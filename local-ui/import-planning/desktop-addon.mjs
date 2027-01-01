import {LOCAL_DATABASE_NAME, LOCAL_OWNER_ID, dateOf, digest} from '../frontend/web/local/common.mjs';
import {openOfflineDB} from '../frontend/web/offline/db.mjs';
import {olderWidgetNotes,markWidgetNote} from '../frontend/web/local/widget-note-review.mjs';
import {todoCountChange} from '../frontend/web/core/todo-count.mjs';
import {createLocalApi} from '../frontend/web/local/api.mjs';
import {exportDesktopBackup, inspectDesktopBackupText, restoreDesktopBackupToRecoveryProfile} from './logical-backup.mjs';
import {ImportPlanningError, planTodoImport, TODO_TARGET_FORMAT} from './todos.mjs';
import {createDesktopTodoImportSession} from './transaction.mjs';
import {saveWebsiteReview} from '../frontend/web/local/website-review-cache.mjs';
import {mirrorTarget, readMirror, mergeMirror} from '../frontend/web/local/website-readonly.mjs';
import {desktopWebsiteBootstrapState, importWebsiteWorkbench} from '../desktop-sync/release-workbench-import.mjs';
import {prepareDesktopTodoSync, finishDesktopTodoSync} from '../desktop-sync/desktop-todo-sync.mjs';

const ORIGIN = 'https://haoduoyu.original-ui.invalid';
const SOURCE_LIMIT = 1024 * 1024;
const encoder = new TextEncoder();
const jobIdPattern = /^[A-Za-z0-9_-]{1,64}$/;
// Widget errors the local API marks as definitely not saved. Any other not-saved refusal is
// reported as LOCAL_NOT_SAVED, so the widget never mistakes it for an unknown outcome.
const stickyErrors = new Set(['VALIDATION_ERROR', 'VERSION_CONFLICT', 'RECORD_DELETED', 'IDEMPOTENCY_CONFLICT', 'LOCAL_STORAGE_FAILURE',
  'NOTES_TODAY_ONLY', 'NOTES_LIMIT', 'NOT_FOUND', 'LABEL_UNAVAILABLE', 'LOCAL_NOT_SAVED']);
const exposedCodes = new Set([
  'IMPORT_BAD_REQUEST', 'IMPORT_SOURCE_INVALID', 'IMPORT_SOURCE_LIMIT', 'IMPORT_BATCH_LIMIT',
  'IMPORT_CONFLICT', 'IMPORT_REVIEW_REQUIRED', 'IMPORT_STALE', 'IMPORT_BACKUP_REQUIRED',
  'IMPORT_BACKUP_STALE', 'IMPORT_METADATA', 'BACKUP_INVALID', 'BACKUP_DIGEST_MISMATCH',
  'BACKUP_TARGET_CONFLICT', 'RESTORE_DISABLED', 'OFFLINE_SCOPE_CHANGED', 'REVIEW_CHANGED', 'REVIEW_CACHE_INVALID',
]);

const errorResult = code => ({state: 'error', code});
function fail(code) { throw Object.assign(new Error(code), {code}); }

function requireFields(value, fields) {
  if (!value || Object.getPrototypeOf(value) !== Object.prototype) fail('IMPORT_BAD_REQUEST');
  const properties = Object.getOwnPropertyDescriptors(value);
  const keys = Reflect.ownKeys(properties);
  if (keys.length !== fields.length || fields.some(field => !Object.hasOwn(properties, field) ||
      !Object.hasOwn(properties[field], 'value') || !properties[field].enumerable)) {
    fail('IMPORT_BAD_REQUEST');
  }
}

