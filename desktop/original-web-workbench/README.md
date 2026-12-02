# Haoduoyu Windows desktop host

The Windows app displays the shared interface bundled with the installer. Its WPF host provides local workspaces, native file dialogs, and the desktop sticky note.

The standard desktop build uses the bundled website layout throughout Settings. The independent synthetic candidate adds a Windows menu for exercising desktop import, backup and recovery.

The desktop uses the verified website styles for navigation, surfaces and lists. `src/Host/DesktopWorkbench.css` sets the Windows scrollbar appearance. Keep the upstream frontend snapshot and its source hashes intact.

## Windows 3.0.6 desktop installer

Distribute `Haoduoyu-win32-x64-user-3.0.6-setup.exe` for Windows 10/11 x64. It installs for the current Windows user and embeds the desktop MSI, the private .NET Desktop runtime and Microsoft's standalone x64 WebView2 installer. Start **好多鱼工作台** from the desktop or Start menu. The installer uses the workspace shared by earlier production 3.0.x installers.

The app automatically verifies and synchronizes dated todos while the workbench is running. Changes to a todo's completion state, notes, deletion and restoration use its server version and public workspace binding. New todos retain the same UUID across retries. An unavailable connection or unsupported website revision leaves updates on this computer. An unresolved concurrent change remains as a conflict. The desktop uses a recent 60-day snapshot and fetches individual dates when viewed or when there are pending operations for those dates.

A new workspace also initializes the previously supported workbench records, AI reports and V字 review cache from the public website. Ongoing two-way sync covers dated todos. Existing windows and local records survive a disconnected restart.

