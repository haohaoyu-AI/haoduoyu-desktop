import {openPublicWorkspace} from './public-workspace.mjs';
import {createWorkbenchSyncPrototype} from './workbench-prototype.mjs';
import {createScopeBoundWriter, unsupportedWrite} from './scope-bound-writer.mjs';

// Proposed capability, exercised with the isolated Worker fixture. Keep its
// scope independent of the existing dated-todo capability.
export const DESKTOP_NOTES_MEMOS_GUARD = 'desktop-notes-memos-expected-scope-v1';
const uuid = '[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}';
const noteEntry = new RegExp('^/note-entries/' + uuid + '$');
const memo = new RegExp('^/memos/(groups|notes)/' + uuid + '$');
function acceptsWrite(path, method) {
  return (method === 'PUT' || method === 'DELETE') && noteEntry.test(path) ||
    method === 'PUT' && memo.test(path);
}

export async function createGuardedNotesMemosSync(options) {
  const sendBoundWrite = createScopeBoundWriter(options?.request, {acceptsWrite,
    advertisesGuard: index => Array.isArray(index.write_scope_guards) &&
      index.write_scope_guards.includes(DESKTOP_NOTES_MEMOS_GUARD)});
  const session = await openPublicWorkspace({...options, sendBoundWrite});
  const runtime = createWorkbenchSyncPrototype({...options, ...session});
  return {...runtime, call(path, input = {}) {
    const method = (input.method || 'GET').toUpperCase();
    if (method !== 'GET' && !acceptsWrite(path, method)) throw unsupportedWrite();
    return runtime.call(path, input);
  }};
}
