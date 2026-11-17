import {openPublicWorkspace} from './public-workspace.mjs';
import {createTodoSyncPrototype} from './todo-prototype.mjs';
import {createScopeBoundWriter, unsupportedWrite} from './scope-bound-writer.mjs';
export {DESKTOP_WRITE_PREFIX as DESKTOP_TODO_WRITE_PREFIX, EXPECTED_SCOPE_HEADER} from './scope-bound-writer.mjs';

// Proposed server contract. The distinct route is required so a rollback to
// an older Worker cannot silently ignore a new header on an old write route.
export const DESKTOP_TODO_GUARD = 'desktop-todo-expected-scope-v1';
const patch = /^\/todos\/[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/;
const acceptsWrite = (path, method) => method === 'POST' && path === '/todos' || method === 'PATCH' && patch.test(path);

export async function createGuardedDesktopTodoSync(options) {
  const {request, lightweightScope = false} = options ?? {};
  const sendBoundWrite = createScopeBoundWriter(request, {acceptsWrite,
    advertisesGuard: index => index.write_scope_guard === DESKTOP_TODO_GUARD});
  const session = await openPublicWorkspace({...options, sendBoundWrite});
  const runtime = createTodoSyncPrototype({...options, lightweightScope, request: session.request, snapshotVersion: 2});
  return {...runtime, workspace: session.workspace, call(path, input = {}) {
    if ((input.method ?? 'GET') !== 'GET' && !acceptsWrite(path, input.method))
      throw unsupportedWrite();
    return runtime.call(path, input);
  }};
}
