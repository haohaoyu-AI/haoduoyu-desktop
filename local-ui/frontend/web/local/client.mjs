// The installed app delegates scoped online-only page reads and daily scores to its host.
// Ordinary local edits continue to use the transactional local store.
import {runtime,state} from '../core/state.mjs';
import {getLocalRuntime} from './runtime.mjs';
import {desktopNoteSuggestionsEnabled,requestDesktopNoteSuggestion} from './note-suggestions.mjs';
let requestDesktopPage;
export function setDesktopPageRequest(handler){requestDesktopPage=handler;}
async function localRequest(path,options = {}) {
  const epoch = runtime.sessionEpoch, identity = state.me?.id ?? null;
  const active = () => {
    if (epoch !== runtime.sessionEpoch || identity !== (state.me?.id ?? null) || options.signal?.aborted ||
      options.context?.controller?.signal.aborted) throw new DOMException('请求已取消','AbortError');
  };
  const local = await getLocalRuntime(); active();
  const reviewRead=(options.method??'GET')==='GET' && ['/review/ai?account=V%E5%AD%97','/review/ai/tags?account=V%E5%AD%97'].includes(path);
  if(requestDesktopPage && (reviewRead || /^\/daily-scores(?:[?/]|$)/.test(path))){
    const data=await requestDesktopPage(path,options);active();return options.envelope?{data}:data;
  }
  if (options.method === 'POST' && (path === '/note-suggest' || path === '/ideas/todo-text') && desktopNoteSuggestionsEnabled()) {
    const signals = [options.signal, options.context?.controller?.signal].filter(Boolean);
    const data = await requestDesktopNoteSuggestion(options.body, {
      idea:path === '/ideas/todo-text', signal:signals.length ? AbortSignal.any(signals) : undefined,
    });
    active();
    return options.envelope ? {data} : data;
  }
  const committed = globalThis.haoduoyuDesktopClose?.captureCommit(path,options);
  const result=await local.call(path,{...options,offlineGuard:active});
  committed?.();
  if(globalThis.__haoduoyuDesktopTodoSync && path==='/ideas' && (options.method??'GET')==='GET'){
    const list=options.envelope?result.data:result;
    list.readOnly=true;
  }
  return result;
}
export const api = localRequest;
export const apiNetwork = localRequest;
