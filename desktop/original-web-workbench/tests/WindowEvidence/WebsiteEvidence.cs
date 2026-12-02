using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;

internal static class WebsiteEvidence
{
    static T? Find<T>(DependencyObject parent, Func<T,bool> match) where T : DependencyObject
    {
        if (parent is T value && match(value)) return value;
        for (var n = 0; n < VisualTreeHelper.GetChildrenCount(parent); n++)
            if (Find(VisualTreeHelper.GetChild(parent, n), match) is T found) return found;
        return null;
    }

    internal static int Run(Application app, AssetCatalog assets, string phase, string evidence)
    {
        if (Dns.GetHostAddresses("haoduoyu.xyz").Any(ip => !IPAddress.IsLoopback(ip))) throw new IOException("Live site is not isolated");
        var profile = FileSystemTrust.PrepareProfile(Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, "live-website-profile"));
        var window = new OriginalUiWindow(assets, profile, Path.Combine(profile,"Recovery"),false);
        // WindowEvidence also builds against the previous installed MSI.
        typeof(OriginalUiWindow).GetProperty("LiveWebsite", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window,true);
        int code = 1;
        window.Loaded += async (_, _) => {
            try {
                if (phase == "website-first-offline") {
                    TextBox? editor = null;
                    for (int n=0;n<150 && editor == null;n++) {
                        await Task.Delay(200);
                        editor = Find<TextBox>(window, box=>box.MaxLength == 500);
                    }
                    if (editor == null) throw new IOException("Bundled offline editor missing: "+window.LastFailure);
                    var folder=Path.Combine(Path.GetDirectoryName(profile)!,"3.5-3.6 本机旧记录");
                    void Check(string file, string expected) {
                        if(!File.ReadAllText(Path.Combine(folder,file)).Contains(expected,StringComparison.Ordinal))throw new IOException("Missing migrated "+expected);
                    }
                    Check("entities.jsonl","synthetic-old-note");Check("outbox.jsonl","synthetic-uncertain");
                    Check("conflicts.jsonl","preserve local");Check("conflicts.jsonl","preserve website");Check("本机编辑草稿.json","synthetic-editor-text");
                    if(!File.Exists(Path.Combine(Path.GetDirectoryName(profile)!,"挂件待确认","dada0000-0000-4000-8000-000000000001.json")))
                        throw new IOException("Historical note not retained in review");
                    editor.Text = "断网首装合成待办";
                    var draft=Path.Combine(Path.GetDirectoryName(profile)!,"断网草稿.json");
                    var bytes=File.ReadAllBytes(draft);
                    using var saved=JsonDocument.Parse(bytes);
                    if(saved.RootElement.GetProperty("Text").GetString()!=editor.Text) throw new IOException("Offline draft differed");
                    // Keep the fixture draft aside while independently measuring a clean site and its SW.
                    File.Move(draft,Path.Combine(evidence,"synthetic-draft.json"),true);
                } else {
                    await window.Ready.WaitAsync(TimeSpan.FromSeconds(45));
                    if (new Uri(window.Core.Source).Host!="haoduoyu.xyz") throw new IOException("Wrong top-level origin");
                    async Task<JsonElement> Evaluate(string expression) {
                        var raw=await window.Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                            JsonSerializer.Serialize(new {expression,awaitPromise=true,returnByValue=true}));
                        using var json=JsonDocument.Parse(raw);
                        if(json.RootElement.TryGetProperty("exceptionDetails",out var error))throw new IOException(error.ToString());
                        return json.RootElement.GetProperty("result").GetProperty("value").Clone();
                    }
                    var version=(await Evaluate("document.querySelector('meta[name=haoduoyu-shell-version]').content")).GetString();
                    var oldVersion=Path.Combine(evidence,"website-A.txt");
                    if(phase=="website-online"){
                        await Evaluate("(async()=>{await navigator.serviceWorker.ready;return true})()");
                        File.WriteAllText(oldVersion,version);
                    }
                    if(phase=="website-offline-reopen" && version!=File.ReadAllText(oldVersion))throw new IOException("Offline shell changed");
                    if(phase=="website-refresh"){
                        if(!(await Evaluate("fetch('/api/v1/auth/me').then(r=>r.ok)")).GetBoolean())throw new IOException("Still offline");
                        window.Core.Reload();
                        await Task.Delay(1500);
                        if(!(await Evaluate("!!document.querySelector('.shell[data-user] #main')")).GetBoolean())throw new IOException("Refresh failed");
                    }
                    if(phase=="website-update-check")
                        await Evaluate("(async()=>{const r=await navigator.serviceWorker.ready;await r.update();for(let n=0;n<100&&r.installing;n++)await new Promise(f=>setTimeout(f,100));return true})()");
                    if(phase=="website-updated"){
                        if(version==File.ReadAllText(oldVersion))throw new IOException("Restart still shows the previous site");
                        if(!(await Evaluate("window.haoduoyuDesktop?.version===1")).GetBoolean())throw new IOException("Desktop bridge unavailable");
                        await WebsiteParity.Compare(window.Core,evidence);
                    }
                    await using var image=File.Create(Path.Combine(evidence,phase+".png"));
                    await window.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
                }
                File.WriteAllText(Path.Combine(evidence,phase+".txt"),"通过 "+phase);
                code=0;
            } catch(Exception e){ File.WriteAllText(Path.Combine(evidence,phase+"-error.txt"),e.ToString());Console.Error.WriteLine(e); }
            typeof(OriginalUiWindow).GetField("closeAuthorized", BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,true);
            window.Close();
            app.Shutdown(code);
        };
        window.Show();
        app.Run();
        return code;
    }
}