// JSON.parse checks syntax but silently resolves repeated properties. Walk the
// valid token stream to reject duplicate keys, including escaped equivalents.
function rejectDuplicateKeys(json) {
  const stack = [];
  let expectingKey = false;
  for (const [token] of json.matchAll(/"(?:[^"\\]|\\.)*"|[{}\[\],:]|[^"{}\[\],:\s]+/g)) {
    if (token === '{' || token === '[') {
      expectingKey = token === '{';
      stack.push(expectingKey ? new Set() : null);
      if (stack.length > 16) fail('IMPORT_SOURCE_INVALID');
    } else if (token === '}' || token === ']') {
      stack.pop();
      expectingKey = false;
    } else if (token === ',') {
      expectingKey = stack.at(-1) instanceof Set;
    } else if (expectingKey) {
      const key = JSON.parse(token);
      const keys = stack.at(-1);
      if (keys.has(key)) fail('IMPORT_SOURCE_INVALID');
      keys.add(key);
      expectingKey = false;
    }
  }
}

function readSource(json, binding) {
  if (typeof json !== 'string' || !json.length || !json.isWellFormed()) fail('IMPORT_SOURCE_INVALID');
  if (json.length > SOURCE_LIMIT || encoder.encode(json).byteLength > SOURCE_LIMIT) fail('IMPORT_SOURCE_LIMIT');
  let source;
  try { source = JSON.parse(json); } catch { fail('IMPORT_SOURCE_INVALID'); }
  rejectDuplicateKeys(json);
  // Validate scope and schema before opening the desktop database.
  planTodoImport(source, {format: TODO_TARGET_FORMAT, owner_id: LOCAL_OWNER_ID, entities: [], origins: []}, binding);
  return source;
}

function publicError(error) {
  if (error instanceof ImportPlanningError) {
    return errorResult(error.location.startsWith('target') ? 'IMPORT_METADATA' : 'IMPORT_SOURCE_INVALID');
  }
  return errorResult(exposedCodes.has(error?.code) ? error.code : 'IMPORT_INTERNAL');
}

const openDesktopDatabase = () => openOfflineDB({name: LOCAL_DATABASE_NAME});

