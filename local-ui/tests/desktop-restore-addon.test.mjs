import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {setImmediate as nextTurn} from 'node:timers/promises';
import test from 'node:test';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {canonical, digest, LOCAL_DATABASE_NAME, LOCAL_OWNER_ID, LOCAL_SCOPE} from '../frontend/web/local/common.mjs';
import {createMemoryDB, OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {createDesktopImportController} from '../import-planning/desktop-addon.mjs';
import {exportDesktopBackup} from '../import-planning/logical-backup.mjs';
import {createDesktopTodoImportSession} from '../import-planning/transaction.mjs';

const format = 'haoduoyu-desktop-logical-backup-v1';
const fileDigest = json => createHash('sha256').update(json, 'utf8').digest('hex');
const error = code => ({state: 'error', code});
const result = value => ({state: 'ok', value});
const counts = Object.fromEntries(OFFLINE_STORES.map(store => [store, 1]));
const put = (db, store, row) => db.transaction([store], 'readwrite', tx => tx.put(store, row));
const snapshot = db => db.transaction(OFFLINE_STORES, 'readonly', async tx =>
  Promise.all(OFFLINE_STORES.map(store => tx.getAll(store))));

async function syntheticBackup(extraMeta = []) {
  const db = createMemoryDB();
  for (const store of OFFLINE_STORES) await put(db, store, {key: 'synthetic-' + store, content: '恢复样本 🌱'});
  for (const row of extraMeta) await put(db, 'meta', row);
  const {json: backupJson, sha256: backupSha256} = await exportDesktopBackup(db);
  return {backupJson, backupSha256, original: await snapshot(db)};
}

function composerRow(changes = {}) {
  const row = {format: 'haoduoyu-local-composer-v1', scope: LOCAL_SCOPE, kind: 'todo',
    identity: '2026-11-10', text: '', revision: 1, writeId: '21000000-0000-4000-8000-000000000001:1', ...changes};
  row.key ??= JSON.stringify([row.scope, row.format, row.kind, row.identity]);
  return row;
}

function fixture({allowRestore, db = createMemoryDB()} = {}) {
  let opens = 0;
  let jobs = 0;
  const controller = createDesktopImportController({allowRestore, openDatabase: async () => { opens++; return db; }});
  return {
    db,
    get opens() { return opens; },
    async run(op, args) {
      const id = 'recovery-' + ++jobs;
      assert.deepEqual(controller.start(op, id, args), {state: 'pending'});
      const deadline = Date.now() + 10000;
      while (Date.now() < deadline) {
        const state = controller.poll(id);
        if (state.state !== 'pending') return state;
        await nextTurn();
      }
      assert.fail('Desktop recovery job did not settle');
    },
  };
}

test('desktop restore preview gives metadata and exact file digest without opening either profile', async () => {
  const {backupJson, backupSha256} = await syntheticBackup();
  assert.equal(backupSha256, fileDigest(backupJson));
  const expected = result({format, name: LOCAL_DATABASE_NAME, sha256: backupSha256, ...counts});
  for (const allowRestore of [true, false, 'true', undefined]) {
    const target = fixture({allowRestore});
    assert.deepEqual(await target.run('restorePreview', {backupJson}), expected);
    if (allowRestore !== true) {
      assert.deepEqual(await target.run('restoreApply', {backupJson, backupSha256, verifyOnly: false}), error('RESTORE_DISABLED'));
    }
    assert.equal(target.opens, 0);
  }
});

test('invalid structure, checksum, logical identity, canonical encoding and file hashes stop before storage', async () => {
  const {backupJson, backupSha256} = await syntheticBackup();
  const target = fixture({allowRestore: true});
  const envelope = JSON.parse(backupJson);
  const encode = async payload => canonical({payload, sha256: await digest(payload)});
  const invalid = [
    '{',
    canonical({...envelope, sha256: '0'.repeat(64)}),
    await encode({...envelope.payload, format: 'haoduoyu-synthetic-logical-backup-v1'}),
    await encode({...envelope.payload, name: 'haoduoyu-synthetic-wrong'}),
    backupJson + '\n',
    backupJson.replace('"payload":', '"payload":null,"payload":'),
    ' '.repeat(16 * 1024 * 1024 + 1),
  ];
  for (const invalidJson of invalid) {
    assert.deepEqual(await target.run('restorePreview', {backupJson: invalidJson}), error('BACKUP_INVALID'));
    assert.deepEqual(await target.run('restoreApply',
      {backupJson: invalidJson, backupSha256: fileDigest(invalidJson), verifyOnly: false}), error('BACKUP_INVALID'));
  }
  assert.deepEqual(await target.run('restoreApply', {backupJson, backupSha256: '0'.repeat(64), verifyOnly: false}),
    error('BACKUP_DIGEST_MISMATCH'));
  assert.deepEqual(await target.run('restoreApply', {backupJson, backupSha256, verifyOnly: 'false'}),
    error('IMPORT_BAD_REQUEST'));
  assert.equal(target.opens, 0);
});

test('restore writes all four stores once and exact replays and verification are no-ops', async () => {
  const {backupJson, backupSha256, original} = await syntheticBackup();
  const target = fixture({allowRestore: true});
  const apply = verifyOnly => target.run('restoreApply', {backupJson, backupSha256, verifyOnly});
  assert.deepEqual(await apply(false), result({status: 'restored', sha256: backupSha256, ...counts}));
  assert.deepEqual(await snapshot(target.db), original);
  assert.deepEqual(await apply(false), result({status: 'already-restored', sha256: backupSha256, ...counts}));
  assert.deepEqual(await apply(true), result({status: 'already-restored', sha256: backupSha256, ...counts}));
  assert.deepEqual(await snapshot(target.db), original);
});

test('a desktop backup preserves imported todos, a saved note and the receipt across isolated recovery and rollback', async () => {
  const date = '2026-11-10';
  const stamp = date + 'T00:00:00.000Z';
  const binding = {
    sourceNamespace: 'synthetic:desktop-upgrade-rollback',
    sourceOwnerId: '41000000-0000-4000-8000-000000000001',
    targetOwnerId: LOCAL_OWNER_ID,
  };
  const todos = ['合成待办一', '合成待办二'].map((text, index) => ({
    id: '42000000-0000-4000-8000-00000000000' + (index + 1),
    text, date, version: 1, completed: index, created_at: stamp, updated_at: stamp, deleted_at: null,
  }));
  const source = fixture();
  const {value: {previewId, newCount, conflictCount}} = await source.run('preview', {
    sourceOwnerId: binding.sourceOwnerId, sourceNamespace: binding.sourceNamespace,
    sourceJson: JSON.stringify({format: 'haoduoyu-business-todos-v1', namespace: binding.sourceNamespace,
      owner_id: binding.sourceOwnerId, exported_at: stamp, coverage: 'todos-only-v1', todos}),
  });
  assert.deepEqual([newCount, conflictCount], [2, 0]);
  const {value: {sha256: importBackupSha}} = await source.run('backup', {previewId});
  const {value: {receiptId, inserted}} = await source.run('commit', {previewId, backupSha256: importBackupSha});
  assert.equal(inserted, 2);

  const noteId = '43000000-0000-4000-8000-000000000001';
  const beforeText = '升级前的合成便笺 🌱';
  const afterText = '候选版修改后的合成便笺';
  const apiFor = db => createLocalApi({db, now: () => Date.parse(stamp)});
  const saveNote = (db, version, saveId, text) => apiFor(db)('/note-entries/' + noteId, {
    method: 'PUT', body: {version, save_id: saveId, date, category: 'life', text, labels: ['学习']},
  });
  const checkRecords = async (db, text) => {
    const api = apiFor(db);
    const {items} = await api('/todos?date=' + date);
    assert.deepEqual(items.map(row => row.id).sort(), todos.map(row => row.id));
    const {entries} = await api('/note-entries?date=' + date);
    assert.deepEqual(entries.map(row => ({id: row.id, text: row.text})), [{id: noteId, text}]);
    const receipt = await createDesktopTodoImportSession({db, binding}).verify(receiptId);
    assert.deepEqual(receipt, {verified: true, inserted: 2});
  };
  const backup = async target => {
    const state = await target.run('backupExport', {});
    assert.equal(state.state, 'ok');
    assert.equal(state.value.sha256, fileDigest(state.value.json));
    return state.value;
  };
  const restore = (target, saved, verifyOnly = false) => target.run('restoreApply', {
    backupJson: saved.json, backupSha256: saved.sha256, verifyOnly,
  });

  await saveNote(source.db, 0, '43000000-0000-4000-8000-000000000002', beforeText);
  const before = await backup(source);
  const candidate = fixture({allowRestore: true});
  assert.equal((await restore(candidate, before)).value?.status, 'restored');
  await checkRecords(candidate.db, beforeText);
  assert.deepEqual(await backup(candidate), before);

  await saveNote(candidate.db, 1, '43000000-0000-4000-8000-000000000003', afterText);
  const after = await backup(candidate);
  assert.notEqual(after.sha256, before.sha256);
  const recovered = fixture({allowRestore: true});
  assert.equal((await restore(recovered, after)).value?.status, 'restored');
  const reopened = fixture({allowRestore: true, db: recovered.db});
  assert.equal((await restore(reopened, after, true)).value?.status, 'already-restored');
  await checkRecords(reopened.db, afterText);
  assert.deepEqual(await backup(reopened), after);

  assert.deepEqual(await restore(candidate, before), error('BACKUP_TARGET_CONFLICT'));
  assert.deepEqual(await backup(candidate), after);
  const rollback = fixture({allowRestore: true});
  assert.equal((await restore(rollback, before)).value?.status, 'restored');
  await checkRecords(rollback.db, beforeText);
  assert.deepEqual(await backup(rollback), before);
  assert.deepEqual(await backup(source), before);
});

test('a nonempty different target always conflicts, and verify-only never repopulates an emptied target', async () => {
  const {backupJson, backupSha256} = await syntheticBackup();
  const target = fixture({allowRestore: true});
  const apply = verifyOnly => target.run('restoreApply', {backupJson, backupSha256, verifyOnly});
  const empty = await snapshot(target.db);
  assert.deepEqual(await apply(true), error('BACKUP_TARGET_CONFLICT'));
  assert.deepEqual(await snapshot(target.db), empty);

  await put(target.db, 'outbox', {key: 'synthetic-conflict', value: 'preserve'});
  const occupied = await snapshot(target.db);
  assert.deepEqual(await apply(false), error('BACKUP_TARGET_CONFLICT'));
  assert.deepEqual(await apply(true), error('BACKUP_TARGET_CONFLICT'));
  assert.deepEqual(await snapshot(target.db), occupied);
});

test('completed-workspace verification tolerates only additional first-write empty composer placeholders', async () => {
  const {backupJson, backupSha256} = await syntheticBackup();
  const target = fixture({allowRestore: true});
  const apply = verifyOnly => target.run('restoreApply', {backupJson, backupSha256, verifyOnly});
  assert.equal((await apply(false)).value.status, 'restored');
  await put(target.db, 'meta', composerRow());
  await put(target.db, 'meta', composerRow({kind: 'future', identity: ''}));
  const unchanged = await snapshot(target.db);
  assert.deepEqual(await apply(true), result({status: 'already-restored', sha256: backupSha256, ...counts}));
  assert.deepEqual(await apply(false), error('BACKUP_TARGET_CONFLICT'));
  assert.deepEqual(await snapshot(target.db), unchanged);
});

test('verification rejects additional near-match placeholders and additional rows outside meta', async () => {
  const {backupJson, backupSha256} = await syntheticBackup();
  const args = {backupJson, backupSha256};
  const candidates = [
    ['meta', composerRow({text: 'synthetic edit'})],
    ['meta', composerRow({revision: 2, writeId: '21000000-0000-4000-8000-000000000001:2'})],
    ['meta', composerRow({writeId: 'invalid:1'})],
    ['meta', composerRow({scope: 'local:v1:foreign'})],
    ['meta', composerRow({format: 'other-v1'})],
    ['meta', composerRow({extra: true})],
    ['meta', composerRow({identity: '2026-02-29'})],
    ['meta', composerRow({kind: 'future'})],
    ['meta', composerRow({key: 'other-key'})],
    ['outbox', composerRow()],
  ];
  for (const [store, row] of candidates) {
    const target = fixture({allowRestore: true});
    assert.equal((await target.run('restoreApply', {...args, verifyOnly: false})).value.status, 'restored');
    await put(target.db, store, row);
    const unchanged = await snapshot(target.db);
    assert.deepEqual(await target.run('restoreApply', {...args, verifyOnly: true}), error('BACKUP_TARGET_CONFLICT'));
    assert.deepEqual(await snapshot(target.db), unchanged);
  }
});

test('verification still compares every composer key already in the backup', async () => {
  const original = composerRow();
  const {backupJson, backupSha256} = await syntheticBackup([original]);
  const target = fixture({allowRestore: true});
  const args = {backupJson, backupSha256};
  assert.equal((await target.run('restoreApply', {...args, verifyOnly: false})).value.status, 'restored');
  await put(target.db, 'meta', {...original, writeId: '21000000-0000-4000-8000-000000000002:1'});
  const unchanged = await snapshot(target.db);
  assert.deepEqual(await target.run('restoreApply', {...args, verifyOnly: true}), error('BACKUP_TARGET_CONFLICT'));
  assert.deepEqual(await snapshot(target.db), unchanged);
});

test('a failure after writes to multiple stores aborts all restoration and allows a clean retry', async () => {
  const {backupJson, backupSha256, original} = await syntheticBackup();
  const db = createMemoryDB();
  let armed = true;
  const target = fixture({allowRestore: true, db: {...db, transaction(stores, mode, work) {
    return db.transaction(stores, mode, async tx => {
      let successfulWrites = 0;
      return work({...tx, async put(store, row) {
        await tx.put(store, row);
        if (armed && ++successfulWrites === 2) {
          armed = false;
          throw new Error('simulated storage interruption');
        }
      }});
    });
  }}});
  const empty = await snapshot(db);
  const args = {backupJson, backupSha256, verifyOnly: false};
  assert.deepEqual(await target.run('restoreApply', args), error('IMPORT_INTERNAL'));
  assert.deepEqual(await snapshot(db), empty);
  assert.deepEqual(await target.run('restoreApply', args), result({status: 'restored', sha256: backupSha256, ...counts}));
  assert.deepEqual(await snapshot(db), original);
});
