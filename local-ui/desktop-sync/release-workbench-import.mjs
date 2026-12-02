import {LOCAL_DATABASE_NAME, LOCAL_SCOPE, canonical, digest, plain} from '../frontend/web/local/common.mjs';
import {OFFLINE_STORES, openOfflineDB} from '../frontend/web/offline/db.mjs';
import {isInitialEmptyComposer} from '../import-planning/logical-backup.mjs';
import {websiteReviewReader} from '../frontend/web/local/website-review-cache.mjs';
import {verifyWorkbenchWindow} from './engine/window-sync.mjs';
import {snapshotReadBudget, SNAPSHOT_PULL_LIMITS} from './engine/sync.mjs';

const receiptKey = JSON.stringify([LOCAL_SCOPE, 'website-bootstrap', 'v1']);
const mirrorKey = JSON.stringify([LOCAL_SCOPE, 'website-read-mirror', 'v1']);
const syncBindingKey = JSON.stringify([LOCAL_SCOPE, 'desktop-auto-todos-v1', 'binding']);
const revisionKey = JSON.stringify([LOCAL_SCOPE, 'meta', 'revision']);
const uuid = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/;
const encoder = new TextEncoder();
const typeOf = {todos:'todo', life_notes:'life_note', work_notes:'work_note', work_reminders:'work_reminder',
  memo_groups:'memo_group', memos:'memo_note', unscheduled_todos:'unscheduled_todo', note_labels:'note_label'};
const prefixOf = {todo:'todo',work_reminder:'work-reminder',memo_group:'memo-group',memo_note:'memo-note',
  unscheduled_todo:'unscheduled_todo', note_label:'note-label', note_entry:'note-entry'};
function requireValue(ok, code='IMPORT_SOURCE_INVALID') {
  if (!ok) throw Object.assign(new Error(code), {code});
}
function entity(kind,id,value) {
  return {key:JSON.stringify([LOCAL_SCOPE,kind,id]), scope:LOCAL_SCOPE, kind, id, value};
}
function fieldsOf(record) {
  const {version,created_at,updated_at,deleted_at,change_seq} = record;
  requireValue(version < Number.MAX_SAFE_INTEGER && (change_seq === undefined || change_seq < Number.MAX_SAFE_INTEGER));
  return {version,created_at,updated_at,deleted_at,...(change_seq === undefined ? {} : {change_seq})};
}

// The v2 window has only the first note label, no archive state, and no future scheduling fields.
// Those rows have no faithful standalone representation. Keep their counts separate from imported data.
function project(collection, r, summary) {
  const {entity_type:type, source, source_id:id, date, category} = r;
  requireValue(type === typeOf[collection]);
  const isNote = type === 'life_note' || type === 'work_note';
  if (isNote) requireValue(type === category+'_note' && ['note_entry','legacy_daily_note'].includes(source));
  else requireValue(source === type && category === undefined);
  const isLegacy = source === 'legacy_daily_note';
  const prefix = isLegacy ? 'legacy-'+category : prefixOf[source];
  requireValue(r.entity_id === prefix+':'+id && (isLegacy ? id===date : source==='note_label' || uuid.test(id)));
  requireValue((isNote || type==='todo' || type==='work_reminder') === (date!==null));
  const common = fieldsOf(r);
  if (r.deleted_at !== null) { summary.deleted++; return; }
  if (source === 'note_entry') { summary.skippedNoteEntries++; return; }
  if (source === 'note_label') { summary.skippedLabels++; return; }
  if (source === 'unscheduled_todo') { summary.skippedFutureTodos++; return; }
  if (isLegacy) {
    requireValue(plain(r.text));
    const localId = category+':'+id;
    summary.legacyNotes++;
    return entity('legacy_note', localId, {...common,id:localId,date,category,text:r.text});
  }
  if (type === 'todo') {
    requireValue(plain(r.text) && r.created_at !== null && [0,1].includes(r.completed) &&
      (r.note===undefined || plain(r.note)));
    summary.todos++;
    return entity('todo', id, {...common,id,date,text:r.text,completed:Boolean(r.completed),
      ...(r.note===undefined ? {} : {note:r.note})});
  }
  if (type === 'work_reminder') {
    requireValue(plain(r.source_key) && plain(r.summary));
    summary.reminders++;
    return entity('work-reminder', id, {...common,id,date,source_key:r.source_key,summary:r.summary});
  }
  requireValue(r.created_at!==null && plain(r.title) && Number.isSafeInteger(r.position));
  const memo = {...common,id,title:r.title,position:r.position};
  if (type === 'memo_group') {
    summary.memoGroups++;
    return entity(type,id,memo);
  }
  requireValue(type === 'memo_note' && uuid.test(r.group_id) && plain(r.body));
  summary.memos++;
  return entity(type,id,{...memo,group_id:r.group_id,body:r.body});
}