/** One caller at a time, with one staged review and at most one unread result. */
export function createDesktopImportController({openDatabase = openDesktopDatabase, allowRestore = false, allowSticky = false,
  allowWebsiteReview = false, allowTodoSync = false, openWebsiteReviewDatabase} = {}) {
  let job;
  let staged;

  function clear() {
    const review = staged;
    staged = undefined;
    review?.db.close();
  }

  function requireReview(previewId) {
    if (!staged || staged.id !== previewId) fail('IMPORT_REVIEW_REQUIRED');
    return staged;
  }

  async function run(op, args) {
    if (op === 'prepareDesktopTodoSync' || op === 'finishDesktopTodoSync' || op === 'desktopWebsiteBootstrapState') {
      if (!allowTodoSync || allowRestore) fail('IMPORT_BAD_REQUEST');
      let handle;
      if (op === 'prepareDesktopTodoSync') {
        const fields = ['scope', 'window', 'canWrite'];
        if (Object.hasOwn(args, 'canWriteText')) fields.push('canWriteText');
        if (Object.hasOwn(args, 'requestedDate')) {
          fields.push('requestedDate');
          if (args.requestedDate !== null) dateOf(args.requestedDate);
        }
        requireFields(args, fields);
        if (typeof args.canWrite !== 'boolean' || Object.hasOwn(args, 'canWriteText') && typeof args.canWriteText !== 'boolean')
          fail('IMPORT_BAD_REQUEST');
        handle = prepareDesktopTodoSync;
      } else if (op === 'finishDesktopTodoSync') {
        requireFields(args, Object.hasOwn(args,'current')?['scope','operationId','outcome','current']:['scope','operationId','outcome']);
        handle = finishDesktopTodoSync;
      } else {
        requireFields(args, []);
        handle = desktopWebsiteBootstrapState;
      }
      const db = await openDatabase();
      try {
        const result = await handle(args, {db, openWebsiteReviewDatabase});
        return op === 'finishDesktopTodoSync' ? {finished:true} : result;
      }
      finally { db.close(); }
    }
    if (op === 'importWebsiteWorkbench') {
      if (!allowWebsiteReview || !allowSticky || allowRestore) fail('IMPORT_BAD_REQUEST');
      requireFields(args, ['scope','windows','aiReports']);
      const db = await openDatabase();
      try { return await importWebsiteWorkbench(args, {db, initializeConnected:allowTodoSync}); }
      finally { db.close(); }
    }
    if (op === 'cacheWebsiteReview') {
      if (!allowWebsiteReview || !allowSticky || allowRestore) fail('IMPORT_BAD_REQUEST');
      requireFields(args, ['snapshot']);
      return saveWebsiteReview(args.snapshot, openWebsiteReviewDatabase);
    }
    if (op === 'stickyDayToken') {
      if (!allowSticky) fail('IMPORT_BAD_REQUEST');
      requireFields(args, ['date']);
      const date = dateOf(args.date);
      const db = await openDatabase();
      try {
        const day = await createLocalApi({db})('/todos?date=' + date);
        return await digest([day.items,(await olderWidgetNotes(db,date)).length]);
      } finally { db.close(); }
    }
    if (op === 'stickyTodo') {
      if (!allowSticky) fail('IMPORT_BAD_REQUEST');
      requireFields(args, ['method', 'path', 'body']);
      const {method, path, body} = args;
      if (typeof path !== 'string') fail('IMPORT_BAD_REQUEST');
      if (method === 'GET' && /^\/todos\?date=\d{4}-\d{2}-\d{2}$/.test(path) && body === null) {
        // The ordinary dated list has no request body.
      } else if (method === 'GET' && path === '/note-entries/labels' && body === null) {
        // Read existing labels through the shared local API.
      } else if (method === 'POST' && path === '/note-entries/labels') {
        requireFields(body, ['name', 'save_id']);
      } else if (method === 'GET' && /^\/note-entries\?date=\d{4}-\d{2}-\d{2}&category=(life|work)$/.test(path) && body === null) {
        // Today's notes for the widget's 碎碎念 tab, one category at a time, read through the shared local API.
      } else if (method === 'PUT' && /^\/note-entries\/[a-f0-9-]{36}$/.test(path)) {
        requireFields(body, ['category','date','text','version','save_id','labels']);
        if (body.version !== 0 || path !== '/note-entries/'+body.save_id) fail('IMPORT_BAD_REQUEST');
      } else if (method === 'POST' && /^\/todos\/[a-f0-9-]{36}\/count$/.test(path)) {
        requireFields(body, ['version']);
      } else if (method === 'POST' && path === '/todos') requireFields(body, ['id', 'date', 'text']);
      else if (method === 'PATCH' && /^\/todos\/[a-f0-9-]{36}$/.test(path)) requireFields(body, ['completed', 'version']);
      else fail('IMPORT_BAD_REQUEST');
      const db = await openDatabase();
      try {
        const api = createLocalApi({db});
        if (path.endsWith('/count')) {
          const itemPath = path.slice(0,-6);
          const current = await api(itemPath);
          if (body.version !== current.version) fail('VERSION_CONFLICT');
          const note = todoCountChange(current.note, 'add');
          if (note === null) fail('VALIDATION_ERROR');
          return await api(itemPath+'/note', {method:'PATCH', body:{version:body.version,note}});
        }
        if(method==='PUT') return await api(path,{method,body,localDraftCommit:markWidgetNote});
        const result=await api(path, method === 'GET' ? {method} : {method, body});
        if(method==='GET' && path.startsWith('/todos?')) result.widgetNotesForReview=(await olderWidgetNotes(db,result.today)).length;
        // The 碎碎念 tab also shows today's website notes, read-only, from the cache the main window keeps.
        if(method==='GET' && path.startsWith('/note-entries?')) {
          const target = mirrorTarget(path);
          try { return mergeMirror(target, result, await readMirror(db, target), 3); } catch { return result; }
        }
        return result;
      } catch (error) {
        if (error?.localNotSaved === true) fail(stickyErrors.has(error.code) ? error.code : 'LOCAL_NOT_SAVED');
        throw error;
      } finally { db.close(); }
    }
    if (op === 'preview') {
      clear();
      requireFields(args, ['sourceJson', 'sourceOwnerId', 'sourceNamespace']);
      const {sourceOwnerId, sourceNamespace} = args;
      const binding = {sourceOwnerId, sourceNamespace, targetOwnerId: LOCAL_OWNER_ID};
      const source = readSource(args.sourceJson, binding);
      const db = await openDatabase();
      try {
        const session = createDesktopTodoImportSession({db, binding});
        const review = await session.preview(source);
        const previewId = globalThis.crypto.randomUUID();
        staged = {id: previewId, db, session, review};
        return {previewId, newCount: review.counts.new, duplicateCount: review.counts.exactDuplicates,
          conflictCount: review.counts.conflicts, sourceOwnerId, sourceNamespace};
      } catch (error) {
        db.close();
        throw error;
      }
    }
    if (op === 'backup') {
      requireFields(args, ['previewId']);
      const current = requireReview(args.previewId);
      current.backupSha256 = undefined;
      if (current.review.counts.conflicts) fail('IMPORT_CONFLICT');
      const backup = await exportDesktopBackup(current.db);
      current.backupSha256 = backup.sha256;
      return backup;
    }
    if (op === 'backupExport') {
      requireFields(args, []);
      const db = await openDatabase();
      try { return await exportDesktopBackup(db); }
      finally { db.close(); }
    }
    if (op === 'commit') {
      requireFields(args, ['previewId', 'backupSha256']);
      const current = requireReview(args.previewId);
      if (!current.backupSha256 || args.backupSha256 !== current.backupSha256) fail('IMPORT_BACKUP_REQUIRED');
      try { return await current.session.commit(current.review, current.backupSha256); }
      finally { clear(); }
    }
    if (op === 'restorePreview') {
      requireFields(args, ['backupJson']);
      return inspectDesktopBackupText(args.backupJson);
    }
    if (op === 'restoreApply') {
      if (allowRestore !== true) fail('RESTORE_DISABLED');
      requireFields(args, ['backupJson', 'backupSha256', 'verifyOnly']);
      clear();
      return restoreDesktopBackupToRecoveryProfile({openDatabase, ...args});
    }
    requireFields(args, []);
    clear();
    return {cancelled: true};
  }

  function start(op, id, args = {}) {
    if (typeof id !== 'string' || !jobIdPattern.test(id) ||
        !['preview', 'backup', 'backupExport', 'commit', 'cancel', 'restorePreview', 'restoreApply', 'stickyTodo', 'stickyDayToken', 'cacheWebsiteReview','importWebsiteWorkbench',
          'prepareDesktopTodoSync', 'finishDesktopTodoSync', 'desktopWebsiteBootstrapState'].includes(op)) return errorResult('IMPORT_BAD_REQUEST');
    if (job?.result.state === 'pending') return errorResult('IMPORT_BUSY');
    job = {id, result: {state: 'pending'}};
    const current = job;
    Promise.resolve().then(() => run(op, args)).then(
      value => { current.result = {state: 'ok', value}; },
      error => { current.result = op === 'stickyTodo' && stickyErrors.has(error?.code) ?
        errorResult(error.code) : publicError(error); }
    );
    return {state: 'pending'};
  }

  function poll(id) {
    if (!job || job.id !== id) return errorResult('IMPORT_NO_JOB');
    const {result} = job;
    if (result.state !== 'pending') job = undefined;
    return result;
  }

  return Object.freeze({start, poll});
}

if (globalThis.location?.origin === ORIGIN && globalThis.top === globalThis) {
  const allowRestore = globalThis.__haoduoyuNativeRecoveryTarget === true;
  const allowSticky = globalThis.__haoduoyuNativeSticky === true;
  const allowWebsiteReview = globalThis.__haoduoyuWebsiteReviewCandidate === true;
  const allowTodoSync = globalThis.__haoduoyuDesktopTodoSync === true;
  Object.defineProperty(globalThis, 'haoduoyuDesktopImport', {value: createDesktopImportController({allowRestore, allowSticky, allowWebsiteReview, allowTodoSync})});
}
