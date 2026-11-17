// Pure comparison only. This module has no file, database, browser or transport API.
// The source contract is business-only; a raw server backup is deliberately invalid.
export const TODO_SOURCE_FORMAT = 'haoduoyu-business-todos-v1';
export const TODO_TARGET_FORMAT = 'haoduoyu-local-todo-snapshot-v1';
export const TODO_PLAN_LIMITS = Object.freeze({records: 10000, textBytes: 8 * 1024 * 1024});

const SOURCE_FIELDS = ['id', 'date', 'text', 'completed', 'version', 'created_at', 'updated_at', 'deleted_at'];
const LOCAL_OPTIONAL_FIELDS = ['template_id', 'created_template_id', 'note'];
const UUID = /^[a-f0-9]{8}-[a-f0-9]{4}-[1-8][a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/;
const encoder = new TextEncoder();

export class ImportPlanningError extends TypeError {
  constructor(code, location) {
    super('Invalid import planning input at ' + location);
    this.name = 'ImportPlanningError'; this.code = code; this.location = location;
  }
}
const reject = (location, code = 'INVALID_SCHEMA') => { throw new ImportPlanningError(code, location); };
function object(value, required, optional, location) {
  if (!value || Object.getPrototypeOf(value) !== Object.prototype) reject(location);
  const descriptors = Object.getOwnPropertyDescriptors(value), names = Reflect.ownKeys(descriptors);
  if (names.some(name => typeof name !== 'string' || ![...required, ...optional].includes(name)) ||
      required.some(name => !Object.hasOwn(descriptors, name)) ||
      names.some(name => !Object.hasOwn(descriptors[name], 'value') || !descriptors[name].enumerable)) reject(location);
}
function array(value, location) {
  if (!Array.isArray(value) || Object.getPrototypeOf(value) !== Array.prototype || value.length > TODO_PLAN_LIMITS.records) reject(location);
  const descriptors = Object.getOwnPropertyDescriptors(value), names = Reflect.ownKeys(descriptors);
  if (names.length !== value.length + 1 || names.some(name => name !== 'length' &&
      (typeof name !== 'string' || !/^(0|[1-9]\d*)$/.test(name) || Number(name) >= value.length ||
       !Object.hasOwn(descriptors[name], 'value') || !descriptors[name].enumerable))) reject(location);
}
function uuid(value, location) { if (typeof value !== 'string' || !UUID.test(value)) reject(location); return value; }
function namespace(value, location) {
  if (typeof value !== 'string' || !/^[A-Za-z0-9][A-Za-z0-9._:/-]{0,159}$/.test(value)) reject(location);
  return value;
}
function date(value, location) {
  if (typeof value !== 'string' || !/^(?!0000)\d{4}-\d{2}-\d{2}$/.test(value)) reject(location);
  const parsed = new Date(value + 'T00:00:00.000Z');
  if (!Number.isFinite(parsed.getTime()) || parsed.toISOString().slice(0, 10) !== value) reject(location);
}
function timestamp(value, location) {
  if (typeof value !== 'string' || !/^(?!0000)\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/.test(value) ||
      !Number.isFinite(Date.parse(value)) || new Date(value).toISOString() !== value) reject(location);
}
function text(value, location, budget, {empty = false, max = 500} = {}) {
  if (typeof value !== 'string' || !value.isWellFormed() || /[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/.test(value) ||
      value.length > max || !empty && (!value.trim() || value !== value.trim())) reject(location);
  budget.bytes += encoder.encode(value).length;
  if (budget.bytes > TODO_PLAN_LIMITS.textBytes) reject(location, 'PLAN_TOO_LARGE');
}
function todo(value, location, budget, local = false) {
  object(value, SOURCE_FIELDS, local ? LOCAL_OPTIONAL_FIELDS : [], location);
  uuid(value.id, location + '.id'); date(value.date, location + '.date'); text(value.text, location + '.text', budget);
  if (local ? typeof value.completed !== 'boolean' : ![0, 1].includes(value.completed)) reject(location + '.completed');
  if (!Number.isSafeInteger(value.version) || value.version < 1 || value.version >= Number.MAX_SAFE_INTEGER) reject(location + '.version');
  timestamp(value.created_at, location + '.created_at'); timestamp(value.updated_at, location + '.updated_at');
  if (value.created_at > value.updated_at) reject(location + '.updated_at');
  if (value.deleted_at !== null) {
    timestamp(value.deleted_at, location + '.deleted_at');
    if (value.deleted_at < value.created_at || value.deleted_at > value.updated_at) reject(location + '.deleted_at');
  }
  if (local) {
    for (const field of ['template_id', 'created_template_id']) if (Object.hasOwn(value, field)) uuid(value[field], location + '.' + field);
    if (Object.hasOwn(value, 'created_template_id') && value.created_template_id !== value.template_id) reject(location + '.created_template_id');
    if (Object.hasOwn(value, 'note')) text(value.note, location + '.note', budget, {empty: true, max: 4000});
  }
}
const sourceIdentity = (ns, owner, id) => JSON.stringify([ns, owner, 'todo', id]);
const localKey = (scope, id) => JSON.stringify([scope, 'todo', id]);
const equal = (left, right) => {
  const a = Object.keys(left).sort(), b = Object.keys(right).sort();
  return a.length === b.length && a.every((field, index) => field === b[index] && left[field] === right[field]);
};
function freeze(value) {
  if (value && typeof value === 'object') { Object.values(value).forEach(freeze); Object.freeze(value); }
  return value;
}

export function validateTodoImportBinding(binding) {
  object(binding, ['sourceNamespace', 'sourceOwnerId', 'targetOwnerId'], [], 'binding');
  namespace(binding.sourceNamespace, 'binding.sourceNamespace');
  uuid(binding.sourceOwnerId, 'binding.sourceOwnerId'); uuid(binding.targetOwnerId, 'binding.targetOwnerId');
}

/**
 * Compare a deliberately narrow business todo projection with a caller-supplied
 * local snapshot. No operation here authenticates an owner or authorizes a write.
 */
export function planTodoImport(source, target, binding) {
  validateTodoImportBinding(binding);
  object(source, ['format', 'namespace', 'owner_id', 'exported_at', 'coverage', 'todos'], [], 'source');
  if (source.format !== TODO_SOURCE_FORMAT || source.coverage !== 'todos-only-v1') reject('source.format');
  namespace(source.namespace, 'source.namespace'); uuid(source.owner_id, 'source.owner_id'); timestamp(source.exported_at, 'source.exported_at');
  if (source.namespace !== binding.sourceNamespace || source.owner_id !== binding.sourceOwnerId) reject('source', 'SOURCE_BINDING_MISMATCH');
  object(target, ['format', 'owner_id', 'entities', 'origins'], [], 'target');
  if (target.format !== TODO_TARGET_FORMAT) reject('target.format');
  uuid(target.owner_id, 'target.owner_id');
  if (target.owner_id !== binding.targetOwnerId) reject('target', 'TARGET_BINDING_MISMATCH');
  array(source.todos, 'source.todos'); array(target.entities, 'target.entities'); array(target.origins, 'target.origins');
  const scope = 'local:v1:' + target.owner_id, budget = {bytes: 0};
  const existing = new Map(), origins = new Map(), originTargets = new Set(), sourceIds = new Set();
  source.todos.forEach((row, index) => {
    const location = 'source.todos[' + index + ']'; todo(row, location, budget);
    if (sourceIds.has(row.id)) reject(location, 'DUPLICATE_SOURCE_ID'); sourceIds.add(row.id);
  });
  target.entities.forEach((row, index) => {
    const location = 'target.entities[' + index + ']'; object(row, ['key', 'scope', 'kind', 'id', 'value'], [], location);
    uuid(row.id, location + '.id'); todo(row.value, location + '.value', budget, true);
    if (row.scope !== scope || row.kind !== 'todo' || row.value.id !== row.id || row.key !== localKey(scope, row.id)) reject(location, 'TARGET_SCOPE_MISMATCH');
    if (existing.has(row.id)) reject(location, 'DUPLICATE_TARGET_ID'); existing.set(row.id, row);
  });
  target.origins.forEach((origin, index) => {
    const location = 'target.origins[' + index + ']';
    object(origin, ['sourceNamespace', 'sourceOwnerId', 'sourceId', 'targetId'], [], location);
    namespace(origin.sourceNamespace, location + '.sourceNamespace'); uuid(origin.sourceOwnerId, location + '.sourceOwnerId');
    uuid(origin.sourceId, location + '.sourceId'); uuid(origin.targetId, location + '.targetId');
    const identity = sourceIdentity(origin.sourceNamespace, origin.sourceOwnerId, origin.sourceId);
    if (origins.has(identity) || originTargets.has(origin.targetId)) reject(location, 'AMBIGUOUS_ORIGIN');
    origins.set(identity, origin.targetId); originTargets.add(origin.targetId);
  });
  const counts = {new: 0, exactDuplicates: 0, conflicts: 0};
  const entries = [...source.todos].sort((a, b) => a.id.localeCompare(b.id)).map(row => {
    const identity = sourceIdentity(source.namespace, source.owner_id, row.id);
    const priorTarget = origins.get(identity), id = priorTarget ?? row.id, current = existing.get(id);
    const value = Object.fromEntries(SOURCE_FIELDS.map(field => [field, field === 'id' ? id : field === 'completed' ? row.completed === 1 : row[field]]));
    const proposal = {key: localKey(scope, id), scope, kind: 'todo', id, value};
    let status, reason;
    if (priorTarget !== undefined && !current) { status = 'conflict'; reason = 'previous-target-missing'; }
    else if (priorTarget !== undefined && equal(value, current.value)) { status = 'exact-duplicate'; reason = 'same-origin-and-content'; }
    else if (priorTarget !== undefined) { status = 'conflict'; reason = 'existing-content-differs'; }
    else if (current || originTargets.has(id)) { status = 'conflict'; reason = 'unmapped-target-identity-collision'; }
    else { status = 'new'; reason = row.deleted_at === null ? 'unused-target-identity' : 'retained-source-tombstone'; }
    counts[status === 'exact-duplicate' ? 'exactDuplicates' : status === 'conflict' ? 'conflicts' : 'new']++;
    return {sourceIdentity: identity, targetKey: proposal.key, status, reason, proposal};
  });
  return freeze({format: 'haoduoyu-todo-import-plan-v1', canApply: false, sourceProvenanceVerified: false,
    comparison: 'caller-supplied-snapshot', coverage: 'todos-only-v1', sourceNamespace: source.namespace,
    sourceOwnerId: source.owner_id, targetOwnerId: target.owner_id, targetScope: scope, counts, entries});
}