The 3.0.6 installer uses the November 30 website release ([production #141](https://github.com/haohaoyu-AI/haoduoyu-web/actions/runs/46371389875), source `287b0b9`). Daily todos include previous day, date picker, next day and today controls. AI reports open on the latest 一页纸. The review page includes the updated prompts, sample grouping and article metrics. Ideas use the current three status tabs and retain their links to local todos. A diary subtitle and its draft are stored for each date on this computer. The label backfill searches recent local notes for the selected label and applies the user's confirmed matches.

Dated and future todos support local text edits. Dated edits wait for the website's workspace-bound text capability. AI reports, V字 review data and decision reminders refresh in the background. The Windows voice button on notes and daily todos uses WebView2 microphone permission and sends the recording for transcription when the user confirms. The result is inserted into the current editor. Settings also includes an opt-in for website AI suggestions on notes and idea-to-todo conversions. With it enabled, the desktop sends the selected idea or saved note text and applicable label names to the website model. Suggested changes are applied through the usual local save actions.

Build the production MSI with `packaging/Build-ReadOnlyInstaller.ps1 -Production -OutputRoot <fresh-directory>`. Run `packaging/Build-WindowsSetup.ps1` with its `msi` directory, Microsoft's signed `MicrosoftEdgeWebView2RuntimeInstallerX64.exe`, WiX 4.0.6 with its Bal and Util extensions, and a separate output directory. Test the resulting EXE itself for installation and restart before distribution.

## Windows 3.0.2 independent MSI

The Windows candidate embeds the standalone interface from `local-ui/frontend/source-provenance.json`. The 2026-11-18 candidate uses website commit `6e13a0a1587f87bd32c3cd0f791ee203f7c105f9` and has its own user profile and installation directory. A new website release is adopted on explicit request.

R3.1 keeps the window controls in the top-right corner. The icons sit directly on the glass background, with a rounded highlight on hover and a visible keyboard focus ring. When an article drawer or another page control occupies that corner, the host reserves room and continues the page background behind the buttons. The Start menu entry and local workspace are separate from R2.

In the independent R3.1 candidate, open **设置 → 导入、备份与恢复 → 网站资料（只读下载） → 下载「V字」复盘**. This command reads nine review collections for the selected account and its shared rules. The app checks the public workspace before and after download and pins all pages to one revision. On success, open **内容复盘** to see the downloaded articles and review data offline, including after restarting the app. Repeat the same command to refresh. The local logical backup covers the workbench data. The website review cache has its own database and can be downloaded again. Website review downloads and dated todo downloads are both manual.

On Windows x64, use PowerShell 7, Node 22 or newer, Python 3, WiX 4.0.6, and .NET SDK 10.0.403 with its x64 .NET and Windows Desktop 10.0.14 runtimes. From the checked-out repository root, run:

```powershell
npm ci --prefix local-ui
node local-ui/scripts/verify-provenance.mjs
./desktop/original-web-workbench/packaging/Build-ReadOnlyInstaller.ps1 -OutputRoot C:\temp\haoduoyu-302-build
```

Choose a fresh, short output path outside the checkout, such as the one above. MSBuild needs to resolve WebView2 SDK references within the Windows path length limit. The build accepts explicit `-DotnetPath`, `-WixPath`, and `-NugetConfig` paths for an existing toolchain or offline NuGet mirror. It builds the shared UI and both desktop add-ons, checks all 13 embedded site resources and the two Windows runtime projections, then generates the per-user MSI in the output's `msi` directory. The installed app uses the system WebView2 Runtime.

### Test the installed candidate

Use a fresh Windows test account with WebView2 and the pinned .NET SDK. Install the MSI. The test below opens the installed launcher and drives the application and native file pickers on a separate Windows desktop using synthetic records. It writes a backup, opens a restored workspace, then starts a second process to check both workspaces.

```powershell
# From desktop/original-web-workbench, with the build output path used above
$manifest = 'C:\temp\haoduoyu-302-build\msi\installer-input.json'
$build = Get-Content $manifest -Raw | ConvertFrom-Json
$installed = [Environment]::ExpandEnvironmentVariables($build.install_directory)
$appDir = Join-Path $installed App
$evidence = Join-Path $env:TEMP ("haoduoyu-accept-" + [Guid]::NewGuid().ToString("N"))
dotnet build tests/InstalledParity -p:AppDir="$appDir"
if ($LASTEXITCODE -ne 0) { throw 'Test harness build failed.' }
$runner = (Resolve-Path tests/InstalledParity/bin/Debug/net10.0-windows10.0.17763.0/win-x64/Haoduoyu.OriginalUi.IntegrationTests.dll).Path
python tests/InstalledParity/run_private.py $manifest $runner $evidence launcher launcher-host seed reopen chrome
if ($LASTEXITCODE -ne 0) { throw 'Installed candidate acceptance failed.' }
```

All phases share one private Windows desktop. The two launcher phases check the
native window, request a normal close, and wait for the WebView2 processes owned
by that host to exit before reusing the profile. The harness
phases record when the WebView2 controller becomes available, when the local
document loads and when the workbench navigation and save lifecycle are usable.
Each phase writes its own log in the evidence directory. The 45-second deadline
applies to document readiness in the test runner.

For a visual check using an offline article, run the installed harness in an interactive Windows session. It opens a non-activating window outside the visible desktop, creates a fresh test profile in the temp directory and compares the native frame with the article rendered by WebView2.

```powershell
$runtime = Join-Path $installed 'Runtime/dotnet.exe'
$proof = Join-Path $env:TEMP ("haoduoyu-caption-" + [Guid]::NewGuid().ToString("N"))
& $runtime $runner caption-proof $appDir $proof
if ($LASTEXITCODE -ne 0) { throw 'Installed caption proof failed.' }
```

## Historical Linux prototype checkpoint

- Linux synthetic host-policy suite: 52 passing checks (see `policy-test-output.txt`), plus 16 static boundary assertions (`source-boundary-output.txt`). Neither is Windows UI execution.
- Windows x64 cross-build: Host and shown-window test harness both succeeded with 0 warnings and 0 errors; PE32+ x64 executables verified. See `build-output.txt`.
- Real shown WebView2 execution/screenshots: **not run in this Linux environment**. The executable acceptance harness and instructions are provided, not represented as passed.
- Revised phase 2b is adopted byte-for-byte for local integration from immutable source commit 51505afbc00ee4c223bdb48a794e4000a29d3571. Source manifest SHA-256 is 0303e9eab153b65adb5b419ea4fb52c47e591007c2bdd37e855c7ab60da34aff. Its 13 files rebuild exactly from the separately reviewed 173-file shared source. This remains an acceptance candidate, not a Windows-runtime or safe-close pass. A host built without the pinned embedded manifest fails closed with an honest local message. The synthetic fixture is test-only and is never bundled as the user's UI.

The historical phase 1 source checkpoint remains in `CHECKPOINT.json`. Current local acceptance preparation is recorded separately under `artifacts/`; the previous phase 2 was withdrawn and archived locally without modifying its source checkpoint. Revised phase 2b has passed source/rebuild/policy/static/cross-build checks, but still requires actual Windows execution and screenshot review before delivery as a usable app.

### Prototype dependencies

.NET 10 SDK (pinned 10.0.403 for this workspace), Windows desktop targeting pack, and official `Microsoft.Web.WebView2` NuGet SDK 1.0.4314.35. Runtime deployment requires Windows x64, the .NET 10 Desktop Runtime for this framework-dependent build, and a current stable Microsoft Edge WebView2 Runtime installed by the environment owner. No runtime is auto-downloaded or installed. The NuGet SDK is not the WebView2 runtime. No MSI/installer/updater/startup entry is supplied, and no old product identity is reused.

### Prototype build and test

On this Linux workspace, `scripts/dotnet-local.sh` directs SDK caches/home exclusively into this project and reuses the existing SDK without changing it. Set `DOTNET_BIN` elsewhere if needed. `global.json` requires the exact SDK, without roll-forward.

```
scripts/dotnet-local.sh run --project tests/PolicyTests -c Release
scripts/dotnet-local.sh build tests/WindowsIntegration -c Release
```

On Windows with prerequisites installed, use `dotnet` directly. See `docs/WINDOWS-ACCEPTANCE.md` for real shown-window tests. No command here triggers remote CI.

After independent review of the immutable shared checkpoint:

```
python3 scripts/adopt-shared-bundle.py <checkpoint/site> <checkpoint/manifest.json> <reviewed-manifest-sha256>
dotnet build src/Host -c Release
```

The adoption command verifies every common asset digest and exact allowlist, copies bytes without editing them, and generates a manifest embedded by the host build. It refuses to overwrite an existing checkpoint. `bundle/site` is the very same common frontend intended for Windows/Android, not a duplicated CRUD or UI implementation. Only the frontend owner changes the data adapter.

See `docs/SECURITY-AND-DATA.md` for exact restrictions, separate profile, encryption limitations, close-handshake contract, explicitly unsupported file exports, and page-network versus browser-process networking distinction.


Local acceptance staging is in `staging/windows-acceptance`, not `.github/workflows`. It does not create or dispatch CI. The expanded host failure/timeout harness cross-compiles but still requires real Windows execution. `scripts/package-source.py` creates a deterministic local source-only archive and exact SHA-256 file-scope manifest for subsequent upload approval. It never uploads, installs, publishes or includes build/profile/cache output. See the acceptance document for phase 2's reachable-page limits and the immediate-last-keystroke close/reopen gate.
