# Public workspace binding checkpoint

`public-workspace.mjs` composes the existing workbench runtime and its four
IndexedDB stores. It creates no database, transport, UI, login flow or migration.
It is not included in any delivered desktop build.

`openPublicWorkspace` exposes the same binding guard to other internal domain
adapters through `{workspace, request}`. Each adapter must enforce its reviewed
route/body policy; the host transport also has its own fixed route allowlist.
This internal composition interface must not be exposed as a webpage request
proxy. `createPublicWorkbenchPrototype` composes it with the workbench adapter.

The host supplies an independent profile UUID and a reviewed fixed-origin
transport. On the first connection, the module requires all four stores to be
empty, reads the actual public identity and v2 scope envelope, then rechecks
emptiness and saves one binding record in a transaction covering all stores.
No local record is relabeled or imported. The unchanged snapshot engine remains
responsible for complete entity/hash validation.

Subsequent opens reuse the saved origin, profile UUID and scope. Authentication
cannot adopt a different public scope after restart. Each business write checks
the current scope before sending, and a changed or corrupt persistent binding
also stops transmission. An existing bound workspace can reopen offline using
its existing identity/cache/outbox. A never-connected empty workspace requires
the first successful public probe.

Ordinary list reads do not carry their own scope field, so the guard probes the
scope before and after each such read. This adds requests and must respect
server rate limits. It prevents an observed scope change from reaching the
cache; only a server-provided atomic scope contract can remove the remaining
change-between-probes race.

The host must persist its profile UUID outside the logical database, preserve
it on ordinary reopen, and generate a new one when creating a recovery workspace.
A copied binding with a different host profile UUID is rejected before network
access, preserving restored requests without sending them. Copying both the
database and original host UUID cannot be distinguished here from an ordinary
reopen; host recovery integration is still required.

The origin field is a binding, not an HTTP implementation. The host transport
must enforce `https://haoduoyu.xyz`, reviewed API routes, normal TLS checks,
no redirects, bounded JSON and the site's public-write headers. Neither a
password nor a personal-session cookie is part of this workflow.

The server still lacks an atomic expected-scope precondition. A scope probe
and a mutation remain separate requests. This module prevents restart and
recovery rebinding; it does not resolve that server race or implement scope
transitions caused by changing the public account set.

Run the synthetic actual-Worker tests with the clean pinned c30 checkout:

```powershell
$env:HAODUOYU_SYNTHETIC_V2_SOURCE = 'C:\Users\Thinkpad\Documents\Codex\2026-11-09\haoduoyu-desktop-local\work\desktop-sync-c30-20261111'
node --test --test-concurrency=1 tests/desktop-sync-binding.test.mjs
```

The 12 cases cover ordinary/offline reopen and subsequent sync, changed scope
while closed, every nonempty logical store, recovered profile mismatch, private
identity, incomplete index, a concurrent local save during the scope probe and
corrupt binding, and scope drift during an unscoped list read. They use the actual c30 public Worker and the same four-store
transaction API through test SQLite persistence. They are not WebView2 or native
process durability tests. No production requests or writes are made.

## Commit-time guard for dated todos

The 3584b78 production snapshot supplies `scope_id`. The legacy todo write
routes check the actor and record version. The release does not expose a
commit-time expected-workspace check or advertise a guarded write capability.

`createGuardedDesktopTodoSync` is the adapter for an independent desktop
profile. It uses the existing v2 reader and durable outbox. Its write contract
is currently exercised by the synthetic fixture only.

* The v2 index advertises `write_scope_guard: "desktop-todo-expected-scope-v1"`.
* The adapter sends `POST /api/v1/desktop-sync/v1/todos` or
  `PATCH /api/v1/desktop-sync/v1/todos/{id}` with
  `X-Expected-Workspace-Scope` set to the persisted binding.
* The server must resolve the effective public workspace and assert that
  scope inside the same transaction as the mutation. A mismatch returns
  `412 WORKSPACE_SCOPE_MISMATCH` with no committed changes. Existing record
  version conflicts retain their `409 VERSION_CONFLICT` response.
* A missing capability or a missing guarded route blocks the outbox entry.
  Using a distinct route prevents a rolled-back Worker from applying a write
  through a legacy handler that ignores the expected-scope header.

The adapter covers dated todo creation and completion. The existing APP 3.0.2
bundle and native connection probe do not enable these writes.

Run the guard tests with `HAODUOYU_PRODUCTION_SYNC_SOURCE` set to the path of a
clean checkout at the pinned production SHA:

