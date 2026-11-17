export const recoveryDiscardTransforms = [
  // The rendered confirmation owns exactly the snapshots it displays.
  ['daily-notes-controller.mjs',
    'function archiveConfirmRow(key, question, expected) {',
    'function archiveConfirmRow(key, question, expected, records) {'],
  ['daily-notes-controller.mjs',
    "  const accept = archiveButton('确认删除', () => void deleteArchiveRecords(key, expected), 'btn text notes-retained-danger');",
    "  const selection = [...records];\n  const accept = archiveButton('确认删除', () => {\n    if (accept.isConnected && archiveConfirm === key) void deleteArchiveRecords(selection, expected);\n  }, 'btn text notes-retained-danger');"],
  ['daily-notes-controller.mjs',
    'section.append(archiveConfirmRow(group.key, question, expected));',
    'section.append(archiveConfirmRow(group.key, question, expected, records));'],
  ['daily-notes-controller.mjs',
    '份本机保留草稿？删除后无法恢复。`, expected)]',
    '份本机保留草稿？删除后无法恢复。`, expected, records)]'],
  // Capture each editor's identity and revision before any asynchronous work.
  // Only the exact journal row that restored an unchanged item may reset it.
  ['daily-notes-controller.mjs',
    'async function deleteArchiveRecords(key, expected) {',
    [
      'function archiveDiscardTarget(record, expected) {',
      '  const row = record.data;',
      "  const isEntry = row?.kind === 'note_entry';",
      '  const store = isEntry ? entryStores.get(row.category) : null;',
      '  const item = isEntry ? store?.entry(row.id) : null;',
      '  const epoch = item?.writeEpoch, revision = item && entryDraftRevision(item);',
      '  const proof = item && entryRecoveryGuard.proof(item), busy = archiveRecordBusy(record);',
      '  const active = () => expected === notesIdentityNow() && !busy && !archiveRecordBusy(record) &&',
      '    (!isEntry || entryStores.get(row.category) === store && store?.entry(row.id) === item &&',
      '      (!item || item.writeEpoch === epoch && entryDraftRevision(item) === revision));',
      '  return {record, active, drop() {',
      '    if (!proof || proof.key !== record.key || proof.write_id !== record.write_id || !active()) return;',
      '    const currentProof = entryRecoveryGuard.proof(item);',
      '    if (currentProof?.key === proof.key && currentProof.write_id === proof.write_id)',
      '      store.dropRestoredDraft(row.id, row.draft);',
      '  }};',
      '}',
      'async function deleteArchiveRecords(selection, expected) {',
    ].join('\n')],
  ['daily-notes-controller.mjs',
    "  archiveBusy = true; archiveConfirm = ''; archiveMessage = '正在删除…'; await showRetainedArchive();\n" +
      "  let removed = 0, editing = 0, failed = 0;\n  try {\n    const records = [...await offline.retainedDraftRecords('legacy'), ...await offline.retainedDraftRecords('note_entry')];\n" +
      "    for (const record of records.filter(record => key === 'all' || archiveGroupKey(record) === key)) {",
    "  const targets = selection.map(record => archiveDiscardTarget(record, expected));\n" +
      "  archiveBusy = true; archiveConfirm = ''; archiveMessage = '正在删除…';\n" +
      "  let removed = 0, editing = 0, failed = 0;\n  try {\n    await showRetainedArchive();\n    for (const {record, active, drop} of targets) {"],
  ['daily-notes-controller.mjs',
    "      if (archiveRecordBusy(record)) { editing++; continue; }\n      try {\n        await offline.discardSelectedDraft(record); removed++;\n" +
      "        const row = record.data;\n        if (row?.kind === 'note_entry') entryStores.get(row.category)?.dropRestoredDraft(row.id, row.draft);\n" +
      "        await restoreLegacyAfterDiscard(row, expected);",
    "      if (!active()) { editing++; continue; }\n      try {\n        await offline.discardSelectedDraft(record, active); removed++;\n" +
      "        drop();\n        await restoreLegacyAfterDiscard(record.data, expected);"],
  // Keep the existing full-row compare and also guard the transaction through
  // completion of its final delete request.
  ['offline/drafts.mjs',
    'async function discardSelectedDraft({db, getScope, getGeneration, pending}, snapshot) {',
    'async function discardSelectedDraft({db, getScope, getGeneration, pending}, snapshot, stillActive = () => true) {'],
  ['offline/drafts.mjs',
    "    const current = await tx.get('meta', snapshot.key);\n    if (!current || current.scope !== owner || current.draft_kind !== snapshot.draft_kind ||",
    "    const current = await tx.get('meta', snapshot.key);\n    if (!stillActive() || !current || current.scope !== owner || current.draft_kind !== snapshot.draft_kind ||"],
  ['offline/drafts.mjs',
    "    await tx.delete('meta', snapshot.key);\n    if (owner !== getScope() || generation !== getGeneration())",
    "    await tx.delete('meta', snapshot.key);\n    if (!stillActive()) throw new Error('草稿已变化，请重新查看后再删除。');\n" +
      '    if (owner !== getScope() || generation !== getGeneration())'],
  ['offline/drafts.mjs',
    '  const discardSelected = snapshot => discardSelectedDraft(tools, snapshot);',
    '  const discardSelected = (snapshot, stillActive) => discardSelectedDraft(tools, snapshot, stillActive);'],
];
