# Shared-store automatic synchronization prototype

`createSyncCoordinator` combines the existing workbench runtime with the
independent work-reminder and saved-AI-report adapters. All use one bound public
workspace and the existing four-store adapter. No product database, website
bundle, native bridge, installer or live network is created by this module.

Construct each adapter from the same `openPublicWorkspace` session. Give the
coordinator the workbench runtime, the session's workspace, and the reviewed
domain adapters. The coordinator checks every adapter's origin, profile and
scope before starting. Its lifecycle listens to online/focus/visibility/manual-sync
events and polls every five minutes. Call `notifyQueued()` after a successful
local enqueue. Calls during a running pass coalesce into a later pass. Domains
run sequentially; scope/binding failures or rate limiting stop later dispatch.

The original workbench lifecycle is parked with an inert hidden environment
and immediately stopped; it cannot independently schedule writes alongside the
coordinator. Its runtime, draft journal, outbox, conflict and snapshot code are
otherwise unchanged. Domain adapters retain their own validation, leases,
durable status and response/receipt checks.

The original runtime describes unfamiliar operation protocols as needing an
upgrade. The combined queue clears that display flag only when a reviewed
domain adapter's capability validator recognizes the operation. It does not
alter the persisted operation. Unknown or malformed protocols remain visible
and untouched. Each adapter still performs its full validation before sending.

`stop()` removes automatic wake sources and prevents subsequent domain passes.
It does not pretend that an already-started HTTP request was never sent.
`whenIdle()` lets the host await the current pass before closing the shared
database. Host integration must also retain the existing draft flush, close
timeout and unknown-result rules. A restart while a previous pass is finishing
retains the new lifecycle wake.

The protocol suites run against the actual pinned c30 Worker with synthetic
SQLite storage and no sockets. The composite suite checks three queued types
in one store, offline reopen, an online lifecycle wake, scope changes stopping
the entire pass, and an unrecognized future protocol remaining preserved.
On a dated todo cache miss or partial offline read, the bound prototype can
project the day from a complete v2 snapshot. It checks the persisted identity,
binding, manifest and dated records in one read transaction, then overlays
pending local edits. Todo display preferences still require separate API evidence.
The scheduler unit suite covers coalescing, stop/restart, error propagation and
rate-limit boundaries. These are not native WebView2 or installed-app tests.

This is still a partial implementation of the requested all-data sync. Saved
reports are data only; no AI provider is invoked. Articles/operational records,
all review collections, current multi-label/archive semantics and the remaining
todo operations are not supplied by this coordinator. The server's missing
atomic expected-scope contract and nonrevisioned report pagination remain
explicit protocol limits. The r3 Windows installer is a separate offline UI
candidate and does not contain or enable these synchronization modules.
