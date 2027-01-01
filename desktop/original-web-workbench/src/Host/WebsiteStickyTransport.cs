#if DESKTOP_PRODUCTION && DESKTOP_NATIVE_STICKY_CANDIDATE
using System.Text.Json;
using Haoduoyu.NativeSticky;

namespace Haoduoyu.OriginalUi;

internal sealed partial class OriginalUiWindow
{
    private sealed class WebsiteStickyTransport(OriginalUiWindow window) : ILocalTodoTransport
    {
        public string WorkspaceToken => window.profileDirectory + "|public";
        public async Task<JsonElement> CallAsync(string path, string method, JsonElement? body, CancellationToken cancellation)
        {
            try {return await Send(path,method,body,cancellation);}
            catch(WebsiteRequestException ex) when(ex.Status==401 && ex.Code=="LOGIN_REQUIRED"){
                throw new LocalTodoApiException("LOGIN_REQUIRED",localNotSaved:true);
            }
        }
        private Task<JsonElement> Send(string path, string method, JsonElement? body, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (method == "PUT" && body is {} note && path.StartsWith("/note-entries/", StringComparison.Ordinal) &&
                Guid.TryParseExact(path["/note-entries/".Length..], "D", out var noteId))
                return window.SubmitWidgetNoteAsync(noteId, note);
            if (!window.WidgetDocument()) throw new LocalTodoApiException("NOT_SENT", true);
            if (method == "GET" && path.StartsWith("/todos?date=", StringComparison.Ordinal))
                return window.ReadWidgetRows(path[12..]);
            if (method == "GET" && path == "/note-entries/labels") return window.WebsiteCallAsync("labels", null);
            if (method == "POST" && path == "/note-entries/labels" && body is {} labelValue) return window.WebsiteCallAsync("createLabel", labelValue);
            if (method == "GET" && path.StartsWith("/note-entries?date=", StringComparison.Ordinal))
            {
                var values = path[19..].Split("&category=");
                return window.ReadWidgetRows(values[0], values[1]);
            }
            if (body is not {} value) throw new LocalTodoApiException("NOT_SENT", true);
            if (method == "POST" && path == "/todos") return window.WebsiteCallAsync("createTodo", value);
            var parts = path.Trim('/').Split('/');
            if (parts.Length < 2 || !Guid.TryParseExact(parts[1], "D", out var id)) throw new LocalTodoApiException("NOT_SENT", true);
            if (parts[0] == "todos" && method == "PATCH")
                return window.WebsiteCallAsync("setCompleted", new { id, completed = value.GetProperty("completed"), version = value.GetProperty("version") });
            if (parts[0] == "todos" && parts.Length == 3 && parts[2] == "count" && method == "POST")
                return window.WebsiteCallAsync("increment", new { id, date = DateTime.UtcNow.AddHours(8).ToString("yyyy-MM-dd"), version = value.GetProperty("version") });
            throw new LocalTodoApiException("NOT_SENT", true);
        }
    }
}
#endif
