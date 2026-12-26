using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private record EditorDraft([property:JsonPropertyName("page")] string Page,
        [property:JsonPropertyName("label")] string Label, [property:JsonPropertyName("text")] string Text,
        [property:JsonPropertyName("journaled")] bool Journaled);
    private EditorDraft[] lastEdits = [];
    private string DraftFolder => Path.Combine(Path.GetDirectoryName(profileDirectory)!, "关窗草稿");
    private static readonly TimeSpan CloseDeadline = TimeSpan.FromMilliseconds(1500);

    private void ConnectCloseState(CoreWebView2 core)
    {
        core.WebMessageReceived += (_, e) => {
            if (!RequestPolicy.IsDocumentNavigation(e.Source) || e.Source != core.Source) return;
            var raw = e.WebMessageAsJson;
            if (raw == "\"app-open-close-drafts\"") {
                try {
                    FileSystemTrust.RejectLinksInExistingPath(DraftFolder);
                    Directory.CreateDirectory(DraftFolder);
                    Process.Start(new ProcessStartInfo(DraftFolder) { UseShellExecute = true });
                } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
                    MessageBox.Show(this, error.Message, "无法打开关窗草稿");
                }
            } else if (raw.StartsWith("[\"app-edit-state\",", StringComparison.Ordinal)) {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.GetArrayLength() == 2) ReadEditedFields(doc.RootElement[1]);
            }
        };
    }

    private void ReadEditedFields(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array) return;
        try {
            var fields = array.Deserialize<EditorDraft[]>();
            if (fields is not null && fields.All(field => field?.Text is not null)) lastEdits = fields;
        } catch (JsonException) { }
    }

    private async Task InspectEdits(CancellationToken token)
    {
        var json = await Core.ExecuteScriptAsync(LiveWebsite ? "window.haoduoyuDesktop?.snapshot()" : "window.haoduoyuDesktopClose?.snapshot()").WaitAsync(token);
        using var doc = JsonDocument.Parse(json);
        ReadEditedFields(doc.RootElement);
    }

    private async Task<bool> FlushLocalEdits(string id, CancellationToken token)
    {
#if DESKTOP_PRODUCTION
        if (LiveWebsite)
        {
            await WebsiteCallAsync("flushDrafts", null).WaitAsync(token);
            return true;
        }
#endif
        var result = await Core.ExecuteScriptAsync($"window.haoduoyuLocalLifecycle?.requestFlush('{id}')").WaitAsync(token);
        while (result == "\"pending\"") {
            await Task.Delay(40, token);
            result = await Core.ExecuteScriptAsync($"window.haoduoyuLocalLifecycle?.status('{id}')").WaitAsync(token);
        }
        return result == "\"complete\"";
    }

    private void RevealForCloseQuestion()
    {
        if (IsVisible && !loadingOffscreen) return;
#if DESKTOP_PRODUCTION
        ShowWorkspace();
#else
        Show();
#endif
    }

    private async Task AuthorizeWindowClose()
    {
#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
        await StopHistoryDownloads();
        if(widgetRecorder!=null) await widgetRecorder.Shutdown();
        // Dispose the reader while its parent HWND and the main WebView are still alive.
        if(recordingPage!=null)CloseRecordings();
#else
        await Task.CompletedTask;
#endif
        closeAuthorized = true;
        _ = Dispatcher.InvokeAsync(Close);
    }

    private async Task CloseWorkbenchAsync()
    {
        if (flushingClose) return;
        flushingClose = true;
        var id = Guid.NewGuid().ToString("N");
        var flushStarted = false;
        try {
            using var deadline = new CancellationTokenSource(CloseDeadline);
            var initialFlushConfirmed = false;
            try {
                if (!failed) await InspectEdits(deadline.Token);
                if (!failed && lastEdits.Length == 0) {
                    flushStarted = true;
                    initialFlushConfirmed = await FlushLocalEdits(id, deadline.Token);
                }
            } catch (Exception ex) { CloseFailure = ex.Message; }
            if (lastEdits.Length == 0) {
#if DESKTOP_PRODUCTION
                if(LiveWebsite && websiteReady && !initialFlushConfirmed) {
                    RevealForCloseQuestion();
                    if(MessageBox.Show(this,"网站未确认草稿已保存。仍要退出吗？","关窗草稿",
                        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                }
#endif
                await AuthorizeWindowClose(); return;
            }

            // Closing the widget of a widget-only session can land here with the workbench hidden.
            // Never ask (or stay open) out of sight: a refused close would leave an invisible process.
            RevealForCloseQuestion();
            var choice = CloseDraftDialog.Choose(this);
            if (choice == CloseDraftChoice.Cancel) return;
            if (choice == CloseDraftChoice.Save) {
                // Keep the native snapshot across slow, failed or unreachable page storage.
                var saved = lastEdits.ToArray();
                using var saveDeadline = new CancellationTokenSource(CloseDeadline);
                var flushed = false;
                try {
                    flushStarted = true;
                    if (!failed) flushed = await FlushLocalEdits(id, saveDeadline.Token);
                } catch (Exception ex) { CloseFailure = ex.Message; }
                var recovery = flushed ? saved.Where(field => !field.Journaled).ToArray() : saved;
                if (recovery.Length > 0) {
                    FileSystemTrust.RejectLinksInExistingPath(DraftFolder);
                    Directory.CreateDirectory(DraftFolder);
                    var path = Path.Combine(DraftFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + id + ".txt");
                    var text = string.Join(Environment.NewLine + Environment.NewLine,
                        recovery.Select(field => field.Page + " · " + field.Label + Environment.NewLine + field.Text));
                    await File.WriteAllTextAsync(path + ".tmp", text, Encoding.UTF8);
                    File.Move(path + ".tmp", path);
                }
            }
            await AuthorizeWindowClose();
        } catch (Exception ex) {
            CloseFailure = ex.Message;
            RevealForCloseQuestion();
            MessageBox.Show(this, "未能写入关窗草稿，编辑仍然打开。\n" + ex.Message, "本机保存失败");
        } finally {
            if (!closeAuthorized && flushStarted) {
                try { await Core.ExecuteScriptAsync($"window.haoduoyuLocalLifecycle?.resume('{id}')").WaitAsync(TimeSpan.FromMilliseconds(200)); }
                catch (Exception) { }
            }
            flushingClose = false;
        }
    }
}

internal enum CloseDraftChoice { Cancel, Save, Discard }

internal static class CloseDraftDialog
{
    internal static CloseDraftChoice Choose(Window owner)
    {
        var choice = CloseDraftChoice.Cancel;
        var dialog = new Window {
            Owner = owner, Title = "还有未保存的输入", ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = new Thickness(20), MaxWidth = 460 };
        panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = "保存后可以继续编辑。页面暂时无法保存时，原文会存入 Windows 设置里的「关窗草稿」。已经保存在本机的记录会保留。" });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0) };
        foreach (var (label, action) in new[] { ("保存后关闭", CloseDraftChoice.Save),
                     ("不保存直接关闭", CloseDraftChoice.Discard), ("取消", CloseDraftChoice.Cancel) }) {
            var button = new Button { Content = label, Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4),
                IsDefault = action == CloseDraftChoice.Save, IsCancel = action == CloseDraftChoice.Cancel };
            button.Click += (_, _) => { choice = action; dialog.Close(); };
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.ShowDialog();
        return choice;
    }
}