async function plan({scope,windows,aiReports}) {
  requireValue(typeof scope === 'string' && /^[a-f0-9]{64}$/.test(scope) &&
    Array.isArray(windows) && windows.length > 0 && Array.isArray(aiReports));
  requireValue(windows.length <= SNAPSHOT_PULL_LIMITS.maxRequests && aiReports.length <= 20000,'IMPORT_SOURCE_LIMIT');
  const budget = snapshotReadBudget(SNAPSHOT_PULL_LIMITS, globalThis.crypto);
  const rows=[], sources=new Map(), proofs=[], aiHashes=[], seenDays=new Set();
  const summary = {rows:0,todos:0,legacyNotes:0,reminders:0,memoGroups:0,memos:0,aiReports:0,
    deleted:0,skippedNoteEntries:0,skippedFutureTodos:0,skippedLabels:0};
  let globalHash;
  for (const [index,win] of windows.entries()) {
    const historyDay = index ? win?.coverage?.from : undefined;
    if (index) requireValue(typeof historyDay === 'string' && historyDay < summary.coverageFrom && !seenDays.has(historyDay));
    const verified = await verifyWorkbenchWindow(win,scope,historyDay,budget);
    const {coverage} = verified;
    if (!index) {
      globalHash = verified.index.global_content_hash;
      summary.coverageFrom = coverage.from;
      summary.coverageTo = coverage.to;
    } else {
      requireValue(verified.index.global_content_hash === globalHash);
      seenDays.add(historyDay);
    }
    proofs.push([coverage.from,coverage.to,verified.index.manifest_hash]);
    for (const [collection, records] of Object.entries(win.data)) for (const record of records) {
      const old = sources.get(record.entity_id);
      if (old) {
        requireValue(record.date===null && old.hash===record.content_hash && old.collection===collection);
        continue;
      }
      sources.set(record.entity_id,{hash:record.content_hash,collection});
      const row = project(collection,record,summary);
      if (row) rows.push(row);
    }
  }
  const groups = new Set(rows.filter(r=>r.kind==='memo_group').map(r=>r.id));
  const reminderCounts = new Map();
  for (const row of rows) {
    if (row.kind==='memo_note') requireValue(groups.has(row.value.group_id));
    if (row.kind==='work-reminder') {
      const count = (reminderCounts.get(row.value.date) || 0) + 1;
      requireValue(count<=100,'IMPORT_SOURCE_LIMIT');
      reminderCounts.set(row.value.date,count);
    }
  }
  requireValue(summary.memoGroups<=32 && summary.memos<=200, 'IMPORT_SOURCE_LIMIT');
  const aiIds=new Set();
  let aiBytes=0;
  for (const report of aiReports) {
    requireValue(report && Object.keys(report).sort().join(',')==='author,content,content_hash,created_at,id');
    const {id,author,content,created_at,content_hash} = report;
    requireValue(typeof id==='string' && uuid.test(id) && !aiIds.has(id) &&
      plain(author) && author.trim() && !/[\n\r\t]/.test(author) && [...author].length<=120 &&
      plain(content) && content.trim() && encoder.encode(content).length<=16384 &&
      typeof created_at==='string' && /^\d{4}-\d{2}-\d{2}T/.test(created_at) && Number.isFinite(Date.parse(created_at)));
    aiIds.add(id);
    const value={id,author,content,created_at};
    aiBytes += encoder.encode(JSON.stringify(value)).length+1;
    requireValue(aiBytes + 20 <= 16*1024*1024,'IMPORT_SOURCE_LIMIT');
    requireValue(content_hash === await digest(value));
    aiHashes.push([id,content_hash]);
    rows.push(entity('ai-report',id,value));
  }
  summary.aiReports=aiIds.size;
  summary.rows=rows.length;
  summary.unmapped=summary.skippedLabels+summary.skippedFutureTodos+summary.skippedNoteEntries;
  summary.historyDays=seenDays.size;
  const fingerprint=await digest({format:1,scope,windows:proofs.sort(),ai:aiHashes.sort()});
  const revision = windows[0].index.workbench_revision;
  return {rows,summary,fingerprint,mirrorRevision:Number.isSafeInteger(revision) && revision >= 0 ? revision : null};
}

