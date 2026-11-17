# Desktop connected-sync development checkpoint

This separate prototype is the first step toward the requested **all-data,
bidirectional automatic sync** with `https://haoduoyu.xyz/`. It does not satisfy
that full requirement yet. It is not included in any desktop/web bundle,
installer, launcher or existing profile. There is no production transport,
credential, URL setting, production workspace selection or migration in this directory.

`todo-prototype.mjs` composes the desktop runtime and snapshot validator in
`engine/`, and the shared durable outbox. The desktop runtime retains the
workspace binding, read-only window mode and upgrade handling when the
website frontend in `frontend/` is refreshed.
The public call surface enforces dated-todo operations, and the injected
transport allows only those routes plus identity and the selected snapshot
version. The default selects v1; `snapshotVersion: 2` explicitly selects the
v2 pull protocol. Notes/memos/labels mutation features remain disabled. This
working tree's old Worker rejects the v2 query
accepted by newer vendored clients. That finding is limited to this local source:
the parent task's 2026-11-11 read-only production probes returned complete v1
and v2 indexes. It must not be described as a limitation of the live website.
`workbench-prototype.mjs` separately enables the existing v2, todo, note, memo
and scalar-label features. Its caller/transport allowlists accept only supported
read paths and queued mutations. Caller-supplied headers and unrelated options
are rejected; the unchanged runtime validates content fields before queueing.
It cannot fall through to unmanaged writes for labels, reminders, articles or
unsupported restore/move routes. `lifecycle.mjs` supplies both compositions with
an additional wake listener that requests the engine's coalesced rerun when an
online event arrives during its initial offline check.

Run from the repository root with Node 24:

```powershell
node --test --test-concurrency=1 tests/desktop-sync-prototype.test.mjs
```

2026-11-11 home-machine result for these three protocol test files: **37 tests
passed, 0 failed, 0 skipped**,
Node 24.19.0. This comprises 13 original/private/public protocol tests, 3 public
v2 snapshot/todo tests and 21 additional public-workbench tests. The latter 24
run against the exact clean source commit
`c30a8a956715b6ea809db4b87c0f4fcddf8f61de`. A dedicated detached checkout was fetched into
`haoduoyu-desktop-local/work/desktop-sync-c30-20261111`; no existing worktree,
branch, website files or Grok changes were replaced. The loader checks the
exact HEAD and clean status before importing this source's actual Worker and
migrations. No build or dependency install is needed for these source tests.
The recorded TAP run completed in 17.641 seconds with exit code 0 at
`haoduoyu-desktop-local/work/desktop-sync-37-tests-20261111.tap` (SHA-256
`29fa937fa34f99f83b3c866e9312820aabf83f8ca056cefa8a767eb5f1c2c0f3`).

To reproduce the combined run, point to that clean pinned source:

```powershell
$env:HAODUOYU_SYNTHETIC_V2_SOURCE = 'C:\Users\Thinkpad\Documents\Codex\2026-11-09\haoduoyu-desktop-local\work\desktop-sync-c30-20261111'
node --test --test-concurrency=1 tests/desktop-sync-prototype.test.mjs tests/desktop-sync-v2-public.test.mjs tests/desktop-sync-workbench-public.test.mjs
```

Without the explicit source variable, the 24 pinned-source tests report skipped;
they must not be counted as passing or as exercising the newer backend.

The fixture runs the **actual Worker source**, migrations, public-workspace
Origin/header checks, optional session/CSRF checks, snapshot hashes, optimistic
version checks and SQL mutations. Only
the irrelevant static-assets import and D1 adapter are substituted. D1 batches
execute as real SQLite transactions. Both web and desktop callers reach the same
Worker. No HTTP listener, socket, production request, password login or real
data is involved. Synthetic client stores are new `HaoduoyuSyntheticSync-*`,
`HaoduoyuSyntheticSyncV2-*` and `HaoduoyuSyntheticWorkbench-*` temporary folders
and are retained for inspection. This is non-GUI protocol verification; no
screenshots were taken or fabricated.

The tests cover web create/update pulled into desktop; desktop queued create
visible on web; offline queue retained after closing/reopening the client
database and runtime; concurrent-row conflict preserving original local intent
and remote state; a response lost after actual SQL commit, reconciled after
reopen without another POST; scope change stopping business writes; automatic
sync from the online lifecycle event; unsupported routes and actual CSRF/v1
checks. Client durability here uses a **test-only SQLite adapter**, not WebView2
IndexedDB or an independent native application process. This does not replace
Windows, real-network/TLS, installer or public-workspace acceptance.

The expanded suite individually verifies future todos, templates, life/work
note entries, memo groups and memo notes: offline create, close/reopen, upload,
web update read back through the runtime, concurrent edits retaining both sides,
conflict reopen, and a committed reply lost then reconciled without a second
write. It also verifies parent-before-child memo dependency draining; supported
future/template/note deletion; future restore; and scope changes stopping all
six queued categories. A v1 note text edit preserves the server's existing v3
multi-label set, but the client stores only scalar label evidence and rejects a
v3 `labels` mutation. This is compatibility protection, not full label sync.

## Remaining full-sync work

