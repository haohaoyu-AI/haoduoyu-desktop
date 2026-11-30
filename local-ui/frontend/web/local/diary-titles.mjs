import {currentVersion, dateOf, exact, idOf, invalid, queryOnly, unsupported, versionOf} from './common.mjs';

const kind = 'diary-title';

function titleOf(value) {
  if (typeof value !== 'string' || !value.isWellFormed() ||
      /[\p{Cc}\p{Cf}\u2028\u2029<>:"/\\|?*]/u.test(value) || [...value.trim()].length > 40) {
    throw invalid('小标题最多 40 个字，不能包含换行或文件名不支持的符号。');
  }
  return value.trim();
}

function view(date, row) {
  return {date, title:row?.title ?? '', version:row?.version ?? 0, updated_at:row?.updated_at ?? null};
}

export async function diaryTitlesRoute(c) {
  const match = /^\/diary-titles\/(\d{4}-\d{2}-\d{2})$/.exec(c.path);
  if (!match || !['GET', 'PUT'].includes(c.method)) throw unsupported();
  queryOnly(c.url.searchParams);
  const date = dateOf(match[1]);
  if (date > c.today) throw invalid('请选择有效的日记日期。');
  const row = c.get(kind, date);
  const current = view(date, row);
  if (c.method === 'GET') return current;

  exact(c.body, ['title', 'version', 'save_id']);
  const title = titleOf(c.body.title), version = versionOf(c.body.version, 0), saveId = idOf(c.body.save_id);
  if (title === current.title && !await c.receipt(kind, saveId)) {
    currentVersion(row, version, {allowMissing:true});
    return current;
  }
  return c.commit(kind, saveId, {date, title, version}, async () => {
    currentVersion(row, version, {allowMissing:true});
    const next = {
      id:date, date, title, version:version + 1, created_at:row?.created_at ?? c.stamp,
      updated_at:c.stamp, change_seq:await c.revision(),
    };
    await c.history(kind, row);
    await c.put(kind, date, next);
    return {response:view(date, next), checks:[{kind, id:date, version:next.version}]};
  });
}
