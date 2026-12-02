#if DESKTOP_PRODUCTION
using System.IO;
using System.Text;
using System.Text.Json;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private string? legacyWarning;
    private string LegacyFolder => Path.Combine(Path.GetDirectoryName(profileDirectory)!, "3.5-3.6 本机旧记录");
    // Use one inert document on the old origin. Never boot its scripts or start either old writer.
    private async Task BackupLegacyAsync(CoreWebView2 core, CoreWebView2Environment env)
    {
        FileSystemTrust.RejectLinksInExistingPath(LegacyFolder);
        if (File.Exists(Path.Combine(LegacyFolder, "清单.json"))) return;
        var staging = LegacyFolder + "." + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        var origin = RequestPolicy.Origin + "/desktop-migration";
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Resource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            e.Response = e.Request.Uri == origin ? env.CreateWebResourceResponse(
                new MemoryStream("<!doctype html><title>正在备份本机旧记录</title>"u8.ToArray()), 200, "OK",
                "Content-Type: text/html; charset=utf-8\r\nContent-Security-Policy: default-src 'none'; frame-ancestors 'none'") : Denied(env);
        }
        void Navigated(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess && core.Source == origin) opened.TrySetResult();
            else opened.TrySetException(new IOException("旧资料页面无法打开。"));
        }
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += Resource;
        core.NavigationCompleted += Navigated;
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Network.setBypassServiceWorker", """{"bypass":true}""");
            core.Navigate(origin);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(20));
            async Task<JsonElement> Read(string expression) {
                var response = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                    JsonSerializer.Serialize(new {expression, awaitPromise = true, returnByValue = true}));
                using var json = JsonDocument.Parse(response);
                if (json.RootElement.TryGetProperty("exceptionDetails", out _)) throw new IOException("旧资料读取失败，原库保留。");
                return json.RootElement.GetProperty("result").GetProperty("value").Clone();
            }
            var stores = await Read("""
                (async()=>{
                  const name='haoduoyu-standalone-local-v1';
                  if (!(await indexedDB.databases()).some(db=>db.name===name)) return [];
                  window.legacyDb=await new Promise((resolve,reject)=>{
                    const r=indexedDB.open(name);r.onsuccess=()=>resolve(r.result);r.onerror=()=>reject(r.error);
                    r.onupgradeneeded=()=>r.transaction.abort();
                  });
                  return Array.from(legacyDb.objectStoreNames);
                })()
                """);
            var counts = new Dictionary<string,int>();
            var index = 0;
            foreach (var item in stores.EnumerateArray()) {
                var store = item.GetString()!;
                // Filenames are native constants, including for unknown stores.
                var filename = store is "entities" or "outbox" or "conflicts" or "meta" ? store : "store-" + index;
                index++;
                using var output = new StreamWriter(Path.Combine(staging, filename + ".jsonl"), false, new UTF8Encoding(false));
                var last = "null";
                int count = 0;
                while (true) {
                    var page = await Read($$"""
                        new Promise((resolve,reject)=>{
                          const store=legacyDb.transaction({{JsonSerializer.Serialize(store)}},'readonly').objectStore({{JsonSerializer.Serialize(store)}});
                          const last={{last}}, rows=[], req=store.openCursor(last===null?null:IDBKeyRange.lowerBound(last,true));
                          req.onerror=()=>reject(req.error);
                          req.onsuccess=()=>{const c=req.result;
                            if(!c || rows.length===16){resolve(rows);return;}
                            rows.push({key:c.primaryKey,value:c.value});c.continue();
                          };
                        })
                        """);
                    foreach (var row in page.EnumerateArray()) {
                        await output.WriteLineAsync(row.GetProperty("value").GetRawText());
                        last = row.GetProperty("key").GetRawText();
                        count++;
                    }
                    if (page.GetArrayLength() < 16) break;
                }
                counts.Add(store, count);
            }
            var storage = await Read("Object.fromEntries(Object.keys(localStorage).map(k=>[k,localStorage.getItem(k)]))");
            await File.WriteAllTextAsync(Path.Combine(staging, "本机编辑草稿.json"), storage.GetRawText());
            if (Directory.Exists(DraftFolder)) {
                FileSystemTrust.RejectLinksInExistingPath(DraftFolder);
                var drafts = Directory.CreateDirectory(Path.Combine(staging, "关窗草稿"));
                foreach (var file in Directory.EnumerateFiles(DraftFolder)) {
                    FileSystemTrust.RejectLinksInExistingPath(file);
                    File.Copy(file, Path.Combine(drafts.FullName, Path.GetFileName(file)));
                }
            }
            await File.WriteAllTextAsync(Path.Combine(staging, "清单.json"), JsonSerializer.Serialize(counts));
            // Preserve a previous incomplete export and publish the newly finished one in its place.
            if (Directory.Exists(LegacyFolder))
                Directory.Move(LegacyFolder, LegacyFolder + ".未完成." + Guid.NewGuid().ToString("N"));
            Directory.Move(staging, LegacyFolder);
        }
        finally {
            core.WebResourceRequested -= Resource;
            core.NavigationCompleted -= Navigated;
            core.RemoveWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            await core.CallDevToolsProtocolMethodAsync("Network.setBypassServiceWorker", """{"bypass":false}""");
        }
    }
}
#endif
