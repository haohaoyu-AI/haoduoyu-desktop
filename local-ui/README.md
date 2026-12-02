# Original website interface, independent local client

This is a separate, unshipped development branch. It preserves the website interface rather than the rejected Android native redesign. The old native preview and its data are untouched.

## Provenance

Windows 3.2.0-preview is checked against website main `c5e87bb8c018aa430792a03249cc6e4440e7b42e`. The website UI source and resources are unchanged from the asset release below.

The Windows 3.0.6 frontend comes from website production release #141 on
2026-11-30, source `287b0b9b2d9accef774595f27af0d1b8fb08c613`. The readable
modules reproduce the deployed JavaScript bundle. The commit, tree, shell
version and individual resource digests are recorded in
`frontend/source-provenance.json`.
[Production release](https://github.com/haohaoyu-AI/haoduoyu-web/actions/runs/46371389875)

Run `node local-ui/scripts/verify-provenance.mjs` to check the 14 recorded
public files and reproduce the website's JavaScript bundle with the pinned
esbuild dependency. Append `--source <website-checkout>` to also verify a
clean checkout against the recorded source commit, tree and assets.
Both forms use local files.

## Architecture

- Original HTML, CSS, icon, page markup and navigation stay unchanged. Both Android and Windows can consume the same `build/site` package.
- The standalone entry point omits service-worker installation and remote updates. A build-time alias replaces network API and online-bound offline initialization with a local transaction service.
- IndexedDB is private to the new application and uses `haoduoyu-standalone-local-v1`. It does not open/import the old website database or the native preview's SQLite file. Draft protection reuses the original durable journal.
- Local data has an explicit local owner/scope. It is not an invented public server identity or upload consent. No production transport or fallback is bundled. Unsupported server-dependent routes fail with an honest error rather than fabricated empty results.
- Android uses an isolated package and fixed secure local asset origin. It has no INTERNET permission, arbitrary native bridge, broad file access or remote navigation.
- Semantic text corrections (for example removing “requires network” for a local future-item move) and nonvisual readiness adapters are listed in `build/manifest.json`; no alternate visual design is introduced.

## Current boundaries

Implementation and tests are still in progress. Do not describe this as a delivered, fully validated APK. Real-phone verification, existing-data import, independent full-backup/export compatibility, remote-only analytics/AI and file-download support are not implied by preserving their original UI buttons. No user data, formal signing key, website deployment or device has been touched.

The phase 2b candidate adds a durable todo/future composer journal, exact-request retry protection,
and the shared close/flush/resume handshake. Original note controllers collect current editor
values before closing. The original content-review loader now reads eight genuine local
collections, empty on a clean installation. It does not invent user records or run AI analysis.
See `draft-lifecycle.md` for protected/unsupported input scope and `phase2-acceptance.md` for
actual page selectors and the still-required real-host checks. The new archive-export guard
explains that saving files is not supported and leaves all retained drafts unchanged.

The previous phase 2 snapshot was withdrawn as a close-safe candidate after an independent
synthetic test reproduced a repaint overwriting raw tail characters before capture. Phase 2b
captures supported editors and identities synchronously before any await or repainting edit,
then rejects conflicting or changed identities without writing into the wrong record. If the
original editor DOM is destroyed, its in-memory request snapshot is not a visible or durable
recovery system. This path refuses close; it is not a promise of lossless arbitrary navigation.

The source/API/contract suite passes 99 tests after rebuilding the phase 2b site, including
the actual Java URL policy and synthetic transaction/controller lifecycle checks. These are
not real-browser IndexedDB or Android/Windows runtime acceptance. Current original navigation
does not expose the old memo page despite its retained service-level compatibility. The shared
JavaScript subset is 92 tests; the other seven require the separate Android host source and JDK.

## Reproducible shared build

Use Node 24 (the package supports Node 22+) and the locked official esbuild 0.28.2 dependency.
On a newly approved checkout, run these commands from the `local-ui` directory in this order:

```
npm ci
npm run verify:provenance
npm run build
npm run test:shared
```

The preservation tests require the freshly generated `build/site`, manifest and input metadata,
so running tests before the build is not a complete fresh-checkout check. `test:shared` excludes
the Android host checks. In the full engineering checkout, `npm test` additionally runs those
seven checks and needs the Android standalone source and a JDK on PATH. A shared-only source
export omits the Android host test and must not report those seven checks as having run there.
Neither command installs Android tooling or runs a real WebView.

Both build scripts check the exact esbuild version. An existing approved installation can be
used read-only through an explicit absolute `ESBUILD_MODULE` path instead of installing again.
The scripts themselves never install dependencies, connect to production, or publish files.
Build working-directory normalization and local `.gitattributes` preserve output asset bytes
across repository-root and package-directory invocation. Browser/device/transaction acceptance
must pass for an exact final build before delivery.
