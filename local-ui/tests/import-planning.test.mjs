import test from 'node:test';
import assert from 'node:assert/strict';
import {planTodoImport, ImportPlanningError, TODO_SOURCE_FORMAT, TODO_TARGET_FORMAT, TODO_PLAN_LIMITS} from '../import-planning/todos.mjs';
import {recheckTodoTarget} from '../import-planning/recheck.mjs';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createLocalApi} from '../frontend/web/local/api.mjs';

const OWNER = '10000000-0000-4000-8000-000000000001';
const TARGET = '00000000-0000-4000-8000-000000000001';
const A = '20000000-0000-4000-8000-000000000001';
const B = '20000000-0000-4000-8000-000000000002';
const STAMP = '2026-11-09T00:00:00.000Z';
const binding = () => ({sourceNamespace: 'synthetic:desktop-transfer', sourceOwnerId: OWNER, targetOwnerId: TARGET});
const todo = (changes = {}) => ({id: A, date: '2026-11-09', text: 'Synthetic todo', completed: 0, version: 3,
  created_at: STAMP, updated_at: STAMP, deleted_at: null, ...changes});
const source = (rows = [todo()]) => ({format: TODO_SOURCE_FORMAT, namespace: binding().sourceNamespace,
  owner_id: OWNER, exported_at: STAMP, coverage: 'todos-only-v1', todos: rows});
const target = () => ({format: TODO_TARGET_FORMAT, owner_id: TARGET, entities: [], origins: []});
const origin = (changes = {}) => ({sourceNamespace: binding().sourceNamespace, sourceOwnerId: OWNER, sourceId: A, targetId: A, ...changes});
const proposal = (changes = {}) => {
  const value = {...todo(), completed: false, ...changes}, scope = 'local:v1:' + TARGET;
  return {key: JSON.stringify([scope, 'todo', value.id]), scope, kind: 'todo', id: value.id, value};
};
function invalid(fn, code) {
  assert.throws(fn, error => error instanceof ImportPlanningError && (!code || error.code === code));
}

test('proposes exact local todo wrappers and preserves source values without mutation', () => {
  const input = source([todo({text: '中文 🌊\nsecond line', completed: 1})]), local = target();
  const before = structuredClone({input, local}), plan = planTodoImport(input, local, binding());
  assert.deepEqual({input, local}, before);
  assert.equal(plan.canApply, false); assert.equal(plan.sourceProvenanceVerified, false);
  assert.deepEqual(plan.counts, {new: 1, exactDuplicates: 0, conflicts: 0});
  assert.equal(plan.entries[0].proposal.value.text, input.todos[0].text);
  assert.equal(plan.entries[0].proposal.value.completed, true);
  assert.equal(plan.entries[0].proposal.value.version, 3);
  assert.deepEqual(JSON.parse(plan.entries[0].sourceIdentity), [input.namespace, OWNER, 'todo', A]);
  assert(Object.isFrozen(plan.entries[0].proposal.value));
});

test('synthetic proposals are readable by the actual local API without any importer', async () => {
  const db = createMemoryDB(), plan = planTodoImport(source([todo({completed: 1}), todo({id: B, deleted_at: STAMP})]), target(), binding());
  // Test-only storage of synthetic proposals checks the wrapper contract. Production has no apply function.
  await db.transaction(['entities'], 'readwrite', async tx => { for (const entry of plan.entries) await tx.put('entities', entry.proposal); });
  const api = createLocalApi({db, now: () => Date.parse(STAMP), ownerId: TARGET});
  const result = await api('/todos?date=2026-11-09');
  assert.equal(result.items.length, 1); assert.equal(result.items[0].id, A); assert.equal(result.items[0].completed, true);
  assert.equal(plan.entries.find(row => row.proposal.id === B).reason, 'retained-source-tombstone');
});

test('exact duplicate needs the same source identity and complete equal content', () => {
  const local = target(); local.entities = [proposal()]; local.origins = [origin()];
  const plan = planTodoImport(source(), local, binding());
  assert.equal(plan.entries[0].status, 'exact-duplicate');
  assert.deepEqual(plan.counts, {new: 0, exactDuplicates: 1, conflicts: 0});
});

