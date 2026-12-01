import {LOCAL_SCOPE, canonical, plain} from '../frontend/web/local/common.mjs';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {OFFLINE_STORES} from '../frontend/web/offline/db.mjs';
import {verifyWorkbenchWindow} from './engine/window-sync.mjs';

const protocol = 'desktop-auto-todos-v1';
const key = (...parts) => JSON.stringify([LOCAL_SCOPE, ...parts]);
const bindingKey = key(protocol, 'binding');
const bootstrapKey = key('website-bootstrap', 'v1');
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/;
const same = (a, b) => canonical(a ?? null) === canonical(b ?? null);
const inWindow = (date, coverage) => date >= coverage.from && date <= coverage.to;
const stateKey = id => key(protocol, 'row', id);
const queueKey = operationId => key(protocol, 'operation', operationId);
const moveKey = id => key(protocol, 'rescheduled', id);
const conflictKey = id => key(protocol, 'conflict', id);
function requireValue(condition, code) {
  if (!condition) throw Object.assign(new Error(code), {code});
}

// The snapshot omits template linkage. Never erase fields that it cannot attest.
function project(row) {
  const id = row.source_id;
  requireValue(row.source === 'todo' && row.entity_type === 'todo' && uuid.test(id) &&
    row.entity_id === 'todo:' + id && row.date !== null && Number.isSafeInteger(row.version) &&
    row.version < Number.MAX_SAFE_INTEGER &&
    (row.deleted_at !== null || row.created_at !== null && plain(row.text) && [0, 1].includes(row.completed)) &&
    (row.note === undefined || plain(row.note)), 'OFFLINE_SNAPSHOT_INVALID');
  return {id, date:row.date, text:row.text ?? '', completed:Boolean(row.completed),
    note:row.note ?? '', version:row.version, created_at:row.created_at, updated_at:row.updated_at,
    deleted_at:row.deleted_at};
}
function equivalent(a, b) {
  if (!a || !b || a.id !== b.id || a.date !== b.date) return false;
  // A verified tombstone intentionally has no text or completion value.
  if (a.deleted_at || b.deleted_at) return !!a.deleted_at && !!b.deleted_at;
  return a.text === b.text && a.completed === b.completed && (a.note ?? '') === (b.note ?? '');
}

// Standalone saves have committed these receipts in the same transaction as the visible row
// since 3.0.2. Discover edits after a crash, including edits made before this adapter existed.
function localIntents(meta) {
  const result = new Map();
  const prefix = JSON.stringify([LOCAL_SCOPE, 'receipt:todo']).slice(0, -1) + ',';
  for (const receipt of meta) {
    if (!receipt.key.startsWith(prefix)) continue;
    const checks = receipt.checks?.filter(check => check.kind === 'todo') || [];
    if (!checks.length) continue;
    let request;
    try { request = JSON.parse(receipt.fingerprint); } catch { /* retain as an unsupported change */ }
    for (const {id, version} of checks) {
      if (!uuid.test(id) || !Number.isSafeInteger(version) || version < 1) continue;
      const operationId = id + ':' + version;
      const response = receipt.response;
      let kind = 'unsupported', body = null;
      if (request && checks.length === 1 && response?.id === id && response.version === version &&
          receipt.fingerprint === canonical(request) && receipt.key === key('receipt:todo',
            request.method + ':' + request.path + ':' + (request.version ?? 'create:' + id))) {
        if (request.method === 'POST' && request.path === '/todos' && request.id === id &&
            version === 1 && !request.template_id && typeof request.text === 'string' && response.text === request.text.trim() &&
            response.date === request.date) {
          kind = 'create'; body = {id, text:response.text, date:response.date};
        } else if (request.method === 'PATCH' && request.path === '/todos/' + id &&
            request.version + 1 === version && typeof request.completed === 'boolean' &&
            response.completed === request.completed) {
          kind = 'complete'; body = {completed:request.completed};
        } else if (request.version + 1 === version) {
          if (request.method === 'PATCH' && request.path === '/todos/' + id + '/note' &&
              plain(request.note) && request.note.length <= 4000 && (response.note ?? '') === request.note) {
            kind = 'note'; body = {note:request.note};
          } else if (request.method === 'PATCH' && request.path === '/todos/' + id + '/text' &&
              plain(request.text) && request.text.length <= 500 && request.text.trim() &&
              response.text === request.text.trim()) {
            kind = 'text'; body = {text:response.text};
          } else if (request.date === response.date && request.method === 'DELETE' &&
              request.path === '/todos/' + id && response.deleted_at) {
            kind = 'delete'; body = {date:request.date};
          } else if (request.date === response.date && request.method === 'POST' &&
              request.path === '/todos/' + id + '/restore' && !response.deleted_at) {
            kind = 'restore'; body = {date:request.date};
          }
        }
      }
      if (!result.has(id)) result.set(id, []);
      result.get(id).push({id, version, operationId, kind, body, response});
    }
  }
  for (const changes of result.values()) changes.sort((a, b) => a.version - b.version);
  return result;
}

