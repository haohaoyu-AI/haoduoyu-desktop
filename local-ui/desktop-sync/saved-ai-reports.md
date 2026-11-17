# Saved AI reports: independent desktop data adapter

This prototype synchronizes **already saved author/content**, not AI requests or
provider jobs. It is not connected to the frozen frontend or the desktop Host.
It does not create a database, open a socket/window, supply credentials, or call
generation, publishing, scraping, Notion, or another third party.

## Composition

```js
const session = await openPublicWorkspace({db, request: fixedPublicTransport, profileId});
const reports = createSavedAiReportsSync({db, ...session});
await reports.append({id: stableLowercaseUuid, author, content});
await reports.sync();
```

`openSavedAiReports(options)` is the equivalent convenience composition. The
`request` injected into `createSavedAiReportsSync` must be the guard returned by
`openPublicWorkspace`; that guard is not a network implementation. The underlying
transport remains responsible for the fixed HTTPS origin, redirect policy,
public Origin/header policy, response bounds and parsed error `retryAfterMs`.

The adapter uses existing `entities`, `outbox`, `conflicts`, `meta` stores. It
does not migrate local-only namespaces into a public workspace. Each transaction
checks the persisted scope/profile binding. Its records have adapter marker
`haoduoyu-desktop-saved-ai-reports-v1`, entity type `saved_ai_report` and protocol
`1001`. Other domains' entities, outbox and conflict rows are never modified.
The existing scope-level `outbox-rate-limit` meta key is shared for HTTP 429.

## Contract and recovery

- Only `GET /ai-reports?offset=N` and `PUT /ai-reports/:uuid` are business calls;
  `GET /workbench-snapshot/index?version=2` checks scope. The Worker prefix is
  `/api/v1`, supplied by the transport.
- PUT contains exactly `author` and `content`, normalized to c30's validation.
  UUID and normalized content remain fixed. Append commits intent and local
  content together before any network work. Existing ID with different content
  is rejected or retained as a conflict.
- GET walks every page, validates full row shape/hash/order/unique IDs and page
  boundaries, then requires two consecutive equal complete scans. A changed
  scan can restart within a maximum of three passes. No partial scan is applied.
- **There is no server read revision. Two equal scans reduce ordinary pagination
  races but do not prove a transactional snapshot.** A missing record is never
  deleted locally. History is retained within the same row budget; exceeding
  that budget stops the transaction instead of evicting old records.
- Sending is persisted first. A lost/malformed response or interrupted process
  leaves Unknown; startup converts leftover Sending to Unknown. Unknown is
  never automatically queued or resent. A later exact immutable UUID/content
  readback can confirm the desired persisted effect; it is labelled readback,
  not an operation receipt. Missing readback leaves Unknown.
- A validated PUT response records a confirmation with the server timestamp
  and computed hash. A failed acknowledgement transaction retains Sending for
  recovery. Conflict/blocked requests remain retained and are not retried.
- No deletion or conflict-resolution UI/API is supplied by this prototype.

Default budgets: 4,000 retained rows/operations, 40 pages per scan, three scans,
2 MiB per page, 32 MiB across the scan attempts, 128 underlying request units and
20 writes per sync. These limits may be reduced, not increased, by options.
Request accounting includes the guard's two extra probes per unscoped GET and
one per PUT. Valid HTTP 429 delays persist across reopen; no timer retries.

Scope probes cannot close a server-side race between a probe and business
mutation. Atomic `expected_scope` remains a server contract improvement.

## Scheduler interface

- `append({id, author, content})`: persist fixed intent; no network.
- `read()`: own reports, all own operation history, own conflicts, last scan.
- `canDispatch(op)`: synchronous ownership/routing capability predicate;
  execution separately verifies the stored request hash before sending.
- `queue()`: own unconfirmed operations and unresolved conflicts only.
- `refresh()` / `state`: scope, phase, pending, queued, unknown, blocked,
  conflicts, unsupported, error and rateLimitedUntil.
- `pull()`: bounded verified merge and exact immutable readback reconciliation.
- `sync()`: pull first, send only queued records, stop after uncertain/rejected
  writes; returns `read()` shape. Same-instance calls serialize.

The frozen workbench runtime preserves these rows and cannot dispatch them,
but counts them as unsupported/upgrade-required. The desktop composition must
aggregate known adapter capabilities instead of displaying that legacy count
unchanged. No frozen runtime file was patched.

## Synthetic validation

`tests/desktop-saved-ai-reports.test.mjs` uses the explicit clean pinned c30
Worker, its migrations/auth/SQL, and the existing SQLite test adapter for the
same four transaction stores. It opens no listening server and uses no real
website, user database or provider. The restart tests close/reopen actual client
SQLite connections. One hidden child process is deliberately terminated after
durable Sending; it reopens as Unknown and is not resent. This is evidence for
the adapter protocol and durable test storage, not WebView2/IndexedDB GUI QA.

Run from the repository root with `HAODUOYU_SYNTHETIC_V2_SOURCE` explicitly set
to the clean c30 checkout:

```text
node --test tests/desktop-saved-ai-reports.test.mjs
```