test('an equal occupied UUID without source provenance remains a conflict', () => {
  const local = target(); local.entities = [proposal()];
  assert.equal(planTodoImport(source(), local, binding()).entries[0].reason, 'unmapped-target-identity-collision');
  local.origins = [origin({sourceNamespace: 'another:source'})];
  assert.equal(planTodoImport(source(), local, binding()).entries[0].status, 'conflict');
});

test('a previously explicit target mapping is respected, never generated', () => {
  const local = target(); local.entities = [proposal({id: B})]; local.origins = [origin({targetId: B})];
  const plan = planTodoImport(source(), local, binding());
  assert.equal(plan.entries[0].status, 'exact-duplicate'); assert.equal(plan.entries[0].proposal.id, B);
  assert.equal(JSON.parse(plan.entries[0].sourceIdentity).at(-1), A);
});

test('changed text, version, local note or template link are conflicts, without overwrite', () => {
  for (const changes of [{text: 'Local edit'}, {version: 4}, {note: 'Local note'}, {note: 'n'.repeat(4000)}, {template_id: B}]) {
    const local = target(); local.entities = [proposal(changes)]; local.origins = [origin()];
    const before = structuredClone(local), entry = planTodoImport(source(), local, binding()).entries[0];
    assert.equal(entry.status, 'conflict'); assert.equal(entry.reason, 'existing-content-differs'); assert.deepEqual(local, before);
  }
});

test('a missing previously mapped target is a conflict, not automatic recreation', () => {
  const local = target(); local.origins = [origin()];
  assert.equal(planTodoImport(source(), local, binding()).entries[0].reason, 'previous-target-missing');
});

test('source and target owner/namespace bindings are explicit', () => {
  for (const change of [{sourceOwnerId: TARGET}, {sourceNamespace: 'another:source'}, {targetOwnerId: OWNER}]) {
    invalid(() => planTodoImport(source(), target(), {...binding(), ...change}));
  }
  const local = target(); local.entities = [proposal()]; local.entities[0].scope = 'local:v1:' + OWNER;
  invalid(() => planTodoImport(source(), local, binding()), 'TARGET_SCOPE_MISMATCH');
});

test('rejects raw backup and credential-bearing or unsupported input fields', () => {
  invalid(() => planTodoImport({data: {}, sha256: 'synthetic'}, target(), binding()));
  for (const field of ['users', 'api_keys', 'audit', 'idempotency', 'password', 'token', 'memo_notes', 'todo_templates']) {
    const input = source(); input[field] = [];
    invalid(() => planTodoImport(input, target(), binding()));
  }
  for (const field of ['user_id', 'template_id', 'note', 'authorization', 'constructor']) {
    const input = source(); input.todos[0][field] = 'synthetic';
    invalid(() => planTodoImport(input, target(), binding()));
  }
});

test('rejects invalid business fields rather than normalizing or dropping them', () => {
  const changes = [{completed: true}, {completed: 2}, {version: 0}, {version: Number.MAX_SAFE_INTEGER},
    {date: '2026-02-30'}, {date: '0000-01-01'}, {text: '  trim would change source  '}, {text: ''}, {text: '\ud800'},
    {text: 'bad\u0000text'}, {text: 'x'.repeat(501)}, {id: A.toUpperCase().replace('2', 'A')},
    {created_at: '2026-11-10T00:00:00.000Z'}, {updated_at: '2026-11-09T00:00:00Z'},
    {deleted_at: '2026-11-10T00:00:00.000Z'}];
  for (const value of changes) invalid(() => planTodoImport(source([todo(value)]), target(), binding()));
});

test('rejects duplicate sources, ambiguous provenance and inconsistent target keys', () => {
  invalid(() => planTodoImport(source([todo(), todo()]), target(), binding()), 'DUPLICATE_SOURCE_ID');
  const local = target(); local.entities = [proposal(), proposal()];
  invalid(() => planTodoImport(source(), local, binding()), 'DUPLICATE_TARGET_ID');
  local.entities = []; local.origins = [origin(), origin()];
  invalid(() => planTodoImport(source(), local, binding()), 'AMBIGUOUS_ORIGIN');
  local.origins = [origin(), origin({sourceNamespace: 'other'})];
  invalid(() => planTodoImport(source(), local, binding()), 'AMBIGUOUS_ORIGIN');
  local.origins = []; local.entities = [proposal()]; local.entities[0].key += 'x';
  invalid(() => planTodoImport(source(), local, binding()), 'TARGET_SCOPE_MISMATCH');
});

