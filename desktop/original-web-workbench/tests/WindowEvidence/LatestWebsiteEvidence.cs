// 3.10：安装好的桌面端直接加载最新网站（本机 HTTPS 夹具、合成 D1），网站发版后在窗口最小化时自动换上新版。
// 顺路拍主窗口、日记页、挂件浅色和深色、窄窗口、程序图标，以及「检查更新」点下去立刻有反馈。
// 再验三件不能换页的事：正在放原声、正在录音（合成麦克风，收起面板）时最小化不换；网站新版打不开时第一次就退回
// 上次缓存，之后也不再换回那一版。只在临时 Windows runner 上运行。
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
                var core = window.Core;
                var capture = new LiveCapture(window, directory);
                async Task<JsonElement> Js(string expression, bool gesture = false) {
                    var reply = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                        JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true, userGesture = gesture }));
                    using var doc = JsonDocument.Parse(reply);
                    if (doc.RootElement.TryGetProperty("exceptionDetails", out var error)) throw new InvalidDataException(error.ToString());
                    var result = doc.RootElement.GetProperty("result");
                    return result.TryGetProperty("value", out var value) ? value.Clone() : default;
                }
                async Task Until(string expression, string what, int tries = 150) {
                    for (int i = 0; i < tries; i++) {
                        try { if ((await Js("(async()=>Boolean(await (" + expression + ")))()")).GetBoolean()) return; }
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
                var target = typeof(OriginalUiWindow).GetField("followTarget", Members)!;
                var tick = typeof(OriginalUiWindow).GetMethod("FollowTickAsync", Members)!;
                var probe = typeof(OriginalUiWindow).GetField("nextFollowProbe", Members)!;
                var blocker = typeof(OriginalUiWindow).GetMethod("WebsiteFollowBlockerAsync", Members)!;
                var busy = typeof(OriginalUiWindow).GetField("followBusy", Members)!;
                var canFollow = typeof(OriginalUiWindow).GetMethod("CanFollowWebsite", Members)!;
                bool HostIdle() => (bool)canFollow.Invoke(window, null)! && !(bool)busy.GetValue(window)!;
                Task<string> PageBlocker() => (Task<string>)blocker.Invoke(window, null)!;
                async Task<string> Blocker() {
                    string state;
                    try { state = await PageBlocker(); }
                    catch (Exception e) { state = "(" + e.GetType().Name + ")"; }
                    return state + "; can follow " + canFollow.Invoke(window, null) + ", following " + busy.GetValue(window) +
                        ", out of sight " + typeof(OriginalUiWindow).GetMethod("WebsiteOutOfSight", Members)!.Invoke(window, null) +
                        ", target " + (target.GetValue(window) as string ?? "none");
                }
                // 网站发了版：不等十分钟一次的例行核对，直接让桌面端现在核对，直到它在后台装好、记下要换的版本。
                async Task<string> Pending(string what) {
                    for (int i = 0; i < 60 && target.GetValue(window) == null; i++) {
                        probe.SetValue(window, DateTime.MinValue);
                        await (Task)tick.Invoke(window, null)!;
                        if (target.GetValue(window) == null) await Task.Delay(500);
                    }
                    return target.GetValue(window) as string ?? throw new IOException("The app did not notice " + what);
                }
                // 最小化（或收进托盘），等桌面端换上 expected，再把窗口拿回来。
                async Task Follow(string expected, string what) {
                    window.WindowState = WindowState.Minimized;
                    var shown = "";
                    var unavailable = 0;
                    for (int i = 0; i < 375 && shown != expected; i++) {
                        await Task.Delay(200);
                        if (!HostIdle()) unavailable++;
                        try { shown = await PageVersion(); } catch (Exception) { /* Reloading. */ }
                    }
                    if (shown != expected) throw new IOException("Minimizing did not bring in " + what + "; busy or unavailable samples " + unavailable + "/375, page " + shown + ", blocker '" + await Blocker() + "'");
                    window.WindowState = WindowState.Normal;
                    window.Activate();
                    await Until("document.querySelector('.shell[data-user] #main')", what);
                }
                // 最小化一会儿，页面不能换；返回桌面端此刻等着的原因。
                async Task<string> StayMinimized(string page, string what, int seconds) {
                    window.WindowState = WindowState.Minimized;
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                    var reason = (await Blocker()).Split(';')[0];
                    var shown = await PageVersion();
                    window.WindowState = WindowState.Normal;
                    window.Activate();
                    if (shown != page) throw new IOException("The page reloaded " + what + " (now " + shown + ", blocker '" + reason + "')");
                    return reason;
                }

                // 1. 旧版网站（素描皮肤之前）已在本机装好。
                var before = await PageVersion();
                for (int i = 0; i < 150 && await ActiveVersion() != before; i++) await Task.Delay(200);
                if (await ActiveVersion() != before) throw new IOException("The previous website shell never became active");
                await Task.Delay(600);
                await capture.Still("01-website-before");
                Note("开始：网站旧版 " + before[..12]);

                // 2. 网站发版。主窗口开着、主人正在看时，只在后台装好，不刷新页面。
                File.WriteAllText(versionFile, "B");
                var latest = await Pending("the website release");
                if (await PageVersion() != before) throw new IOException("The page reloaded while the owner was looking at it");
                Note("网站新版 " + latest[..12] + " 已在后台装好，窗口在前台时没有刷新");
                await capture.Still("02-new-version-ready-not-reloaded");

                // 3. 主人把窗口最小化（或收进托盘），桌面端换上新版。
                await Follow(latest, "the latest website");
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

                await Until("document.querySelector('#site-nav [data-nav=diary]+[data-desktop-recordings]')", "library after diary");
                await Js("document.querySelector('#site-nav [data-nav=settings]').click();true");
                await Until("document.querySelector('#main>.page-tabs [data-action=settings-tab]') && document.querySelector('#desktop-update-settings')", "settings tabs");
                await Until("""
                    (()=>{
                      const left=s=>document.querySelector(s).getBoundingClientRect().left;
                      return !document.querySelector('#site-nav .brand').offsetWidth &&
                        Math.abs(left('#page-header')-left('#main>.page-tabs'))<1 &&
                        Math.abs(left('#desktop-update-settings')-left('#main>.page-tabs'))<1;
                    })()
                    ""","settings alignment and single brand");
                await capture.Still("05-settings-aligned");
                await Js("document.querySelector('[data-nav=diary]').click();true");
                await Until("document.querySelector('#diary')", "return to diary");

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

                // 12. 网站又发了一版（C）。窗口在眼前时不换；正在放原声时最小化也不换，声音接着放。
                File.WriteAllText(versionFile, "C");
                var next = await Pending("the next website release");
                if (await PageVersion() != latest) throw new IOException("The page reloaded in front of the owner");
                await Js("""
                    (async()=>{
                      const tone=document.createElement('audio');
                      tone.id='desktop-ci-tone';tone.controls=true;tone.src='/__fixture/tone.wav';
                      tone.style.cssText='position:fixed;left:24px;bottom:24px;z-index:2147483647';
                      document.body.append(tone);
                      await tone.play();
                      return true;
                    })()
                    """, gesture: true);
                await Until("document.getElementById('desktop-ci-tone').currentTime>0.5", "the synthetic audio playing");
                var heard = (await Js("document.getElementById('desktop-ci-tone').currentTime")).GetDouble();
                var playing = await StayMinimized(latest, "while audio was playing", 10);
                var played = (await Js("document.getElementById('desktop-ci-tone').currentTime")).GetDouble();
                if (played < heard + 5 || (await Js("document.getElementById('desktop-ci-tone').paused")).GetBoolean())
                    throw new IOException("The audio stopped while minimized: " + heard + " -> " + played);
                await Task.Delay(500);
                await capture.Still("12-playing-not-reloaded", foreground: card);
                Note("放原声时最小化 10 秒：没换页（等的是 " + playing + "），声音从 " + heard.ToString("0.0") + " 秒放到 " + played.ToString("0.0") + " 秒");
                await Js("document.getElementById('desktop-ci-tone').pause();document.getElementById('desktop-ci-tone').remove();true");

                // 13. 日记页点「录日记」（合成麦克风），收起录音面板后最小化：不换页，录音接着录。
                const string RecordingLock = "navigator.locks.query().then(l=>[...l.held,...l.pending].some(x=>x.name.startsWith('haoduoyu-recording:')))";
                await Js("document.querySelector('[data-nav=diary]').click();true");
                await Until("document.querySelector('#diary [data-dj=voice]')", "the diary voice button");
                await Js("document.querySelector('#diary [data-dj=voice]').click();true", gesture: true);
                await Until("document.querySelector('#rl-rec-layer [data-rl-action=collapse]')", "the recording panel");
                await Until(RecordingLock, "the recording lock");
                await Until("/[1-9]/.test(document.querySelector('#rl-rec-layer .rl-clock-num')?.textContent||'')", "the recording clock", 300);
                await Js("document.querySelector('#rl-rec-layer [data-rl-action=collapse]').click();true", gesture: true);
                await Task.Delay(800);
                await capture.Still("13-recording-collapsed", foreground: card);
                var clock = (await Js("document.querySelector('#rl-rec-layer .rl-clock-num').textContent")).GetString();
                var recording = await StayMinimized(latest, "while recording", 10);
                await Task.Delay(1500);
                var later = (await Js("document.querySelector('#rl-rec-layer .rl-clock-num')?.textContent||''")).GetString();
                if (later == clock || !(await Js(RecordingLock)).GetBoolean()) throw new IOException("The recording did not continue while minimized: " + clock + " -> " + later);
                await capture.Still("14-recording-not-reloaded", foreground: card);
                Note("录日记时收起面板、最小化 10 秒：没换页（等的是 " + recording + "），录音从 " + clock + " 录到 " + later);

                // 在眼前点「结束」，等录音锁放开、面板关掉（最后一段写进本机、交给网站这一步走完），再最小化才换上 C。
                await Js("document.querySelector('#rl-rec-layer [data-rl-action=stop]').click();true", gesture: true);
                await Until("!document.querySelector('#rl-rec-layer,#rl-sheet-layer') && " + RecordingLock + ".then(busy=>!busy)", "the recording to be saved", 600);
                // 录音锁释放不代表宿主调用和网页收尾都结束了。前台连续空闲一秒再最小化，仍由宿主自动换页。
                int idle = 0;
                for (int i = 0; i < 50 && idle < 5; i++) {
                    await Task.Delay(200);
                    idle = HostIdle() ? idle + 1 : 0;
                    if (idle == 5 && (await PageBlocker() != "" || !HostIdle())) idle = 0;
                }
                if (idle < 5) throw new IOException("Still busy after saving the recording: " + await Blocker());
                await capture.Still("15-recording-saved", foreground: card);
                if (await PageVersion() != latest || (target.GetValue(window) as string) != next)
                    throw new IOException("The foreground page or pending version changed after saving the recording");
                Note("录音保存后已空闲，前台仍是旧页，下一版仍待切换");
                await Follow(next, "the next website after the recording was saved");
                Note("录音存好、面板关掉以后，最小化换上网站 " + next[..12]);
                await Task.Delay(800);
                await capture.Still("16-next-website-after-recording", foreground: card);

                // 14. 网站又发了一版，可这一版打不开（X：能装上，画不出主界面）。模拟冷启动：开屏还没揭开时打开网站，
                //     45 秒后退回上次的缓存（C）。第一次退回就要能用，不能再换回 X。
                File.WriteAllText(versionFile, "X");
                var broken = await Pending("the broken website release");
                typeof(OriginalUiWindow).GetField("revealed", Members)!.SetValue(window, false);
                var ready = typeof(OriginalUiWindow).GetField("websiteReady", Members)!;
                var opened = DateTime.UtcNow;
                core.Navigate("https://haoduoyu.xyz/");
                await Task.Delay(3000);
                var fellBack = "";
                for (int i = 0; i < 400 && fellBack != next; i++) {
                    await Task.Delay(200);
                    if (!(bool)ready.GetValue(window)!) continue;
                    try { fellBack = await PageVersion(); } catch (Exception) { /* Navigating. */ }
                }
                var waited = (DateTime.UtcNow - opened).TotalSeconds;
                if (fellBack != next || !core.Source.Contains("/__desktop-cache/", StringComparison.Ordinal))
                    throw new IOException("The broken release did not fall back to the last cache the first time: page " + fellBack + " at " + core.Source + " after " + waited.ToString("0") + " s");
                await Until("document.querySelector('.shell[data-user] #main')", "the cached website");
                var brokenShell = typeof(OriginalUiWindow).GetField("brokenShell", Members)!;
                for (int i = 0; i < 150 && brokenShell.GetValue(window) as string != broken; i++) await Task.Delay(200);
                if (brokenShell.GetValue(window) as string != broken) throw new IOException("The app did not remember the broken release");
                await Task.Delay(800);
                await capture.Still("17-broken-release-fell-back-once", foreground: card);
                Note("网站打不开的一版 " + broken[..12] + "：" + waited.ToString("0") + " 秒后第一次就退回上次缓存 " + next[..12] + "，主界面可用");

                // 15. 再最小化：不再换回打不开的那一版。
                var stayed = await StayMinimized(next, "back to the broken release", 12);
                if (!core.Source.Contains("/__desktop-cache/", StringComparison.Ordinal) || target.GetValue(window) != null)
                    throw new IOException("The app still wants the broken release");
                await Task.Delay(500);
                await capture.Still("18-broken-release-not-retried", foreground: card);
                Note("最小化 12 秒：没有再换回打不开的那一版（页面上" + (stayed == "" ? "没有要等的事" : "等的是 " + stayed) + "，也没有可换的版本）");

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

    internal static void ShotAround(Window widget, string file)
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

    internal static void IconSheet(string exe, string file)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128];
        const int half = 480;
        using var sheet = new System.Drawing.Bitmap(2 * half, 316);
        using var g = System.Drawing.Graphics.FromImage(sheet);
        foreach (var (left, background) in new[] { (0, System.Drawing.Color.FromArgb(243, 243, 243)), (half, System.Drawing.Color.FromArgb(32, 32, 32)) }) {
            using (var brush = new System.Drawing.SolidBrush(background)) g.FillRectangle(brush, left, 0, half, 316);
            int x = left + 12;
            foreach (var size in sizes) {
                using var icon = System.Drawing.Icon.ExtractIcon(exe, 0, size) ?? throw new IOException("Missing icon size " + size);
                g.DrawIcon(icon, new System.Drawing.Rectangle(x, 148 - size, size, size));
                // The second row is a simulated circular mask over the extracted Windows icon.
                using var bitmap=icon.ToBitmap();
                using var circle=new System.Drawing.Drawing2D.GraphicsPath();
                circle.AddEllipse(x,304-size,size,size);
                var state=g.Save();
                g.SetClip(circle);
                g.DrawImageUnscaled(bitmap,x,304-size);
                g.Restore(state);
                x += size + 12;
            }
        }
        sheet.Save(file, System.Drawing.Imaging.ImageFormat.Png);
    }
}
