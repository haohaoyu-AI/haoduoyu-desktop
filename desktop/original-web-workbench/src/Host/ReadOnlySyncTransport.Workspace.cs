#if DESKTOP_PRODUCTION
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Haoduoyu.OriginalUi;

internal sealed partial class ReadOnlySyncTransport
{
    private const string EntityId = "[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}";
    internal static bool WorkspaceRoute(string method, string path)
    {
        const string date = "[0-9]{4}-[0-9]{2}-[0-9]{2}";
        if (Regex.IsMatch(path,"^/daily-scores\\?(?:date="+date+"|month=[0-9]{4}-[0-9]{2})\\z")) return method=="GET";
        if (Regex.IsMatch(path,"^/daily-scores/"+date+"\\z")) return method=="PUT";
        if (path is "/review/ai?account=V%E5%AD%97" or "/review/ai/tags?account=V%E5%AD%97") return method == "GET";
        if (method == "GET" && path == "/workbench-snapshot/scope") return true;
        if (Regex.IsMatch(path, "^/work-reminders\\?date="+date+"\\z")) return method=="GET";
        if(Regex.IsMatch(path,"^/articles\\?fields=index&limit=100&offset=[0-9]{1,7}\\z") ||
            Regex.IsMatch(path,"^/daily-metrics\\?from="+date+"&to="+date+"\\z") ||
            Regex.IsMatch(path,"^/review/(?:snapshots|reports|notes)\\?account=V%E5%AD%97&offset=[0-9]{1,7}\\z"))return method=="GET";
        if(Regex.IsMatch(path,"^/review/(?:snapshots|reports|notes)/"+EntityId+"\\z"))return method is "GET" or "PATCH" || method=="PUT" && path.StartsWith("/review/notes/",StringComparison.Ordinal);
        if(path=="/ideas")return method=="GET";
        if(path=="/todos"||Regex.IsMatch(path,"^/ideas/"+EntityId+"/todos\\z"))return method=="POST";
        if(Regex.IsMatch(path,"^/todos\\?date="+date+"\\z"))return method=="GET";
        if (path == "/note-entries/labels" || path == "/unscheduled-todos") return method is "GET" or "POST";
        if (Regex.IsMatch(path, "^/diary-titles/"+date+"\\z")) return method is "GET" or "PUT";
        if (Regex.IsMatch(path, "^/note-entries\\?category=(?:life|work)&date="+date+"\\z")) return method == "GET";
        if (Regex.IsMatch(path, "^/note-entries/"+EntityId+"\\z")) return method is "GET" or "PUT" or "DELETE";
        if (Regex.IsMatch(path, "^/unscheduled-todos/"+EntityId+"\\z")) return method is "GET" or "PATCH" or "DELETE";
        if (Regex.IsMatch(path, "^/(?:unscheduled-todos|note-entries)/"+EntityId+"/restore\\z")) return method == "POST";
        if (Regex.IsMatch(path, "^/unscheduled-todos/"+EntityId+"/period\\z")) return method == "PATCH";
        return method == "POST" && Regex.IsMatch(path, "^/unscheduled-todos/"+EntityId+"/(?:move|complete-today)\\z");
    }

    internal async Task<JsonElement> WorkspaceAsync(string scope, string method, string path, JsonElement body, CancellationToken token)
    {
        if (!WorkspaceRoute(method,path)) throw new WebsiteReadException("ROUTE_DENIED",400);
        var current = await ReadVerifiedScopeAsync(token);
        if (path == "/workbench-snapshot/scope") return current;
        if (ReadText(current,"scope_id") != scope) throw new WebsiteReadException("OFFLINE_SCOPE_CHANGED",412);
        var target=path;
        if(path=="/todos" && method=="POST"){
            if(ReadText(current,"write_scope_guard")!=TodoScopeGuard)throw new WebsiteReadException("DESKTOP_SCOPE_GUARD_MISSING",412);
            target="/desktop-sync/v1"+path;
        }
        using var request = new HttpRequestMessage(new HttpMethod(method), Origin+"/api/v1"+target);
        if(target!=path)request.Headers.Add("X-Expected-Workspace-Scope",scope);
        request.Headers.Add("Origin",Origin);
        request.Headers.Add("X-Note-Labels-Version","3");
        request.Headers.Add("X-Note-Labels-Archive","1");
        if (method != "GET") {
            request.Headers.Add("X-Public-Business","1");
            request.Content = new StringContent(body.GetRawText(),Encoding.UTF8,"application/json");
        }
        try
        {
            using var response = await SendAsync(request,token);
            await response.Content.LoadIntoBufferAsync(MaxBytes);
            if ((int)response.StatusCode is 502 or 504)
                throw new WebsiteReadException("NETWORK_UNAVAILABLE", (int)response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            if (!response.IsSuccessStatusCode)
                throw new WebsiteReadException("WORKSPACE_HTTP", (int)response.StatusCode);
            return json.RootElement.GetProperty("data").Clone();
        }
        // The page keeps the edit and retries; it can tell a lost connection from a refusal.
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new WebsiteReadException("NETWORK_UNAVAILABLE"); }
        catch (HttpRequestException) { throw new WebsiteReadException("NETWORK_UNAVAILABLE"); }
        catch (IOException) { throw new WebsiteReadException("NETWORK_UNAVAILABLE"); }
    }
}
#endif
