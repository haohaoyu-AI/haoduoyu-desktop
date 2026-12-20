import test from 'node:test';
import assert from 'node:assert/strict';
import {catalog} from '../../desktop/original-web-workbench/src/Host/Recorder/Page/catalog.mjs';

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
