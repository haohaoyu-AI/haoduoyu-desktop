// Keep an online/focus wake that arrives during the initial offline flight.
// The original engine owns serialization, retry and storage; this only requests
// its supported coalesced rerun and removes our listeners when the host stops.
export function withReliableWake(runtime) {
  let removeWakeListeners = () => {};
  function stop() {removeWakeListeners(); removeWakeListeners = () => {}; runtime.stop();}
  function start(environment = {}) {
    stop();
    runtime.start(environment);
    const window = environment.window ?? globalThis.window, document = environment.document ?? globalThis.document;
    const wake = () => {if (document?.visibilityState !== 'hidden') void runtime.sync({rerun: true});};
    window?.addEventListener?.('online', wake); window?.addEventListener?.('focus', wake);
    document?.addEventListener?.('visibilitychange', wake);
    removeWakeListeners = () => {
      window?.removeEventListener?.('online', wake); window?.removeEventListener?.('focus', wake);
      document?.removeEventListener?.('visibilitychange', wake);
    };
    return stop;
  }
  return {...runtime, start, stop};
}
