import {digest} from '../../frontend/web/local/common.mjs';

const names = ['todos','life_notes','work_notes','work_reminders','memo_groups','memos','unscheduled_todos','note_labels'];
export const syntheticId = suffix => '00000000-0000-4000-8000-' + String(suffix).padStart(12,'0');
export async function syntheticRecentWindow({scope='a'.repeat(64), day='2026-11-18', rows, history=false}={}) {
  const stamp = day + 'T01:00:00.000Z';
  const coverage = {from:history ? day : new Date(Date.parse(stamp)-59*86400000).toISOString().slice(0,10), to:day};
  const generated_at = stamp, snapshot_format = 'haoduoyu-workbench-snapshot-v2';
  const data = Object.fromEntries(names.map(name=>[name,[]]));
  rows ??= [['todos',{source:'todo', entity_type:'todo', source_id:syntheticId(1), entity_id:'todo:'+syntheticId(1),
    date:day, text:'合成待办：核对桌面导入', completed:0, note:'合成备注'}]];
  for (const [kind, fields] of rows) {
    const row = {version:1, created_at:stamp, updated_at:stamp, deleted_at:null, ...fields};
    data[kind].push({...row, content_hash:await digest(row)});
  }
  const cmp = (a,b) => a.entity_id < b.entity_id ? -1 : a.entity_id > b.entity_id ? 1 : 0;
  for (const list of Object.values(data)) list.sort(cmp);
  const entities = Object.values(data).flat().sort(cmp).map(({entity_id,entity_type,date,updated_at,deleted_at,content_hash})=>
    ({entity_id,entity_type,date,updated_at,deleted_at,content_hash}));
  const manifest_hash = await digest({snapshot_format,scope_id:scope,entities});
  const dayHash = date => digest({scope_id:scope,entities:entities.filter(row=>row.date===date)});
  const dates = await Promise.all([...new Set(entities.map(row=>row.date).filter(Boolean))].sort().map(async date=>
    ({date,content_hash:await dayHash(date)})));
  return {batch_format:'haoduoyu-workbench-window-v1', coverage, data,
    index:{snapshot_format,scope_id:scope,timezone:'Asia/Shanghai',generated_at,projection:'current',complete:true,
      entities,dates,manifest_hash,index_hash:manifest_hash,global_content_hash:await dayHash(null)}};
}