| Data | Verified in this independent prototype | Unresolved integration |
| --- | --- | --- |
| Dated todos | Actual public v1/v2 pull, queued create/complete, UUID replay, version conflict and reopen; original engine also exposes delete/restore | Host transport, public scope binding and same production IDB integration; text/date editing is not the queued PATCH contract |
| Future todos | Actual public v2 pull, create/complete/delete/restore, unknown result, conflict/reopen | Move/complete-today routes are not queued; production Host/IDB integration remains |
| Templates | Actual public create/update/delete, unknown result, conflict/reopen and explicit list read | Templates are absent from workbench v2 snapshots. Lifecycle sync does not refresh their list; a reviewed automatic read policy is still needed |
| Todo preferences | Backend routes exist | No preferences outbox, complete mapping or automatic pull in this prototype |
| Life/work note entries | Actual public create/update/delete, save receipts, conflict/reopen; scalar label association and newer server labels preserved during text edits | Restore, v3 full label sets, local drafts and legacy daily-note writes are not integrated. New entries require Beijing's current day |
| Label definitions and association sets | Actual public label POST succeeds; v2 definition pull and scalar association evidence persist | Definition CRUD/archive/delete and full v3 sets lack this client's outbox and complete local representation; not a permission/login blocker |
| Work reminders | Actual public PUT succeeds; unchanged runtime v2 pull and offline read survive reopen | PUT/delete/restore have no existing JS outbox route; no reminder mutation receipt lookup route in this pinned Worker. Unknown-result reconciliation needs explicit design/tests |
| Memo groups/notes | Actual public PUT creates/updates, receipts, parent-child queue ordering, conflict/reopen | Delete/restore/empty-trash and full local-draft mapping are not integrated; unsupported writes are rejected |
| Accounts, articles, metrics, review collections | Native API route/schema/verifier coverage; local-only review collections | No shared JS outbox coverage or complete delta/tombstone mapping; preserve pagination/revisions and draft baselines |
| AI reports and AI-dependent actions | Native API includes append-only AI reports | Separate saved report replication from actions that invoke providers; no automatic paid/action replay |
| Imported local records, backups and recovery | Existing local-only import receipts and four-store backup | Connected row/scope/outbox schema differs. Do not relabel old local data or replay restored queued requests. Need explicit migration, new backup schema and paused recovery |

All rows above still need the real Host's existing four-store IndexedDB,
network bridge, lifecycle and backup integration. The test-only SQLite adapter
must not become a second application data store. The independent prototype is
not a declaration that the packaged app now supports these writes.

The user confirms the website has no account/password workflow. The parent task
also read `GET /api/v1/auth/me` without cookies and received `publicBusiness:true`,
`id:"public-business"`, and `username:"公开编辑"`. No login/account-name question is
required to proceed. The five public-mode tests create **zero sessions**, send no
Cookie/Authorization/CSRF token, and prove bidirectional writes, offline/reopen,
unknown-result reconciliation, conflicts and changed-scope protection. The v2
suite additionally seeds eight record types in the synthetic SQLite database,
then validates the actual Worker's complete projection and entity hashes through
the unchanged JS snapshot engine and a reopened client store. These are todo,
unscheduled_todo, life_note, work_note, note_label, work_reminder, memo_group and
memo_note. The additional workbench suite proves the mutation subset in the
matrix; the eight-type pull alone does not establish full bidirectional support.

Anonymous writes in `src/public-business.mjs` require the exact configured
Origin and `X-Public-Business: 1`; the allowed business routes are explicit.
Notes and memos have a separate public policy in `src/public-note-access.mjs`.
The actual pinned-source fixture additionally proves public label creation and
reminder saving return HTTP 200 without sessions, and rejects missing public
headers or wrong origins with HTTP 403 for notes, memos, labels and reminders.
Public access does not make admin/backup/export APIs public: the private todo
JSON exporter is explicitly rejected in the public-mode tests. Server ownership
comes from `PUBLIC_BUSINESS_USER_ID`, `DAILY_NOTES_OWNER_ID`, `MEMOS_OWNER_ID` and
the configured public account set. Snapshot scope includes these resolved
owners/accounts and the public mode; `public-business` is a display identity,
not a database owner UUID or a sufficient workspace binding.

Before a real connected build, establish source capabilities and bind an
independent connected profile to the fixed HTTPS origin and server-derived
public scope. Reuse the native API adapter's public-request headers and its
fixed-route/no-redirect/size-limit policy where useful;
do not import the rejected native UI or its SQLite workspace into the WebView
product. A native HTTP transport can proxy only the reviewed API routes while
the page remains a bundled UI. The existing offline build's no-network policy
and frozen asset manifest must remain unchanged.

`desktop/windows/Haoduoyu.Api/README.md` documents an unresolved server race:
scope is checked in one request, then a separate write is sent. The backend
does not atomically compare an expected scope with the business commit. A new
explicit expected-scope precondition (enforced within the guarded mutation)
and source capability negotiation are needed for robust automatic full-sync;
a client-only preflight cannot claim to solve it. The legacy native adapter
also hardcodes snapshot v2, so tests against this old working tree need version
alignment; the parent task has independently confirmed v2 on the live service.

The public-workspace transport needs no credentials. Optional private-session
support, if separately required later, must keep credentials outside business
rows/outbox/backups; only the private-mode fixture uses synthetic cookies here.
The user has selected a distributable Windows installer, but this checkpoint
does not build, sign, install, publish or enable one. Full-data mapping and
verified public scope remain engineering requirements, not a missing-password
blocker. Production writes and migration are not performed by this checkpoint.

The next smallest data extension is work-reminder mutations: reuse version,
save_id and public-scope checks; retain tombstones and implement explicit
unknown-result reconciliation before enabling PUT/delete/restore in the same
four-store IDB/outbox. Full v3 labels require a larger representation upgrade
(sets, archive/delete state and hashes), so they cannot be made lossless by
simply enabling the scalar-label flag. Neither extension requires a password.
