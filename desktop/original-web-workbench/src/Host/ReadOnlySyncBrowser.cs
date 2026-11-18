#if DESKTOP_READ_ONLY_SYNC_CANDIDATE
using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

internal sealed class ReadOnlySyncBrowser(CoreWebView2 core, CoreWebView2Environment environment,
    ReadOnlySyncTransport transport, Func<CancellationToken, Task<WebsiteReviewReceipt>> downloadReview) : IDisposable
{
    internal const string StartUrl = "https://haoduoyu.readonly-sync.invalid/";
    private const string SecurityHeaders = "Content-Security-Policy: default-src 'none'; script-src 'self'; " +
        "style-src 'unsafe-inline'; connect-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'\r\n" +
        "X-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\n";
    private readonly CancellationTokenSource stop = new();
    private bool busy;
    private bool disposed;

    internal void Start()
    {
        var settings = core.Settings;
        settings.IsWebMessageEnabled = true;
        settings.AreHostObjectsAllowed = false;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != StartUrl;
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => {
            e.State = CoreWebView2PermissionState.Deny; e.SavesInProfile = false; e.Handled = true;
        };
        core.ServerCertificateErrorDetected += (_, e) => e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        core.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        core.ClientCertificateRequested += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += ServeResource;
        core.WebMessageReceived += ReadRequest;
        core.Navigate(StartUrl);
    }

    private void ServeResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        e.Response = e.Request.Method == "GET" ? e.Request.Uri switch {
            StartUrl => Resource("ReadOnlySyncHtml", "text/html; charset=utf-8"),
            StartUrl + "sync.js" => Resource("ReadOnlySyncJs", "text/javascript; charset=utf-8"),
            _ => Denied()
        } : Denied();
    }

    private CoreWebView2WebResourceResponse Resource(string name, string contentType)
    {
        var stream = typeof(ReadOnlySyncBrowser).Assembly.GetManifestResourceStream(name);
        return stream is null ? Denied() : environment.CreateWebResourceResponse(stream, 200, "OK",
            "Content-Type: " + contentType + "\r\n" + SecurityHeaders);
    }

    private CoreWebView2WebResourceResponse Denied() =>
        environment.CreateWebResourceResponse(Stream.Null, 403, "Denied", SecurityHeaders);

    private async void ReadRequest(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (disposed || core.Source != StartUrl || e.Source != StartUrl || e.WebMessageAsJson.Length > 256) return;
        int id;
        string path;
        try
        {
            using var json = JsonDocument.Parse(e.WebMessageAsJson);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("id", out var requestId) || requestId.ValueKind != JsonValueKind.Number ||
                !requestId.TryGetInt32(out id) || id < 1 ||
                !root.TryGetProperty("path", out var rawPath) || rawPath.ValueKind != JsonValueKind.String ||
                rawPath.GetString() is not { } url) return;
            path = url;
        }
        catch (JsonException) { return; }

        if (busy) { Reply(id, new { error = new { code = "OFFLINE_SYNC_BUSY" } }); return; }
        busy = true;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            if (path == "/desktop/download-v-review")
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(3));
                var result = await downloadReview(deadline.Token);
                Reply(id, new { value = new {rows = result.Rows, revision = result.Revision} });
            }
            else
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(25));
                Reply(id, await transport.ReadAsync(path, deadline.Token));
            }
        }
        catch (WebsiteReadException error) { Reply(id, new { error = new {code = error.Message, status = error.Status} }); }
        catch (TodoImportException error) { Reply(id, new { error = new {code = error.Code} }); }
        catch (OperationCanceledException) { Reply(id, new { error = new { code = "NETWORK_UNAVAILABLE" } }); }
        catch (Exception) { Reply(id, new { error = new { code = "DESKTOP_SYNC_FAILED" } }); }
        finally { busy = false; }
    }

    private void Reply(int id, object response)
    {
        if (disposed) return;
        try
        {
            if (core.Source == StartUrl) core.PostWebMessageAsJson(JsonSerializer.Serialize(new { id, response }));
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stop.Cancel();
        core.WebMessageReceived -= ReadRequest;
        core.WebResourceRequested -= ServeResource;
        stop.Dispose();
    }
}
#endif
