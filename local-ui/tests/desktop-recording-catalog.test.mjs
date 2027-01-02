import test from 'node:test';
import assert from 'node:assert/strict';
import {catalog,libraryRows} from '../../desktop/original-web-workbench/src/Host/Recorder/Page/catalog.mjs';
import * as catalogModule from '../../desktop/original-web-workbench/src/Host/Recorder/Page/catalog.mjs';

const id='12345678-1234-4567-8234-123456789abc';
const local={id:id.replaceAll('-',''),title:'同名',date:'2026-12-20 12:00',status:'待归类',unclassified:true};
test('Windows 仅按桌面回执编号合并，重复页和同名手机录音不改变本机原件',()=>{
  const desktop={source:'desktop',id,title:'同名'};
  const phone={source:'app',id:'other',title:'同名',started_at:Date.parse('2026-12-20T16:00Z')};
  const rows=catalog([local],[desktop,desktop,phone]);
  assert.equal(rows.length,2);
  assert.equal(rows[0].date,'2026-12-21 00:00');
  assert.equal(rows[1].remote,id);
  assert.equal(rows[1].listStatus,'本机 · 待归类');
  assert.equal(local.remote,undefined);
  assert.equal(catalog([local],[{...phone,id}]).length,2);
});
test('归档和网页端失败待传不产生本机文件操作',()=>{
  const rows=catalog([], [{id:'archive:abc',source:'dedao'}, {id:'tmp',localOnly:true,status:'failed'}]);
  assert.equal(rows.length,2);
  assert.ok(rows.every(r=>r.siteOnly && !r.hasAudio && !r.canRetry));
  assert.ok(rows.find(r=>r.remote==='tmp').pendingUpload);
});

test('网页 pending 进入待归类筛选，归类操作留给原网页',()=>{
  const [item]=catalog([], [{id:'web-pending',mode:'pending',localOnly:true}]);
  assert.equal(item.unclassified,true);
  assert.equal(item.siteOnly,true);
  assert.equal(item.remote,'web-pending');
});

test('没选保存文件夹的录音照常列在分类里，保留选文件夹的提示',()=>{
  const row={...local,unclassified:false,mode:'diary',status:'已在这台电脑转成文字 · 选好保存文件夹后进网站录音库',needsFolder:true,archived:false};
  const {items,recovery}=libraryRows(catalog([row],[]),'','');
  assert.equal(items.length,1);
  assert.equal(items[0].needsFolder,true);
  assert.deepEqual(recovery,[]);
});

test('更新前录的录音留在分类里，等主人点「转成文字」',()=>{
  const row={...local,unclassified:false,mode:'diary',status:'以前的录音，点「转成文字」再开始',canRetry:true,needsStart:true,archived:false};
  const {items,recovery}=libraryRows(catalog([row],[]),'','');
  assert.equal(items[0].listStatus,'本机 · 以前的录音，点「转成文字」再开始');
  assert.equal(items[0].needsStart,true);
  assert.deepEqual(recovery,[]);
});

test('only diary and long enter search; incomplete local recordings stay recoverable',()=>{
  const diary={mode:'diary',title:'样本',pendingUpload:true}, long={mode:'long',title:'样本',canRetry:true};
  const pending={unclassified:true}, old={mode:'note',title:'样本',archived:true};
  const rows=[diary,pending,old,long,{mode:'note',siteOnly:true,title:'样本'}];
  assert.deepEqual(libraryRows(rows,'',''),{items:[diary,long],recovery:[pending]});
  assert.deepEqual(libraryRows(rows,'','样本'),{items:[diary,long],recovery:[]});
  assert.deepEqual(libraryRows(rows,'long','').items,[long]);
  assert.deepEqual(libraryRows(rows,'diary','').items,[diary]);
});

