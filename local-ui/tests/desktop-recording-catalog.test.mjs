import test from 'node:test';
import assert from 'node:assert/strict';
import {catalog,libraryRows} from '../../desktop/original-web-workbench/src/Host/Recorder/Page/catalog.mjs';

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