```powershell
node --test tests/desktop-guarded-todo-sync.test.mjs
```

The fixture uses that Worker's mutation code and a synthetic SQLite
transaction guard. It covers a missing capability, two-way sync, a version
conflict, a workspace change at commit, and rollback to the legacy Worker.

## Commit-time guard for notes and memos

`createGuardedNotesMemosSync` uses the same bound workspace, workbench cache,
conflict store and outbox. Its separate capability is
`desktop-notes-memos-expected-scope-v1` in the v2 index's proposed
`write_scope_guards` array. The dated-todo capability alone cannot enable it.

Guarded paths use the `/api/v1/desktop-sync/v1` prefix and the persisted
`X-Expected-Workspace-Scope` value. This adapter accepts `PUT` and `DELETE`
for note entries and `PUT` for memo groups and entries. Existing note writes
retain the workbench's `X-Note-Labels-Version: 1` header and save IDs. Edits to
the note body preserve website labels. Label management and memo deletion
remain outside this adapter's allowlist.

Unknown results reconcile through the existing scope-fenced save receipt and
version/content validation. Dependencies still drain memo groups before their
new child entries. A rejected commit leaves the original intent in the queue.

Run `node --test tests/desktop-guarded-notes-memos-sync.test.mjs` with the
same pinned fixture. The dedicated guarded routes and commit-time
precondition are synthetic. Formal sync requires the website to implement
and advertise the contract and the desktop host to expose a reviewed
transport for an independent profile.

## Lightweight scope and bounded history

The pinned `b056137` Worker exposes
`GET /api/v1/workbench-snapshot/scope`. The Windows public connection check
uses that endpoint on either side of the anonymous identity request.
It downloads no index or record content. The independent desktop sync
modules opt in with `lightweightScope: true`, preserving the same stored
scope ID and using the small response for all preflight checks. A missing,
malformed, or changed scope does not trigger an index fallback.

`progressiveSnapshot: true` enables the pinned web snapshot engine's bounded
batch behavior. It requests at most six dated details per sync pass, uses
manifest-bound compact responses, prioritizes the selected date, then
processes the newest remaining dates. Progress lives in the existing
offline meta store. The next pass resumes against a newly verified index.
The offline dated-todo view can use a verified date in a partial download.
Dates still pending do not get this completeness proof. A partial pass
does not update the full-sync success timestamp.

The new scope response proves identity only. The pinned Worker has no
commit-time expected-scope write routes. Lightweight scope alone cannot
enable a write, and the production desktop profile continues to have
formal sync disabled. There is no automatic legacy write fallback.

Set `HAODUOYU_LIGHTWEIGHT_SYNC_SOURCE` to a clean `b056137` checkout to run
`node --test tests/desktop-sync-lightweight.test.mjs`. That fixture runs
the Worker with local SQLite and synthetic records.

## Windowed reads in 8fa6cc

Use `createPublicWorkbenchPrototype` with `windowedSnapshot: true` for this
contract. Binding and request fencing use the lightweight scope endpoint.
The recent pull is a single verified 60-day window. `downloadDate(date)`
requests one explicit day. A successful window is committed with its proof
in one IndexedDB transaction. An unsuccessful window leaves other committed
windows and archived snapshot evidence available. The endpoint has no cursor
or per-record success status.

The snapshot gate persists its lease, 15-minute recent refresh throttle,
429 retry deadline and an upgrade marker after 426. The marker is specific
to the current window protocol. Future clients can change the protocol
identifier when they implement a supported replacement.

Windowed mode parks existing outbox rows, including unknown write outcomes
and their save IDs. It does not send business mutations or retry the retired
index and date-detail routes. Server-side commit-time workspace enforcement
and a reviewed product transport are required to enable writes.

The 2026-11-17 Windows candidate includes the windowed runtime in the
Settings menu's read-only website download window. The main site's assets,
local working database, backup flows and sticky note stay separate.
The new window has an independent WebView2 data directory and starts
requests only from explicit download actions. Its host transport accepts
only the public identity, workspace scope, recent window and exact-date
window GET requests. Cache inspection is local. The test harness supplies
an HTTP message handler backed by the pinned Worker and synthetic SQLite.

Set `HAODUOYU_WINDOW_SYNC_SOURCE` to a clean `8fa6cc` checkout and run
`node --test tests/desktop-sync-window.test.mjs` for the local Worker and
desktop compatibility checks.