test('来源听网站的：导入、得到大脑、好多鱼分得开；旧版网站不说来源时不猜哪条是导入的',()=>{
  const {originOf,labelNames}=catalogModule;
  const site=[
    {id:'a',source:'web',mode:'long',title:'导入的课',origin:'import',labels:['上课','会议'],can_label:true,status_label:'已整理'},
    {id:'b',source:'app',mode:'long',title:'手机录的',origin:'haoduoyu',labels:['会议'],can_label:true},
    {id:'archive:c',source:'dedao',mode:'long',title:'得到大脑的',origin:'dedao',labels:[],can_label:false},
    {id:'d',source:'web',mode:'long',title:'旧网站给的'},
    {id:'e',source:'web',mode:'long',title:'写法不认识',origin:'别的',labels:['a',1,'',null,'a','b','c','d','e','f','g'],can_label:'yes'},
    {id:'f',source:'app',mode:'diary',title:'日记',origin:'haoduoyu',labels:[],can_label:false}];
  const rows=catalog([],site),by=Object.fromEntries(rows.map(row=>[row.remote,row]));
  assert.deepEqual([by.a.origin,by.b.origin,by['archive:c'].origin,by.d.origin,by.e.origin],['import','haoduoyu','dedao','haoduoyu','haoduoyu']);
  assert.equal(originOf({source:'dedao'}),'dedao');
  assert.match(by.a.status,/^导入 · /);assert.match(by.d.status,/^网页 · /);
  assert.deepEqual([by.a.labels,by.d.labels,by.e.labels],[['上课','会议'],[],['a','b','c','d','e','f']],'标签只留字符串，最多 6 个');
  assert.deepEqual([by.a.canLabel,by.d.canLabel,by.e.canLabel],[true,false,false],'网站明说能贴才能贴');
  assert.deepEqual(libraryRows(rows,'','','import').items.map(row=>row.remote),['a']);
  assert.deepEqual(libraryRows(rows,'','','dedao').items.map(row=>row.remote),['archive:c']);
  assert.deepEqual(libraryRows(rows,'','','haoduoyu').items.map(row=>row.remote).sort(),['b','d','e','f']);
  assert.deepEqual(libraryRows(rows,'long','','haoduoyu','会议').items.map(row=>row.remote),['b']);
  assert.deepEqual(libraryRows(rows,'','','','会议').items.map(row=>row.remote).sort(),['a','b']);
  assert.deepEqual(labelNames(rows).slice(0,2),['会议','上课'],'用得多的在前');
});

test('这台电脑录的那条：标签跟着网站上的同一条走；只在本机的没有标签，按来源、标签筛选时不混进「录音管理」',()=>{
  const done={...local,unclassified:false,mode:'long',status:'已整理',archived:true};
  const rows=catalog([done,{...local,id:'f'.repeat(32)}],[{source:'desktop',id,title:'同名',origin:'haoduoyu',labels:['会议'],can_label:true}]);
  const mine=rows.find(row=>row.id===done.id),pending=rows.find(row=>row.id==='f'.repeat(32));
  assert.deepEqual([mine.remote,mine.origin,mine.labels,mine.canLabel],[id,'haoduoyu',['会议'],true]);
  assert.deepEqual([pending.origin,pending.labels,pending.canLabel],['haoduoyu',[],false]);
  assert.equal(done.labels,undefined,'不改传进来的本机原件');
  assert.equal(libraryRows(rows,'','').recovery.length,1);
  assert.deepEqual(libraryRows(rows,'','','haoduoyu').recovery,[]);
  assert.deepEqual(libraryRows(rows,'','','','会议'),{items:[mine],recovery:[]});
  assert.deepEqual(libraryRows(rows,'','','import').items,[]);
});

test('旧档只按原始年月归组，不给缺件提供播放器，异常原声仍可回听',async()=>{
  const {historyRow}=await import('../../desktop/original-web-workbench/src/Host/Recorder/Page/history.mjs');
  const item={title:'合成样本',date:'2016-01-01',status:'duration_anomaly',review:'legacy_md5',duration_ms:120000,play:'demo'};
  const row=historyRow(item,0);
  assert.deepEqual([row.month,row.date,row.duration,row.play,row.siteOnly],['2016年1月','2016-01-01','2:00','demo',true]);
  assert.match(row.status,/时长异常.*疑似重复待核/);
  const missing=historyRow({...item,date:null,raw_date_hint:'春天',status:'missing_audio'},1);
  assert.deepEqual([missing.month,missing.date,missing.hasAudio],['日期待核','春天',false]);
  const offline=historyRow({...item,play:null,status:'normal'},2);
  assert.match(offline.status,/暂不能回听/);
  assert.equal(offline.hasAudio,false);
});

