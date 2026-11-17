import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {mkdtempSync, rmdirSync, unlinkSync} from 'node:fs';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import test from 'node:test';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {assertOfflineData, OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {TODO_SOURCE_FORMAT} from '../import-planning/todos.mjs';
import {createTodoImportSession} from '../import-planning/transaction.mjs';

const {DatabaseSync} = await import('node:sqlite').catch(error => {
  if (error.code !== 'ERR_UNKNOWN_BUILTIN_MODULE') throw error;
  return {};
});
const durableTest = (name, run) => test(name, {skip: !DatabaseSync && 'Node SQLite is unavailable'}, run);

const binding = Object.freeze({
  sourceNamespace: 'synthetic:durable-transfer',
  sourceOwnerId: '10000000-0000-4000-8000-000000000001',
  targetOwnerId: '10000000-0000-4000-8000-000000000002',
});
const A = '20000000-0000-4000-8000-000000000001';
const B = '20000000-0000-4000-8000-000000000002';
const C = '20000000-0000-4000-8000-000000000003';
const DATE = '2026-11-09';
const STAMP = DATE + 'T00:00:00.000Z';
const todo = (id = A, changes = {}) => ({
  id, date: DATE, text: 'Synthetic todo 🌱', completed: 0, version: 1,
  created_at: STAMP, updated_at: STAMP, deleted_at: null, ...changes,
});
const source = (...todos) => ({
  format: TODO_SOURCE_FORMAT, namespace: binding.sourceNamespace, owner_id: binding.sourceOwnerId,
  exported_at: STAMP, coverage: 'todos-only-v1', todos,
});
function localTodo(id, {owner = binding.targetOwnerId, ...changes} = {}) {
  const scope = 'local:v1:' + owner;
  return {key: JSON.stringify([scope, 'todo', id]), scope, kind: 'todo', id,
    value: {...todo(id), completed: false, ...changes}};
}

// Test adapter uses a real temporary SQLite file, with no access to app profiles.
// Only the adapter is substituted. Import logic and the todo reader are production modules.
function openTestDB(file, readOnly = false) {
  const database = new DatabaseSync(file, {readOnly});
  if (!readOnly) {
    database.exec('CREATE TABLE IF NOT EXISTS records (store TEXT, key TEXT, value TEXT, PRIMARY KEY (store, key))');
  }
  const get = database.prepare('SELECT value FROM records WHERE store = ? AND key = ?');
  const getAll = database.prepare('SELECT value FROM records WHERE store = ? ORDER BY key');
  const put = database.prepare('INSERT OR REPLACE INTO records VALUES (?, ?, ?)');
  const remove = database.prepare('DELETE FROM records WHERE store = ? AND key = ?');
  let tail = Promise.resolve();
  let failAfter = 0;
  return {
    close: () => database.close(),
    failOnWrite(number) { failAfter = number; },
    transaction(stores, mode, work) {
      const operation = tail.then(async () => {
        let writes = 0;
        function check(store, write = false) {
          assert(stores.includes(store) && OFFLINE_STORES.includes(store));
          if (write) {
            assert.equal(mode, 'readwrite');
            if (++writes === failAfter) {
              failAfter = 0;
              throw new Error('synthetic interrupted write');
            }
          }
        }
        database.exec(mode === 'readwrite' ? 'BEGIN IMMEDIATE' : 'BEGIN');
        try {
          const result = await work({
            async get(store, key) {
              check(store);
              const row = get.get(store, key);
              return row && JSON.parse(row.value);
            },
            async getAll(store) {
              check(store);
              return getAll.all(store).map(row => JSON.parse(row.value));
            },
            async put(store, row) {
              check(store, true);
              assertOfflineData(row);
              assert.equal(typeof row.key, 'string');
              put.run(store, row.key, JSON.stringify(row));
            },
            async delete(store, key) {
              check(store, true);
              remove.run(store, key);
            },
          });
          database.exec('COMMIT');
          return result;
        } catch (error) {
          database.exec('ROLLBACK');
          throw error;
        }
      });
      tail = operation.catch(() => {});
      return operation;
    },
  };
}

function fixture(t) {
  const directory = mkdtempSync(join(tmpdir(), 'haoduoyu-synthetic-import-'));
  const file = join(directory, 'synthetic.sqlite');
  let db = openTestDB(file);
  t.after(() => {
    db.close();
    unlinkSync(file);
    rmdirSync(directory);
  });
  return {
    file,
    get db() { return db; },
    session: () => createTodoImportSession({db, binding}),
    reopen() {
      db.close();
      db = openTestDB(file);
    },
  };
}

function verifyInFreshProcess(file, receiptId) {
  const script = `
    import assert from 'node:assert/strict';
    import {DatabaseSync} from 'node:sqlite';
    const [importer, offline, file, receiptId, config] = process.argv.slice(1);
    const {createTodoImportSession} = await import(importer);
    const {assertOfflineData, OFFLINE_STORES} = await import(offline);
    ${openTestDB.toString()}
    const db = openTestDB(file, true);
    try {
      const session = createTodoImportSession({db, binding: JSON.parse(config)});
      console.log(JSON.stringify(await session.verify(receiptId)));
    } finally {
      db.close();
    }
  `;
  const child = spawnSync(process.execPath, ['--input-type=module', '-e', script,
    new URL('../import-planning/transaction.mjs', import.meta.url).href,
    new URL('../frontend/web/offline/db.mjs', import.meta.url).href,
    file, receiptId, JSON.stringify(binding)], {encoding: 'utf8', timeout: 15000});
  assert.ifError(child.error);
  assert.equal(child.status, 0, child.stderr);
  return JSON.parse(child.stdout);
}

const readStore = (db, store) => db.transaction([store], 'readonly', tx => tx.getAll(store));
const writeRow = (db, store, row) => db.transaction([store], 'readwrite', tx => tx.put(store, row));
const snapshot = db => db.transaction(OFFLINE_STORES, 'readonly', async tx => {
  return Promise.all(OFFLINE_STORES.map(store => tx.getAll(store)));
});

durableTest('commits new todos and tombstones, verifies and deduplicates after reopen, then rolls back safely', async t => {
  const rig = fixture(t);
  const existing = localTodo(C, {note: 'Preserve synthetic note'});
  const otherOwner = localTodo(A, {owner: binding.sourceOwnerId, text: 'Preserve other owner'});
  await writeRow(rig.db, 'entities', existing);
  await writeRow(rig.db, 'entities', otherOwner);
  const input = source(todo(A, {completed: 1, text: '合成记录 🌱'}), todo(B, {deleted_at: STAMP}));
  const session = rig.session();
  const review = await session.preview(input);
  assert(Object.isFrozen(review));
  assert.deepEqual(review.counts, {new: 2, exactDuplicates: 0, conflicts: 0});
  const receipt = await session.commit(review);
  assert.equal(receipt.inserted, 2);
  assert.equal(receipt.exactDuplicates, 0);
  assert.equal(typeof receipt.receiptId, 'string');

  const independent = verifyInFreshProcess(rig.file, receipt.receiptId);
  assert.equal(independent.verified, true);
  assert.equal(independent.inserted, 2);
  rig.reopen();
  const restarted = rig.session();
  const verification = await restarted.verify(receipt.receiptId);
  assert.equal(verification.verified, true);
  assert.equal(verification.inserted, 2);
  const localApi = createLocalApi({db: rig.db, ownerId: binding.targetOwnerId, now: () => Date.parse(STAMP)});
  const visible = (await localApi('/todos?date=' + DATE)).items;
  assert.equal(visible.length, 2);
  assert.equal(visible.find(row => row.id === A).text, '合成记录 🌱');
  assert.equal(visible.find(row => row.id === A).completed, true);
  assert(!visible.some(row => row.id === B));
  const beforeReplay = await snapshot(rig.db);
  const duplicate = await restarted.preview(input);
  assert.deepEqual(duplicate.counts, {new: 0, exactDuplicates: 2, conflicts: 0});
  const replay = await restarted.commit(duplicate);
  assert.equal(replay.receiptId, null);
  assert.equal(replay.inserted, 0);
  assert.equal(replay.exactDuplicates, 2);
  assert.deepEqual(await snapshot(rig.db), beforeReplay);

  const rollback = await restarted.rollback(receipt.receiptId);
  assert.equal(rollback.removed, 2);
  rig.reopen();
  assert.deepEqual(new Set(await readStore(rig.db, 'entities')), new Set([existing, otherOwner]));
  const reopened = rig.session();
  await assert.rejects(() => reopened.verify(receipt.receiptId));
  assert.deepEqual((await reopened.preview(input)).counts, {new: 2, exactDuplicates: 0, conflicts: 0});
});

durableTest('one occupied target identity blocks the whole batch without touching preexisting content', async t => {
  const rig = fixture(t);
  await writeRow(rig.db, 'entities', localTodo(A));
  const before = await snapshot(rig.db);
  const session = rig.session();
  const review = await session.preview(source(todo(A), todo(B)));
  assert.deepEqual(review.counts, {new: 1, exactDuplicates: 0, conflicts: 1});
  await assert.rejects(() => session.commit(review), {code: 'IMPORT_CONFLICT'});
  assert.deepEqual(await snapshot(rig.db), before);
});

durableTest('a concurrent edit to a different todo makes the reviewed snapshot stale', async t => {
  const rig = fixture(t);
  const session = rig.session();
  await writeRow(rig.db, 'entities', localTodo(C));
  const review = await session.preview(source(todo()));
  const edited = localTodo(C, {text: 'Synthetic edit after review', version: 2});
  await writeRow(rig.db, 'entities', edited);
  const before = await snapshot(rig.db);
  await assert.rejects(() => session.commit(review), {code: 'IMPORT_STALE'});
  assert.deepEqual(await snapshot(rig.db), before);
});

durableTest('interrupted commit leaves neither todos nor import metadata after reopen', async t => {
  const rig = fixture(t);
  await writeRow(rig.db, 'entities', localTodo(C));
  const before = await snapshot(rig.db);
  const session = rig.session();
  const input = source(todo(A), todo(B));
  const review = await session.preview(input);
  rig.db.failOnWrite(2);
  await assert.rejects(() => session.commit(review));
  rig.reopen();
  assert.deepEqual(await snapshot(rig.db), before);
  const reopened = rig.session();
  assert.equal((await reopened.commit(await reopened.preview(input))).inserted, 2);
});

durableTest('only the original review authorizes committing the captured source snapshot', async t => {
  const rig = fixture(t);
  const input = source(todo());
  const session = rig.session();
  const review = await session.preview(input);
  input.todos[0].text = 'Synthetic text changed after review';
  input.todos.push(todo(B));
  const before = await snapshot(rig.db);
  await assert.rejects(() => session.commit(structuredClone(review)));
  await assert.rejects(() => rig.session().commit(review));
  assert.deepEqual(await snapshot(rig.db), before);
  assert.equal((await session.commit(review)).inserted, 1);
  assert.deepEqual(await readStore(rig.db, 'entities'), [localTodo(A)]);
});

durableTest('changed imported content blocks both verification and rollback of every row in the batch', async t => {
  const rig = fixture(t);
  const session = rig.session();
  const review = await session.preview(source(todo(A), todo(B)));
  const receipt = await session.commit(review);
  await writeRow(rig.db, 'entities', localTodo(B, {text: 'Preserve a later synthetic edit', version: 2}));
  const before = await snapshot(rig.db);
  await assert.rejects(() => session.verify(receipt.receiptId));
  await assert.rejects(() => session.rollback(receipt.receiptId));
  assert.deepEqual(await snapshot(rig.db), before);
});

durableTest('an interrupted rollback leaves the applied rows and receipt intact after reopen', async t => {
  const rig = fixture(t);
  const session = rig.session();
  const receipt = await session.commit(await session.preview(source(todo(A), todo(B))));
  const before = await snapshot(rig.db);
  rig.db.failOnWrite(2);
  await assert.rejects(() => session.rollback(receipt.receiptId));
  rig.reopen();
  assert.deepEqual(await snapshot(rig.db), before);
  const restarted = rig.session();
  assert.equal((await restarted.verify(receipt.receiptId)).verified, true);
  assert.equal((await restarted.rollback(receipt.receiptId)).removed, 2);
});

durableTest('missing persisted import metadata blocks verification and rollback without touching data', async t => {
  const rig = fixture(t);
  const session = rig.session();
  const receipt = await session.commit(await session.preview(source(todo(A), todo(B))));
  const related = (await readStore(rig.db, 'meta')).filter(row => row.key.includes(receipt.receiptId));
  assert(related.length > 0);
  await rig.db.transaction(['meta'], 'readwrite', async tx => {
    for (const row of related) await tx.delete('meta', row.key);
  });
  const before = await snapshot(rig.db);
  await assert.rejects(() => session.verify(receipt.receiptId));
  await assert.rejects(() => session.rollback(receipt.receiptId));
  assert.deepEqual(await snapshot(rig.db), before);
});

durableTest('parallel commits from the same reviewed target cannot both apply', async t => {
  const rig = fixture(t);
  const first = rig.session();
  const second = rig.session();
  const [firstReview, secondReview] = await Promise.all([
    first.preview(source(todo(A))), second.preview(source(todo(B))),
  ]);
  const results = await Promise.allSettled([first.commit(firstReview), second.commit(secondReview)]);
  assert.equal(results.filter(result => result.status === 'fulfilled').length, 1);
  assert.equal(results.find(result => result.status === 'rejected').reason.code, 'IMPORT_STALE');
  assert.equal((await readStore(rig.db, 'entities')).length, 1);
});
