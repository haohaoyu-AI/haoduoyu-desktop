import {beijingDay} from './common.mjs';
import {element,button} from './desktop-controls.mjs';

const metrics={reads:'阅读',impressions:'展现',likes:'点赞',comments:'评论',favorites:'收藏',shares:'分享',approvals:'赞同',reading_users:'阅读人数'};
const reviewFields={snapshots:{reads:'阅读',impressions:'展现',likes:'点赞',comments:'评论'},reports:{summary_md:'复盘正文'},notes:{title:'标题',body_md:'笔记正文'}};
const labels={daily:'文章每日指标',snapshots:'文章快照',reports:'复盘报告',notes:'复盘笔记'};
const today=()=>beijingDay(Date.now());
const account='V%E5%AD%97';
const conflict=()=>Object.assign(new Error('网站版本已变化，请重新读取并核对草稿。'),{status:409});
export async function saveReviewEdit(send,{kind,id,seen,values}){
  if(!Object.hasOwn(reviewFields,kind))throw Error('每日指标只读，请在网页上修改。');
  const path='/review/'+kind+'/'+id;
  const current=await send('GET',path).catch(e=>{if(e.status===404)return null;throw e;});
  if(current&&Object.entries(values).every(([key,v])=>current[key]===v))return current;
  if(current?.content_hash!==seen?.content_hash)throw conflict();
  if(current&&!current.content_hash)throw conflict();
  await send(current?'PATCH':'PUT',path,current?{...values,expected_hash:current.content_hash}:values);
  const after=await send('GET',path);
  if(!after?.content_hash||!Object.entries(values).every(([k,v])=>after[k]===v))throw conflict();
  return after;
}
export function reviewEditor(request,boundScope){
  return async function open(){
    const dialog=element('dialog','desk-system-dialog'), heading=element('h2','','文章指标与复盘'),kind=element('select'),choice=element('select'),
      date=element('input'),fields=element('div'),readOnlyHint=element('p','','每日指标只读，请在网页上修改。'),status=element('p'),current=element('small'),save=button('保存到网站',()=>run(submit),null,'desk-primary');
    date.type='date';date.value=today();date.max=today();
    dialog.setAttribute('aria-label',heading.textContent);status.setAttribute('role','status');
    function label(text,control){const node=element('label','desk-editor-field',text);node.append(control);return node;}
    for(const [k,v] of Object.entries(labels))kind.add(new Option(v,k));
    const filters=element('section');filters.append(label('类型',kind),label('记录',choice),label('日期',date));
    dialog.append(heading,filters,readOnlyHint,fields,current,status,save,button('重新读取网站',()=>run(inspect)),button('关闭',()=>dialog.close()));
    dialog.onclose=()=>dialog.remove();document.body.append(dialog);dialog.showModal();
    let scope,seen,id,draftKey,controls=[],busy=false,list=[];
    const send=(method,path,body)=>request(scope,method,path,body);
    async function run(fn){
      if(busy)return;busy=true;dialog.inert=true;
      try{await fn();}
      catch(e){status.textContent=e.status===409?'网站出现新版本，草稿已保留。重新读取后可比较再保存。':e.message||'读取失败';}
      finally{dialog.inert=false;busy=false;}
    }
    async function load(){
      readOnlyHint.hidden=kind.value!=='daily';save.hidden=kind.value==='daily';save.disabled=true;status.textContent='';choice.replaceChildren();fields.replaceChildren();current.textContent='';list=[];
      if(!scope){
        const checkpoint=await request('','GET','/workbench-snapshot/scope'),bound=await boundScope();
        if(!checkpoint.scope_id||bound&&checkpoint.scope_id!==bound)throw Error('网站工作区已切换');
        scope=checkpoint.scope_id;
      }
      const k=kind.value;
      for(let offset=0;;offset+=100){
        const path=k==='daily'?'/articles?fields=index&limit=100&offset='+offset:'/review/'+k+'?account='+account+'&offset='+offset;
        const page=await send('GET',path);
        const rows=k==='daily'?page:page.items;
        if(!Array.isArray(rows))throw Error('网站列表无效');
        list.push(...rows);
        if(k==='daily'?rows.length<100:!page.has_more)break;
      }
      for(const row of list)choice.add(new Option(row.title||row.period_end||[row.snapshot_date,row.article_id].filter(Boolean).join(' · ')||row.id,row.id));
      if(k==='notes')choice.add(new Option('＋ 新建复盘笔记','new'));
      await inspect();
    }
    async function inspect(){
      const k=kind.value;
      save.disabled=true;save.hidden=k==='daily';fields.replaceChildren();controls=[];current.textContent='';
      status.textContent='';

      if(!choice.value){current.textContent='这个工作区还没有记录';return;}
      if(k==='daily'){
        const article=list.find(r=>r.id===choice.value);
        const rows=await send('GET','/daily-metrics?from='+date.value+'&to='+date.value);
        const row=rows.find(r=>r.article_id===article.id && r.account_id===article.account_id);
        if(!row){current.textContent='该文章当天暂无指标';return;}
        const values=element('dl','desk-properties');
        for(const [key,title] of Object.entries(metrics))values.append(element('dt','',title),element('dd','',String(row.metrics[key]??'—')));
        fields.append(values);return;
      }
      draftKey=JSON.stringify(['desktop-review-draft',scope,k,choice.value,choice.value==='new'?date.value:'']);
      const draft=JSON.parse(localStorage.getItem(draftKey)||'null');
      id=choice.value==='new'?(draft?.id??crypto.randomUUID()):choice.value;
      seen=choice.value==='new'?null:await send('GET','/review/'+k+'/'+id);
      const original=seen,names=reviewFields[k];
      for(const [name,title] of Object.entries(names)){
        const numeric=k==='snapshots',input=element(numeric?'input':'textarea');
        if(numeric){input.type='number';input.min='0';input.step='1';}
        input.value=draft?.values[name]??original?.[name]??'';
        controls.push({input,name,numeric});fields.append(label(title,input));
        input.oninput=()=>localStorage.setItem(draftKey,JSON.stringify({id,values:Object.fromEntries(controls.map(c=>[c.name,c.input.value]))}));
      }
      current.textContent=seen?'网站当前内容 · '+Object.entries(names).map(([key,title])=>title+' '+(original?.[key]??'—')).join(' / '):'网站暂无这条记录';
      status.textContent=draft?'已恢复本机草稿':'';
      save.disabled=false;
    }
    async function submit(){
      const k=kind.value,values={};
      for(const {name,input,numeric} of controls){
        if(numeric){
          if(input.value===''){if(k==='snapshots'&&seen?.[name]!=null)values[name]=null;continue;}
          const value=Number(input.value);if(!Number.isSafeInteger(value)||value<0)throw Error('指标须为非负整数');values[name]=value;
        }else values[name]=input.value;
      }
      if(k==='notes'&&choice.value==='new')Object.assign(values,{kind:'insight',note_date:date.value,account:'V字'});
      await saveReviewEdit(send,{kind:k,id,seen,values});
      localStorage.removeItem(draftKey);
      if(choice.value==='new'){const savedId=id;await load();choice.value=savedId;}
      await inspect();status.textContent='已写回并核对网站记录';
    }
    kind.onchange=()=>run(load);choice.onchange=date.onchange=()=>run(inspect);
    await run(load);
  };
}
