import {bodyText, dateOf, exact, fail, idOf, queryOnly, unsupported} from './common.mjs';
import {todosRoute} from './todos.mjs';

const label = '想法池';
const belongs = note => note && !note.deleted_at && note.labels.includes(label);
const keyFor = (scope, id) => JSON.stringify([scope, 'idea-todo-links', id]);

function readTodo(c, id) {
  const dated = c.get('todo', id), row = dated ?? c.get('unscheduled_todo', id);
  return row && {id, kind:dated ? 'dated' : 'future', date:row.date ?? null, text:row.text,
    completed:row.completed, deleted:Boolean(row.deleted_at), updated_at:row.updated_at};
}

function ideaView(note, todos) {
  const live = todos.filter(todo => !todo.deleted);
  const statusLine = /^\s*状态[：:]\s*(.+?)\s*$/m.exec(note.text)?.[1] ?? '';
  const priorityLabel = /^\s*优先级[：:]\s*(.+?)\s*$/m.exec(note.text)?.[1] ?? '';
  const common = {...note, todos, priority:[...priorityLabel].filter(char => char === '⭐').length || null,
    priority_label:priorityLabel || null};
  if (/^(?:❌|不做了|已?放弃)/.test(statusLine)) {
    return {...common, status:'dropped', label:'不做了', landed_at:null};
  }
  if (live.length) {
    return live.every(todo => todo.completed)
      ? {...common, status:'landed', label:'已落地', landed_at:live.map(todo => todo.updated_at).sort().at(-1)}
      : {...common, status:'todo', label:'已转待办', landed_at:null};
  }
  return /^✅|已落地/.test(statusLine)
    ? {...common, status:'landed', label:'已落地', landed_at:note.updated_at}
    : {...common, status:'idea', label:statusLine || '想法', landed_at:null};
}

export async function ideasRoute(c) {
  queryOnly(c.url.searchParams);
  const links = new Map((await c.tx.getAll('meta'))
    .filter(row => row.key.startsWith(JSON.stringify([c.scope, 'idea-todo-links']).slice(0, -1) + ','))
    .map(row => [row.key, row.value]));
  const makeView = note => ideaView(note, (links.get(keyFor(c.scope, note.id)) ?? []).map(id => readTodo(c, id)).filter(Boolean));
  if (c.path === '/ideas' && c.method === 'GET') {
    const rows = c.list('note_entry').filter(belongs).sort((a, b) => b.created_at.localeCompare(a.created_at) || b.id.localeCompare(a.id));
    return {items:rows.slice(0, 500).map(makeView), total:rows.length, truncated:rows.length > 500};
  }
  if (c.path === '/ideas/todo-text' && c.method === 'POST') {
    exact(c.body, ['text']);
    bodyText(c.body.text);
    return {needs_model:false, off:true};
  }
  const route = /^\/ideas\/([^/]+)\/(todos|convert)$/.exec(c.path);
  if (!route || c.method !== 'POST') throw unsupported();
  const note = c.get('note_entry', idOf(route[1]));
  if (!belongs(note)) throw fail(404, 'NOT_FOUND', '这条想法不存在，或已不在想法池里。');
  const {body} = c, key = keyFor(c.scope, note.id), linked = links.get(key) ?? [];
  const id = idOf(body.todo_id);
  if (!linked.includes(id) && linked.length >= 20) throw fail(409, 'IDEA_LINK_LIMIT', '一条想法最多关联 20 条待办。');
  if (route[2] === 'convert') {
    exact(body, ['todo_id', 'text', 'date']);
    const date = body.date === 'future' ? null : dateOf(body.date);
    const path = date ? '/todos' : '/unscheduled-todos';
    const request = {id, text:body.text, ...(date ? {date} : {})};
    await todosRoute({...c, path, body:request});
  } else exact(body, ['todo_id']);
  const todo = readTodo(c, id);
  if (!todo || todo.deleted) throw fail(404, 'NOT_FOUND', '待办不存在。');
  if (!linked.includes(id)) {
    const value = [...linked, id];
    await c.tx.put('meta', {key, value});
    links.set(key, value);
  }
  return makeView(note);
}
