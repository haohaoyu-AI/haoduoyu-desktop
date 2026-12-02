// A temporary D1 database shared by both renderers. No production URL or credentials.
import {randomUUID} from 'node:crypto';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {REVIEW_COLLECTIONS} from '../../local-ui/frontend/web/local/review.mjs';

export async function comparisonFixture(checkout) {
  const fromSite=name=>import(pathToFileURL(resolve(checkout,name)).href);
  const {fixture}=await fromSite('tests/harness.mjs');
  const {default:worker}=await fromSite('dist/server/index.js');
  const app=await fixture(null);
  try {
    const session=await app.login();
    const owner=(await app.request('/api/v1/auth/me',{session})).data.id;
    const env={DB:app.db,SITE_ORIGIN:app.origin,PUBLIC_BUSINESS_MODE:'1',PUBLIC_BUSINESS_USER_ID:owner,
      PUBLIC_BUSINESS_ACCOUNT_IDS:'["toutiao-haoduoyu"]',DAILY_NOTES_OWNER_ID:owner,MEMOS_OWNER_ID:owner};
    async function respond(path,method='GET',body,headers={}) {
      const options=new Headers(headers);
      if(body!==undefined){options.set('Origin',app.origin);options.set('Content-Type','application/json');}
      return worker.fetch(new Request(app.origin+'/api/v1'+path,{method,headers:options,
        body:body===undefined?undefined:JSON.stringify(body)}),env);
    }
    async function api(path,method='GET',body) {
      const response=await respond(path,method,body,{'X-Note-Labels-Version':'3','X-Public-Business':'1'});
      const json=await response.json();
      if(!response.ok)throw Error(method+' '+path+' '+response.status+' '+JSON.stringify(json));
      return json.data;
    }
    const now=Date.now(), day=at=>new Date(at+8*3600000).toISOString().slice(0,10),date=day(now);
    for(const [i,text] of ['核对本周复盘指标','整理十二月的阅读笔记','汇总本周的讨论记录'].entries()){
      const row=await api('/todos','POST',{id:randomUUID(),date,text});
      if(i===2)await api('/todos/'+row.id,'PATCH',{version:row.version,completed:true});
    }
    const future=[];
    for(const [offset,text] of [[1,'合成明日到期事项'],[-1,'合成逾期事项']]){
      const row=await api('/unscheduled-todos','POST',{id:randomUUID(),text});
      future.push(await api('/unscheduled-todos/'+row.id+'/period','PATCH',{period:null,version:row.version,due_date:day(now+offset*86400000)}));
    }
    const notes=[];
    for(const [category,text,labels] of [['life','晨间读完了采访稿，圈出三处想追问的细节。',['生活']],
      ['work','梳理下一期访谈的大纲',['想法池']]]){
      const url='/note-entries/'+randomUUID();
      await api(url,'PUT',{version:0,save_id:randomUUID(),date,category,text,labels});
      notes.push(await api(url));
    }
    const reportId=randomUUID();
    await api('/ai-reports/'+reportId,'PUT',{author:'Codex',content:day(now-86400000)+'\n合成日报：整理了访谈提纲。'});
    await app.db.prepare('INSERT INTO matrix_review_articles(user_id,id,account,title,published_at,created_at,updated_at) VALUES(?,?,?,?,?,?,?)')
      .bind(owner,randomUUID(),'V字','十二月访谈手记',date,new Date(now).toISOString(),new Date(now).toISOString()).run();
    const scope=await api('/workbench-snapshot/scope'),window=await api('/workbench-snapshot?window=recent&version=2');
    const reports=(await api('/ai-reports?offset=0')).items;
    const collections={};
    for(const kind of REVIEW_COLLECTIONS){
      const data=await api('/review/'+kind+'?account='+encodeURIComponent('V字')+'&offset=0');
      collections[kind]=data.items;
    }
    return {now,respond,dispose:()=>app.mf.dispose(),data:{scope:scope.scope_id,window,notes,reports,future,
      review:{sourceScope:scope.scope_id,revision:String(window.index.workbench_revision??scope.workbench_revision??0),account:'V字',collections}}};
  }catch(e){await app.mf.dispose();throw e;}
}
