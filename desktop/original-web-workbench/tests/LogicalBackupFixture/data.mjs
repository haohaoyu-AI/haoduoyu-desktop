export const sourceName = 'haoduoyu-synthetic-native-backup-source-v1';
export const targetName = 'haoduoyu-synthetic-native-backup-restored-v1';
export const ownerId = 'b1000000-0000-4000-8000-000000000001';
export const activeId = 'b2000000-0000-4000-8000-000000000001';
const deletedId = 'b2000000-0000-4000-8000-000000000002';
export const date = '2026-11-10';
const stamp = date + 'T00:00:00.000Z';
const scope = 'local:v1:' + ownerId;
export const activeText = 'checksum-guard source 中文 🐟';
const todo = (id, text, completed, deleted_at) => ({
  key: JSON.stringify([scope, 'todo', id]), scope, kind: 'todo', id,
  value: {id, date, text, completed, version: 3, created_at: stamp, updated_at: stamp, deleted_at}
});
export const rows = {
  entities: [
    todo(deletedId, 'Synthetic deleted todo', false, stamp),
    todo(activeId, activeText, true, null)
  ],
  outbox: [{key: 'synthetic-pending', status: 'queued', payload: {items: ['中文', 0, null]}}],
  conflicts: [{key: 'synthetic-conflict', localVersion: 1, remoteVersion: 2, resolved: false}],
  meta: [
    {key: 'synthetic-data-marker', scope, value: {observed: true, stamp}},
    {key: JSON.stringify([scope, 'meta', 'revision']), value: 7}
  ]
};
export const occupied = {key: 'unrelated-synthetic-target', value: 'must remain unchanged'};

export async function populate(db, source = rows) {
  const stores = Object.keys(source);
  await db.transaction(stores, 'readwrite', async tx => {
    for (const store of stores) {
      if ((await tx.getAll(store)).length) throw new Error('The synthetic fixture database is not empty: ' + store);
      for (const row of source[store]) await tx.put(store, row);
    }
  });
}
