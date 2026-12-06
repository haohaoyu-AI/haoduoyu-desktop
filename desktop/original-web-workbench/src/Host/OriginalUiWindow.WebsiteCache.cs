#if DESKTOP_PRODUCTION
using System.IO;
using System.Text.Json;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private string LastWebsiteVersion => Path.Combine(Path.GetDirectoryName(profileDirectory)!,"上次网站版本.txt");
    private static bool IsShellVersion(string? value) => value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private string? cachedNavigation;
    private byte[]? cachedIndex;

    private void InstallCachedNavigation(CoreWebView2 core, CoreWebView2Environment environment)
    {
        // SW navigations always select its active version. Only this one native button may open an
        // index from the last successful version. That index already pins all assets by __shell.
        core.AddWebResourceRequestedFilter(WebsiteHome+"__desktop-cache/*",CoreWebView2WebResourceContext.Document);
        core.WebResourceRequested+=(_,e)=>{
            if(!e.Request.Uri.StartsWith(WebsiteHome+"__desktop-cache/",StringComparison.Ordinal))return;
            if(e.Request.Uri!=cachedNavigation || cachedIndex==null || e.Request.Method!="GET") { e.Response=Denied(environment);return; }
            e.Response=environment.CreateWebResourceResponse(new MemoryStream(cachedIndex,false),200,"OK",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-src 'none'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'");
            cachedIndex=null;
        };
    }

    private async Task<bool> NavigateLastCacheAsync(int? generation=null)
    {
        FileSystemTrust.RejectLinksInExistingPath(LastWebsiteVersion);
        if(!File.Exists(LastWebsiteVersion))return false;
        var version=File.ReadAllText(LastWebsiteVersion);
        if(!IsShellVersion(version))return false;
        var names=await Core.CallDevToolsProtocolMethodAsync("CacheStorage.requestCacheNames",
            """{"securityOrigin":"https://haoduoyu.xyz"}""");
        using var list=JsonDocument.Parse(names);
        foreach(var cache in list.RootElement.GetProperty("caches").EnumerateArray()){
            if(cache.GetProperty("cacheName").GetString()!="haoduoyu-shell-v1-"+version)continue;
            var raw=await Core.CallDevToolsProtocolMethodAsync("CacheStorage.requestCachedResponse",JsonSerializer.Serialize(new {
                cacheId=cache.GetProperty("cacheId").GetString(),requestURL=WebsiteHome,requestHeaders=Array.Empty<object>()}));
            using var response=JsonDocument.Parse(raw);
            var index=Convert.FromBase64String(response.RootElement.GetProperty("response").GetProperty("body").GetString()!);
            if(!System.Text.Encoding.UTF8.GetString(index).Contains("name=\"haoduoyu-shell-version\" content=\""+version+"\"",StringComparison.Ordinal))return false;
            if(surfaceClosed || websiteReady || generation.HasValue && generation!=websiteGeneration)return false;
            cachedIndex=index;
            cachedNavigation=WebsiteHome+"__desktop-cache/"+Guid.NewGuid().ToString("N");
            Core.Navigate(cachedNavigation);
            return true;
        }
        return false;
    }
    private async Task RememberWebsiteVersion(int generation)
    {
        var raw=await Core.ExecuteScriptAsync("document.querySelector('meta[name=haoduoyu-shell-version]')?.content");
        var version=JsonSerializer.Deserialize<string>(raw);
        if(!IsShellVersion(version) || generation!=websiteGeneration || surfaceClosed)return;
        FileSystemTrust.RejectLinksInExistingPath(LastWebsiteVersion);
        File.WriteAllText(LastWebsiteVersion+".tmp",version);
        File.Move(LastWebsiteVersion+".tmp",LastWebsiteVersion,true);
    }
}
#endif