function publicOperation(intent, server) {
  if (intent.kind === 'create') return {id:intent.id, operationId:intent.operationId,
    method:'POST', path:'/todos', body:intent.body};
  const method = {complete:'PATCH',note:'PATCH',text:'PATCH',delete:'DELETE',restore:'POST'}[intent.kind];
  const suffix = {complete:'',note:'/note',text:'/text',delete:'',restore:'/restore'}[intent.kind];
  return {id:intent.id, operationId:intent.operationId, method, path:'/todos/' + intent.id + suffix,
    body:{...intent.body, version:server.version}};
}
function committed(queued, found, base, intent) {
  if (!queued?.attempted || queued.status === 'conflict' || !found) return false;
  const {body} = queued.operation;
  if (intent.kind === 'create') return !found.deleted_at && found.version === 1 && found.date === body.date &&
    found.text === body.text && !found.completed && !found.note;
  if (found.version !== body.version + 1) return false;
  if (intent.kind === 'delete') return !!found.deleted_at && found.date === body.date;
  if (intent.kind === 'restore') return !found.deleted_at && equivalent(found,intent.response);
  return !found.deleted_at && equivalent(found, {...base, ...intent.body});
}
const retryMs = 15000;
const leaseMs = 120000;

/** Verify the wire data before the IDB transaction; never hold a transaction across the network. */
export async function prepareDesktopTodoSync({scope, window, canWrite = false, canWriteText = false, requestedDate = null}, {db, now = Date.now}) {
  requireValue(typeof scope === 'string' && /^[0-9a-f]{64}$/.test(scope), 'OFFLINE_SCOPE_CHANGED');
  requireValue(typeof canWrite === 'boolean' && typeof canWriteText === 'boolean','DESKTOP_SYNC_BAD_INPUT');
  requireValue(requestedDate === null || typeof requestedDate === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(requestedDate),
    'DESKTOP_SYNC_BAD_INPUT');
  const {coverage} = await verifyWorkbenchWindow(window, scope, requestedDate);
  const remote = new Map(window.data.todos.map(row => { const item = project(row); return [item.id, item]; }));
  return db.transaction(OFFLINE_STORES, 'readwrite', async tx => {
    const meta = await tx.getAll('meta'), metadata = new Map(meta.map(row => [row.key, row]));
    const binding = metadata.get(bindingKey), bootstrap = metadata.get(bootstrapKey);
    requireValue((!binding || binding.value?.scope === scope) &&
      (!bootstrap || bootstrap.value?.scope === scope), 'OFFLINE_SCOPE_CHANGED');
    if (!binding) await tx.put('meta', {key:bindingKey, value:{scope}});
    const existingConflicts = new Map((await tx.getAll('conflicts')).filter(row =>
      row.protocol === protocol && row.scope === scope).map(row => [row.id,row]));
    const all = (await tx.getAll('entities')).filter(row => row.scope === LOCAL_SCOPE);
    const local = new Map(all.filter(row => row.kind === 'todo').map(row => [row.id, row]));
    const history = new Map(all.filter(row => row.kind === 'history').map(row => [row.id, row.value]));
    const requests = localIntents(meta);
    const ids = new Set([...remote.keys(), ...local.keys()]);
    const operations = [], pendingDates = new Set(), time = now();
    let pending = 0, textPending = 0, conflicts = 0, changed = 0;

    for (const id of ids) {
      const entry = local.get(id), value = entry?.value, found = remote.get(id) ?? null;
      const changes = requests.get(id) || [];
      const original = metadata.get(stateKey(id))?.value;
      let server = original?.server ?? null, through = original?.through ?? 0;
      const saveState = async () => {
        const value = {server, through};
        if (!same(value, original)) await tx.put('meta', {key:stateKey(id), value});
      };
      const conflict = async reason => {
        conflicts++;
        // Include both alternatives. No local edit or remote evidence is overwritten.
        await tx.put('conflicts', {key:conflictKey(id), protocol, scope, id, reason,
          local:value ?? null, remote:found, base:server});
      };
      const prior = existingConflicts.get(id);
      if (prior?.reason === 'text-version') {
        // The 409 proves only text/version. A full dated snapshot proves other fields.
        const proof = prior.remote ?? prior.responseCurrent;
        const localChanged = value && !same(value, prior.local);
        const covered = value && inWindow(value.date, coverage);
        if (!covered || !found || found.version < proof.version ||
            found.version === proof.version && !found.deleted_at && found.text !== proof.text) {
          if (value && !covered) pendingDates.add(value.date);
          if (localChanged) await tx.put('conflicts', {...prior, local:value, decision:null});
          conflicts++;
          continue;
        }
        const matchesSelection = found.version === proof.version && found.text === proof.text &&
          !found.deleted_at && !localChanged;
        const next = {...prior, local:value, remote:found, decision:matchesSelection ? prior.decision ?? null : null};
        if (next.decision) {
          await applyResolution(tx, entry, next, next.decision);
          changed++;
        } else {
          if (!same(prior, next)) await tx.put('conflicts', next);
          conflicts++;
        }
        continue;
      }
      if (prior) {
        if (value && inWindow(value.date,coverage)) await conflict('concurrent-change');
        else conflicts++;
        continue;
      }
      // A delayed read cannot undo a newer acknowledged server version.
      if (found && server && found.version < server.version) continue;
      let blocked = false;
      for (const intent of changes.filter(change => change.version > through)) {
        let queued = await tx.get('outbox', queueKey(intent.operationId));
        if (intent.kind === 'unsupported') { await conflict('unsupported-local-edit'); blocked = true; break; }
        if (!server && intent.kind !== 'create' && bootstrap) {
          // During migration determine the exact baseline from the history entry the edit replaced.
          server = history.get('todo:' + id + ':' + (intent.version - 1)) ?? null;
        }
        if (intent.kind === 'create' && value?.deleted_at && !queued?.attempted && !found) {
          // A create discarded before any upload needs no network proof. A subsequent restore reopens its history.
          if (queued) await tx.delete('outbox', queued.key);
          await saveState(); blocked = true; break;
        }
        if (!value || !inWindow(value.date, coverage)) {
          // The verified window says nothing about this date. Ask for its explicit proof.
          if (value?.date) pendingDates.add(value.date);
          pending++; blocked = true; break;
        }
        // A remote deletion must follow verification of its replacement, including
        // the preserved note and completion. Follow rapid A → B → C reschedules.
        if (intent.kind === 'delete') {
          let moved = metadata.get(moveKey(id))?.value;
          const seen = new Set([id]);
          while (moved && metadata.has(moveKey(moved.id))) {
            requireValue(!seen.has(moved.id), 'INVALID_RESCHEDULE_CHAIN');
            seen.add(moved.id); moved = metadata.get(moveKey(moved.id)).value;
          }
          if (moved && !local.get(moved.id)?.value?.deleted_at &&
              (metadata.get(stateKey(moved.id))?.value?.through ?? 0) < moved.version) {
            pending++; pendingDates.add(moved.date); blocked = true; break;
          }
        }
        if (committed(queued, found, server, intent)) {
          through = intent.version; server = found;
          await tx.delete('outbox', queued.key); await saveState();
          continue;
        }
        if (queued?.status === 'conflict' || (intent.kind === 'create' ? !!found :
          !server || !found || !!found.deleted_at !== (intent.kind === 'restore') ||
          found.version !== server.version || !equivalent(server,found))) {
          if(intent.kind==='text' && found && !found.deleted_at){
            conflicts++;
            await tx.put('conflicts',{key:conflictKey(id),protocol,scope,id,reason:'text-version',local:value,remote:found,base:server});
          }else await conflict('concurrent-change');
          blocked = true; break;
        }
        // Do not send an earlier action once later local changes outside this contract are known.
        if (changes.some(item => item.version > intent.version && item.kind === 'unsupported')) {
          await conflict('unsupported-local-edit'); blocked = true; break;
        }
        const operation = publicOperation(intent, server);
        if (!queued) {
          queued = {key:queueKey(intent.operationId), protocol, scope, operation,
            attempted:false, status:'pending', nextTry:0};
          await tx.put('outbox', queued);
        }
        const textSupported = intent.kind !== 'text' || canWriteText;
        if (canWrite && textSupported && operations.length < 16 && time >= queued.nextTry) {
          const attempt = (queued.attempt || 0) + 1;
          const claimId = intent.operationId + ':' + attempt;
          await tx.put('outbox', {...queued, attempt, claimId, previouslyAttempted:queued.attempted,
            attempted:true, status:'sending', nextTry:time + leaseMs});
          operations.push({...operation, operationId:claimId});
        }
        if (!textSupported) textPending++;
        pending++; await saveState(); blocked = true; break;
      }
      if (blocked || !found) continue;
      if (!value && found.deleted_at) continue;
      const known = server || value;
      if (known && (known.version > found.version ||
          known.version === found.version && !equivalent(known, found))) {
        await conflict('inconsistent-revision'); continue;
      }
      if (value && !server && !bootstrap && !equivalent(value, found)) {
        await conflict('unverified-local-origin'); continue;
      }
      // Preserve the local revision namespace when web and desktop changes interleave.
      const localVersion = value && equivalent(value, found) ? value.version :
        Math.max(found.version, (value?.version ?? 0) + 1);
      if (!equivalent(value, found)) {
        const next = {...(value || {}), ...found, version:localVersion};
        if (found.deleted_at && value) {
          next.text = value.text; next.completed = value.completed; next.note = value.note ?? '';
        }
        await tx.put('entities', {key:key('todo', id), scope:LOCAL_SCOPE, kind:'todo', id, value:next});
        changed++;
      }
      server = found; through = Math.max(through, localVersion); await saveState();
    }
    return {operations, pending, textPending, conflicts, changed, pendingDates:[...pendingDates].sort()};
  });
}

