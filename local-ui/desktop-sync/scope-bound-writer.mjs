export const DESKTOP_WRITE_PREFIX = '/desktop-sync/v1';
export const EXPECTED_SCOPE_HEADER = 'X-Expected-Workspace-Scope';

const blocked = (code, message) => Object.assign(new Error(message), {status: 412, code});
const unavailable = () => blocked('DESKTOP_SCOPE_GUARD_UNAVAILABLE',
  '网站尚未提供提交时的工作区校验，原资料和待同步操作已保留。');

export function unsupportedWrite() {
  return blocked('DESKTOP_SYNC_UNSUPPORTED', '该操作尚未接入提交时的工作区校验。');
}

export function createScopeBoundWriter(request, {acceptsWrite, advertisesGuard}) {
  return async ({path, input, workspace, index}) => {
    if (!acceptsWrite(path, input.method)) throw unsupportedWrite();
    if (index?.scope_only === true || !advertisesGuard(index)) throw unavailable();
    input.signal?.throwIfAborted();
    const headers = {[EXPECTED_SCOPE_HEADER]: workspace.scopeId};
    // The workbench engine supplies this version when writing or reconciling a
    // note. No other caller headers can cross the guarded transport boundary.
    if (input.headers?.['X-Note-Labels-Version'] === '1') headers['X-Note-Labels-Version'] = '1';
    try {
      return await request(DESKTOP_WRITE_PREFIX + path, {
        method: input.method, body: input.body, signal: input.signal, headers,
      });
    } catch (error) {
      // The old public Worker authenticates unknown paths before routing.
      if (error.status === 401 || error.status === 404 && error.code === 'NOT_FOUND') throw unavailable();
      if (error.code === 'WORKSPACE_SCOPE_MISMATCH')
        throw blocked(error.code, '提交时的公开工作区与本机绑定不一致，待同步操作已保留。');
      throw error;
    }
  };
}
