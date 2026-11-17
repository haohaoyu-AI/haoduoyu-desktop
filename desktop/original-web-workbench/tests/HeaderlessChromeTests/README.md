# Headerless desktop candidate checks

The main webpage is unchanged. The WPF host uses `WindowChrome` with a zero-height
caption and a full-size `WebView2CompositionControl`. The control is required because
the old HWND-backed WebView2 would cover WPF overlays. The only added visible content
is minimize/maximize/close controls in a measured blank part of the existing page.
There is no title, brand, workspace, candidate, or native-data row above the page.
Candidate and recovery identity remain in the OS window title metadata. Data tools
remain accessible only on the existing settings route.

`HeaderlessChromeTests` renders the real WPF controls using `RenderTargetBitmap`
without constructing a Window, HWND or WebView2. It checks layout, hit-region policy,
physical monitor work-area arithmetic, and a stale overlay action's rejection when
newly measured page content occupies its old location. PNGs named
`offscreen-controls-only-*` are **component renders**, not screenshots of an application
window. `geometry-script.test.mjs` runs the actual readonly DOM-measurement script
against a synthetic DOM adapter; it is not a browser integration test.

The host hides measured native input targets before page mouse/keyboard input,
resize, zoom and route changes. It remeasures every 500 ms for other page changes.
Text rectangles, SVG/images/canvas/video, interactive elements, pseudo-content,
and image backgrounds are excluded. Viewport geometry is bounded, nonpersistent,
and contains no text contents. Mouse-down withdraws its native target and rechecks
current DOM geometry. A system-button action additionally waits for release in the
original target and rechecks geometry again. Failed or stale geometry cancels the
native action; it never blindly replays input into unknown webpage content.

## Required real-window acceptance (not performed by these checks)

- Verify CompositionControl renders the complete frozen webpage correctly, including
  input, IME, focus, dropdowns, dialogs, scrolling, browser zoom and recovery windows.
- Verify visible controls and blank-area dragging, double-click maximize/restore,
  resize edges, taskbar maximize bounds and mixed-DPI monitor movement. The host's
  maximize hook uses physical monitor work-area coordinates; native integration
  remains unverified until a real window is allowed.
- Verify Alt+Space and Alt+F4 while focus is inside CompositionControl. Standard OS
  styles are retained and a WPF Alt+Space handler is present, but a component render
  cannot prove WebView2 forwards the key.
- Verify close buttons and system-menu close still run the existing save handshake,
  including rejection/retry after failed flush and recovered-workspace persistence.
- Check rapid DOM mutations, scrolling and window-control clicks. The 500 ms sampling
  interval cannot guarantee zero visual overlap between measurements. If content
  moves into a stale hit target before mouse-down, its native command is cancelled;
  that page click may need repeating. This is intentionally safer than replaying it.
- A page with no sufficiently wide blank top region exposes no visible system
  buttons/drag target. Keyboard system commands are the fallback; do not claim
  that mouse controls are available on every route, overlay or narrow viewport.

The test and build do not launch the daily/trial/candidate application, create its
profile, install anything, or modify the frozen site. Microsoft documents the
composition control's capture path and potential frame-rate tradeoff:
https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.wpf.webview2compositioncontrol
https://learn.microsoft.com/en-us/dotnet/api/system.windows.shell.windowchrome
