// 网站上的未来待办在桌面端只读显示（local/website-readonly.mjs 把它们加进 /unscheduled-todos 的读取结果，
// 带 website_only）。这里让这些行不能勾选、不出现「安排」菜单，标一个「网站」，也不进入一句话处理的候选；
// 网站数据更新后，打开着的未来待办和今日的到期提醒原地重读。
const WEB_BADGE = '<span class="todo-future-repeat todo-future-web" title="网站上的未来待办，桌面端只读，请在网站修改">网站</span>';

export const websiteReadOnlyTransforms = [
  ['pages/unscheduled-todos.mjs',
    "const v=current(),busy=v.pending||v.uncertain[item.id],off=busy?'disabled':'',check=`future-check-${item.id}`,open=v.open===item.id;",
    "const v=current(),busy=v.pending||v.uncertain[item.id]||item.website_only,off=busy?'disabled':'',check=`future-check-${item.id}`,open=v.open===item.id&&!item.website_only;"],
  ['pages/unscheduled-todos.mjs',
    `    \`<button class="icon-button todo-future-more" type="button" data-action="todo-future-menu" data-id="\${e(item.id)}" \` +
    \`aria-expanded="\${open}" aria-controls="todo-future-panel-\${e(item.id)}" aria-label="安排 \${e(item.text)}">▾</button>\` +
    (v.uncertain[item.id]?dateField(item,v,''):open?futurePanel(item,v,off):'') + \`</li>\`;`,
    `    (item.website_only?'${WEB_BADGE}':\`<button class="icon-button todo-future-more" type="button" data-action="todo-future-menu" data-id="\${e(item.id)}" \` +
    \`aria-expanded="\${open}" aria-controls="todo-future-panel-\${e(item.id)}" aria-label="安排 \${e(item.text)}">▾</button>\` +
    (v.uncertain[item.id]?dateField(item,v,''):open?futurePanel(item,v,off):'')) + \`</li>\`;`],
  ['pages/unscheduled-todos.mjs',
    "const v=current(),lead=group.open[0]||group.copies[0],busy=v.pending||group.copies.some(x=>v.uncertain[x.id]),off=busy?'disabled':'';",
    "const v=current(),lead=group.open[0]||group.copies[0],website=group.copies.some(x=>x.website_only)||lead.website_only,busy=v.pending||website||group.copies.some(x=>v.uncertain[x.id]),off=busy?'disabled':'';"],
  ['pages/unscheduled-todos.mjs',
    `    \`<button class="icon-button todo-future-more" type="button" data-action="todo-future-menu" data-id="\${e(lead.id)}" \` +
    \`aria-expanded="\${open}" aria-controls="todo-future-panel-\${e(lead.id)}" aria-label="安排 \${e(group.text)}">▾</button>\` +
    (open?panel:'') + \`</li>\`;`,
    `    (website?'${WEB_BADGE}':\`<button class="icon-button todo-future-more" type="button" data-action="todo-future-menu" data-id="\${e(lead.id)}" \` +
    \`aria-expanded="\${open}" aria-controls="todo-future-panel-\${e(lead.id)}" aria-label="安排 \${e(group.text)}">▾</button>\` +
    (open?panel:'')) + \`</li>\`;`],
  ['pages/unscheduled-todos.mjs',
    'const check=`due-check-${item.id}`,busy=v.pending||v.uncertain[item.id],over=',
    'const check=`due-check-${item.id}`,busy=v.pending||v.uncertain[item.id]||item.website_only,over='],
  ['pages/unscheduled-todos.mjs',
    'const lead=group.open[0],check=`due-check-${lead.id}`,busy=v.pending||v.uncertain[lead.id];',
    'const lead=group.open[0],check=`due-check-${lead.id}`,busy=v.pending||v.uncertain[lead.id]||group.copies.some(x=>x.website_only);'],
  ['pages/unscheduled-todos.mjs', 'export function refreshFutureTodos() {',
    `if(typeof window!=='undefined')window.addEventListener('haoduoyu:website-future-refreshed',()=>{if(onTodos())refreshFutureTodos();});
export function refreshFutureTodos() {`],
  // A website 碎碎念 already hides 编辑 and ⋯ (can_edit:false); its status says where to change it.
  ['core/note-entries-state.mjs',
    "item.canEdit = value.can_edit;\n    item.serverText = value.deleted ? '' : value.text;",
    "item.canEdit = value.can_edit; item.websiteOnly = value.website_only === true;\n    item.serverText = value.deleted ? '' : value.text;"],
  ['pages/daily-notes.mjs',
    // Its own phase: a saved entry's status is hidden by .note-entry-status[data-phase="saved"].
    "status.textContent = statuses[item.phase] || (item.deleted ? '已删除' : item.version ? '已保存' : '未发送');\n  status.dataset.phase = item.phase;",
    "status.textContent = item.websiteOnly ? '网站 · 只读' : statuses[item.phase] || (item.deleted ? '已删除' : item.version ? '已保存' : '未发送');\n  status.title = item.websiteOnly ? '网站上的碎碎念，桌面端只读，请在网站修改' : '';\n  status.dataset.phase = item.websiteOnly ? 'website' : item.phase;"],
  ['pages/todo-command.mjs',
    'future = (data.items || []).filter(row => !row.deleted_at && !row.deleted && !row.completed)',
    'future = (data.items || []).filter(row => !row.deleted_at && !row.deleted && !row.completed && !row.website_only)'],
];
