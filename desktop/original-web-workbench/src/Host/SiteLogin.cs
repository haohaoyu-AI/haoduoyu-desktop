using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// 网站打开登录（LOGIN_REQUIRED=1）以后，没登录的请求一律回 401 LOGIN_REQUIRED。
/// 电脑端自己发的网站请求（录音整理、录音库、语音转写、AI 密钥）碰到这个 401，就借窗口里网站页面的登录再发一次，之后都带上。
/// 网站还公开的时候什么也不带，跟以前一样；网站退回公开模式时（带着登录的写入回 403 CSRF）自动不再带。
/// </summary>
internal static class SiteLogin
{
    internal const string CookieName = "matrix_session";
    private static int required;
    internal static Action? Rejected {get;set;}
    internal static long RecordingEpoch=0;
    internal static Action<long>? RecordingRejected {get;set;}

    /// <summary>主窗口提供：读窗口里网站页面的 cookie，返回 Cookie 请求头；没登录、读不到时返回 null。</summary>
    internal static Func<Task<string?>>? Cookies { get; set; }

    /// <summary>见过 401 LOGIN_REQUIRED 以后为 true：之后的网站请求一开始就带上登录，不用每次先被拒一回。</summary>
    internal static bool Required
    {
        get => Volatile.Read(ref required) == 1;
        set => Volatile.Write(ref required, value ? 1 : 0);
    }

    internal static bool Applies(Uri? uri) =>
        uri is not null && uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort && uri.IdnHost == "haoduoyu.xyz" &&
        uri.UserInfo.Length == 0 && uri.AbsolutePath.StartsWith("/api/v1/", StringComparison.Ordinal);

    /// <summary>只取网站登录那一个 cookie。值里有分号、空白、控制字符这类不该有的字，就当没登录。</summary>
    internal static string? Header(IEnumerable<(string Name, string Value)> cookies)
    {
        foreach (var (name, value) in cookies)
            if (name == CookieName && value.Length is > 0 and <= 4096 &&
                value.All(c => c is > ' ' and < '\u007f' and not (';' or ',' or '"' or '\\')))
                return name + "=" + value;
        return null;
    }
}

/// <summary>
/// 包在电脑端访问网站的 HttpClient 外面，只管 https://haoduoyu.xyz/api/v1/ 的请求，别的（谷歌云端硬盘等）原样放过。
/// 被 401 LOGIN_REQUIRED 拒掉的请求在网站那边什么也没做，带上登录再发一次是安全的。
/// </summary>
internal sealed class SiteLoginHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private const int MaxErrorBytes = 64 * 1024;
    internal static TimeSpan CookieWait { get; set; } = TimeSpan.FromSeconds(5);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!SiteLogin.Applies(request.RequestUri)) return await base.SendAsync(request, cancellationToken);
        if(request.Headers.TryGetValues("X-Recording-Owner",out var owners))
            return await SendOwned(request,owners.Single(),cancellationToken);
        // 可能要再发一次，请求内容先留在内存里（录音段、文字本来就在内存里）。
        if (request.Content is not null) await request.Content.LoadIntoBufferAsync();
        long epoch=Interlocked.Read(ref SiteLogin.RecordingEpoch);
        bool tried = SiteLogin.Required;
        bool attached = tried && await Attach(request, cancellationToken);
        var response = await base.SendAsync(request, cancellationToken);
        if (!tried && await ErrorCode(response, HttpStatusCode.Unauthorized, cancellationToken) == "LOGIN_REQUIRED")
        {
            SiteLogin.Required = true;
            if (!await Attach(request, cancellationToken)) return response;
            response.Dispose();
            response = await base.SendAsync(request, cancellationToken);
            attached = true;
        }
        if (attached && await ErrorCode(response, HttpStatusCode.Unauthorized, cancellationToken) == "LOGIN_REQUIRED" && epoch==Interlocked.Read(ref SiteLogin.RecordingEpoch))
            SiteLogin.Rejected?.Invoke();
        if (attached && await ErrorCode(response, HttpStatusCode.Forbidden, cancellationToken) == "CSRF")
        {
            // 网站退回公开模式：登录又算主人本人，写入要页面上的安全码。不带登录，照以前那样再发一次。
            SiteLogin.Required = false;
            request.Headers.Remove("Cookie");
            response.Dispose();
            return await base.SendAsync(request, cancellationToken);
        }
        return response;
    }

    // Never retry personal content anonymously. Pin the exact same cookie to the identity
    // check and the write, including recording/process and note-entries (no server owner guard).
    private async Task<HttpResponseMessage> SendOwned(HttpRequestMessage request,string owner,CancellationToken cancel)
    {
        long epoch=Interlocked.Read(ref SiteLogin.RecordingEpoch);
        void Current(){
            cancel.ThrowIfCancellationRequested();
            if(epoch!=Interlocked.Read(ref SiteLogin.RecordingEpoch))throw new OperationCanceledException();
        }
        HttpResponseMessage Reject(){
            Current();
            SiteLogin.RecordingRejected?.Invoke(epoch);
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }
        Current();
        if(!await Attach(request,cancel))return Reject();
        string cookie=request.Headers.GetValues("Cookie").Single();
        if(!await VerifiedOwner(cookie,owner,cancel))return Reject();
        Current();
        var response=await base.SendAsync(request,cancel);
        try{
            Current();
            if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden){
                // An older site may require authorization even for unknown routes.
                // Only the capability GET gets a second identity check. Never retry
                // the denied request or use that denial as a grant to the library.
                bool flag=request.Method==HttpMethod.Get && request.RequestUri!.PathAndQuery=="/api/v1/recordings/enabled";
                bool expired=!flag || !await VerifiedOwner(cookie,owner,cancel);
                Current();
                if(expired)SiteLogin.RecordingRejected?.Invoke(epoch);
            }
            return response;
        }catch{response.Dispose();throw;}
    }

    private async Task<bool> VerifiedOwner(string cookie,string owner,CancellationToken cancel)
    {
        using var check=new HttpRequestMessage(HttpMethod.Get,"https://haoduoyu.xyz/api/v1/auth/me");
        check.Headers.CacheControl=new(){NoStore=true};
        check.Headers.TryAddWithoutValidation("Cookie",cookie);
        using var identity=await base.SendAsync(check,cancel);
        if(identity.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)return false;
        identity.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await identity.Content.ReadAsStringAsync(cancel));
        return doc.RootElement.TryGetProperty("data",out var data) &&
            data.TryGetProperty("login",out var login) && login.ValueKind==JsonValueKind.True &&
            data.TryGetProperty("recordingScope",out var scope) && scope.GetString()==owner;
    }

    private static async Task<bool> Attach(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove("Cookie");
        if (SiteLogin.Cookies is not { } source) return false;
        string? cookie;
        try { cookie = await source().WaitAsync(CookieWait, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        // 窗口关了、页面还没准备好、一时读不到：当作没登录，请求照常回 401，调用方按原来的办法留着等下次。
        catch (Exception) { cookie = null; }
        if (cookie is null) return false;
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        return true;
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage response, HttpStatusCode status, CancellationToken cancellationToken)
    {
        if (response.StatusCode != status || response.Content.Headers.ContentLength is > MaxErrorBytes) return null;
        try
        {
            await response.Content.LoadIntoBufferAsync(MaxErrorBytes);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException or InvalidOperationException) { return null; }
    }
}
