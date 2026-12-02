import {openOfflineDB} from '../../local-ui/frontend/web/offline/db.mjs';
import {LOCAL_DATABASE_NAME,beijingDay} from '../../local-ui/frontend/web/local/common.mjs';
import {createLocalApi} from '../../local-ui/frontend/web/local/api.mjs';

window.seedEvidence=async()=>{
  const date=beijingDay(Date.now()),db=await openOfflineDB({name:LOCAL_DATABASE_NAME}),api=createLocalApi({db});
  try{
    for(let i=0;i<34;i++){
      const text=['核对每周阅读笔记','整理访谈问题','预约资料归档','完成本周复盘'][i%4]+' · '+(i+1);
      await api('/todos',{method:'POST',body:{id:crypto.randomUUID(),date,text}});
      if(i<18)await api('/todo-templates',{method:'POST',body:{id:crypto.randomUUID(),text:'常用事项 · '+(i+1)}});
      if(i<20)await api('/unscheduled-todos',{method:'POST',body:{id:crypto.randomUUID(),text:'未来安排 · '+(i+1)}});
      if(i<18)await api('/note-entries/'+crypto.randomUUID(),{method:'PUT',body:{version:0,save_id:crypto.randomUUID(),date,
        category:i%2?'work':'life',text:'合成随记 · '+(i+1)+'，准备访谈的记录。',labels:i%2?['想法池']:['生活']}});
    }
    return true;
  }finally{db.close();}
};

// Only bundled into the isolated Windows evidence harness.
window.widgetEvidenceRead=async()=>{
  const db=await openOfflineDB({name:LOCAL_DATABASE_NAME}),api=createLocalApi({db}),date=beijingDay(Date.now());
  try{
    const todos=await api('/todos?date='+date),notes=await api('/note-entries?category=work&date='+date);
    return {todo:todos.items.some(row=>row.text==='挂件录屏合成待办'),
      completed:todos.items.find(row=>row.text==='挂件录屏合成待办')?.completed===true,
      counted:todos.items.find(row=>row.text==='挂件录屏计次')?.note??null,
      note:notes.entries.find(row=>row.text==='挂件录屏工作碎碎念')?.text};
  }finally{db.close();}
};
// A counted todo written by the main window, for the widget's +1.
window.widgetEvidenceCounted=async()=>{
  const db=await openOfflineDB({name:LOCAL_DATABASE_NAME}),api=createLocalApi({db}),id=crypto.randomUUID();
  try{
    await api('/todos',{method:'POST',body:{id,date:beijingDay(Date.now()),text:'挂件录屏计次'}});
    await api('/todos/'+id+'/note',{method:'PATCH',body:{version:1,note:'1/∞ 次'}});
    return id;
  }finally{db.close();}
};

// Generate a verified website snapshot for the installed-window reconnect scenario.
import {syntheticRecentWindow} from '../../local-ui/tests/fixtures/release-workbench.mjs';
window.networkEvidenceSnapshot = async scope => {
  const snapshot = await syntheticRecentWindow({scope, day:beijingDay(Date.now())});
  snapshot.index.workbench_revision = 1;
  snapshot.index.write_scope_guard = 'desktop-todo-expected-scope-v1';
  return snapshot;
};
window.networkEvidenceTodoImported = async () => {
  const db = await openOfflineDB({name:LOCAL_DATABASE_NAME});
  try {
    const api = createLocalApi({db});
    const todos = await api('/todos?date=' + beijingDay(Date.now()));
    return todos.items.some(row => row.text === '合成待办：核对桌面导入');
  } finally { db.close(); }
};

// Website notes and future to-dos: cached for read-only display, never written into the local records.
import {NOTES_KEY,FUTURE_KEY} from '../../local-ui/frontend/web/local/website-readonly.mjs';
window.networkEvidenceMirror = async () => {
  const db = await openOfflineDB({name:LOCAL_DATABASE_NAME});
  try {
    const day = beijingDay(Date.now());
    const [notes, future, entities] = await db.transaction(['meta','entities'], 'readonly', async tx =>
      [(await tx.get('meta', NOTES_KEY))?.value, (await tx.get('meta', FUTURE_KEY))?.value, await tx.getAll('entities')]);
    const texts = entities.map(row => row.value?.text).filter(text => typeof text === 'string');
    return {
      notes: ['life','work'].flatMap(category => (notes?.days?.[day]?.[category]?.entries ?? []).map(row => row.text)),
      future: (future?.items ?? []).map(row => row.text),
      localCopies: texts.filter(text => text.includes('合成网站')),
    };
  } finally { db.close(); }
};

// First start (installed-window harness only): what the page stored by itself, read straight from IndexedDB
// in one read-only transaction, without the local API, so the probe cannot trigger a sync or a refresh.
window.firstStartEvidenceState = async todo => {
  const db = await openOfflineDB({name:LOCAL_DATABASE_NAME});
  try {
    const day = beijingDay(Date.now());
    const [notes, future, entities] = await db.transaction(['meta','entities'], 'readonly', async tx =>
      [(await tx.get('meta', NOTES_KEY))?.value, (await tx.get('meta', FUTURE_KEY))?.value, await tx.getAll('entities')]);
    const texts = entities.map(row => row.value?.text).filter(text => typeof text === 'string');
    return {
      todo: texts.includes(todo),
      notes: ['life','work'].flatMap(category => (notes?.days?.[day]?.[category]?.entries ?? []).map(row => row.text)),
      future: (future?.items ?? []).map(row => row.text),
      localCopies: texts.filter(text => text.includes('合成网站')),
    };
  } finally { db.close(); }
};
