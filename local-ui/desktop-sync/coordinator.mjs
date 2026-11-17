// Development-only coordinator. Domain adapters keep their own existing
// entities/outbox/receipts; this layer adds no persistence or network transport.
// The frozen workbench runtime remains unchanged.
function sameWorkspace(a, b) {
  return a?.origin === b.origin && a.profileId === b.profileId && a.scopeId === b.scopeId;
}

export function createSyncCoordinator({workbench, domains = [], workspace, online = () => true,
  intervalMs = 300000, now = Date.now} = {}) {
  if (!workbench?.sync || !workbench?.queue || !workbench?.call ||
      !workspace?.origin || !workspace.profileId || !workspace.scopeId || !sameWorkspace(workbench.workspace, workspace) ||
      !Number.isSafeInteger(intervalMs) || intervalMs < 1000 || intervalMs > 3600000 ||
      domains.some(domain => !/^[a-z][a-z0-9_-]{0,39}$/.test(domain.name) ||
        !domain.adapter?.sync || !domain.adapter?.canDispatch || !domain.adapter?.refresh ||
        !sameWorkspace(domain.adapter.workspace, workspace)) ||
      new Set(domains.map(domain => domain.name)).size !== domains.length)
    throw new TypeError('Explicit bound workbench and reviewed domain adapters are required');
  let flight = null, again = false, running = false, epoch = 0, removeListeners = () => {};
  const listeners = new Set();
  const state = {phase: 'idle', pending: 0, conflicts: 0, unsupported: 0, errors: [], scope: workspace.scopeId,
    snapshotRemainingDates: null};
  const snapshot = () => structuredClone(state);
  const emit = () => {for (const listener of listeners) listener(snapshot());};
  const errorCode = error => error?.code || (typeof error === 'string' && /^[A-Z][A-Z0-9_]{0,79}$/.test(error) ? error : 'SYNC_FAILED');
  const requiresPause = error => errorCode(error) === 'OFFLINE_SCOPE_CHANGED' ||
    /^(?:DESKTOP_WORKSPACE_|DESKTOP_PUBLIC_)/.test(errorCode(error));
  const errorSummary = (domain, error) => ({domain, code: errorCode(error),
    message: typeof error === 'string' ? error : error?.message || '同步尚未完成，原资料保留。'});

  // Establish and stop the original lifecycle without ever installing real
  // page listeners or starting a visible-page sync. Only this coordinator owns
  // the automatic timer, including when original mutations request a retry.
  const inert = {addEventListener() {}, removeEventListener() {}};
  workbench.start?.({window: inert, document: {...inert, visibilityState: 'hidden'}, BroadcastChannel: null});
  workbench.stop?.();

  function handler(operation) {
    return domains.find(domain => domain.adapter.canDispatch(operation));
  }
  async function queue() {
    const value = await workbench.queue();
    const annotate = operation => {
      const domain = handler(operation);
      // Unknown/malformed protocols retain the original upgrade flag. Only an
      // adapter's exact validator may claim ownership of a new operation.
      if (!domain) return {...operation};
      const result = {...operation, sync_domain: domain.name}; delete result.needs_upgrade;
      return result;
    };
    return {operations: value.operations.map(annotate), conflicts: value.conflicts.map(conflict => {
      const domain = handler(conflict.operation);
      if (!domain) return {...conflict};
      const result = {...conflict, operation: annotate(conflict.operation), sync_domain: domain.name};
      delete result.needs_upgrade; return result;
    })};
  }
  async function refresh() {
    state.snapshotRemainingDates = workbench.state?.snapshotRemainingDates ?? null;
    state.errors = state.errors.filter(error => error.domain !== 'queue');
    try {
      const value = await queue();
      state.pending = value.operations.length; state.conflicts = value.conflicts.length;
      state.unsupported = value.operations.filter(operation => operation.needs_upgrade === true).length;
    } catch (error) {
      // Preserve the last known counts when the store is temporarily unreadable.
      state.errors.push(errorSummary('queue', error));
      if (requiresPause(error)) state.phase = 'paused';
    }
    if (state.phase !== 'syncing' && state.phase !== 'paused') state.phase = !online() ? 'offline' :
      state.errors.some(error => error.domain === 'queue') ? 'pending' :
        state.unsupported ? 'upgrade-required' : state.conflicts ? 'conflict' :
        state.pending || state.errors.length ? 'pending' :
          state.snapshotRemainingDates > 0 || workbench.state?.historyIncomplete ? 'partial' : 'synced';
    emit(); return snapshot();
  }
  async function run(generation) {
    state.errors = []; state.phase = 'syncing'; emit();
    try {
      // Also hydrates the existing cached identity on an offline reopen.
      await workbench.call('/auth/me');
      if (generation !== epoch) {state.phase = 'idle'; return await refresh();}
      if (workbench.state?.scope !== workspace.scopeId)
        throw Object.assign(new Error('桌面工作区范围不一致，原队列保留。'), {code: 'OFFLINE_SCOPE_CHANGED'});
      if (!online()) {state.phase = 'offline'; return await refresh();}
      const main = await workbench.sync();
      if (generation !== epoch) {state.phase = 'idle'; return await refresh();}
      if (main?.error) state.errors.push(errorSummary('workbench', main.error));
      if (workbench.state?.verifiedScope !== workspace.scopeId || main?.error) {
        state.phase = workbench.state?.verifiedScope !== workspace.scopeId ? 'paused' : 'pending';
        return await refresh();
      }
      for (const domain of domains) {
        if (generation !== epoch) {state.phase = 'idle'; break;}
        if (!online()) {state.phase = 'offline'; break;}
        const result = await domain.adapter.sync();
        const error = result?.error || domain.adapter.state?.error;
        if (error) state.errors.push(errorSummary(domain.name, error));
        if (result?.phase === 'paused' || domain.adapter.state?.phase === 'paused' || requiresPause(error)) {
          state.phase = 'paused'; break;
        }
        // A rate limit applies to the shared public service, not just one tab.
        if (error?.status === 429 || ['RATE_LIMIT', 'RATE_LIMITED', 'NOTES_RATE_LIMIT'].includes(errorCode(error)) ||
            Number.isFinite(domain.adapter.state?.rateLimitedUntil) && domain.adapter.state.rateLimitedUntil > now()) break;
      }
      if (state.phase === 'syncing') state.phase = 'idle';
    } catch (error) {
      state.errors.push(errorSummary('coordinator', error));
      state.phase = requiresPause(error) ? 'paused' : 'idle';
    }
    return refresh();
  }
  function sync({rerun = false} = {}) {
    if (flight) {if (rerun) again = true; return flight;}
    const generation = epoch;
    flight = run(generation).finally(() => {
      flight = null;
      const requested = again; again = false;
      if (requested && running) {
        const nextGeneration = epoch;
        queueMicrotask(() => {if (running && nextGeneration === epoch) void sync();});
      }
    });
    return flight;
  }
  function stop() {
    running = false; epoch++; again = false; removeListeners(); removeListeners = () => {};
    workbench.stop?.();
  }
  function start({window = globalThis.window, document = globalThis.document} = {}) {
    stop(); running = true;
    const wake = () => {if (document?.visibilityState !== 'hidden') void sync({rerun: true});};
    const offline = () => {state.phase = 'offline'; void refresh();};
    for (const name of ['online', 'focus', 'haoduoyu:sync-request']) window?.addEventListener?.(name, wake);
    window?.addEventListener?.('offline', offline); document?.addEventListener?.('visibilitychange', wake);
    const timer = setInterval(wake, intervalMs); timer.unref?.();
    removeListeners = () => {
      clearInterval(timer);
      for (const name of ['online', 'focus', 'haoduoyu:sync-request']) window?.removeEventListener?.(name, wake);
      window?.removeEventListener?.('offline', offline); document?.removeEventListener?.('visibilitychange', wake);
    };
    wake(); return stop;
  }
  return {state, sync, queue, refresh, start, stop,
    notifyQueued() {if (running) return sync({rerun: true}); return refresh();},
    // A host may stop automatic work then await this before closing its shared DB.
    // It must retain its existing close timeout and draft-save handshake.
    whenIdle: () => flight ?? Promise.resolve(snapshot()),
    subscribe(listener) {listeners.add(listener); listener(snapshot()); return () => listeners.delete(listener);}};
}
