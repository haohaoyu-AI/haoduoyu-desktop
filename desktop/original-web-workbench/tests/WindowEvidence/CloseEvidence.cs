using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class CloseEvidence
{
    internal static int Run(Application app, AssetCatalog assets, string profile, string directory)
    {
        var code = 1;
        app.Dispatcher.InvokeAsync(async () => {
            try {
                foreach (var page in new[] {"todos", "future", "history", "templates", "notes", "ideas", "ai-reports", "review", "settings",
                                             "stalled-clean", "stalled-edited", "cancel-discard", "local-queue"})
                    await Verify(page);
                code = 0;
            } catch (Exception error) {
                Console.Error.WriteLine(error);
                File.WriteAllText(Path.Combine(directory,"close-error.txt"),error.ToString());
            }
            app.Shutdown(code);
        });
        app.Run();
        return code;

        async Task Verify(string page) {
            var window = new OriginalUiWindow(assets,profile,null,false);
            window.EnableWebsiteSync(new ReadOnlySyncTransport(new NoNetwork()));
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_,_) => closed.TrySetResult();
            window.Show();
            await window.Ready.WaitAsync(TimeSpan.FromSeconds(30));
            var core = window.Core;
            async Task Until(string predicate) {
                for(int n=0;n<100;n++) {
                    if(await core.ExecuteScriptAsync("Boolean("+predicate+")")=="true") return;
                    await Task.Delay(70);
                }
                throw new Exception("Close probe did not reach "+predicate);
            }
            await Until("document.querySelector('#todo-text') && window.haoduoyuDesktopClose");
            if(page is "future" or "history" or "templates") {
                await core.ExecuteScriptAsync($"document.querySelector('[data-action=todo-panel][data-panel={page}]').click()");
                await Until($"document.querySelector('[data-panel={page}][aria-current=page]')");
            } else if(page is "notes" or "ideas" or "ai-reports" or "review" or "settings") {
                await core.ExecuteScriptAsync($"document.querySelector('.nav-item[data-nav={page}]').click()");
                await Until($"document.querySelector('.nav-item.active[data-nav={page}]')");
            }
            await Task.Delay(300);
            var draft = "合成关闭草稿 "+page;
            var drafts = Path.Combine(Path.GetDirectoryName(profile)!,"关窗草稿");
            if(page is "stalled-edited" or "cancel-discard" or "local-queue") {
                await core.ExecuteScriptAsync("document.querySelector('#todo-text').focus()");
                await core.CallDevToolsProtocolMethodAsync("Input.insertText",JsonSerializer.Serialize(new{text=draft}));
                await Until("window.haoduoyuDesktopClose.snapshot().length===1");
                if(page=="local-queue"){
                    await core.ExecuteScriptAsync("document.querySelector('#todo-text').form.requestSubmit()");
                    await Until("window.haoduoyuDesktopClose.snapshot().length===0 && document.querySelector('#todo-items').textContent.includes('合成关闭草稿 local-queue')");
                }
            }
            if(page.StartsWith("stalled",StringComparison.Ordinal)){
                await core.ExecuteScriptAsync("window.haoduoyuLocalLifecycle={requestFlush:()=> 'pending',status:()=> 'pending',resume(){}};");
                // Also stall the first inspect call so the test exercises the last edit held by WPF.
                await core.ExecuteScriptAsync("setTimeout(()=>{const until=performance.now()+2400;while(performance.now()<until){}},1)");
                await Task.Delay(40);
            }
            var answers = page switch {
                "stalled-edited" => new[]{"保存后关闭"}, "cancel-discard" => new[]{"取消","不保存直接关闭"}, _ => Array.Empty<string>()
            };
            int dialogs = 0;
            var timer = new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(50)};
            timer.Tick += (_,_) => {
                var dialog=app.Windows.OfType<Window>().FirstOrDefault(candidate=>candidate.Owner==window&&candidate.Title=="还有未保存的输入");
                if(dialog is null)return;
                var label=dialogs<answers.Length?answers[dialogs]:"不保存直接关闭";
                dialogs++;
                var button=FindButton(dialog,label)??throw new Exception("Missing close option "+label);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start();
            try {
                var elapsed = Stopwatch.StartNew();
                window.Close();
                if(page=="cancel-discard"){
                    await Until("document.querySelector('#todo-text').value.includes('cancel-discard')");
                    for(int i=0;i<50 && (dialogs==0||window.CloseInProgress);i++) await Task.Delay(60);
                    if(!window.IsVisible || dialogs!=1)throw new Exception("Cancel lost the open editor");
                    window.Close();
                }
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(8));
                if(dialogs!=answers.Length)throw new Exception("Unexpected close prompt count "+dialogs+" on "+page);
                if(page=="stalled-clean" && elapsed.ElapsedMilliseconds>2150)throw new Exception("Idle hung page exceeded closing deadline");
                if(page=="stalled-edited" && (!Directory.Exists(drafts)||!Directory.EnumerateFiles(drafts,"*.txt").Any(file=>File.ReadAllText(file).Contains(draft))))
                    throw new Exception("Saved recovery text missing");
                File.AppendAllText(Path.Combine(directory,"close-checks.txt"),$"{page}: OK, {dialogs} dialog(s), {elapsed.ElapsedMilliseconds} ms"+Environment.NewLine);
            } finally {timer.Stop();}
        }
    }
    private static Button? FindButton(DependencyObject parent,string text) {
        if(parent is Button button && Equals(button.Content,text))return button;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
            var found=FindButton(VisualTreeHelper.GetChild(parent,i),text);
            if(found is not null)return found;
        }
        return null;
    }
}