/** A transport response alone never marks a local write as synchronized. Confirm via the next verified read. */
export async function finishDesktopTodoSync({scope, operationId, outcome, current=null}, {db, now = Date.now}) {
  requireValue(['accepted','unknown','conflict','retry'].includes(outcome), 'DESKTOP_SYNC_BAD_INPUT');
  return db.transaction(['meta','entities','outbox','conflicts'], 'readwrite', async tx => {
    requireValue((await tx.get('meta',bindingKey))?.value.scope === scope, 'OFFLINE_SCOPE_CHANGED');
    const receiptId = operationId.slice(0, operationId.lastIndexOf(':'));
    const item = await tx.get('outbox',queueKey(receiptId));
    if (item?.scope !== scope || item.status !== 'sending' || item.claimId !== operationId) return;
    const id=item.operation.id;
    if(outcome==='conflict' && item.operation.path==='/todos/'+id+'/text' &&
        current && typeof current.text==='string' && current.text.isWellFormed() && !current.text.includes('\0') &&
        current.text.length>0 && current.text.length<=500 && Number.isSafeInteger(current.version) &&
        current.version>0 && current.version<Number.MAX_SAFE_INTEGER){
      const local=(await tx.get('entities',key('todo',id)))?.value;
      const base=(await tx.get('meta',stateKey(id)))?.value?.server;
      if(local)await tx.put('conflicts',{key:conflictKey(id),protocol,scope,id,reason:'text-version',
        local,base:base??null,remote:null,sentText:item.operation.body.text,
        responseCurrent:{text:current.text,version:current.version}});
    }
    await tx.put('outbox', {...item, attempted:outcome === 'retry' ? item.previouslyAttempted : true,
      status:outcome, nextTry:now() + retryMs});
  });
}