test('历史标题不参与日期推断，日期线索和冲突分别待核，只有新版已关联的录音能读文字',async()=>{
  const {historyRow}=await import('../../desktop/original-web-workbench/src/Host/Recorder/Page/history.mjs');
  const item={title:'保留的手改名20261226',original_title:'合成原题',status:'normal',result_status:'ready',detail_id:'detail',
    play:'play',raw_date_hint:'日期线索 2018-04-01',group:'clue',clue_dates:['2018-04-01']};
  const row=historyRow(item,0,1);
  assert.deepEqual([row.title,row.original,row.month,row.detail,row.play],[item.title,item.original_title,'2018年4月 · 待核','detail','play']);
  assert.match(row.status,/可读.*日期待核/);
  assert.equal(historyRow({...item,group:'conflict'},1,1).month,'日期线索冲突 · 待核');
  assert.equal(historyRow({...item,title:''},1,1).title,item.original_title);
  assert.equal(historyRow(item,0).detail,null);
  assert.equal(historyRow({...item,status:'missing_audio'},0,1).detail,null);
  for(const result_status of ['needs_review','unavailable']){
    const review=historyRow({...item,result_status},0,1);
    assert.equal(review.detail,null);
    assert.equal(review.play,'play');
    assert.match(review.status,result_status==='needs_review'?/待回听/:/暂无文字/);
  }
});

test('历史月筛选使用完整日历月，列表精简后仍标明日期线索、冲突和原声异常',async()=>{
  const {historyMonthRange,historyRow}=await import('../../desktop/original-web-workbench/src/Host/Recorder/Page/history.mjs');
  assert.deepEqual(historyMonthRange(2024,2),['2024-02-01','2024-02-29']);
  assert.deepEqual(historyMonthRange(2025,2),['2025-02-01','2025-02-28']);
  assert.deepEqual(historyMonthRange(2016,12),['2016-12-01','2016-12-31']);
  const item={title:'录音20261226',group:'clue',clue_dates:['2016-12-13'],raw_date_hint:'12月13日',status:'normal',play:'demo',result_status:'ready',detail_id:'detail'};
  const row=historyRow(item,0,1);
  assert.deepEqual([row.listDate,row.listStatus,row.date],['2016-12-13 待核','可读','12月13日']);
  const conflict=historyRow({...item,group:'conflict',status:'decode_anomaly'},0,1);
  assert.equal(conflict.listDate,'日期冲突待核');
  assert.match(conflict.listStatus,/解码异常/);
  assert.match(historyRow({...item,status:'missing_audio'},0,1).listStatus,/未取得原声/);
});

test('历史录音融入长录音：按原录制日期排序、无日期兜底且不产生名为历史的来源',async()=>{
  const {mergeHistoryRows,archiveSummary,libraryRows}=catalogModule;
  const {historyRow}=await import('../../desktop/original-web-workbench/src/Host/Recorder/Page/history.mjs');
  const base=catalog([], [{id:'l1',source:'web',mode:'long',title:'2026年末长录音',started_at:Date.parse('2026-12-20T02:00Z')}]);
  const hist=[
    historyRow({title:'旧课录音',date:'2024-06-16',status:'normal',duration_ms:1800000,play:'p1'},0,1),
    historyRow({title:'无日期旧录音',date:null,raw_date_hint:'某年夏天',status:'normal',duration_ms:600000,play:'p2'},1,1)
  ];
  const merged=mergeHistoryRows(base,hist);
  assert.equal(merged.length,3);
  assert.deepEqual(merged.map(r=>r.title),['2026年末长录音','旧课录音','无日期旧录音']);
  assert.ok(merged.every(r=>r.mode==='long' && r.origin!=='history'));
  const arch=archiveSummary(merged);
  assert.deepEqual(arch.years.map(y=>[y.year,y.count]),[['2026',1],['2024',1]]);
  assert.equal(arch.pendingCount,1);
  assert.deepEqual(libraryRows(merged,'long','','','',{date:'pending'}).items.map(r=>r.title),['无日期旧录音']);
  assert.deepEqual(libraryRows(merged,'long','','','',{date:'2024-06'}).items.map(r=>r.title),['旧课录音']);
});

