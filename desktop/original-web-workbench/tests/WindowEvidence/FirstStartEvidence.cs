// A clean install's first start with the website reachable from the very first request.
// The synthetic website (NetworkEvidence.Site, no production data or writes) serves one dated to-do for today,
// one life and one work 碎碎念 and one 未来待办. Nothing refreshes by hand: no Ctrl+K, no 「重试」, no reload,
// no refresh event from the harness. The harness only reads the page and, where stated, opens a page or the
// widget the way the owner would.
//   first-start       Today's to-do appears on the default page by itself; the website notes and future to-do
//                     are fetched in the background before any other page is opened, then show at once on
//                     their pages and in the widget.
//   first-start-open  The 未来待办 list and the widget's 碎碎念 tab are opened before the website data has
//                     arrived, and fill in by themselves.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class FirstStartEvidence
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const string TodayTodo = "合成今日待办（首启）：核对桌面导入";
    private const string LifeNote = "合成网站碎碎念（首启）：午饭后散步二十分钟";
    private const string WorkNote = "合成网站碎碎念（首启）：选题会定下周主题";
    private const string Future = "合成网站未来待办（首启）：整理年度照片";

    private static object Get(object target, string name) =>
        target.GetType().GetProperty(name, Members)?.GetValue(target) ?? throw new InvalidOperationException("The installed app has no " + name + ".");
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static bool Has(JsonElement state, string list, string text) =>
        state.GetProperty(list).EnumerateArray().Any(item => item.GetString() == text);
    private static string Literal(string text) => JsonSerializer.Serialize(text);

    internal static int Run(Application app, AssetCatalog assets, string profile, string data, string directory, string installed, string seed, bool openFirst)
    {
        var name = openFirst ? "first-start-open" : "first-start";
        var clock = Stopwatch.StartNew();
        var log = new StringBuilder();
        var checks = new StringBuilder();
        void Mark(string text)
        {
            Console.WriteLine(text);
            log.AppendLine(clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture).PadLeft(6) + " s  " + text);
        }
        void Pass(string text)
        {
            Mark("PASS " + text);
            checks.AppendLine("PASS " + text + "  (" + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s after the window was created)");
        }
        void Write()
        {
            File.WriteAllText(Path.Combine(directory, name + "-timeline.txt"), log.ToString());
            File.WriteAllText(Path.Combine(directory, name + "-checks.txt"), checks.ToString());
        }

        // Lists opened early must be seen empty first: that variant answers every request after 0.8 s, like a
        // slow line. The website still answers from the first request; nothing is ever refused.
        var site = new NetworkEvidence.Site { Online = true, DelayMs = openFirst ? 800 : 0 };
        var day =DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        try
        {
            var snapshotFile = Environment.GetEnvironmentVariable("FIRST_START_SNAPSHOT");
            Require(!string.IsNullOrEmpty(snapshotFile) && File.Exists(snapshotFile), "FIRST_START_SNAPSHOT is missing.");
            using var file = JsonDocument.Parse(File.ReadAllText(snapshotFile!));
            Require(file.RootElement.GetProperty("day").GetString() == day,
                "The synthetic to-do window was made for another Beijing day (midnight passed); run the job again.");
            site.Snapshot = file.RootElement.GetProperty("snapshot").Clone();
            site.AddNote("life", day, LifeNote);
            site.AddNote("work", day, WorkNote);
            site.AddFuture(Future);
            Mark("profile " + data + " was created for this run (it did not exist before)");
            Mark("synthetic website online before the window exists, for " + day + ": to-do 「" + TodayTodo + "」, notes 「" +
                LifeNote + "」「" + WorkNote + "」, future to-do 「" + Future + "」" + (openFirst ? "; every answer takes 0.8 s" : ""));
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            File.WriteAllText(Path.Combine(directory, name + "-error.txt"), e.ToString());
            Write();
            return 1;
        }

        var window = new OriginalUiWindow(assets, profile, Path.Combine(data, "Recovery"), false) { Title = "好多鱼工作台 体验版" };
        using var appIcon = System.Drawing.Icon.ExtractAssociatedIcon(Path.Combine(installed, "Haoduoyu.OriginalUi.exe"));
        if (appIcon is not null)
            window.Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(appIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        window.EnableWebsiteSync(new ReadOnlySyncTransport(site));
        Mark("window created with the synthetic website as its only network");
        var code = 1;
        window.Loaded += async (_, _) =>
        {
            // On the side (item 2, recorded only): does the one-time widget tip open by itself on a real first start?
            TimeSpan? tipOpenedAt = null;
            var tipWatch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            tipWatch.Tick += (_, _) =>
            {
                if (tipOpenedAt is null && ((Popup?)Get(window, "Caption").GetType().GetProperty("FirstRunTip", Members)?.GetValue(Get(window, "Caption")))?.IsOpen == true)
                    tipOpenedAt = clock.Elapsed;
            };
            tipWatch.Start();
            try
            {
                await window.Ready.WaitAsync(TimeSpan.FromSeconds(90));
                Mark("page ready");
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
                async Task Until(Func<Task<bool>> reached, string what, int seconds)
                {
                    var deadline = DateTime.UtcNow.AddSeconds(seconds);
                    while (!await reached())
                    {
                        if (DateTime.UtcNow > deadline) throw new TimeoutException("Did not reach within " + seconds + " s: " + what);
                        await Task.Delay(150);
                    }
                    Pass(what);
                }
                Task UntilJs(string expression, string what, int seconds) =>
                    Until(async () => (await Js("Boolean(" + expression + ")")).GetBoolean(), what, seconds);
                async Task<bool> Now(string expression) => (await Js("Boolean(" + expression + ")")).GetBoolean();

                // The read-only probe (seed-window.mjs) is added again if the page reloads.
                var probe = await File.ReadAllTextAsync(seed);
                async Task<JsonElement> Stored()
                {
                    if (!(await Js("typeof window.firstStartEvidenceState === 'function'")).GetBoolean()) await core.ExecuteScriptAsync(probe);
                    return await Js("window.firstStartEvidenceState(" + Literal(TodayTodo) + ")");
                }

                var todayShown = "[...document.querySelectorAll('#todo-items .daily-todo-row')].some(r=>r.textContent.includes(" +
                    Literal(TodayTodo) + ") && r.getClientRects().length>0)";
                var futureShown = "[...document.querySelectorAll('#todo-future-items .daily-todo-row')].some(r=>r.textContent.includes(" +
                    Literal(Future) + ") && r.getClientRects().length>0 && r.querySelector('.todo-future-web') && " +
                    "r.querySelector('input[type=checkbox]').disabled && !r.querySelector('.todo-future-more'))";
                string NoteShown(string text) => "[...document.querySelectorAll('.note-entry-reader')].some(r=>r.textContent.includes(" +
                    Literal(text) + ") && r.getClientRects().length>0 && r.closest('[data-category]')?.querySelector('[data-note-entry-action=edit]')?.hidden && " +
                    "r.closest('[data-category]')?.querySelector('.note-entry-status')?.textContent===" + Literal("网站 · 只读") +
                    " && getComputedStyle(r.closest('[data-category]').querySelector('.note-entry-status')).display!=='none')";
                const string openTodos = "document.querySelector('#site-nav .nav-item[data-nav=todos]').click()";
                const string openFuture = "document.querySelector('[data-action=todo-panel][data-panel=future]').click()";
                const string openNotes = "document.querySelector('#site-nav .nav-item[data-nav=notes]').click()";

                var caption = (FrameworkElement)Get(window, "Caption");
                var widgetButton = (ToggleButton)Get(caption, "Widget");
                Window Widget() => app.Windows.OfType<Window>().Single(w => w != window && w.IsVisible && w.GetType().Name == "GlassTodoWindow");
                bool WidgetOpen() => app.Windows.OfType<Window>().Any(w => w != window && w.IsVisible && w.GetType().Name == "GlassTodoWindow");
                object WidgetModel() => Get(Widget(), "Model");
                bool WidgetHas(string list, string text) => ((IEnumerable)Get(WidgetModel(), list)).Cast<object>().Any(row => (string)Get(row, "Text") == text);
                async Task OpenWidget()
                {
                    await Until(() => Task.FromResult(widgetButton.IsEnabled), "the caption's 「挂件」 button is enabled", 30);
                    NetworkEvidence.Toggle(widgetButton);
                    await Until(() => Task.FromResult(WidgetOpen() && widgetButton.IsChecked == true), "the widget opened from the caption's 「挂件」 button", 30);
                }

                if (!openFirst)
                {
                    var search = (await Js("location.search")).GetString() ?? "";
                    var todayOnScreen = await Now("document.querySelector('#todo-items')?.getClientRects().length");
                    Mark("default page after the first start: " + search + (todayOnScreen ? " (today's to-do list is on screen)" : " (today's to-do list is not on screen)"));

                    // 1. Nothing is touched. Today's website to-do is imported and appears on the default page by itself.
                    if (todayOnScreen)
                        await UntilJs(todayShown, "1 today's website to-do 「" + TodayTodo + "」 appears on the default 每日待办 · 今日 page by itself", 90);
                    await Until(async () => (await Stored()).GetProperty("todo").GetBoolean(),
                        "1 today's website to-do is in this computer's to-do list, imported without any action", 90);

                    // 2. Still nothing touched. The website notes and future to-do are fetched and cached in the background.
                    await Until(async () => { var s = await Stored(); return Has(s, "notes", LifeNote) && Has(s, "notes", WorkNote) && Has(s, "future", Future); },
                        "2 both website notes and the website future to-do were fetched in the background before any other page was opened", 90);
                    var before = site.Requests.ToArray();
                    Require(before.Contains("online GET /api/v1/note-entries?category=life&date=" + day) &&
                        before.Contains("online GET /api/v1/note-entries?category=work&date=" + day) &&
                        before.Contains("online GET /api/v1/unscheduled-todos"),
                        "The background fetch did not request the notes and future to-dos itself.");
                    Pass("2 the website was asked for today's life and work notes and the future to-dos by the app itself (" + before.Length + " requests before any page was opened)");
                    await Task.Delay(400);
                    await NetworkEvidence.SaveWindow(window, directory, name + "-1-today-default-page");

                    if (!todayOnScreen)
                    {
                        await Js(openTodos);
                        await UntilJs(todayShown, "1 today's website to-do shows when 每日待办 is opened", 10);
                        await Task.Delay(300);
                        await NetworkEvidence.SaveWindow(window, directory, name + "-1-today-opened");
                    }

                    // 3. Opening 未来待办 shows the website item at once, marked 「网站」 and read-only.
                    await UntilJs("document.querySelector('[data-action=todo-panel][data-panel=future]')", "the 未来待办 tab is present", 20);
                    await Js(openFuture);
                    await UntilJs(futureShown, "3 the website future to-do shows on 未来待办 within 10 s of opening it, marked 「网站」, checkbox disabled, no edit menu", 10);
                    await Task.Delay(300);
                    await NetworkEvidence.SaveWindow(window, directory, name + "-2-future");

                    // 4. Opening 碎碎念 shows both website notes at once, marked 「网站 · 只读」 without an edit button.
                    await Js(openNotes);
                    await UntilJs(NoteShown(LifeNote) + " && " + NoteShown(WorkNote),
                        "4 both website notes show on 碎碎念 within 10 s of opening it, marked 「网站 · 只读」, no edit button", 10);
                    await Task.Delay(300);
                    await NetworkEvidence.SaveWindow(window, directory, name + "-3-notes");

                    // 5. The widget, opened from the caption, has today's to-do and both website notes.
                    await OpenWidget();
                    await Until(() => Task.FromResult(WidgetHas("PendingItems", TodayTodo)), "5 the widget's 待办 tab lists today's website to-do", 10);
                    await Task.Delay(400);
                    NetworkEvidence.SaveWidget(Widget(), directory, name + "-4-widget-todos");
                    WidgetModel().GetType().GetProperty("NotesTab")!.SetValue(WidgetModel(), true);
                    await Until(() => Task.FromResult(WidgetHas("Notes", LifeNote) && WidgetHas("Notes", WorkNote)),
                        "5 the widget's 碎碎念 tab lists both website notes", 10);
                    await Task.Delay(400);
                    NetworkEvidence.SaveWidget(Widget(), directory, name + "-5-widget-notes");

                    // On the side (item 2): the one-time tip on this genuine first start. Recorded, not required here.
                    var onboarding = Path.Combine(Path.GetDirectoryName(profile)!, "System", "onboarding.json");
                    var note = "NOTE item 2 (recorded only): one-time widget tip " + (tipOpenedAt is { } at
                        ? "opened by itself " + at.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s after the window was created"
                        : "did not open by itself within " + clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s") +
                        "; onboarding.json " + (File.Exists(onboarding) ? "written: " + File.ReadAllText(onboarding) : "not written");
                    Mark(note);
                    checks.AppendLine(note);
                }
                else
                {
                    // Open the 未来待办 list and the widget's 碎碎念 tab straight away, before the website data has arrived.
                    await Js(openTodos);
                    await UntilJs("document.querySelector('[data-action=todo-panel][data-panel=future]')", "the 未来待办 tab is present", 20);
                    await Js(openFuture);
                    await OpenWidget();
                    WidgetModel().GetType().GetProperty("NotesTab")!.SetValue(WidgetModel(), true);
                    // Neither stored, nor on the page, nor in the widget: checked before and after the two screenshots,
                    // so the "opened early" images show the lists without the website items.
                    async Task<bool> NothingYet()
                    {
                        var s = await Stored();
                        return !Has(s, "future", Future) && !Has(s, "notes", LifeNote) && !Has(s, "notes", WorkNote) &&
                            !await Now(futureShown) && !WidgetHas("Notes", LifeNote) && !WidgetHas("Notes", WorkNote);
                    }
                    Require(await NothingYet(), "The website data had already arrived when the lists were opened, so this run cannot show them filling in by themselves.");
                    await Task.Delay(300);
                    await NetworkEvidence.SaveWindow(window, directory, name + "-0-future-opened-early");
                    NetworkEvidence.SaveWidget(Widget(), directory, name + "-0-widget-notes-opened-early");
                    Require(await NothingYet(), "The website data arrived while the open lists were being captured; the early screenshots may already show it.");
                    Pass("6 未来待办 and the widget's 碎碎念 tab were open, and captured, before the website items arrived (not stored, not shown)");

                    // Nothing else is touched: both open lists fill in by themselves.
                    await UntilJs(futureShown, "6 the already open 未来待办 list fills in with the website future to-do by itself, marked 「网站」, read-only", 90);
                    await Until(() => Task.FromResult(WidgetHas("Notes", LifeNote) && WidgetHas("Notes", WorkNote)),
                        "6 the already open widget 碎碎念 tab fills in with both website notes by itself", 90);
                    await Task.Delay(400);
                    await NetworkEvidence.SaveWindow(window, directory, name + "-1-future-filled");
                    NetworkEvidence.SaveWidget(Widget(), directory, name + "-2-widget-notes-filled");
                    await Until(() => Task.FromResult(WidgetHas("PendingItems", TodayTodo)), "6 the open widget's 待办 list has today's website to-do", 30);
                }

                // The whole run: the website answered every request from the first; nothing was copied or written back.
                var requests = site.Requests.ToArray();
                Require(requests.Length > 0 && requests.All(r => r.StartsWith("online ", StringComparison.Ordinal)),
                    "A website request went unanswered during a first start with the website reachable.");
                Pass("the website answered every request from the first one (" + requests.Length + " requests, none offline)");
                Require(!(bool)Get(window, "Offline"), "The caption went offline although the website answered.");
                Pass("the caption never had to show 「离线」");
                var final = await Stored();
                Require(final.GetProperty("localCopies").GetArrayLength() == 0, "Website notes or future to-dos were copied into this computer's records.");
                Require(site.ScoreWrites.IsEmpty && !requests.Any(r => !r.Contains(" GET ", StringComparison.Ordinal) &&
                    (r.Contains("/note-entries", StringComparison.Ordinal) || r.Contains("/unscheduled-todos", StringComparison.Ordinal))),
                    "Something was written to the website.");
                Pass("website notes and the future to-do are shown read-only, not copied into this computer's records, and nothing was written to the website");
                Mark("requests: " + string.Join(" | ", requests.Take(300)));
                code = 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                File.WriteAllText(Path.Combine(directory, name + "-error.txt"), e.ToString());
                Mark("FAILED " + e.Message);
                Mark("requests so far: " + string.Join(" | ", site.Requests.Take(300)));
                try { await NetworkEvidence.SaveWindow(window, directory, name + "-failure"); } catch (Exception) { }
            }
            finally
            {
                Write();
                app.Shutdown(code);
            }
        };
        window.Show();
        app.Run();
        return code;
    }
}
