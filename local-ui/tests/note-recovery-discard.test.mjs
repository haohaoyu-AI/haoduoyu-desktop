import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs/promises';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createDraftRevisionTracker, createEntryRecoveryGuard} from '../frontend/web/offline/retained-drafts.mjs';
import {createNoteEntriesStore} from '../frontend/web/core/note-entries-state.mjs';
import {dailyNotesToday} from '../frontend/web/core/daily-notes-state.mjs';
import {createStandaloneRuntime} from '../frontend/web/local/runtime.mjs';
import {LOCAL_SCOPE} from '../frontend/web/local/common.mjs';
import {recoveryDiscardTransforms} from '../scripts/recovery-discard-transforms.mjs';

const date = dailyNotesToday(), identity = 'synthetic-workspace', draft = 'SYNTHETIC 同一份草稿';
const firstId = '50000000-0000-4000-8000-000000000001', laterId = '50000000-0000-4000-8000-000000000002';
const draftFor = id => ({kind:'note_entry', category:'life', id, date, draft, version:0,
  serverText:'', contentHash:'', labels:[], labelKnown:true, dirty:true, phase:'dirty'});
const file = name => new URL('../frontend/web/' + name, import.meta.url);
async function adapted(name) {
  let source = await fs.readFile(file(name), 'utf8');
  for (const [target, before, after] of recoveryDiscardTransforms) if (target === name) {
    assert.equal(source.split(before).length - 1, 1, target + ' adapter anchor');
    source = source.replace(before, after);
  }
  return source;
}
const adaptedJournal = (await adapted('offline/drafts.mjs')).replace(/from (['"])(\.[^'"]+)\1/g,
  (_, quote, relative) => 'from ' + quote + new URL(relative, file('offline/drafts.mjs')).href + quote);
const {createDraftJournal} = await import('data:text/javascript;base64,' + Buffer.from(adaptedJournal).toString('base64'));
const controllerSource = await adapted('daily-notes-controller.mjs');
const fieldStart = controllerSource.indexOf('const draftFields =');
const fieldEnd = controllerSource.indexOf('const hydratedDrafts =');
const archiveStart = controllerSource.indexOf('let archiveConfirm =');
const archiveEnd = controllerSource.indexOf('async function exportDraftArchive()');
const draftFields = new Function(controllerSource.slice(fieldStart, fieldEnd) + 'return draftFields;')();
const archiveFunctions = controllerSource.slice(archiveStart, archiveEnd);

class Node {
  constructor(tag) { this.tag = tag; this.children = []; this.handlers = {}; }
  append(...nodes) { for (const node of nodes) { node.parent = this; this.children.push(node); } }
  replaceChildren(...nodes) { for (const node of this.children) node.parent = null; this.children = []; this.append(...nodes); }
  after(node) { this.parent.append(node); }
  remove() { this.parent.children = this.parent.children.filter(node => node !== this); this.parent = null; }
  setAttribute() {}
  addEventListener(type, listener) { this.handlers[type] = listener; }
  get isConnected() { return this.tag === 'root' || Boolean(this.parent?.isConnected); }
  all(test) { return this.children.flatMap(node => [...(test(node) ? [node] : []), ...node.all(test)]); }
  querySelector(selector) {
    return this.all(node => selector.startsWith('#') ? node.id === selector.slice(1) :
      selector.startsWith('.') ? node.className === selector.slice(1) : node.tag === selector)[0];
  }
}
const makeGate = () => {
  let release;
  const ready = new Promise(resolve => { release = resolve; });
  return {ready, release};
};

async function fixture({beforeDelete, afterCommit, pending = null} = {}) {
  const db = createMemoryDB(), getScope = () => LOCAL_SCOPE;
  const deletionDb = {transaction: (names, mode, callback) => db.transaction(names, mode,
    tx => callback({...tx, delete(...args) { return beforeDelete ? beforeDelete(() => tx.delete(...args)) : tx.delete(...args); }}))};
  const journal = createDraftJournal({db, getScope});
  const deletingJournal = createDraftJournal({db:deletionDb, getScope});
  await journal.capture([{...draftFor(firstId), pending}]);
  const [selected] = await journal.records('note_entry');
  const offline = {
    retainedDraftRecords:journal.records,
    async discardSelectedDraft(record, active) {
      const result = await deletingJournal.discardSelected(record, active);
      await afterCommit?.();
      return result;
    },
  };
  const entryDraftRevision = createDraftRevisionTracker(), entryRecoveryGuard = createEntryRecoveryGuard(draftFields);
  const runtime = createStandaloneRuntime({db});
  const load = () => runtime.call('/note-entries?category=life&date=' + date, {headers:{'X-Note-Labels-Version':'3'}});
  const store = createNoteEntriesStore({category:'life', manualSave:true, multiLabels:true, load,
    onChange() { for (const item of store.entries.values()) entryDraftRevision(item); }});
  await store.read(date);
  const item = store.restoreDraft(selected.data);
  entryRecoveryGuard.remember(item, selected);
  const root = new Node('root'), original = new Node('div');
  original.id = 'notes-drafts'; root.append(original);
  const document = {querySelector:() => root, createElement:tag => new Node(tag)};
  const archive = new Function('document', 'notesIdentityNow', 'notesVisible', 'getOfflineRuntime', 'entryStores',
    'entryRecoveryGuard', 'entryDraftRevision',
    'let visibleArchiveSequence=0,notesDraftRevision=0;\n' + archiveFunctions +
    '\nreturn {showRetainedArchive, busy:()=>archiveBusy};')(
    document, () => identity, () => true, () => offline, new Map([['life',store]]), entryRecoveryGuard, entryDraftRevision);
  async function confirmation(label) {
    await archive.showRetainedArchive();
    const box = root.querySelector('#notes-retained-archive');
    box.open = true;
    await archive.showRetainedArchive();
    root.all(node => node.textContent === label)[0].handlers.click();
    await archive.showRetainedArchive();
    return root.all(node => node.textContent === '确认删除')[0].handlers.click;
  }
  async function completed() {
    for (let i = 0; i < 100 && archive.busy(); i++) await new Promise(resolve => setImmediate(resolve));
    assert.equal(archive.busy(), false);
  }
  return {db,getScope,store,item,selected,confirmation,completed,proof:() => entryRecoveryGuard.proof(item),
    records:() => offline.retainedDraftRecords('note_entry')};
}

for (const label of ['删除这份草稿', '全部删除（1 份）']) {
  test(label + ' deletes the confirmed snapshot and keeps a later equal-text archive member', async () => {
    const h = await fixture();
    try {
      const confirm = await h.confirmation(label);
      const anotherOwner = createDraftJournal({db:h.db, getScope:h.getScope});
      await anotherOwner.capture([draftFor(laterId)]);
      confirm(); await h.completed();
      assert.deepEqual((await h.records()).map(row => row.data.id), [laterId]);
      assert.ok(!h.store.entry(firstId));
    } finally { h.store.dispose(); }
  });
}

for (const timing of ['before journal commit', 'after journal commit']) {
  test('a same-text label edit ' + timing + ' preserves the live recovered draft', async () => {
    const started = makeGate(), finish = makeGate();
    const pause = async next => { started.release(); await finish.ready; await next?.(); };
    const h = await fixture(timing === 'before journal commit' ? {beforeDelete:pause} : {afterCommit:pause});
    try {
      const confirm = await h.confirmation('删除这份草稿');
      confirm(); await started.ready;
      assert.equal(h.store.relabelDraft(firstId,['生活']), true);
      assert.equal(h.item.draft, draft);
      finish.release(); await h.completed();
      assert.equal(h.store.entry(firstId), h.item);
      assert.deepEqual(h.item.labels, ['生活']);
      assert.equal(h.item.dirty, true);
      assert.deepEqual((await h.records()).map(row => row.key), timing === 'before journal commit' ? [h.selected.key] : []);
    } finally { finish.release(); h.store.dispose(); }
  });
}

test('editing away and back after archive commit cannot reset a live draft with identical text and proof', async () => {
  const committed = makeGate(), finish = makeGate();
  const h = await fixture({afterCommit:async () => { committed.release(); await finish.ready; },
    pending:{kind:'put',version:0,saveId:'50000000-0000-4000-8000-000000000003',text:draft,labels:[]}});
  try {
    const proof = h.proof(), epoch = h.item.writeEpoch;
    assert.ok(proof);
    const confirm = await h.confirmation('删除这份草稿');
    confirm(); await committed.ready;
    h.store.edit(firstId,draft + ' 后来的编辑');
    h.store.edit(firstId,draft);
    assert.deepEqual(h.proof(), proof);
    assert.equal(h.item.writeEpoch, epoch);
    finish.release(); await h.completed();
    assert.equal(h.store.entry(firstId), h.item);
    assert.equal(h.item.pending.uncertain, true);
    assert.equal(h.item.draft, draft);
  } finally { finish.release(); h.store.dispose(); }
});