export async function runDesktopTodoSync({db, transport, now = Date.now}) {
  const batch = await transport.read();
  const result = await prepareDesktopTodoSync(batch, {db, now});
  for (const [index, operation] of result.operations.entries()) {
    let outcome;
    try { await transport.write(batch.scope, operation); outcome = 'accepted'; }
    catch (error) {
      outcome = [409,410].includes(error.status) ? 'conflict' : error.status === 412 || error.status === 429 ? 'retry' : 'unknown';
      const current=error.status===409 && error.code==='VERSION_CONFLICT'?error.current:null;
      await finishDesktopTodoSync({scope:batch.scope, operationId:operation.operationId, outcome,current}, {db,now});
      if (outcome !== 'conflict') {
        for (const unattempted of result.operations.slice(index + 1))
          await finishDesktopTodoSync({scope:batch.scope, operationId:unattempted.operationId, outcome:'retry'}, {db,now});
        break;
      }
      continue;
    }
    await finishDesktopTodoSync({scope:batch.scope, operationId:operation.operationId, outcome}, {db,now});
  }
  return result;
}

// The detail pane reads only the selected row and this protocol's state.
export async function desktopTodoDetail(db, id) {
  return db.transaction(['entities','meta','outbox','conflicts'],'readonly',async tx=>{
    const item=(await tx.get('entities',key('todo',id)))?.value;
    const state=(await tx.get('meta',stateKey(id)))?.value;
    const conflict=await tx.get('conflicts',conflictKey(id));
    const pending=item && await tx.get('outbox',queueKey(id+':'+((state?.through ?? 0)+1)));
    const status=conflict?'冲突':['unknown','retry'].includes(pending?.status)?'同步失败 · 等待重试':pending?.status==='sending'?'同步中':
      item && state?.through>=item.version && equivalent(state.server,item)?'已同步':'本机已存 · 待传';
    return {item,conflict,status};
  });
}

