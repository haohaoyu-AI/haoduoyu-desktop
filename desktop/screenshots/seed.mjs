// Translate the same synthetic website rows into the formats the installed host persists.
import {openOfflineDB} from '../../local-ui/frontend/web/offline/db.mjs';
import {LOCAL_DATABASE_NAME,LOCAL_SCOPE,digest} from '../../local-ui/frontend/web/local/common.mjs';
import {importWebsiteWorkbench} from '../../local-ui/desktop-sync/release-workbench-import.mjs';
import {saveWebsiteReview} from '../../local-ui/frontend/web/local/website-review-cache.mjs';

globalThis.seedDesktop=async({scope,window,notes,reports,review,future})=>{
  const db=await openOfflineDB({name:LOCAL_DATABASE_NAME});
  try{
    const aiReports=await Promise.all(reports.map(async({id,author,content,created_at})=>{
      const value={id,author,content,created_at};return {...value,content_hash:await digest(value)};
    }));
    await importWebsiteWorkbench({scope,windows:[window],aiReports},{db});
    await db.transaction(['entities','meta'],'readwrite',async tx=>{
      for(const value of notes)await tx.put('entities',{key:JSON.stringify([LOCAL_SCOPE,'note_entry',value.id]),
        scope:LOCAL_SCOPE,kind:'note_entry',id:value.id,value});
      for(const value of future)await tx.put('entities',{key:JSON.stringify([LOCAL_SCOPE,'unscheduled_todo',value.id]),
        scope:LOCAL_SCOPE,kind:'unscheduled_todo',id:value.id,value});
      await tx.put('meta',{key:JSON.stringify([LOCAL_SCOPE,'desktop-auto-todos-v1','binding']),value:{scope}});
    });
    await saveWebsiteReview(review);
  }finally{db.close();}
};

globalThis.seedConflict=async id=>{
  const db=await openOfflineDB({name:LOCAL_DATABASE_NAME});
  try{
    await db.transaction(['entities','meta','conflicts'],'readwrite',async tx=>{
      const protocol='desktop-auto-todos-v1', key=(...parts)=>JSON.stringify([LOCAL_SCOPE,...parts]);
      const {value:local}=await tx.get('entities',key('todo',id));
      const {value:{scope}}=await tx.get('meta',key(protocol,'binding'));
      await tx.put('conflicts',{key:key(protocol,'conflict',id),id,protocol,scope,local,
        reason:'text-version',remote:{...local,text:'网站保留的另一份原文',version:local.version+1}});
    });
  }finally{db.close();}
  window.dispatchEvent(new Event('haoduoyu:desktop-status'));
};