/** Only the two website-owned projections used by AI Daily can change here. */
async function refreshDailyMirror(tx, scope, {rows,summary,fingerprint,mirrorRevision}) {
  const {coverageFrom,coverageTo} = summary;
  const previous = (await tx.get('meta',mirrorKey))?.value;
  if (previous) {
    requireValue(previous.scope === scope,'OFFLINE_SCOPE_CHANGED');
    requireValue(previous.revision <= mirrorRevision && previous.coverageTo <= coverageTo,'REVIEW_CHANGED');
    if (previous.revision === mirrorRevision && previous.coverageTo === coverageTo) {
      requireValue(previous.fingerprint === fingerprint,'REVIEW_CHANGED');
      return false;
    }
  }
  const incoming = new Map(rows.filter(row => row.kind === 'ai-report' || row.kind === 'work-reminder')
    .map(row => [row.key,row]));
  for (const row of await tx.getAll('entities')) {
    const mirrored = row.kind === 'ai-report' || row.kind === 'work-reminder' &&
      row.value?.date >= coverageFrom && row.value.date <= coverageTo;
    if (row.scope !== LOCAL_SCOPE || !mirrored) continue;
    const next = incoming.get(row.key);
    if (!next) await tx.delete('entities',row.key);
    else if (canonical(next.value) === canonical(row.value)) incoming.delete(row.key);
  }
  for (const row of incoming.values()) await tx.put('entities',row);
  await tx.put('meta',{key:mirrorKey,value:{scope,revision:mirrorRevision,coverageTo,fingerprint}});
  return true;
}

export async function desktopWebsiteBootstrapState(_args, {db, openWebsiteReviewDatabase}) {
  const receipt = await db.transaction(['meta'], 'readonly', tx => tx.get('meta', receiptKey));
  if (!receipt) return {needed:true};
  return {needed:!await websiteReviewReader('V字', openWebsiteReviewDatabase)};
}

/** Seed a standalone workspace. A connected workspace may already contain locally edited todos. */
export async function importWebsiteWorkbench(input,{db, initializeConnected=false}={}) {
  let prepared;
  try { prepared=await plan(input); }
  catch (error) {
    if (error.code==='OFFLINE_SNAPSHOT_LIMIT') requireValue(false,'IMPORT_SOURCE_LIMIT');
    if (error.code==='OFFLINE_SNAPSHOT_INVALID') requireValue(false);
    throw error;
  }
  const database=db || await openOfflineDB({name:LOCAL_DATABASE_NAME});
  const {rows,summary,fingerprint}=prepared;
  try {
    return await database.transaction(OFFLINE_STORES,'readwrite',async tx=>{
      const binding = initializeConnected && await tx.get('meta', syncBindingKey);
      if (binding) requireValue(binding.value?.scope === input.scope, 'OFFLINE_SCOPE_CHANGED');
      const receipt=await tx.get('meta',receiptKey);
      if (receipt) {
        requireValue(receipt.value.scope === input.scope && (initializeConnected || receipt.value.fingerprint === fingerprint),'IMPORT_CONFLICT');
        const refresh = initializeConnected && prepared.mirrorRevision !== null;
        return {...summary,repeated:!refresh || !await refreshDailyMirror(tx,input.scope,prepared)};
      }
      let missing=rows;
      if (binding) {
        // Only the guarded todo reconciler may write dated todos after a device has bound.
        // Other entities are populated once, without replacing local rows or tombstones.
        const existing = new Set((await tx.getAll('entities')).map(row => row.key));
        missing=rows.filter(row => row.kind !== 'todo' && !existing.has(row.key));
      } else {
        const empty=await Promise.all(OFFLINE_STORES.map(async name=>{
          const existing=await tx.getAll(name);
          return !existing.length || name==='meta' && existing.every(isInitialEmptyComposer);
        }));
        requireValue(empty.every(Boolean),'IMPORT_CONFLICT');
      }
      const current=(await tx.get('meta',revisionKey))?.value || 0;
      const revision=missing.reduce((max,row)=>Math.max(max,row.value.change_seq || 0),current);
      await Promise.all([...missing.map(row=>tx.put('entities',row)), tx.put('meta',{key:revisionKey,value:revision}),
        tx.put('meta',{key:receiptKey,value:{scope:input.scope,fingerprint}})]);
      if (initializeConnected && prepared.mirrorRevision !== null)
        await refreshDailyMirror(tx,input.scope,prepared);
      return {...summary,repeated:false};
    });
  } finally { if (!db) database.close(); }
}
