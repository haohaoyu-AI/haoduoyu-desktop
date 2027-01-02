// 「layout-import」联测用的合成数据：录音库导入、来源、标签（事项 193）。只写进临时 D1，全是编的，不连任何外部服务。
// 网站怎么认「导入」和标签：审计表里 recording-labels:<编号> 那一行（owner、labels、origin）。
import {createHash} from 'node:crypto';

export const IMPORT_SEED = Object.freeze({
  imported: '19300000-0000-4000-8000-000000000001', // 导入的长录音，贴着「上课」
  plain: '19300000-0000-4000-8000-000000000002',    // 手机录的长录音，没有标签
  archive: 'import-dedao',                           // 得到大脑归档的一条，贴着「采访」；录音库里的编号是 archive:import-dedao
});

/** 往临时库里放三条录音和它们的标签、来源。db 是网站测试夹具给的 D1，owner 是合成账号的编号。 */
export async function seedImportWebsite(db, owner, date) {
  const now = Date.now(), stamp = new Date(now).toISOString();
  const recording = (id, source, title, minutesAgo) => db.prepare(`INSERT INTO matrix_recordings
    (id,user_id,mode,source,title,started_at,duration_ms,business_day,status,transcript,audio_store,drive_state,created_at,updated_at)
    VALUES(?,?,'long',?,?,?,1500000,?,'done','合成的课堂转写，没有真实内容。','none','none',?,?)`)
    .bind(id, owner, source, title, now - minutesAgo * 60000, date, now, now).run();
  await recording(IMPORT_SEED.imported, 'web', '合成导入的课', 30);
  await recording(IMPORT_SEED.plain, 'app', '合成手机长录音', 60);
  const mark = (id, labels, origin) => db.prepare(`INSERT INTO matrix_audit(id,actor,action,entity_id,detail_json,created_at)
    VALUES(?,'recording-labels','recording.labels',?,?,?)`)
    .bind('recording-labels:' + id, id, JSON.stringify({owner, labels, ...(origin ? {origin} : {})}), stamp).run();
  await mark(IMPORT_SEED.imported, ['上课'], 'import');
  await db.prepare(`INSERT INTO matrix_drive_archive
    (id,kind,source,date,weekday,title,category,duration_ms,transcript,organized,drive_path,audio_json,fingerprint)
    VALUES(?,'recording','dedao',?,'星期一','合成得到访谈','03-长录音',1971000,'合成的访谈转写。','## 要点\n\n- 合成的整理稿',?,'[]',?)`)
    .bind(IMPORT_SEED.archive, date, '合成备份/03-长录音/合成得到访谈', createHash('sha256').update(IMPORT_SEED.archive).digest('hex')).run();
  await mark('archive:' + IMPORT_SEED.archive, ['采访']);

  // 合成 52 条仅网站侧存在的日记录音（25 条近 30 天 + 25 条更早 + 2 条超 30 天同日），供真实 WebView2 + C# loadMoreSite 翻页实测。
  const diary = (id, title, day, startedAt) => db.prepare(`INSERT INTO matrix_recordings
    (id,user_id,mode,source,title,started_at,duration_ms,business_day,status,transcript,audio_store,drive_state,created_at,updated_at)
    VALUES(?,?,'diary','app',?,?,120000,?,'done','合成日记录音转写。','none','none',?,?)`)
    .bind(id, owner, title, startedAt, day, startedAt, startedAt).run();
  const baseMs = Date.parse(date + 'T04:00:00Z');
  for (let i = 1; i <= 50; i++) {
    const ms = baseMs - (i <= 25 ? (i - 1) : (34 + i - 25)) * 86400000;
    const day = new Date(ms + 28800000).toISOString().slice(0, 10);
    await diary('28700000-0000-4000-8000-' + String(i).padStart(12, '0'), '合成翻页日记 ' + i, day, ms);
  }
  const sameDayMs = baseMs - 90 * 86400000;
  const sameDay = new Date(sameDayMs + 28800000).toISOString().slice(0, 10);
  await diary('28700000-0000-4000-8000-000000000051', '合成翻页同日早间 51', sameDay, sameDayMs);
  await diary('28700000-0000-4000-8000-000000000052', '合成翻页同日晚间 52', sameDay, sameDayMs + 3600000);
}

/** 临时库里现在记着的标签和来源，给走查核对「真的存进网站了」。 */
export async function readImportLabels(db) {
  const rows = await db.prepare("SELECT entity_id,detail_json FROM matrix_audit WHERE id>='recording-labels:' AND id<'recording-labels;' ORDER BY id").all();
  return Object.fromEntries(rows.results.map(row => {
    const saved = JSON.parse(row.detail_json);
    return [row.entity_id, {labels: saved.labels, origin: saved.origin || null}];
  }));
}