// A partial conflict reply can be shown immediately, even after an offline restart.
export async function resolveDesktopTodo(db,displayed,choice){
  const id=displayed.id;
  if(typeof choice==='boolean')choice=choice?'copy':'website';
  requireValue(['mine','website','copy'].includes(choice),'INVALID_CHOICE');
  await db.transaction(OFFLINE_STORES,'readwrite',async tx=>{
    const current=await tx.get('conflicts',conflictKey(id));
    const entry=await tx.get('entities',key('todo',id));
    requireValue(current && same(current,displayed) && same(entry?.value,current.local) &&
      (await tx.get('meta',bindingKey))?.value.scope===current.scope,'CONFLICT_CHANGED');
    if(!current.remote && current.responseCurrent){
      await tx.put('conflicts',{...current,decision:choice});return;
    }
    await applyResolution(tx,entry,current,choice);
  });
}
async function applyResolution(tx,entry,current,choice){
  const id=current.id,copyId=crypto.randomUUID();
  for(const op of await tx.getAll('outbox')) {
    if(op.protocol===protocol && op.scope===current.scope && op.operation?.id===id) {
      requireValue(op.status!=='sending','SYNC_IN_PROGRESS');
      await tx.delete('outbox',op.key);
    }
  }
  const local=current.local, remote=current.remote;
  requireValue(local && remote,'MISSING_REMOTE_PROOF');
  const version=Math.max(local.version,remote.version)+1;
  const chosen={...local,...remote,version};
  if(remote.deleted_at) Object.assign(chosen,{text:local.text,note:local.note});
  await tx.put('entities',{...entry,value:chosen});
  await tx.put('meta',{key:stateKey(id),value:{through:version,server:remote}});
  await tx.put('meta',{key:key(protocol,'resolved',copyId),value:current});
  if(choice==='mine' && local.text!==remote.text){
    requireValue(current.reason==='text-version' && !remote.deleted_at,'MISSING_REMOTE_PROOF');
    const api=createLocalApi({db:{transaction:(_stores,_mode,run)=>run(tx)}});
    await api('/todos/'+id+'/text',{method:'PATCH',body:{text:local.text,version}});
  }
  if(choice==='copy') {
    const api=createLocalApi({db:{transaction:(_stores,_mode,run)=>run(tx)}});
    let copy=await api('/todos',{method:'POST',body:{id:copyId,date:local.date,text:local.text}});
    if(local.note)copy=await api('/todos/'+copyId+'/note',{method:'PATCH',body:{note:local.note,version:copy.version}});
    if(local.completed)await api('/todos/'+copyId,{method:'PATCH',body:{completed:true,version:copy.version}});
  }
  await tx.delete('conflicts',conflictKey(id));
}

// The website models a date change as a replacement. Commit both rows and all
// ordinary sync receipts together so a stale source cannot leave a second copy.
export async function rescheduleDesktopTodo(db, item, date) {
  if (item.date === date) return item.id;
  return db.transaction(OFFLINE_STORES, 'readwrite', async tx => {
    requireValue(!await tx.get('conflicts', conflictKey(item.id)), 'CONFLICT_CHANGED');
    const api = createLocalApi({db:{transaction:(_stores,_mode,run)=>run(tx)}});
    const source = await api('/todos/'+item.id);
    const previous = (await tx.get('meta',moveKey(item.id)))?.value;
    if (source.deleted_at && previous?.sourceVersion === item.version && previous.date === date) return previous.id;
    if (source.deleted_at || source.version !== item.version) throw Object.assign(new Error('待办已变化，请重新选择。'),{status:409});
    const id = crypto.randomUUID();
    const body = {id,date,text:source.text};
    if (item.template_id) body.template_id = item.template_id;
    let copy = await api('/todos',{method:'POST',body});
    if (item.note) copy = await api('/todos/'+id+'/note',{method:'PATCH',body:{note:item.note,version:copy.version}});
    if (item.completed) copy = await api('/todos/'+id,{method:'PATCH',body:{completed:true,version:copy.version}});
    await api('/todos/'+item.id,{method:'DELETE',body:{date:item.date,version:item.version}});
    await tx.put('meta',{key:moveKey(item.id),value:{id,date,version:copy.version,sourceVersion:item.version}});
    return id;
  });
}
