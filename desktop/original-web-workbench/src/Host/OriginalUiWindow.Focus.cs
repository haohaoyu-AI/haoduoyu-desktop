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

    private void InitializeFocus()
    {
        try {
            var saved = LoadSystem("focus.json", focus);
            if (saved.Minutes is >= 5 and <= 240 && saved.Minutes % 5 == 0 &&
                saved.Length is >= 0 and <= 240 &&
                saved.Remaining >= TimeSpan.Zero && saved.Remaining <= TimeSpan.FromMinutes(saved.Planned) &&
                saved.Banked >= TimeSpan.Zero && saved.Banked <= TimeSpan.FromDays(1))
                focus = saved;
        } catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) {
            SetWebsiteSyncStatus("专注设置读取失败：" + ex.Message);
        }
        focusTimer.Tick += (_, _) => RefreshFocus();
        Closed += (_, _) => focusTimer.Stop();
        RefreshFocus();
        focusTimer.Start();
    }

    private void AttachFocus(GlassTodoView view)
    {
        view.EnableFocus(step => ChangeFocus((state, _) => state.Adjust(step)),
            () => ChangeFocus((state, now) => state.Start(now)),
            () => ChangeFocus((state, now) => state.Again(now)),
            () => ChangeFocus((state, now) => state.Started.HasValue ? state.Pause(now) : state.Resume(now)),
            () => ChangeFocus((state, now) => state.End(now)),
            sound => ChangeFocus((state, _) => state with { Sound = sound }));
        view.DisplayFocus(focus, FocusClock.GetUtcNow(), focusFinished);
    }

    private void ChangeFocus(Func<FocusSession, DateTimeOffset, FocusSession> change)
    {
        var now = FocusClock.GetUtcNow();
        if (!focus.Expired(now)) {
            focus = change(focus, now);
            focusFinished = false;
            SaveFocus();
        }
        RefreshFocus();
    }

    private void SaveFocus()
    {
        try { SaveSystem("focus.json", focus); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            SetWebsiteSyncStatus("专注记录保存失败：" + ex.Message);
        }
    }

    private void RefreshFocus()
    {
        var now = FocusClock.GetUtcNow();
        if (focus.Expired(now)) {
            focus = focus.End(now);
            focusFinished = true;
            SaveFocus();
            try {
                var doc = new Windows.Data.Xml.Dom.XmlDocument();
                doc.LoadXml(FocusNotification(focus.Planned, focus.Sound).ToString());
                ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName).Show(new ToastNotification(doc) { Tag = "widget-focus" });
            } catch (Exception ex) {
                SetWebsiteSyncStatus("专注结束，Windows 通知暂不可用：" + ex.Message);
            }
        }
        if (stickyWindow?.Content is GlassTodoView view) view.DisplayFocus(focus, now, focusFinished);
        var interval = focus.Started.HasValue ? TimeSpan.FromSeconds(1) : TimeSpan.FromMinutes(1);
        if (focusTimer.Interval != interval) focusTimer.Interval = interval;
    }

    internal static XElement FocusNotification(int minutes, bool sound) =>
        new("toast", new XElement("visual", new XElement("binding", new XAttribute("template", "ToastGeneric"),
            new XElement("text", "专注结束"), new XElement("text", $"已完成 {minutes} 分钟专注。"))),
            new XElement("audio", sound ? new XAttribute("src", "ms-winsoundevent:Notification.Default") : new XAttribute("silent", "true")));
}
#endif
