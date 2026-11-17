# Public work-reminder adapter checkpoint

`work-reminders.mjs` is an independent development extension. It receives the
**same** four-store DB as the workbench runtime and the internal
`openPublicWorkspace({db, request, profileId})` session. It creates no DB, HTTP
transport, GUI, credentials or production profile. It is not installed in the
frozen bundle or any released application.

```js
const session = await openPublicWorkspace({db, request: fixedPublicTransport, profileId});
const reminders = createWorkReminderAdapter({db, ...session, online});
await reminders.read('2026-11-11'); // actual public can_edit + verified v2 snapshot
await reminders.enqueue('/work-reminders/' + recordId, {
  method: 'PUT',
  body: {date: '2026-11-11', source_key: 'example', summary: 'Text', version: 0, save_id: saveId},
});
await reminders.sync();
```

The caller owns lifecycle scheduling. `enqueue/read/sync/queue/state/refresh/
canDispatch` are the current adapter surface; `scope` is the immutable session
scope. It accepts only reminder PUT, DELETE and POST `/:uuid/restore`, with the
exact audited body fields. `read(date, {includeDeleted:true})` includes validated
tombstones. Unsupported request fields, arbitrary headers/URLs and oversized or
malformed text are rejected before queueing. One unresolved operation per
reminder is allowed; further edits require the UI to retain its draft until the
pending save/conflict is handled. This adapter does not provide conflict
resolution UI or a manual unknown-result override.

## Shared storage and old-engine compatibility

Reminder rows use `work-reminder:<uuid>` in the existing `entities` store.
Operations use `entity_type:work_reminder`, numeric `protocol:101`, the existing
`outbox-sequence` and `outbox-lease` keys. Scope and save IDs remain explicit.
Acknowledgment evidence and public edit capability are metadata in the existing
`meta` store; conflicts use the unchanged `createConflictStore`. The unchanged
v2 `createSnapshotSync` validates complete envelopes, manifests, entity hashes,
repeated indexes and tombstones. Its source and the original runtime/outbox
were not edited or copied.

The original runtime deliberately cannot dispatch protocol 101. Tests prove it
retains reminder queued/unknown/conflict rows, while this adapter leaves normal
todo rows and conflicts intact. A combined scheduler must interpret each
adapter's owned rows; an original-runtime `upgrade-required` state for protocol
101 alone is not a reason to delete or remap those rows. Two reminder adapters
sharing a DB acquire the existing lease and issue one business request.

Snapshot tombstones omit reminder summary/source_key. Only a same-version API
acknowledgment can supply omitted content locally. A tombstone with no such
evidence remains a tombstone, without invented text. Restore sends only the
expected version and save_id; the full actual API reply and its hash are then
verified. A later snapshot retains that acknowledgment as separate evidence.

## Why limited unknown-result replay is permitted here

The tested source is the exact clean detached commit
`c30a8a956715b6ea809db4b87c0f4fcddf8f61de`, not a claim about arbitrary future
production implementations.

* `src/work-reminders.mjs:59-63` checks the original request hash and requires
  the current entity's version/content hash to match the saved receipt.
* `src/work-reminders.mjs:105-115` keys receipts by `work-reminder:<save_id>`
  under the public owner actor. Method, ID and exact body contribute to the
  request hash. Missing receipts still pass the expected-version check before
  any business mutation.
* `src/work-reminders.mjs:138-145` queues the entity write and receipt together.
  `src/storage.mjs:33-49` commits the guarded revision and pending statements in
  one D1 batch. An injected receipt-insert failure in the actual Worker fixture
  rolls back both entity and revision.
* `src/work-reminders.mjs:69-80` reserves no-op receipts without changing the
  entity/global content revision. The repeated revision guard still applies.
* This audited source has no reminder receipt TTL/deletion path. Backup restore
  is fenced and restricted to an empty target, and includes idempotency rows
  (`src/backup.mjs:27,253-279`). This does **not** prove an operator cannot replace
  the database with an older backup while retaining the same public owner IDs.

There is no reminder receipt GET endpoint. Unknown/sending rows therefore may
repeat the **exact persisted scope, path, method, body, save_id and version** only
when the complete snapshot proves that the current entity version exceeds the
original expected version, or that the original request is an unchanged no-op.
If the receipt disappeared in the former case, the actual version guard returns
409 rather than applying the request again. A missing/old remote entity does
not prove safe replay: the operation stays unknown and is not automatically
sent. Matching text or a missing live-list row is never treated as an ack.

Replays are limited to three total business attempts and persistent backoff
(5 s, then 15 s, then the retained next deadline); retries respect a supplied
Retry-After delay. Every request has a 20-second default timeout. Exhaustion
keeps the operation and local intent in `needs-review`, with no further send.
Malformed stored protocol rows remain untouched and report `upgrade-required`.

The tests establish 409 for a reused save_id with different text; conflict after
a successful original save followed by a web update; and no entity/revision
change when the receipt is missing, has the wrong request hash, or contains
malformed JSON. The malformed-JSON case deliberately produces real Worker 500
logs, then stops at the retry cap. These conditions are not generalized to
articles, AI reports, external actions or unrelated APIs.

The public binding and preflight checks are still separate server requests.
The backend has no atomic expected-scope/database-generation guard, so a
configuration switch or whole-database replacement between check and commit
remains a deployment limitation. Production integration needs negotiated
capabilities and that server guard; this local proof is not permission to
enable automatic writes against the live site.

## Recorded verification

```powershell
$env:HAODUOYU_SYNTHETIC_V2_SOURCE = 'C:\Users\Thinkpad\Documents\Codex\2026-11-09\haoduoyu-desktop-local\work\desktop-sync-c30-20261111'
node --test --test-concurrency=1 tests/desktop-sync-reminders-public.test.mjs
```

Home-machine result on 2026-11-11: **17 passed, 0 failed, 0 skipped**, exit 0,
52.388 seconds. TAP:
`haoduoyu-desktop-local/work/desktop-sync-reminders-17-tests-20261111.tap`.
SHA-256:
`41f0c80ca0a788a8e576d99121a745b06a2ccc023214e3f5936400a509cfb558`.
Without the explicit clean pinned source, the tests report skipped rather than
pretending to exercise current public Worker behavior.

Coverage includes web/desktop writes, offline close/reopen, delete/restore,
three mutation kinds losing committed responses, no-op replay, concurrent
conflicts, fixed-scope rejection of the whole reminder queue, exact replay
identity, damaged receipts, bounded retries, shared-store coexistence and shared
lease concurrency. SQLite is only the synthetic fixture adapter for the
existing transaction interface. Actual Host IndexedDB/process durability and
installer acceptance remain separate work. No GUI, screenshots, live writes
or real user records were involved.
