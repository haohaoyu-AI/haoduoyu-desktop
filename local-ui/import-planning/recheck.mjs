import {planTodoImport} from './todos.mjs';

// Inputs are validated by the planner before serialization. Sort object keys
// and the two unordered collections without altering the caller's snapshots.
function canonical(value) {
  if (Array.isArray(value)) return '[' + value.map(canonical).join(',') + ']';
  if (value && typeof value === 'object') return '{' + Object.keys(value).sort()
    .map(key => JSON.stringify(key) + ':' + canonical(value[key])).join(',') + '}';
  return JSON.stringify(value);
}
function snapshotContent(target) {
  return canonical({format: target.format, owner_id: target.owner_id,
    entities: target.entities.map(canonical).sort(), origins: target.origins.map(canonical).sort()});
}

/** Compare two supplied todo snapshots; this is not a lock, authorization or import. */
export function recheckTodoTarget(source, reviewedTarget, currentTarget, binding) {
  const reviewed = planTodoImport(source, reviewedTarget, binding);
  const current = planTodoImport(source, currentTarget, binding);
  return Object.freeze({format: 'haoduoyu-todo-target-recheck-v1', canApply: false,
    sourceProvenanceVerified: false, comparison: 'caller-supplied-snapshots',
    targetSnapshotUnchanged: snapshotContent(reviewedTarget) === snapshotContent(currentTarget),
    reviewedCounts: reviewed.counts, currentCounts: current.counts});
}
