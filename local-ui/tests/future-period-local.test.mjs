import test from 'node:test';
import assert from 'node:assert/strict';
import {createMemoryDB} from '../frontend/web/offline/db.mjs';
import {createLocalApi} from '../frontend/web/local/api.mjs';

// Synthetic data only. Mirrors the website's 2026-11-16 future-todo contract (period, recurrence, due_date).
const today = '2026-11-18'; // a Wednesday in ISO week 2026-W47
const time = Date.parse(today + 'T04:00:00Z');
const ID = number => '20000000-0000-4000-8000-' + String(number).padStart(12, '0');
let counter = 100;
const fixture = () => createLocalApi({db: createMemoryDB(), now: () => time, uuid: () => ID(counter++)});
const post = body => ({method: 'POST', body}), patch = body => ({method: 'PATCH', body});
const rejects = (work, check) => assert.rejects(work, check);

test('a future todo takes, keeps and clears a week, month, repeat and deadline', async () => {
  const api = fixture();
  await api('/unscheduled-todos', post({id: ID(1), text: '看一部电影'}));
  const week = await api(`/unscheduled-todos/${ID(1)}/period`, patch({period: '2026-W48', version: 1}));
  assert.equal(week.period, '2026-W48'); assert.equal(week.version, 2); assert.ok(!('recurrence' in week));
  const repeat = await api(`/unscheduled-todos/${ID(1)}/period`, patch({period: '2026-W47', recurrence: 'week', version: 2}));
  assert.equal(repeat.recurrence, 'week');
  // A month no longer fits a weekly repeat, so the repeat is dropped; the deadline stays until it is cleared.
  const due = await api(`/unscheduled-todos/${ID(1)}/period`, patch({period: null, due_date: '2026-12-16', version: 3}));
  assert.equal(due.due_date, '2026-12-16'); assert.ok(!('recurrence' in due)); assert.ok(!('period' in due));
  const month = await api(`/unscheduled-todos/${ID(1)}/period`, patch({period: '2026-12', version: 4}));
  assert.equal(month.due_date, '2026-12-16', 'the deadline stays when only the period changes');
  const cleared = await api(`/unscheduled-todos/${ID(1)}/period`, patch({period: null, due_date: null, version: 5}));
  assert.ok(!('period' in cleared) && !('due_date' in cleared));
  assert.equal((await api('/unscheduled-todos')).items[0].version, 6);
});

test('invalid periods, mismatched repeats and stale versions are refused without saving', async () => {
  const api = fixture();
  await api('/unscheduled-todos', post({id: ID(2), text: '体检'}));
  for (const body of [{period: '下周', version: 1}, {period: '2026-W60', version: 1}, {period: '2026-12', recurrence: 'week', version: 1},
    {period: '2026-W48', recurrence: 'day', version: 1}, {period: null, due_date: '2026-13-01', version: 1}, {period: null, version: 1, extra: true}])
    await rejects(api(`/unscheduled-todos/${ID(2)}/period`, patch(body)), error => error.status === 400);
  await rejects(api(`/unscheduled-todos/${ID(2)}/period`, patch({period: '2026-12', version: 9})), error => error.code === 'VERSION_CONFLICT');
  assert.equal((await api(`/unscheduled-todos/${ID(2)}`)).version, 1);
});

test('completing a weekly item today leaves next week\'s copy in the same transaction', async () => {
  const api = fixture();
  await api('/unscheduled-todos', post({id: ID(3), text: '每周看一部电影'}));
  await api(`/unscheduled-todos/${ID(3)}/period`, patch({period: '2026-W47', recurrence: 'week', version: 1}));
  const done = await api(`/unscheduled-todos/${ID(3)}/complete-today`, post({date: today, version: 2}));
  assert.equal(done.todo.completed, true); assert.equal(done.todo.date, today);
  assert.equal(done.next.period, '2026-W48'); assert.equal(done.next.recurrence, 'week'); assert.equal(done.next.text, '每周看一部电影');
  const items = (await api('/unscheduled-todos')).items;
  assert.deepEqual(items.map(row => [row.id, row.period, row.recurrence]), [[done.next.id, '2026-W48', 'week']]);
  // A plain item moved to a day leaves nothing behind.
  await api('/unscheduled-todos', post({id: ID(4), text: '交表'}));
  assert.ok(!('next' in await api(`/unscheduled-todos/${ID(4)}/move`, post({date: '2026-11-20', version: 1}))));
});

test('一句话加待办 falls back to adding as typed, since the AI reader needs the website', async () => {
  const api = fixture();
  assert.deepEqual(await api('/todo-parse', post({text: '下周看一部电影'})), {needs_model: false, off: true, local_only: true});
});
