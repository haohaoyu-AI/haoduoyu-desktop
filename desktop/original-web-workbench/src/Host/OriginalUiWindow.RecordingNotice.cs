#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Xml.Linq;
using Haoduoyu.NativeSticky;
using Haoduoyu.OriginalUi.Recorder;
using Windows.UI.Notifications;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// 录音的状态和「存到哪里」在主人眼前的地方说：正在看主窗口就在主窗口，挂件开着就在挂件，都不在就发一条不出声的通知。
/// 不为了录音把主窗口抢到最前面。
/// </summary>
internal sealed partial class OriginalUiWindow
{
    // 走查用：Actions 的窗口不一定拿得到前台。
    internal Func<bool>? RecordingInFront { get; set; }
    private bool stopFromPage;
    // 存好了，但那时账号还没核实。核对是同一个账号以后再问。
    private string? choiceWaiting;
    private string recordingNote = "";
    private DateTime recordingNoteUntil;
    // 不是主人自己停的原因。通知同时只留一条，问分类的那条要带上它，不然刚弹出就被换掉。
    private string stopNote = "";

    private bool InMainWindow => RecordingInFront?.Invoke() ?? (IsActive && IsVisible && WindowState != WindowState.Minimized);
    /// <summary>展开着、没被登录提示盖住的挂件。收成胶囊时放不下按钮，按没有算。</summary>
    private GlassTodoView? RecordingWidget =>
        stickyWindow is { IsVisible: true, Collapsed: false } widget && widget.Content is GlassTodoView { TakesInput: true } view ? view : null;

    private void WatchRecorder(WidgetRecorder recorder)
    {
        double? shown = null;
        recorder.LevelChanged += () => {
            if (shown is null && recorder.Level is null) return;
            shown = recorder.Level;
            if (surfaceClosed || !IsVisible || WindowState == WindowState.Minimized) return;
            PostToWebsite(() => JsonSerializer.Serialize(new { kind = "desktop-record-level", level = shown }));
        };
        recorder.StateChanged += (recording, _) => { if (recording) stopNote = ""; };
        recorder.Noticed += SayRecording;
        recorder.ClassificationRequested += OfferClassification;
        recorder.ManageKeysRequested += () => { ShowWorkspace(); OpenWebsiteKeys(); };
    }

    private void SayRecording(string text)
    {
        if (surfaceClosed) return;
        recordingNote = text;
        if (widgetRecorder is { IsRecording: false }) stopNote = text;
        recordingNoteUntil = DateTime.UtcNow.AddSeconds(15);
        PaintSidebarRecorder();
        var widget = RecordingWidget;
        widget?.Feedback(text, transient: true);
        // 停在登录页或断网页时，主窗口里没有侧栏，也用通知说。
        if ((!InMainWindow || !websiteReady) && widget is null) RecordingToast("录音提醒", text, null);
    }

    /// <summary>侧栏的按钮：主人就在主窗口里，停下后在主窗口问存到哪里。</summary>
    private async Task ToggleRecordingFromPage(WidgetRecorder recorder)
    {
        stopFromPage = recorder.IsRecording;
        try { await recorder.Toggle(this); }
        finally { stopFromPage = false; }
    }

    /// <summary>全局快捷键：在后台开始和停止，不打开主窗口。</summary>
    private async Task ToggleRecordingFromShortcut()
    {
        if (widgetRecorder is not {} recorder) return;
        if (!recorder.IsRecording && recorder.Reporter.Identity == RecordingIdentity.Locked)
        {
            // 没登录或账号还没核实时录不了，只有这时打开主窗口让主人处理。
            ShowWorkspace();
            return;
        }
        var recording = recorder.IsRecording;
        await recorder.Toggle(stickyWindow is { IsVisible: true } widget ? widget : this);
        if (!recording && recorder.IsRecording && !InMainWindow && RecordingWidget is null)
            RecordingToast("正在录音", $"再按一次 {Shortcut(recordKey)} 停止。", null);
    }

    private void OfferWaitingClassification()
    {
        if (choiceWaiting is not {} id || recordingLibrary is null) return;
        choiceWaiting = null;
        OfferClassification(id);
    }

    private void OfferClassification(string id)
    {
        var fromPage = stopFromPage;
        stopFromPage = false;
        var why = stopNote;
        stopNote = "";
        if (surfaceClosed) return;
        if (loginPage || !websiteReady || recordingLibrary is not {} library)
        {
            choiceWaiting = id;
            // 不是主人自己停的，前面已经说过原因。
            if (why.Length == 0) SayRecording("录音已存到这台电脑，核实账号后再选存到哪里");
            stopNote = "";
            return;
        }
        RecordingJob job;
        // 读不出来多半是换了账号：留着，等开录时的账号登录回来再问。
        try { job = library.Read(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or RecordingIssue)
        {
            if (File.Exists(Path.Combine(library.DirectoryFor(id), "job.json"))) choiceWaiting = id;
            return;
        }
        if (job.Phase != "unclassified") return;
        if (fromPage || InMainWindow) { AskInMainWindow(id); return; }
        if (RecordingWidget is {} view) { AskInWidget(view, id, job); return; }
        RecordingToast("录音已存到这台电脑", (why.Length > 0 ? why + "。" : "") + "点一下选存成日记还是长录音。不选也会留在录音库的「录音管理」里。", id);
    }

    private void AskInMainWindow(string id)
    {
        classifyRecording = id;
        ShowWorkspace();
        ShowRecordings(id);
    }

    private void AskInWidget(GlassTodoView view, string id, RecordingJob job)
    {
        view.OfferRecordingChoice(job.Seconds <= RecordingModes.Minutes("diary") * 60, async choice => {
            if (choice == "more") { AskInMainWindow(id); return (true, ""); }
            if (choice == "later") return (true, "已留在录音库的「录音管理」里，随时可以选");
            try
            {
                await widgetRecorder!.Classify(id, choice, false, "");
                _ = RefreshRecordingIndex();
                return (true, choice == "diary" ? "已存成日记，正在同步" : "已存成长录音，正在同步");
            }
            catch (RecordingIssue issue) { return (false, issue.Message); }
            catch (Exception) { return (false, "没有存成，录音还在这台电脑上，请再选一次"); }
        });
    }

    /// <summary>不出声的通知。带录音编号时，点一下打开这条的归类。</summary>
    private static void RecordingToast(string title, string text, string? id)
    {
        try
        {
            var open = Protocol + ":" + (id ?? "open");
            var xml = new XElement("toast", new XAttribute("activationType", "protocol"), new XAttribute("launch", open),
                new XElement("visual", new XElement("binding", new XAttribute("template", "ToastGeneric"),
                    new XElement("text", title), new XElement("text", text))));
            if (id is not null)
                xml.Add(new XElement("actions", new XElement("action", new XAttribute("content", "选分类"),
                    new XAttribute("arguments", open), new XAttribute("activationType", "protocol"))));
            xml.Add(new XElement("audio", new XAttribute("silent", "true")));
            var doc = new Windows.Data.Xml.Dom.XmlDocument();
            doc.LoadXml(xml.ToString());
            ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName).Show(
                new ToastNotification(doc) { Tag = "desktop-recording", Group = "recordings" });
        }
        catch (Exception) { /* 通知关着时，录音照样存好，录音库里能找到。 */ }
    }
}
#endif