test('长录音按标签统计含未标注，支持小鱼建议解析与未标注筛选',()=>{
  const {tagCounts,libraryRows}=catalogModule;
  const rows=catalog([], [
    {id:'a',source:'web',mode:'long',title:'读书笔记',labels:['读书','复盘'],can_label:true},
    {id:'b',source:'app',mode:'long',title:'未贴标签',labels:[],can_label:true,label_suggestion:'写作'},
    {id:'c',source:'web',mode:'long',title:'另一条',labels:['读书'],can_label:true}
  ], {c: '课程'});
  const counts=tagCounts(rows);
  assert.equal(counts.total,3);
  assert.equal(counts.untagged,1);
  assert.deepEqual(counts.tags,[{name:'读书',count:2},{name:'复盘',count:1}]);
  assert.equal(rows.find(r=>r.remote==='b').suggestion,'写作');
  assert.equal(rows.find(r=>r.remote==='c').suggestion,'课程');
  assert.deepEqual(libraryRows(rows,'long','','','',{untagged:true}).items.map(r=>r.remote),['b']);
  assert.deepEqual(libraryRows(rows,'long','复盘').items.map(r=>r.remote),['a']);
});

test('日记录音默认北京时间最近30天（含元旦与闰年），支持展开更早与按月日筛选',()=>{
  const {beijingToday,recentDiaryCutoff,libraryRows}=catalogModule;
  assert.equal(beijingToday(new Date('2027-01-01T00:30:00Z')),'2027-01-01');
  assert.equal(recentDiaryCutoff(30,new Date('2027-01-01T00:30:00Z')),'2026-12-03');
  assert.equal(recentDiaryCutoff(30,new Date('2024-03-01T00:30:00Z')),'2024-02-01');
  const rows=catalog([], [
    {id:'d1',source:'app',mode:'diary',title:'元旦日记',business_day:'2027-01-01'},
    {id:'d2',source:'app',mode:'diary',title:'30天边界',business_day:'2026-12-03'},
    {id:'d3',source:'app',mode:'diary',title:'更早日记',business_day:'2026-11-28'}
  ]);
  const cutoff=recentDiaryCutoff(30,new Date('2027-01-01T00:30:00Z'));
  assert.deepEqual(libraryRows(rows,'diary','','','',{diaryCutoff:cutoff,earlier:false}).items.map(r=>r.remote),['d1','d2']);
  assert.deepEqual(libraryRows(rows,'diary','','','',{diaryCutoff:cutoff,earlier:true}).items.map(r=>r.remote),['d1','d2','d3']);
  assert.deepEqual(libraryRows(rows,'diary','','','',{date:'2026-11'}).items.map(r=>r.remote),['d3']);
});

test('小鱼建议兼容 F 对象数组与完整响应信封，支持忽略后顺延、重开过滤及 history:<playId> 标签',async()=>{
  const {normalizeSuggestions,mergeHistoryRows}=catalogModule;
  const {historyRow}=await import('../../desktop/original-web-workbench/src/Host/Recorder/Page/history.mjs');
  const fEnvelope={
    id:'history:11111111-1111-4111-8111-111111111111',
    suggestions:[
      {label:'读书',existing:true,reason:'匹配已有标签',score:0.95},
      {label:'复盘',existing:false,reason:'标题提取',score:0.7},
      {label:'读书',existing:true,reason:'重复去重',score:0.5}
    ],
    applied:[],
    dismissed:['读书'],
    basis:'organized'
  };
  assert.deepEqual(normalizeSuggestions(fEnvelope),['复盘'],'忽略的建议重开后不再推荐，并自动去重');
  assert.deepEqual(normalizeSuggestions(fEnvelope.suggestions),['读书','复盘']);
  assert.deepEqual(normalizeSuggestions('写作'),['写作']);
  assert.deepEqual(normalizeSuggestions([{label:'  课程  '},null,{label:''}]),['课程']);

  const h=historyRow({title:'旧课',date:'2024-06-16',status:'normal',duration_ms:1200000,play:'11111111-1111-4111-8111-111111111111'},0,1);
  const merged=mergeHistoryRows([], [h], {[fEnvelope.id]: fEnvelope}, true);
  assert.equal(merged[0].remote,fEnvelope.id);
  assert.equal(merged[0].canLabel,true);
  assert.deepEqual(merged[0].suggestions,['复盘']);
  assert.equal(merged[0].suggestion,'复盘');
  assert.equal(merged[0].play,'11111111-1111-4111-8111-111111111111','保留原件下载 play 标识');
});

