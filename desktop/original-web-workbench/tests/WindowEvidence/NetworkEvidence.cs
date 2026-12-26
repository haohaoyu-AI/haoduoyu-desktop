// The installed 3.5 workbench loses its connection and gets it back, without a restart.
// A synthetic website replaces the network (no production data or writes): it first fails like a
// dropped connection, then answers. The scenario checks the caption state, that 「今日打分」 can be
// given offline and is sent once the website answers, that sync resumes on its own, and records the
// caption (version, widget button, network states) and the first-run tip in light and dark.
// Members added in 3.5 are bound late: this file also builds against the released preview.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using WpfPoint = System.Windows.Point;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

internal static class NetworkEvidence
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    internal static readonly string Scope = new('e', 64);
    private const string WebsiteNote = "合成网站碎碎念：晚上读完第三章", WebsiteWorkNote = "合成网站碎碎念：周会结论已发群里",
        WebsiteFuture = "合成网站未来待办：整理年度照片", WebsiteNoteLater = "合成网站碎碎念：断网期间在手机上记的",
        WebsiteFutureLater = "合成网站未来待办：断网期间新增的安排";

    /// <summary>A synthetic haoduoyu.xyz with the real daily-scores version rules.</summary>
    internal sealed class Site : HttpMessageHandler
    {
        internal volatile bool Online;
        internal volatile int DelayMs, IdeasMode;
        internal JsonElement Snapshot;
        internal readonly ConcurrentQueue<string> Requests = new();
        internal readonly ConcurrentDictionary<string, (int Score, int Version)> Scores = new();
        internal readonly ConcurrentQueue<string> ScoreWrites = new();
        private readonly List<(string Category, string Date, object Row)> notes = [];
        private readonly List<object> future = [];
        /// <summary>A 碎碎念 written on the website (the desktop never imports these; it shows them read-only).</summary>
        internal void AddNote(string category, string date, string text)
        {
            var at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
            var row = new { id = Guid.NewGuid().ToString(), category, date, text, version = 1, change_seq = 1, created_at = at, updated_at = at,
                deleted_at = (string?)null, labels_version = 3, labels = category == "work" ? new[] { "工作" } : new[] { "生活", "读书" },
                deleted = false, can_edit = true, content_hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant() };
            lock (notes) notes.Add((category, date, row));
        }
        /// <summary>A 未来待办 on the website.</summary>
        internal void AddFuture(string text)
        {
            var at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
            lock (future) future.Add(new { id = Guid.NewGuid().ToString(), text, version = 1, completed = false, created_at = at, updated_at = at, deleted_at = (string?)null });
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            var path = request.RequestUri!.PathAndQuery;
            if (request.RequestUri.Host != "haoduoyu.xyz") throw new InvalidOperationException("Unexpected host");
            Requests.Enqueue((Online ? "online " : "offline ") + request.Method + " " + path);
            if (!Online) throw new HttpRequestException("Synthetic network unavailable");
            if (DelayMs > 0) await Task.Delay(DelayMs, cancellation);
            object? data = null;
            var status = HttpStatusCode.OK;
            var day = Regex.Match(path, @"^/api/v1/daily-scores\?date=(\d{4}-\d{2}-\d{2})$");
            var month = Regex.Match(path, @"^/api/v1/daily-scores\?month=(\d{4}-\d{2})$");
            var put = Regex.Match(path, @"^/api/v1/daily-scores/(\d{4}-\d{2}-\d{2})$");
            var noteList = Regex.Match(path, @"^/api/v1/note-entries\?category=(life|work)&date=(\d{4}-\d{2}-\d{2})$");
            if (path == "/api/v1/auth/me") data = new { id = "public-business", username = "synthetic", publicBusiness = true };
            else if (request.Method==HttpMethod.Get && path=="/api/v1/ideas") {
                if(IdeasMode==1)return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("<html>proxy unavailable</html>",Encoding.UTF8,"text/html")};
                object[] ideas=IdeasMode==2 ? [] : [new { id="dad00000-0000-4000-8000-000000000001", text="合成想法：采访城市园丁", status="idea", date="2026-12-02",created_at="2026-12-02T00:00:00Z",todos=Array.Empty<object>() }];
                data=new {items=ideas,total=ideas.Length,truncated=false,readOnly=true};
            }
            else if (path == "/api/v1/workbench-snapshot/scope")
                data = new { scope_id = Scope, scope_only = true, complete = true, projection = "current",
                    generated_at = "2026-12-02T00:00:00Z", workbench_revision = 1, write_scope_guard = "desktop-todo-expected-scope-v1" };
            else if (path == "/api/v1/workbench-snapshot?window=recent&version=2")
                data = Snapshot;
            else if (request.Method == HttpMethod.Get && day.Success)
            {
                var known = Scores.TryGetValue(day.Groups[1].Value, out var row);
                data = new { date = day.Groups[1].Value, score = known ? row.Score : (int?)null, version = known ? row.Version : 0, updated_at = (string?)null, can_edit = true };
            }
            else if (request.Method == HttpMethod.Get && month.Success)
                data = new { month = month.Groups[1].Value, items = Scores.Where(p => p.Key.StartsWith(month.Groups[1].Value, StringComparison.Ordinal))
                    .Select(p => new { date = p.Key, score = p.Value.Score, version = p.Value.Version }).ToArray() };
            else if (request.Method == HttpMethod.Get && noteList.Success)
            {
                var (category, date) = (noteList.Groups[1].Value, noteList.Groups[2].Value);
                object[] rows;
                lock (notes) rows = notes.Where(n => n.Category == category && n.Date == date).Select(n => n.Row).ToArray();
                data = new { category, date, labels_version = 3, entries = rows, can_edit = true };
            }
            else if (request.Method == HttpMethod.Get && path == "/api/v1/unscheduled-todos")
            {
                object[] rows;
                lock (future) rows = future.ToArray();
                data = new { items = rows };
            }
            else if (request.Method == HttpMethod.Put && put.Success)
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation));
                var date = put.Groups[1].Value;
                var current = Scores.TryGetValue(date, out var row) ? row : (0, 0);
                var score = body.RootElement.GetProperty("score").GetInt32();
                var version = body.RootElement.GetProperty("version").GetInt32();
                ScoreWrites.Enqueue($"{date} score={score} version={version} save_id={body.RootElement.GetProperty("save_id").GetString()}");
                if (version != current.Item2) status = HttpStatusCode.Conflict;
                else { Scores[date] = (score, version + 1); data = new { date, score, version = version + 1, can_edit = true }; }
            }
            else status = HttpStatusCode.NotFound;
            var json = status == HttpStatusCode.OK ? JsonSerializer.Serialize(new { data })
                : JsonSerializer.Serialize(new { error = new { code = status == HttpStatusCode.Conflict ? "VERSION_CONFLICT" : "NOT_FOUND" } });
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static object Get(object target, string name) =>
        target.GetType().GetProperty(name, Members)?.GetValue(target) ?? throw new Exception("The installed app has no " + name + ".");
    private static object? Call(object target, string name, params object?[] args) =>
        (target.GetType().GetMethod(name, Members) ?? throw new Exception("The installed app has no " + name + ".")).Invoke(target, args);

    internal static int Run(Application app, AssetCatalog assets, string profile, string data, string directory, string installed, string seed)
    {
        var site = new Site();
        var window = new OriginalUiWindow(assets, profile, Path.Combine(data, "Recovery"), false) { Title = "好多鱼工作台 体验版" };
        using var appIcon = System.Drawing.Icon.ExtractAssociatedIcon(Path.Combine(installed, "Haoduoyu.OriginalUi.exe"));
        if (appIcon is not null) window.Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(appIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        window.EnableWebsiteSync(new ReadOnlySyncTransport(site));
        var log = new StringBuilder();
        void Mark(string text) { Console.WriteLine(text); log.AppendLine(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + text); }
        var code = 1;
        window.Loaded += async (_, _) =>
        {
            try
            {
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                var core = window.Core;
                async Task<JsonElement> Js(string expression)
                {
                    var reply = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                        JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true }));
                    using var doc = JsonDocument.Parse(reply);
                    if (doc.RootElement.TryGetProperty("exceptionDetails", out var error)) throw new InvalidDataException(error.ToString());
                    var result = doc.RootElement.GetProperty("result");
                    return result.TryGetProperty("value", out var value) ? value.Clone() : default;
                }
                async Task Until(Func<Task<bool>> ready, string what, int seconds = 30)
                {
                    var deadline = DateTime.UtcNow.AddSeconds(seconds);
                    while (!await ready())
                    {
                        if (DateTime.UtcNow > deadline) throw new TimeoutException("Did not reach: " + what);
                        await Task.Delay(150);
                    }
                    Mark("reached: " + what);
                }
                Task UntilJs(string expression, string what, int seconds = 30) =>
                    Until(async () => (await Js("Boolean(" + expression + ")")).GetBoolean(), what, seconds);

                var caption = (FrameworkElement)Get(window, "Caption");
                var widget = (ToggleButton)Get(caption, "Widget");
                string State() => Get(caption, "Connection").ToString()!;
                var title = (string)Get(caption, "TitleText");
                if (!Regex.IsMatch(title, @"^好多鱼工作台 体验版 · \d+\.\d+\.\d+-preview · \d{4}-\d{2}-\d{2} \d{2}:\d{2}$")) throw new Exception("Caption title without version: " + title);
                if (AutomationProperties.GetName(widget) != "挂件" || ((ToolTip)widget.ToolTip).Content as string != "打开或关闭桌面挂件")
                    throw new Exception("The widget button lost its name or hint.");
                Mark("caption title: " + title);

                // 1. Started without a connection: offline is shown, with 「重试」.
                await Until(() => Task.FromResult((bool)Get(window, "Offline") && State() == "Offline" && widget.IsEnabled), "offline caption");
                var retry = Descendants<Button>(caption).Single(b => AutomationProperties.GetName(b) == "重试连接网站");
                if (!retry.IsVisible) throw new Exception("Offline caption has no retry button.");
                await Task.Delay(400);
                SaveCaption(window, directory, "network-offline-light");

                // 2. 「今日打分」 while offline: usable at once, kept on this computer, nothing sent.
                await Js("document.querySelector('#site-nav .nav-item[data-nav=notes]').click()");
                await UntilJs("document.querySelector('#daily-score [data-daily-score=\"8\"]') && !document.querySelector('#daily-score [data-daily-score=\"8\"]').disabled",
                    "offline score buttons enabled", 20);
                await Js("document.querySelector('#daily-score [data-daily-score=\"8\"]').click()");
                await UntilJs("document.querySelector('#daily-score-status')?.textContent.includes('已记在本机')", "offline score queued", 25);
                if (!site.ScoreWrites.IsEmpty) throw new Exception("An offline score reached the website.");
                await Task.Delay(300);
                await SaveWindow(window, directory, "score-offline-queued");

                await core.ExecuteScriptAsync(await File.ReadAllTextAsync(seed));
                site.Snapshot = await Js($"window.networkEvidenceSnapshot('{Scope}')");
                var webDay = DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                site.AddNote("life", webDay, WebsiteNote);
                site.AddNote("work", webDay, WebsiteWorkNote);
                site.AddFuture(WebsiteFuture);

                // 3. The connection returns. Windows reports a network change; no restart, no click.
                var before = site.Requests.Count;
                site.Online = true;
                Call(window, "OnNetworkAddressChanged", null, EventArgs.Empty);
                var today = DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd");
                await Until(() => Task.FromResult(site.Scores.TryGetValue(today, out var s) && s.Score == 8 &&
                    (int)Get(window, "ConnectionRestores") >= 1 && State() == "Online"), "queued score sent after reconnecting", 40);
                if (!site.Requests.Skip(before).Any(r => r == "online GET /api/v1/workbench-snapshot?window=recent&version=2"))
                    throw new Exception("Todo sync did not resume after the connection returned.");
                await Until(async () => (await Js("window.networkEvidenceTodoImported()")).GetBoolean(), "website todo imported");
                var write = site.ScoreWrites.Single();
                if (!Regex.IsMatch(write, @"score=8 version=0 save_id=[0-9a-f-]{36}$")) throw new Exception("Unexpected score write " + write);
                await UntilJs("!document.querySelector('#daily-score-status')?.textContent.includes('已记在本机')", "score re-read after upload", 20);
                await UntilJs("document.querySelector('#daily-score-chip')?.textContent.includes('8')", "uploaded score shown", 20);
                Mark("score write: " + write);
                await SaveWindow(window, directory, "score-after-reconnect");
                SaveCaption(window, directory, "network-online-light");

                // 3b. The website's 碎碎念 and 未来待办 are not imported into this computer's records; they appear by
                // themselves, read-only, in the main window (and below, in the widget). No Ctrl+K, no refresh.
                async Task<JsonElement> Mirror() => await Js("window.networkEvidenceMirror()");
                static bool Has(JsonElement list, string text) => list.EnumerateArray().Any(item => item.GetString() == text);
                await Until(async () => { var m = await Mirror(); return Has(m.GetProperty("notes"), WebsiteNote) && Has(m.GetProperty("notes"), WebsiteWorkNote) &&
                    Has(m.GetProperty("future"), WebsiteFuture); }, "website notes and future to-dos cached on first start", 40);
                await UntilJs($"[...document.querySelectorAll('.note-entry-reader')].some(r=>r.textContent.includes('{WebsiteNote}') && r.closest('[data-category]')?.querySelector('[data-note-entry-action=edit]')?.hidden && r.closest('[data-category]')?.querySelector('.note-entry-status')?.textContent==='网站 · 只读' && getComputedStyle(r.closest('[data-category]').querySelector('.note-entry-status')).display!=='none')",
                    "website note shown read-only on the notes page", 30);
                await Task.Delay(300);
                await SaveWindow(window, directory, "website-notes-first-start");
                await Js("document.querySelector('#site-nav .nav-item[data-nav=todos]').click()");
                await UntilJs("document.querySelector('[data-action=todo-panel][data-panel=future]')", "todos page", 20);
                // Today's website to-do was imported by the sync round above; it is on the page without a refresh.
                await UntilJs("[...document.querySelectorAll('#todo-items .daily-todo-row')].some(r=>r.textContent.includes('合成待办：核对桌面导入'))",
                    "website today to-do on the todos page", 30);
                await Task.Delay(300);
                await SaveWindow(window, directory, "website-today-first-start");
                await Js("document.querySelector('[data-action=todo-panel][data-panel=future]').click()");
                string FutureShown(string text) => $"[...document.querySelectorAll('#todo-future-items .daily-todo-row')].some(r=>r.textContent.includes('{text}') && r.querySelector('.todo-future-web') && r.querySelector('input[type=checkbox]').disabled && !r.querySelector('.todo-future-more'))";
                await UntilJs(FutureShown(WebsiteFuture), "website future to-do shown read-only", 30);
                await Task.Delay(300);
                await SaveWindow(window, directory, "website-future-first-start");
                if ((await Mirror()).GetProperty("localCopies").GetArrayLength() != 0) throw new Exception("Website notes or future to-dos were copied into the local records.");
                if (site.Requests.Any(r => !r.Contains(" GET ", StringComparison.Ordinal) && (r.Contains("/note-entries", StringComparison.Ordinal) || r.Contains("/unscheduled-todos", StringComparison.Ordinal))))
                    throw new Exception("A read-only website record was written back.");

                // 4. A slow round shows 「同步中」, then disappears again.
                site.DelayMs = 2500;
                Call(window, "Reconnect", false);
                await Until(() => Task.FromResult(State() == "Syncing"), "syncing caption", 15);
                SaveCaption(window, directory, "network-syncing-light");
                site.DelayMs = 0;
                await Until(() => Task.FromResult(State() == "Online"), "back to quiet caption", 40);

                // 5. The widget button: closed, open (highlighted), in light and dark.
                SaveCaption(window, directory, "caption-light-widget-closed");
                Toggle(widget);
                await Until(() => Task.FromResult((bool)Get(window, "WidgetOpen") && widget.IsChecked == true), "widget opened from the caption", 30);
                window.Activate();
                await Task.Delay(500);
                SaveCaption(window, directory, "caption-light-widget-open");
                Call(window, "MaybeShowWidgetTip", true);
                await Until(() => Task.FromResult(((Popup?)caption.GetType().GetProperty("FirstRunTip", Members)!.GetValue(caption))?.IsOpen == true), "first-run tip", 10);
                await Task.Delay(500);
                SaveTip(window, caption, directory, "first-run-tip-light");
                Call(caption, "HideTip");

                await Js("document.body.style.backgroundColor='rgb(31, 36, 42)'");
                await Until(() => Task.FromResult((bool)Get(caption, "Dark")), "dark caption", 10);
                await Task.Delay(400);
                SaveCaption(window, directory, "caption-dark-widget-open");
                Call(window, "MaybeShowWidgetTip", true);
                await Until(() => Task.FromResult(((Popup?)caption.GetType().GetProperty("FirstRunTip", Members)!.GetValue(caption))?.IsOpen == true), "dark first-run tip", 10);
                await Task.Delay(500);
                SaveTip(window, caption, directory, "first-run-tip-dark");
                Call(caption, "HideTip");
                Toggle(widget);
                await Until(() => Task.FromResult(!(bool)Get(window, "WidgetOpen") && widget.IsChecked == false), "widget closed from the caption", 30);
                await Task.Delay(300);
                SaveCaption(window, directory, "caption-dark-widget-closed");

                Toggle(widget);
                Button? Notice() => app.Windows.OfType<Window>().Where(w => w != window && w.IsVisible)
                    .SelectMany(w => Descendants<Button>(w)).SingleOrDefault(b => b.Name == "NoticeIcon");
                await Until(() => Task.FromResult(Notice() is not null), "online widget ready");
                Window Widget() => app.Windows.OfType<Window>().Single(w => w != window && w.IsVisible && w.GetType().Name == "GlassTodoWindow");
                object WidgetModel() => Get(Widget(), "Model");
                bool WidgetNote(string text) => ((System.Collections.IEnumerable)Get(WidgetModel(), "Notes")).Cast<object>().Any(n => (string)Get(n, "Text") == text);
                bool WidgetTodo(string text) => ((System.Collections.IEnumerable)Get(WidgetModel(), "PendingItems")).Cast<object>().Any(t => (string)Get(t, "Text") == text);
                await Until(() => Task.FromResult(WidgetTodo("合成待办：核对桌面导入")), "website today to-do in the widget's 待办 tab", 30);
                await Task.Delay(400);
                SaveWidget(Widget(), directory, "widget-website-today");
                WidgetModel().GetType().GetProperty("NotesTab")!.SetValue(WidgetModel(), true);
                await Until(() => Task.FromResult(WidgetNote(WebsiteNote) && WidgetNote(WebsiteWorkNote)), "website notes in the widget's 碎碎念 tab", 30);
                await Task.Delay(400);
                SaveWidget(Widget(), directory, "widget-website-notes");
                site.Online = false;
                Call(window, "Reconnect", false);
                await Until(() => Task.FromResult(State() == "Offline"), "dark offline caption", 30);
                await Task.Delay(300);
                await Until(() => Task.FromResult(Notice() is { IsVisible: true, ToolTip: string detail } &&
                    detail.Contains("起连不上网站")), "offline mark on the open widget");
                // While offline the cached website notes stay on screen; meanwhile the website gets new ones.
                if (!WidgetNote(WebsiteNote)) throw new Exception("The widget dropped the cached website notes while offline.");
                site.AddNote("life", today, WebsiteNoteLater);
                site.AddFuture(WebsiteFutureLater);
                SaveCaption(window, directory, "network-offline-dark");
                site.DelayMs = 2500; site.Online = true;
                Call(window, "Reconnect", true);
                await Until(() => Task.FromResult(State() == "Syncing" || State() == "Online"), "dark reconnect", 20);
                if (State() == "Syncing") SaveCaption(window, directory, "network-syncing-dark");
                site.DelayMs = 0;
                await Until(() => Task.FromResult(State() == "Online" && !(bool)Get(window, "Offline")), "dark online again", 40);
                await Until(() => Task.FromResult(Notice() is { IsVisible: false }), "widget offline mark cleared after reconnect");
                // After the reconnect, without a restart or a click: the new website data in the widget and the main window.
                await Until(() => Task.FromResult(WidgetNote(WebsiteNoteLater)), "new website note in the widget after reconnecting", 40);
                await UntilJs(FutureShown(WebsiteFutureLater), "new website future to-do on the page after reconnecting", 40);
                await Until(async () => Has((await Mirror()).GetProperty("notes"), WebsiteNoteLater), "new website note cached for the notes page", 20);
                if ((await Mirror()).GetProperty("localCopies").GetArrayLength() != 0) throw new Exception("Website records were copied into the local records.");
                SaveWidget(Widget(), directory, "widget-website-notes-after-reconnect");
                await SaveWindow(window, directory, "website-future-after-reconnect");
                SaveCaption(window, directory, "network-online-dark");
                await Js("document.body.style.removeProperty('background-color')");
                async Task Ideas(string theme) {
                    site.IdeasMode=1;
                    await Js("document.querySelector('#site-nav [data-nav=ideas]').click()");
                    await UntilJs("document.querySelector('[data-action=ideas-reload]') && document.querySelector('.ideas-page')?.textContent.includes('暂时读不到网站想法池')","Chinese error and retry after a non-JSON website response");
                    await SaveWindow(window,directory,"ideas-error-"+theme);
                    site.IdeasMode=2;
                    await Js("document.querySelector('[data-action=ideas-reload]').click()");
                    await UntilJs("document.querySelector('.ideas-empty')","empty website idea list");
                    await SaveWindow(window,directory,"ideas-empty-"+theme);
                    site.IdeasMode=0;
                    await Js("document.querySelector('#site-nav [data-nav=todos]').click()");
                    await UntilJs("document.querySelector('#todo-items')","back to todos");
                    await Js("document.querySelector('#site-nav [data-nav=ideas]').click()");
                    await UntilJs("document.querySelector('.idea-card')?.textContent.includes('采访城市园丁')","website idea in installed app");
                    await SaveWindow(window,directory,"ideas-loaded-"+theme);
                    await Js("document.querySelector('#site-nav [data-nav=todos]').click()");
                    await UntilJs("document.querySelector('#todo-items')","left ideas page");
                }
                foreach(var theme in new[]{"light","dark"}) {
                    await core.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia",JsonSerializer.Serialize(new {features=new[]{new {name="prefers-color-scheme",value=theme}}}));
                    await Ideas(theme);
                }
                Mark("requests: " + string.Join(" | ", site.Requests.Take(400)));
                code = 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                File.WriteAllText(Path.Combine(directory, "network-error.txt"), e.ToString());
                try { await SaveWindow(window, directory, "network-failure"); } catch (Exception) { }
            }
            finally
            {
                File.WriteAllText(Path.Combine(directory, "network-timeline.txt"), log.ToString());
                app.Shutdown(code);
            }
        };
        window.Show();
        app.Run();
        return code;
    }

    private static void Toggle(ToggleButton button) =>
        ((IToggleProvider)new ToggleButtonAutomationPeer(button).GetPattern(PatternInterface.Toggle)).Toggle();

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);

    /// <summary>The composed window as Windows draws it, including the caption buttons over the extended frame.</summary>
    private static Bitmap Composed(Window window, out Rect bounds)
    {
        var handle = new WindowInteropHelper(window).Handle;
        GetWindowRect(handle, out bounds);
        var image = new Bitmap(Math.Max(1, bounds.Right - bounds.Left), Math.Max(1, bounds.Bottom - bounds.Top), PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(image);
        var hdc = g.GetHdc();
        try { PrintWindow(handle, hdc, 2); } finally { g.ReleaseHdc(hdc); }
        return image;
    }

    private static void SaveCaption(Window window, string directory, string name)
    {
        using var whole = Composed(window, out var bounds);
        var root = (FrameworkElement)window.Content;
        var scale = VisualTreeHelper.GetDpi(root).DpiScaleY;
        var top = (int)Math.Round(root.PointToScreen(new WpfPoint()).Y - bounds.Top);
        var height = Math.Min(whole.Height - top, (int)Math.Round(56 * scale));
        using var strip = whole.Clone(new Rectangle(0, Math.Max(0, top), whole.Width, Math.Max(1, height)), PixelFormat.Format24bppRgb);
        strip.Save(Path.Combine(directory, name + ".png"), ImageFormat.Png);
        // The screen itself as a second view (the runner may not paint its desktop; the PrintWindow copy is primary).
        try
        {
            using var screen = new Bitmap(whole.Width, Math.Max(1, height + Math.Max(0, top)), PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(screen);
            g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, screen.Size);
            screen.Save(Path.Combine(directory, name + "-screen.png"), ImageFormat.Png);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or ExternalException) { }
    }

    private static void SaveWidget(Window widget, string directory, string name)
    {
        using var image = Composed(widget, out _);
        image.Save(Path.Combine(directory, name + ".png"), ImageFormat.Png);
    }

    private static async Task SaveWindow(OriginalUiWindow window, string directory, string name)
    {
        using var whole = Composed(window, out var bounds);
        // Paint the page from WebView2 itself, so the image is never a stale surface.
        if (window.Ready.IsCompletedSuccessfully)
        {
            var browser = Descendants<FrameworkElement>(window).First(e => e is Microsoft.Web.WebView2.Wpf.IWebView2);
            if (!browser.IsVisible) throw new IOException("A ready page is still hidden behind the startup screen");
            using var stream = new MemoryStream();
            await window.Core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, stream);
            stream.Position = 0;
            using var web = new Bitmap(stream);
            var start = browser.PointToScreen(new WpfPoint());
            var end = browser.PointToScreen(new WpfPoint(browser.ActualWidth, browser.ActualHeight));
            using var g = Graphics.FromImage(whole);
            g.DrawImage(web, new Rectangle((int)start.X - bounds.Left, (int)start.Y - bounds.Top,
                (int)Math.Round(end.X - start.X), (int)Math.Round(end.Y - start.Y)));
        }
        whole.Save(Path.Combine(directory, name + ".png"), ImageFormat.Png);
    }

    /// <summary>The tip is its own small window: draw it where it sits over the caption.</summary>
    private static void SaveTip(Window window, object caption, string directory, string name)
    {
        var popup = (Popup)caption.GetType().GetProperty("FirstRunTip", Members)!.GetValue(caption)!;
        var card = (FrameworkElement)popup.Child;
        using var whole = Composed(window, out var bounds);
        var dpi = VisualTreeHelper.GetDpi(card);
        var paint = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(card.ActualWidth * dpi.DpiScaleX)),
            Math.Max(1, (int)Math.Ceiling(card.ActualHeight * dpi.DpiScaleY)), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        // Rendering the card itself would apply its margin as an offset and cut off its right edge.
        var unshifted = new DrawingVisual();
        using (var context = unshifted.RenderOpen())
            context.DrawRectangle(new VisualBrush(card), null, new System.Windows.Rect(0, 0, card.ActualWidth, card.ActualHeight));
        paint.Render(unshifted);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(paint));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        using var tip = new Bitmap(stream);
        var at = card.PointToScreen(new WpfPoint());
        var canvas = new Bitmap(whole.Width, Math.Min(whole.Height, (int)(at.Y - bounds.Top) + tip.Height + 24), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.DrawImageUnscaled(whole, 0, 0);
            g.DrawImage(tip, (int)at.X - bounds.Left, (int)at.Y - bounds.Top, tip.Width, tip.Height);
        }
        canvas.Save(Path.Combine(directory, name + ".png"), ImageFormat.Png);
        canvas.Dispose();
    }
}
