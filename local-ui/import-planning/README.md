# Business-only todo comparison (not an importer)

`planTodoImport(source, target, binding)` is a pure, in-memory comparison module. It is not included in the frozen 13-file shared UI, has no filesystem/database/browser/network calls, and never applies a plan. Every result has `canApply: false` and `sourceProvenanceVerified: false`. Neither a checksum nor a caller-supplied owner ID authenticates an export.

This is a **new narrow input contract**, not an existing production export format or a complete mapping of `haoduoyu-matrix-d1-v9`. No real backup or user data has been opened. A future authorized business-only exporter must produce and validate this projection separately.

Source fields are exactly:

```js
{
  format: 'haoduoyu-business-todos-v1',
  namespace: 'an-explicit-stable-source-namespace',
  owner_id: 'canonical-lowercase-owner-uuid',
  exported_at: '2026-11-09T00:00:00.000Z',
  coverage: 'todos-only-v1',
  todos: [{id, date, text, completed, version, created_at, updated_at, deleted_at}]
}
```

`completed` is the pinned server representation `0` or `1`. Proposals convert it to the local boolean representation. Dates, canonical UTC timestamps, timestamp ordering, UUIDs, versions, exact fields, well-formed text and bounds are checked. Text is preserved byte-for-byte; values requiring trimming or unsupported encodings are rejected. Tombstones remain tombstones. Limits are 10,000 rows per input collection and 8 MiB of combined source/target text. Unknown fields or tables fail closed. Raw `users`, `api_keys`, `audit`, `idempotency`, credentials and a raw v9 backup are never accepted.

Binding is exactly `{sourceNamespace, sourceOwnerId, targetOwnerId}` and must match both envelopes. Owner remapping is explicit input, not an authorization grant. Source identities use the complete `[namespace, sourceOwnerId, 'todo', sourceId]` tuple. Different sources with the same UUID are not implicitly merged.

Target fields are exactly `{format: 'haoduoyu-local-todo-snapshot-v1', owner_id, entities, origins}`. `entities` contains caller-supplied local todo wrapper rows `{key, scope, kind, id, value}`. Keys and scopes must match `local:v1:<targetOwnerId>`. Values have the source fields with boolean completion, plus optional existing local `template_id`, `created_template_id` and `note`. Optional fields participate in comparison, so a source row cannot silently erase a local note or template link.

`origins` contains prior verified import bindings supplied by the future snapshot adapter: `{sourceNamespace, sourceOwnerId, sourceId, targetId}`. The module checks uniqueness, but cannot verify those bindings' provenance. A matching origin and identical **complete** local value is an exact duplicate. Changed content/version or a missing previously mapped target is a conflict. An occupied UUID without that source's origin is a conflict even when the visible content matches. No IDs are automatically regenerated, no conflicts are resolved and no existing data is overwritten.

Supported coverage is only dated todo primitives. Templates, template links, archived/future items, labels, todo notes, accounts/articles/metrics, legacy notes, note entries, memos, reminders, review collections, AI reports, authentication and request capabilities are outside the source contract. Their absence is not evidence that the source contains none. This module cannot claim full export coverage, lossless migration, backup compatibility or synchronization.

Before a real import, implementation still needs an authorized source/export and verified coverage; a durable target snapshot with verified origin records; full supported-schema mapping; conflict review; a recoverable target backup; atomic application and import receipts; interruption/rollback/idempotency tests; and independent reopen/count/content verification. The existing native backup preview and close-handshake boundaries remain unchanged.

`recheckTodoTarget(source, reviewedTarget, currentTarget, binding)` independently validates both caller-supplied snapshots and compares all supported todo entities and origin mappings, ignoring collection and property order. It returns only counts and whether those supplied snapshots have equal content; `canApply` remains false. It detects changes even when they do not affect the current plan's counts. It does not obtain either snapshot, verify provenance or source stability, detect changes that were subsequently reversed, lock a database, or guarantee that a target remains unchanged after the comparison. A future importer must check and apply inside the same suitable transaction and separately establish durable backup and authorization.

Run the synthetic tests with `node --test local-ui/tests/import-planning.test.mjs` from the repository root.