test('历史录音全库搜索参数映射、清空还原与旧响应 serial 保护',()=>{
  const {historyQueryParams,acceptHistoryResponse}=catalogModule;
  assert.deepEqual(historyQueryParams('最早一节',''),{q:'最早一节',from:'',to:'',pending:false});
  assert.deepEqual(historyQueryParams('',''),{q:'',from:'',to:'',pending:false},'清空搜索还原默认无过滤参数');
  assert.deepEqual(historyQueryParams('','pending'),{q:'',from:'',to:'',pending:true});
  assert.deepEqual(historyQueryParams('','2024'),{q:'',from:'2024-01-01',to:'2024-12-31',pending:false});
  assert.deepEqual(historyQueryParams('','2024-02'),{q:'',from:'2024-02-01',to:'2024-02-29',pending:false});
  assert.equal(acceptHistoryResponse(3,2),false,'旧搜索的慢响应不能覆盖新搜索');
  assert.equal(acceptHistoryResponse(3,3),true,'当前 serial 响应正常接收');
  assert.equal(acceptHistoryResponse(0,0),false);
});

test('首屏合并服务端 facets：未加载最老录音的年份、月份与标签仍可见且不随分页丢失',()=>{
  const {archiveSummary,tagCounts}=catalogModule;
  const page1=catalog([], [{id:'n1',source:'web',mode:'long',title:'最新长录音',started_at:Date.parse('2026-12-20T02:00Z'),labels:['读书']}]);
  const facets={
    total:520,
    untagged:12,
    undated:3,
    years:[{year:'2026',count:519},{year:'2018',count:1}],
    months:[{month:'2026-12',count:10},{month:'2018-04',count:1}],
    tags:[{label:'读书',count:50},{label:'最老专属标签',count:1}]
  };
  const arch=archiveSummary(page1,facets);
  assert.deepEqual(arch.years.map(y=>[y.year,y.count]),[['2026',519],['2018',1]]);
  assert.deepEqual(arch.years[1].months,[{month:'2018-04',count:1}]);
  assert.equal(arch.pendingCount,3);
  const tc=tagCounts(page1,facets);
  assert.equal(tc.total,520);
  assert.equal(tc.untagged,12);
  assert.ok(tc.tags.some(t=>t.name==='最老专属标签' && t.count===1));
});

test('网站独有超30天同日两条日记录音位于第3页：默认不预取，按需翻页后同日两条均可选且保留本机数据',()=>{
  const {recentDiaryCutoff,libraryRows}=catalogModule;
  const cutoff=recentDiaryCutoff(30,new Date('2027-01-02T01:00:00Z'));
  const localOnly=[{id:'9'.repeat(32),title:'本机今日日记',date:'2027-01-02 09:00',mode:'diary',status:'已整理',archived:true}];
  const page1=[{id:'site-p1',source:'app',mode:'diary',title:'近30天网站日记',business_day:'2026-12-28'}];
  const page3=[
    {id:'site-old-1',source:'app',mode:'diary',title:'第3页同日早间',business_day:'2026-11-10',started_at:Date.parse('2026-11-10T00:30:00Z')},
    {id:'site-old-2',source:'app',mode:'diary',title:'第3页同日晚间',business_day:'2026-11-10',started_at:Date.parse('2026-11-10T13:15:00Z')}
  ];
  const initial=catalog(localOnly,page1);
  assert.deepEqual(libraryRows(initial,'diary','','','',{diaryCutoff:cutoff,earlier:false}).items.map(r=>r.title),['本机今日日记','近30天网站日记']);
  const afterPage3=catalog(localOnly,[...page1,...page3]);
  const shown=libraryRows(afterPage3,'diary','','','',{diaryCutoff:cutoff,earlier:true}).items;
  assert.deepEqual(shown.map(r=>r.title),['本机今日日记','近30天网站日记','第3页同日晚间','第3页同日早间']);
  assert.equal(shown.filter(r=>r.date.startsWith('2026-11-10')).length,2,'同日两条超30天网站录音均保留且可选');
});
