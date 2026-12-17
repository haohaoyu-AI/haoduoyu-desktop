// 3.10：安装好的桌面端直接加载最新网站（本机 HTTPS 夹具、合成 D1），网站发版后在窗口最小化时自动换上新版。
// 顺路拍主窗口、日记页、挂件浅色和深色、窄窗口、程序图标，以及「检查更新」点下去立刻有反馈。只在临时 Windows runner 上运行。
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class LatestWebsiteEvidence
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static int Run(Application app, AssetCatalog assets, string installed, string directory)
    {
        if (Dns.GetHostAddresses("haoduoyu.xyz").Any(ip => !IPAddress.IsLoopback(ip))) throw new IOException("Live site is not isolated");
        var temp = Environment.GetEnvironmentVariable("RUNNER_TEMP")!;
        var versionFile = Path.Combine(temp, "website-version.txt");
        var profile = FileSystemTrust.PrepareProfile(Path.Combine(temp, "latest-website-profile"));
        var window = new OriginalUiWindow(assets, profile, Path.Combine(profile, "Recovery"), false) { Title = "好多鱼工作台 体验版" };
        // This harness also builds against older installers: bind the members added later by name.
        typeof(OriginalUiWindow).GetProperty("LiveWebsite", Members)!.SetValue(window, true);
        typeof(OriginalUiWindow).GetProperty("IsolatedWebsiteFixture", Members)!.SetValue(window, true);
        var exe = Path.Combine(installed, "Haoduoyu.OriginalUi.exe");
        using (var icon = System.Drawing.Icon.ExtractIcon(exe, 0, 32))
            if (icon != null) window.Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
        var summary = new System.Text.StringBuilder();
        int code = 1;
        window.Loaded += async (_, _) => {
            try {
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(95));
                // 开屏后 30 秒内、还没碰过页面时，新版会直接换上。这里要看「主人正在看时不刷新」，所以先跳过这段宽限。
                typeof(OriginalUiWindow).GetField("firstRevealAt", Members)!.SetValue(window, DateTime.UtcNow.AddMinutes(-10));
                var core = window.Core;
                var capture = new LiveCapture(window, directory);
                async Task<JsonElement> Js(string expression) {
                    var reply = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                        JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true }));
                    using var doc = JsonDocument.Parse(reply);
                    if (doc.RootElement.TryGetProperty("exceptionDetails", out var error)) throw new InvalidDataException(error.ToString());
                    var result = doc.RootElement.GetProperty("result");
                    return result.TryGetProperty("value", out var value) ? value.Clone() : default;
                }
                async Task Until(string expression, string what, int tries = 150) {
                    for (int i = 0; i < tries; i++) {
                        try { if ((await Js("Boolean(" + expression + ")")).GetBoolean()) return; }
                        catch (Exception) { /* The page may be navigating. */ }
                        await Task.Delay(200);
                    }
                    throw new IOException("Page did not reach " + what);
                }
                async Task<string> PageVersion() =>
                    (await Js("document.querySelector('meta[name=haoduoyu-shell-version]')?.content||''")).GetString() ?? "";
                async Task<string> ActiveVersion() => (await Js("""
                    (async()=>{
                      if(!await caches.has('haoduoyu-shell-clients-v1'))return '';
                      const record=await (await caches.open('haoduoyu-shell-clients-v1')).match(location.origin+'/__haoduoyu_sw_internal__/active');
                      return record?(await record.json()).version||'':'';
                    })()
                    """)).GetString() ?? "";
                void Note(string line) { summary.AppendLine(line); Console.WriteLine(line); }

                // 1. 旧版网站（素描皮肤之前）已在本机装好。
                var before = await PageVersion();
                for (int i = 0; i < 150 && await ActiveVersion() != before; i++) await Task.Delay(200);
                if (await ActiveVersion() != before) throw new IOException("The previous website shell never became active");
                await Task.Delay(600);
                await capture.Still("01-website-before");
                Note("开始：网站旧版 " + before[..12]);

                // 2. 网站发版。主窗口开着、主人正在看时，只在后台装好，不刷新页面。
                File.WriteAllText(versionFile, "B");
                var target = typeof(OriginalUiWindow).GetField("followTarget", Members)!;
                var tick = typeof(OriginalUiWindow).GetMethod("FollowTickAsync", Members)!;
                var probe = typeof(OriginalUiWindow).GetField("nextFollowProbe", Members)!;
                for (int i = 0; i < 60 && target.GetValue(window) == null; i++) {
                    // 不等十分钟一次的例行核对，直接让它现在核对。
                    probe.SetValue(window, DateTime.MinValue);
                    await (Task)tick.Invoke(window, null)!;
                    if (target.GetValue(window) == null) await Task.Delay(500);
                }
                var latest = target.GetValue(window) as string ?? throw new IOException("The app did not notice the website release");
                if (await PageVersion() != before) throw new IOException("The page reloaded while the owner was looking at it");
                Note("网站新版 " + latest[..12] + " 已在后台装好，窗口在前台时没有刷新");
                await capture.Still("02-new-version-ready-not-reloaded");

                // 3. 主人把窗口最小化（或收进托盘），桌面端换上新版。
                window.WindowState = WindowState.Minimized;
                var shown = before;
                for (int i = 0; i < 375 && shown != latest; i++) {
                    await Task.Delay(200);
                    try { shown = await PageVersion(); } catch (Exception) { /* Reloading. */ }
                }
                if (shown != latest) {
                    var blocker = typeof(OriginalUiWindow).GetMethod("WebsiteFollowBlockerAsync", Members)!;
                    var reason = await (Task<string>)blocker.Invoke(window, new object[] { false })!;
                    throw new IOException("Minimizing did not bring in the latest website; page " + shown + ", blocker '" + reason + "'");
                }
                window.WindowState = WindowState.Normal;
                window.Activate();
                await Until("document.querySelector('.shell[data-user] #main')", "the latest website");
                if (!(await Js("window.haoduoyuDesktop?.version===1")).GetBoolean()) throw new IOException("Desktop bridge unavailable on the latest website");
                Note("最小化后已换上网站新版，桌面桥接 version 1 可用");
                await Task.Delay(1000);
                await capture.Still("03-latest-website");

                // 4. 主窗口：每日待办（最新网站，默认素描皮肤）。
                await Js("document.querySelector('[data-nav=todos]')?.click();true");
                await Until("document.querySelector('#page-content')", "todos");
                await Task.Delay(1200);
                await capture.Still("04-main-todos");
                var skin = (await Js("document.documentElement.dataset.skin||''")).GetString();
                Note("默认皮肤：" + skin);

                // 5. 日记页。
                await Until("document.querySelector('[data-nav=diary]')", "the diary entry in the sidebar");
                await Js("document.querySelector('[data-nav=diary]').click();true");
                await Until("document.querySelector('#diary')", "the diary page");
                await Task.Delay(1500);
                await capture.Still("05-diary");
                Note("日记页已打开");

                // 6. 挂件：读网站上的待办，浅色和深色毛玻璃。
                window.Caption.Widget.IsChecked = true;
                Window? widget = null;
                for (int i = 0; i < 150 && widget == null; i++) {
                    await Task.Delay(200);
                    widget = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.GetType().Name == "GlassTodoWindow");
                }
                if (widget == null) throw new IOException("The widget did not open");
                var rows = (ItemsControl)((FrameworkElement)widget.Content).FindName("TodoRows");
                for (int i = 0; i < 150 && rows.Items.Count == 0; i++) await Task.Delay(200);
                if (rows.Items.Count == 0) throw new IOException("The widget did not read the website's todos");
                var appearance = widget.GetType().GetMethod("SetAppearance")!;
                foreach (var mode in new[] { "Light", "Dark" }) {
                    appearance.Invoke(widget, new[] { Enum.Parse(appearance.GetParameters()[0].ParameterType, mode) });
                    await Task.Delay(700);
                    ShotAround(widget, Path.Combine(directory, "06-widget-" + mode.ToLowerInvariant() + ".png"));
                }
                Note("挂件读到网站待办 " + rows.Items.Count + " 条，浅色和深色已拍");
                appearance.Invoke(widget, new[] { Enum.Parse(appearance.GetParameters()[0].ParameterType, "Light") });
                widget.Close();
                await Task.Delay(500);

                // 7. 窄窗口（接近手机宽度）。
                var size = (window.Width, window.Height);
                window.Width = 460;
                window.Height = Math.Min(740, SystemParameters.WorkArea.Height);
                await Task.Delay(1500);
                await capture.Still("07-narrow-window");
                window.Width = size.Width;
                window.Height = size.Height;
                await Task.Delay(600);

                // 8. 程序图标（一笔鱼），按 Windows 用到的几种尺寸放在浅色和深色底上。
                IconSheet(exe, Path.Combine(directory, "08-app-icon.png"));

                // 9. 「检查更新」：后台检查还在等 GitHub 时，点托盘菜单也立刻显示「正在检查更新…」。
                var dummy = Path.Combine(temp, "latest-update-fixture.msi");
                File.WriteAllText(dummy, "synthetic release");
                var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new UpdateReleaseFixture(dummy, "3.10.0", "3.10.1") { HoldApi = hold };
                using var http = new HttpClient(release);
                typeof(OriginalUiWindow).GetMethod("WatchUpdates", Members)!.Invoke(window,
                    new object?[] { Path.Combine(Path.GetDirectoryName(profile)!, "update-check"), http, new Version(3, 10, 0), null });
                using var menu = new System.Windows.Forms.ContextMenuStrip();
                typeof(OriginalUiWindow).GetMethod("AddUpdateMenuItem", Members)!.Invoke(window, new object[] { menu });
                var surface = (Panel)typeof(OriginalUiWindow).GetField("windowSurface", Members)!.GetValue(window)!;
                var card = surface.Children.OfType<FrameworkElement>().Single(c => c.GetType().Name == "UpdateCard");
                var message = (TextBlock)card.FindName("Message");
                menu.Items[0].PerformClick();
                await Task.Delay(300);
                if (!card.IsVisible || message.Text != "正在检查更新…") throw new IOException("检查更新 gave no immediate feedback: '" + message.Text + "'");
                await capture.Still("09-check-update-at-once", foreground: card);
                await Js("document.querySelector('[data-nav=settings]')?.click();true");
                await Until("document.getElementById('desktop-update-settings')", "desktop update settings");
                await Js("document.getElementById('desktop-update-settings').scrollIntoView({block:'center'});true");
                await Until("document.querySelector('#desktop-update-label')?.textContent.includes('正在检查')", "the checking state in settings");
                await Task.Delay(300);
                await capture.Still("10-settings-checking", foreground: card);
                hold.TrySetResult(true);
                for (int i = 0; i < 150 && message.Text != "已是最新版"; i++) await Task.Delay(100);
                if (message.Text != "已是最新版") throw new IOException("Manual check did not finish: '" + message.Text + "'");
                await Until("(document.querySelector('#desktop-update-line')?.textContent||'').includes('已是最新')", "the latest state in settings");
                await capture.Still("11-check-update-latest", foreground: card);
                Note("检查更新：点下去 0.3 秒内显示「正在检查更新…」，检查完显示「已是最新版」");

                File.WriteAllText(Path.Combine(directory, "latest-website.txt"), summary.ToString());
                code = 0;
            } catch (Exception e) {
                File.WriteAllText(Path.Combine(directory, "latest-website-error.txt"), summary + Environment.NewLine + e);
                Console.Error.WriteLine(e);
            }
            typeof(OriginalUiWindow).GetField("closeAuthorized", Members)!.SetValue(window, true);
            window.Close();
            app.Shutdown(code);
        };
        window.Show();
        app.Run();
        return code;
    }

    private static void ShotAround(Window widget, string file)
    {
        var origin = widget.PointToScreen(new Point(0, 0));
        var corner = widget.PointToScreen(new Point(widget.ActualWidth, widget.ActualHeight));
        var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(widget).Handle).Bounds;
        var area = System.Drawing.Rectangle.Intersect(screen,
            System.Drawing.Rectangle.FromLTRB((int)origin.X - 16, (int)origin.Y - 16, (int)corner.X + 16, (int)corner.Y + 16));
        using var bitmap = new System.Drawing.Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = System.Drawing.Graphics.FromImage(bitmap)) g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
        bitmap.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static void IconSheet(string exe, string file)
    {
        int[] sizes = [16, 24, 32, 48, 128];
        const int half = 340;
        using var sheet = new System.Drawing.Bitmap(2 * half, 180);
        using var g = System.Drawing.Graphics.FromImage(sheet);
        foreach (var (left, background) in new[] { (0, System.Drawing.Color.FromArgb(243, 243, 243)), (half, System.Drawing.Color.FromArgb(32, 32, 32)) }) {
            using (var brush = new System.Drawing.SolidBrush(background)) g.FillRectangle(brush, left, 0, half, 180);
            int x = left + 12;
            foreach (var size in sizes) {
                using var icon = System.Drawing.Icon.ExtractIcon(exe, 0, size) ?? throw new IOException("Missing icon size " + size);
                g.DrawIcon(icon, new System.Drawing.Rectangle(x, 170 - size, size, size));
                x += size + 12;
            }
        }
        sheet.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }
}
