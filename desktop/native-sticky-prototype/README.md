# Native desktop sticky component prototype

This WPF component is available in the separate connection candidate built
with `DesktopPublicConnectionCandidate=true`, `DesktopNativeStickyCandidate=true`
and the newly built `DesktopImportAddonPath`. Build the candidate's frontend
with `local-ui/scripts/build.mjs --desktop-sticky-refresh <fresh absolute output>`.
The existing todo-page button sends a literal open request to the native host.
The desktop settings menu also offers the native window. The daily, trial and
r3 builds retain their original entries.
The renderer remains a standalone offscreen tool.

The design uses a calm milk-white surface, generous spacing, a rounded border, date heading, two completion filters, and a fixed input area. The only row action is the existing completed boolean. The × in the header closes the component window; there is no per-record × or deletion action. Work/life/study groups, parent/child tasks, pending/cancelled states and task times are not supported by the current ordinary-todo contract and are not invented here.

## Current integration boundary

The current original-web desktop hosts `local-ui/frontend/web/floating-workbench.mjs`, whose entry calls `documentPictureInPicture.requestWindow`. That floating page uses the existing todo controller and local API. This prototype replaces neither that code nor its entry. Website removal is being handled elsewhere and must not be mixed into this work.

`OriginalUiWindow.NativeSticky.cs` supplies the connection candidate's
`ILocalTodoTransport`. The native bridge runs the narrow `stickyTodo` command
in the existing isolated document world. The command calls `createLocalApi`
for the fixed local owner and waits for its transaction to commit. The
window's transport is bound to its host profile and document generation.

The existing source of truth is documented in `local-ui/frontend/web/local/API_CONTRACT.md`: database `haoduoyu-standalone-local-v1`, existing scoped entity/meta transactions, before-images, versions and receipts. This component emits only:

| Operation | Existing contract |
|---|---|
| Read one day | `GET /todos?date=YYYY-MM-DD` |
| Create | `POST /todos`, body `{id,date,text}` |
| Complete/uncomplete | `PATCH /todos/:id`, body `{completed,version}` |

All extra response metadata stays in an immutable cloned `JsonElement`. The
component validates UUIDs, dates, text and safe integer versions. Conflicts
retain the draft and old visible value. A timeout, invalid write reply, or
workspace change after a write blocks further writes and retains the draft.
Unknown write reconciliation against the host's receipts remains pending.

The candidate refreshes the main todo list after a native commit and defers
painting while the main composer is focused. The native window checks the
active day's digest and defers its background reload while its composer is
focused. A hidden WebView2 fixture exercises the actual local IndexedDB and
isolated bridge with synthetic records and simulated document focus events.
Visible-window focus, physical acrylic appearance, process restart, shutdown,
IME composition and recovery workspace acceptance remain separate checks.

## Native material and fallback

`Wpf/GlassTodoWindow.cs` uses documented `DWMWA_SYSTEMBACKDROP_TYPE` with `DWMSBT_TRANSIENTWINDOW` on Windows 11 build 22621 or later. On current Windows this requests Desktop Acrylic, which can expose colors from behind the window. The visual result is controlled by DWM and is not a portable promise of a macOS material. Unsupported Windows, disabled composition, high contrast, or a failed native call uses a readable opaque surface. Windows may itself make acrylic opaque when transparency effects are disabled, power saving applies, or the window is inactive. The code changes no such settings.

The window is not automatically shown, topmost, started with Windows, placed in the tray, or attached to the desktop. Its basic move/resize/close behavior is a prototype choice, not a claim that the user requested those options. Closing while a write is pending or an unsubmitted draft exists is blocked; there is no autosave implementation or alternate draft database.

Official references checked for this prototype:

- [DWM_SYSTEMBACKDROP_TYPE](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwm_systembackdrop_type)
- [DWMWINDOWATTRIBUTE](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)
- [Extending the glass frame into WPF](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/extend-glass-frame-into-a-wpf-application)
- [Acrylic behavior and readability](https://learn.microsoft.com/en-us/windows/apps/design/style/acrylic)

## Non-GUI verification

Use the pinned .NET 10.0.403 SDK. `Tests` is a console suite using only scripted synthetic transport responses. `Renderer` constructs a `UserControl` and uses `RenderTargetBitmap`; it never constructs `GlassTodoWindow`, calls `Window.Show`, obtains a desktop screenshot, or reads wallpaper. Its output directory must be new and absolute; existing output is not overwritten.

```text
dotnet build Tests -c Release
dotnet run --project Tests -c Release --no-build
dotnet build Renderer -c Release
dotnet run --project Renderer -c Release --no-build -- C:\fresh\synthetic-preview-directory
```

The four PNGs show pending, completed, narrow layout and the high-contrast resource branch. They are **synthetic offscreen previews of opaque fallback**, not screenshots of a visible native window, real data, or an active DWM blur. Rendering at 96 DPI does not validate actual high-DPI window behavior. High-contrast resource output uses the current system palette without changing Windows settings.
