import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync, readFileSync, rmdirSync, unlinkSync, writeFileSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import test from 'node:test';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {canonical, digest} from '../frontend/web/local/common.mjs';
import {createMemoryDB, OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {exportSyntheticBackup, inspectSyntheticBackup, restoreSyntheticBackup} from '../import-planning/logical-backup.mjs';
import {createTodoImportSession} from '../import-planning/transaction.mjs';

const SOURCE_NAME = 'haoduoyu-synthetic-backup-source';
const TARGET_NAME = 'haoduoyu-synthetic-backup-target';
const DATE = '2026-11-10';
const STAMP = DATE + 'T00:00:00.000Z';
const ACTIVE_ID = 'b3000000-0000-4000-8000-000000000001';
const DELETED_ID = 'b3000000-0000-4000-8000-000000000002';
const ACTIVE_TEXT = 'SYNTHETIC PAYLOAD A 合成待办 🌱';
const binding = Object.freeze({
  sourceNamespace: 'synthetic:logical-backup-test',
  sourceOwnerId: 'b1000000-0000-4000-8000-000000000001',
  targetOwnerId: 'b2000000-0000-4000-8000-000000000001',
});
const rows = {
  entities: {key: 'synthetic-unrelated-entity', value: {tags: ['保留', '🌱'], selected: false}},
  outbox: {key: 'synthetic-outbox', value: {type: 'fictional', sequence: 1}},
  conflicts: {key: 'synthetic-conflict', value: {base: null, local: ['草稿']}},
  meta: {key: 'synthetic-meta', value: {revision: 12}},
};
const encoder = new TextEncoder();
const decoder = new TextDecoder('utf-8', {fatal: true});

async function snapshot(db) {
  return db.transaction(OFFLINE_STORES, 'readonly', async tx => {
    const result = {};
    for (const store of OFFLINE_STORES) {
      result[store] = (await tx.getAll(store)).sort((a, b) => a.key.localeCompare(b.key));
    }
    return result;
  });
}

async function makeSource() {
  const db = createMemoryDB();
  await db.transaction(OFFLINE_STORES, 'readwrite', async tx => {
    for (const [store, row] of Object.entries(rows)) await tx.put(store, row);
  });
  const common = {date: DATE, version: 2, created_at: STAMP, updated_at: STAMP};
  const input = {
    format: 'haoduoyu-business-todos-v1', namespace: binding.sourceNamespace, owner_id: binding.sourceOwnerId,
    exported_at: STAMP, coverage: 'todos-only-v1', todos: [
      {...common, id: ACTIVE_ID, text: ACTIVE_TEXT, completed: 1, deleted_at: null},
      {...common, id: DELETED_ID, text: 'Synthetic tombstone', completed: 0, deleted_at: STAMP},
    ],
  };
  const session = createTodoImportSession({db, binding});
  const {receiptId} = await session.commit(await session.preview(input));
  return {db, receiptId};
}

function restoreInFreshProcess(file, receiptId) {
  const script = `
    import {readFileSync} from 'node:fs';
    const [backup, offline, importer, local, file, receiptId, target, config, date] = process.argv.slice(1);
    const {inspectSyntheticBackup, restoreSyntheticBackup} = await import(backup);
    const {createMemoryDB} = await import(offline);
    const {createTodoImportSession} = await import(importer);
    const {createLocalApi} = await import(local);
    const bytes = readFileSync(file);
    const db = createMemoryDB();
    const binding = JSON.parse(config);
    const info = await inspectSyntheticBackup(bytes);
    const restored = await restoreSyntheticBackup({db, name: target, bytes});
    const proof = await createTodoImportSession({db, binding}).verify(receiptId);
    const api = createLocalApi({db, ownerId: binding.targetOwnerId, now: () => Date.parse(date + 'T00:00:00.000Z')});
    console.log(JSON.stringify({info, restored, proof, visible: (await api('/todos?date=' + date)).items}));
  `;
  const modules = [
    '../import-planning/logical-backup.mjs', '../frontend/web/offline/db.mjs',
    '../import-planning/transaction.mjs', '../frontend/web/local/api.mjs',
  ].map(path => new URL(path, import.meta.url).href);
  const child = spawnSync(process.execPath, ['--input-type=module', '-e', script,
    ...modules, file, receiptId, TARGET_NAME, JSON.stringify(binding), DATE], {encoding: 'utf8', timeout: 15000});
  assert.ifError(child.error);
  assert.equal(child.status, 0, child.stderr);
  return JSON.parse(child.stdout);
}

test('an independent backup file restores all four stores and the import receipt in a fresh process', async t => {
  const {db, receiptId} = await makeSource();
  const before = await snapshot(db);
  const bytes = await exportSyntheticBackup({db, name: SOURCE_NAME});
  assert(bytes instanceof Uint8Array);
  assert.deepEqual(await snapshot(db), before);
  db.close();

  const directory = mkdtempSync(join(tmpdir(), 'haoduoyu-synthetic-backup-'));
  const file = join(directory, 'synthetic-backup.json');
  t.after(() => { unlinkSync(file); rmdirSync(directory); });
  writeFileSync(file, bytes, {flag: 'wx'});
  const fromDisk = readFileSync(file);
  const info = await inspectSyntheticBackup(fromDisk);
  const counts = Object.fromEntries(OFFLINE_STORES.map(store => [store, before[store].length]));
  assert.equal(info.name, SOURCE_NAME);
  assert.deepEqual({...info.counts}, counts);
  assert.match(info.sha256, /^[0-9a-f]{64}$/);

  const child = restoreInFreshProcess(file, receiptId);
  assert.equal(child.info.sha256, info.sha256);
  assert.equal(child.restored.status, 'restored');
  assert.deepEqual(child.restored.counts, counts);
  assert.equal(child.restored.sha256, info.sha256);
  assert.deepEqual(child.proof, {verified: true, inserted: 2});
  assert.equal(child.visible.length, 1);
  assert.equal(child.visible[0].id, ACTIVE_ID);
  assert.equal(child.visible[0].text, ACTIVE_TEXT);

  const target = createMemoryDB();
  await restoreSyntheticBackup({db: target, name: TARGET_NAME, bytes: fromDisk});
  assert.deepEqual(await snapshot(target), before);
  const api = createLocalApi({db: target, ownerId: binding.targetOwnerId, now: () => Date.parse(STAMP)});
  assert.deepEqual((await api('/todos?date=' + DATE)).items.map(row => row.id), [ACTIVE_ID]);
});

test('repeating an exact restore is a no-op and a changed or partially populated target is preserved', async () => {
  const {db} = await makeSource();
  const bytes = await exportSyntheticBackup({db, name: SOURCE_NAME});
  const target = createMemoryDB();
  assert.equal((await restoreSyntheticBackup({db: target, name: TARGET_NAME, bytes})).status, 'restored');
  const restored = await snapshot(target);
  assert.equal((await restoreSyntheticBackup({db: target, name: TARGET_NAME, bytes})).status, 'already-restored');
  assert.deepEqual(await snapshot(target), restored);

  await target.transaction(['meta'], 'readwrite', tx => tx.put('meta', {...rows.meta, value: {revision: 13}}));
  const changed = await snapshot(target);
  await assert.rejects(() => restoreSyntheticBackup({db: target, name: TARGET_NAME, bytes}));
  assert.deepEqual(await snapshot(target), changed);

  const partial = createMemoryDB();
  await partial.transaction(['conflicts'], 'readwrite', tx => tx.put('conflicts', rows.conflicts));
  const populated = await snapshot(partial);
  await assert.rejects(() => restoreSyntheticBackup({db: partial, name: TARGET_NAME, bytes}));
  assert.deepEqual(await snapshot(partial), populated);
});

test('restoring an empty backup to an empty target is a no-op on both attempts', async () => {
  const source = createMemoryDB();
  const bytes = await exportSyntheticBackup({db: source, name: SOURCE_NAME});
  const target = createMemoryDB();
  const empty = await snapshot(target);
  let writes = 0;
  const observed = {
    transaction: (stores, mode, callback) => target.transaction(stores, mode, tx => callback({
      ...tx,
      put(store, row) { writes++; return tx.put(store, row); },
      delete(store, key) { writes++; return tx.delete(store, key); },
    })),
  };
  for (let attempt = 0; attempt < 2; attempt++) {
    const result = await restoreSyntheticBackup({db: observed, name: TARGET_NAME, bytes});
    assert.equal(result.status, 'already-restored');
    assert.deepEqual({...result.counts}, Object.fromEntries(OFFLINE_STORES.map(store => [store, 0])));
  }
  assert.equal(writes, 0);
  assert.deepEqual(await snapshot(target), empty);
});

test('damaged or invalid UTF-8 backups are rejected before starting a target write transaction', async () => {
  const {db} = await makeSource();
  const bytes = await exportSyntheticBackup({db, name: SOURCE_NAME});
  const text = decoder.decode(bytes);
  assert.match(text, /SYNTHETIC PAYLOAD A/);
  const wrongChecksum = encoder.encode(text.replace('SYNTHETIC PAYLOAD A', 'SYNTHETIC PAYLOAD B'));
  const badUtf8 = Uint8Array.from(bytes);
  badUtf8[Math.floor(badUtf8.length / 2)] = 0xff;
  const damaged = [wrongChecksum, badUtf8, bytes.subarray(0, bytes.length - 10)];
  for (const input of damaged) {
    await assert.rejects(() => inspectSyntheticBackup(input));
    const target = {transaction() { assert.fail('damaged backup reached the target database'); }};
    await assert.rejects(() => restoreSyntheticBackup({db: target, name: TARGET_NAME, bytes: input}),
      error => error.code !== 'ERR_ASSERTION');
  }
});

test('a valid checksum cannot authorize unsupported fields, stores, or duplicate records', async () => {
  const {db} = await makeSource();
  const bytes = await exportSyntheticBackup({db, name: SOURCE_NAME});
  const target = {transaction() { assert.fail('unsupported backup reached the target database'); }};
  const alterations = [
    payload => { payload.format = 'haoduoyu-synthetic-logical-backup-v2'; },
    payload => { payload.stores.unknown = []; },
    payload => { delete payload.stores.outbox; },
    payload => { payload.stores.meta.push(payload.stores.meta[0]); },
    payload => { payload.stores.meta[0].private = {password_hash: 'synthetic-marker'}; },
  ];
  for (const alter of alterations) {
    const {payload} = JSON.parse(decoder.decode(bytes));
    alter(payload);
    const malformed = encoder.encode(canonical({payload, sha256: await digest(payload)}));
    await assert.rejects(() => inspectSyntheticBackup(malformed));
    await assert.rejects(() => restoreSyntheticBackup({db: target, name: TARGET_NAME, bytes: malformed}),
      error => error.code !== 'ERR_ASSERTION');
  }
  const duplicate = encoder.encode(decoder.decode(bytes).replace('"payload":', '"payload":null,"payload":'));
  await assert.rejects(() => inspectSyntheticBackup(duplicate));
});

test('a restore interrupted after successful writes across stores leaves the target empty', async () => {
  const {db} = await makeSource();
  const bytes = await exportSyntheticBackup({db, name: SOURCE_NAME});
  const target = createMemoryDB();
  const before = await snapshot(target);
  const touched = new Set();
  const interrupted = {
    transaction: (stores, mode, callback) => target.transaction(stores, mode, tx => callback({
      ...tx,
      async put(store, row) {
        await tx.put(store, row);
        touched.add(store);
        if (touched.size === 2) throw new Error('Synthetic restore interruption');
      },
    })),
  };
  await assert.rejects(() => restoreSyntheticBackup({db: interrupted, name: TARGET_NAME, bytes}));
  assert.equal(touched.size, 2);
  assert.deepEqual(await snapshot(target), before);
  assert.equal((await restoreSyntheticBackup({db: target, name: TARGET_NAME, bytes})).status, 'restored');
  assert.deepEqual(await snapshot(target), await snapshot(db));
});

test('backup and restore reject daily or identical database names and reject forbidden fields on export', async () => {
  const {db} = await makeSource();
  const bytes = await exportSyntheticBackup({db, name: SOURCE_NAME});
  const target = createMemoryDB();
  await assert.rejects(() => exportSyntheticBackup({db, name: 'haoduoyu-standalone-local-v1'}));
  await assert.rejects(() => restoreSyntheticBackup({db: target, name: SOURCE_NAME, bytes}));
  await assert.rejects(() => restoreSyntheticBackup({db: target, name: 'haoduoyu-standalone-local-v1', bytes}));
  assert.deepEqual(await snapshot(target), Object.fromEntries(OFFLINE_STORES.map(store => [store, []])));

  const malformed = {transaction: (_stores, _mode, work) => work({
    getAll: store => store === 'meta' ? [{key: 'synthetic-forbidden', value: {password: 'synthetic-marker'}}] : [],
  })};
  await assert.rejects(() => exportSyntheticBackup({db: malformed, name: SOURCE_NAME}));
});
