#if DESKTOP_NATIVE_STICKY_CANDIDATE && DESKTOP_PRODUCTION
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using System.Xml.Linq;
using Haoduoyu.NativeSticky;
using Windows.UI.Notifications;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private FocusSession focus = new();
    private readonly DispatcherTimer focusTimer = new();
    internal TimeProvider FocusClock { get; set; } = TimeProvider.System;
    private bool focusFinished;
    private readonly FocusTimeline focusTimeline = new();
    private FocusSession Snapshot(DateTimeOffset wall) => focusTimeline.Snapshot(focus, FocusClock, wall);

    private void InitializeFocus()
    {
        try {
            var local=LoadSystem<LocalFocusState?>("focus-workspace.json",null);
            var saved = local?.Timer ?? LoadSystem("focus.json", focus);
            localFocusRecord=local?.Recording;
            pendingFocus=local?.Pending??[];
            skippedFocus=local?.Skipped??[];
            if (saved.Minutes is >= 5 and <= 240 && saved.Minutes % 5 == 0 &&
                saved.Length is >= 0 and <= 240 &&
                saved.Remaining >= TimeSpan.Zero && saved.Remaining <= TimeSpan.FromMinutes(saved.Planned) &&
                saved.Banked >= TimeSpan.Zero && saved.Banked <= TimeSpan.FromDays(1))
                focus = saved;
        } catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) {
            SetWebsiteSyncStatus("专注设置读取失败：" + ex.Message);
        }
        focusTimeline.Restore(focus, FocusClock);
        focusTimer.Tick += (_, _) => RefreshFocus();
        Closed += (_, _) => { focusTimer.Stop(); if (focus.Started.HasValue) SaveFocus(); };
        RefreshFocus();
        focusTimer.Start();
    }

    private void AttachFocus(GlassTodoView view)
    {
        view.EnableFocus(step => ChangeFocus((state, _) => state.Adjust(step)),
            () => _=FocusAction("start",view),
            () => _=FocusAction("again",view),
            () => _=FocusAction("pause",view),
            () => _=FocusAction("end",view),
            sound => ChangeFocus((state, _) => state with { Sound = sound }),
            () => ChangeFocus((state, _) => state.Active?state:state with {Unlimited=!state.Unlimited}));
        var now = FocusClock.GetUtcNow();
        view.RowFocusRequested=row=>_=FocusAction("start",view,row);
        PaintFocus(view,now);
    }

    private void ChangeFocus(Func<FocusSession, DateTimeOffset, FocusSession> change)
    {
        var now = FocusClock.GetUtcNow();
        var current = Snapshot(now);
        if (!current.Expired(now)) {
            focus = change(current, now);
            QueueFinishedFocus(current,now);
            if (!current.Started.HasValue && focus.Started.HasValue) focusTimeline.Begin(FocusClock);
            focusFinished = false;
            SaveFocus();
        }
        RefreshFocus();
    }

    private void SaveFocus()
    {
        try { SaveSystem("focus-workspace.json",new LocalFocusState(Snapshot(FocusClock.GetUtcNow()),localFocusRecord,pendingFocus,skippedFocus)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            SetWebsiteSyncStatus("专注记录保存失败：" + ex.Message);
        }
    }

    private void RefreshFocus()
    {
        var now = FocusClock.GetUtcNow();
        var current = Snapshot(now);
        if (current.Expired(now)) {
            focus=current.End(now);QueueFinishedFocus(current,now);current=focus;
            focusFinished = true;
            SaveFocus();
            NotifyFocusEnded(focus.Planned);
        }
        if(stickyWindow?.Content is GlassTodoView view)PaintFocus(view,now);
        if(now>=nextFocusRead && LiveWebsite && websiteReady){
            nextFocusRead=now.AddSeconds(10);_=PollWebsiteFocus();
        }
        var interval=focus.Started.HasValue || HasWebsiteFocus ? TimeSpan.FromSeconds(1):TimeSpan.FromSeconds(10);
        if(focusTimer.Interval!=interval)focusTimer.Interval=interval;
    }

    private void NotifyFocusEnded(int minutes)
    {
            try {
                var doc = new Windows.Data.Xml.Dom.XmlDocument();
                doc.LoadXml(FocusNotification(minutes, focus.Sound).ToString());
                ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName).Show(new ToastNotification(doc) { Tag = "widget-focus" });
            } catch (Exception ex) {
                SetWebsiteSyncStatus("专注结束，Windows 通知暂不可用：" + ex.Message);
            }
    }

    internal static XElement FocusNotification(int minutes, bool sound) =>
        new("toast", new XElement("visual", new XElement("binding", new XAttribute("template", "ToastGeneric"),
            new XElement("text", "专注结束"), new XElement("text", $"已完成 {minutes} 分钟专注。"))),
            new XElement("audio", sound ? new XAttribute("src", "ms-winsoundevent:Notification.Default") : new XAttribute("silent", "true")));
}
#endif