test('untrusted getters, sparse arrays and extra properties are rejected without execution', () => {
  const input = source(); let called = 0;
  Object.defineProperty(input.todos[0], 'text', {get() { called++; throw new Error('must not execute'); }, enumerable: true});
  invalid(() => planTodoImport(input, target(), binding())); assert.equal(called, 0);
  const sparse = source(); sparse.todos = new Array(1); invalid(() => planTodoImport(sparse, target(), binding()));
  const extra = source(); extra.todos.token = 'synthetic'; invalid(() => planTodoImport(extra, target(), binding()));
});

test('limits bound planning and the empty projection remains explicitly incomplete', () => {
  const empty = planTodoImport(source([]), target(), binding());
  assert.deepEqual(empty.entries, []); assert.equal(empty.coverage, 'todos-only-v1'); assert.equal(empty.canApply, false);
  const tooMany = source([]); tooMany.todos = new Array(TODO_PLAN_LIMITS.records + 1);
  invalid(() => planTodoImport(tooMany, target(), binding()));
  const large = source(Array.from({length: 6000}, (_, index) => todo({id: '20000000-0000-4000-8000-' + String(index).padStart(12, '0'), text: '中'.repeat(500)})));
  invalid(() => planTodoImport(large, target(), binding()), 'PLAN_TOO_LARGE');
});

test('ordering is deterministic and plans retain no mutable caller references', () => {
  const input = source([todo({id: B}), todo()]), plan = planTodoImport(input, target(), binding());
  assert.deepEqual(plan.entries.map(entry => entry.proposal.id), [A, B]);
  input.todos[0].text = 'changed after planning';
  assert.equal(plan.entries[1].proposal.value.text, 'Synthetic todo');
});

test('recheck ignores collection and property order without mutating snapshots', () => {
  const reviewed = target(); reviewed.entities = [proposal(), proposal({id: B})];
  reviewed.origins = [origin(), origin({sourceId: B, targetId: B})];
  const current = structuredClone(reviewed);
  current.entities.reverse(); current.origins.reverse();
  current.entities[0].value = Object.fromEntries(Object.entries(current.entities[0].value).reverse());
  const before = structuredClone({reviewed, current});
  const result = recheckTodoTarget(source(), reviewed, current, binding());
  assert.equal(result.targetSnapshotUnchanged, true);
  assert.equal(result.canApply, false); assert.equal(result.sourceProvenanceVerified, false);
  assert.deepEqual({reviewed, current}, before); assert(Object.isFrozen(result.currentCounts));
});

test('recheck detects additions, edits, deletions and origin changes even for unrelated todos', () => {
  const reviewed = target(); reviewed.entities = [proposal({id: B})];
  const cases = [
    snapshot => snapshot.entities.push(proposal()),
    snapshot => { snapshot.entities[0].value.text = 'Edited after review'; },
    snapshot => { snapshot.entities[0].value.note = 'Local note'; },
    snapshot => { snapshot.entities = []; },
    snapshot => snapshot.origins.push(origin({sourceId: B, targetId: B})),
  ];
  for (const change of cases) {
    const current = structuredClone(reviewed); change(current);
    const result = recheckTodoTarget(source(), reviewed, current, binding());
    assert.equal(result.targetSnapshotUnchanged, false);
    assert.equal(result.canApply, false);
  }
});

test('recheck validates both snapshots and does not mistake invalid inputs for unchanged', () => {
  const malformed = target(); malformed.entities = [proposal()]; malformed.entities[0].key = 'wrong';
  invalid(() => recheckTodoTarget(source(), malformed, target(), binding()), 'TARGET_SCOPE_MISMATCH');
  invalid(() => recheckTodoTarget(source(), target(), malformed, binding()), 'TARGET_SCOPE_MISMATCH');
  const current = target(); current.owner_id = OWNER;
  invalid(() => recheckTodoTarget(source(), target(), current, binding()), 'TARGET_BINDING_MISMATCH');
});
