#if DESKTOP_READ_ONLY_SYNC_CANDIDATE || DESKTOP_PRODUCTION
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Haoduoyu.OriginalUi;

/// <summary>How website requests reach the internet: the signed-in user's Windows proxy settings
/// (manual proxy, PAC script or automatic detection), one proxy the owner typed, or none.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProxyMode>))]
internal enum ProxyMode { System, Manual, None }

internal sealed record ProxyChoice(ProxyMode Mode = ProxyMode.System, string? Address = null)
{
    internal static ProxyChoice Default { get; } = new();

    /// <summary>Accepts what people copy from a proxy app: <c>127.0.0.1:7890</c>,
    /// <c>http://127.0.0.1:7890</c> or <c>socks5://127.0.0.1:7891</c>.</summary>
    internal static bool TryParseAddress(string? text, [NotNullWhen(true)] out Uri? proxy)
    {
        proxy = null;
        var value = text?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > 200 || value.Any(char.IsWhiteSpace)) return false;
        if (!value.Contains("://", StringComparison.Ordinal)) value = "http://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("http" or "socks4" or "socks4a" or "socks5") || parsed.IsDefaultPort && parsed.Scheme != "http" ||
            parsed.UserInfo.Length > 0 || parsed.AbsolutePath is not ("/" or "") || parsed.Query.Length > 0 || parsed.Fragment.Length > 0 ||
            string.IsNullOrEmpty(parsed.Host)) return false;
        proxy = new Uri(parsed.GetLeftPart(UriPartial.Authority));
        return true;
    }

    /// <summary>A manual choice keeps only a valid proxy address; the other modes carry none.</summary>
    internal ProxyChoice Normalized() => Mode switch
    {
        ProxyMode.Manual => TryParseAddress(Address, out var uri) ? this with { Address = uri.AbsoluteUri.TrimEnd('/') } : Default,
        ProxyMode.None => new ProxyChoice(ProxyMode.None),
        _ => Default,
    };
}

/// <summary>Retry delays after consecutive failed sync rounds: 2 s, 5 s, 15 s, 30 s, then every minute.</summary>
internal static class RetrySchedule
{
    private static readonly int[] Seconds = [2, 5, 15, 30, 60];
    internal static TimeSpan After(int failures) =>
        TimeSpan.FromSeconds(Seconds[Math.Clamp(failures - 1, 0, Seconds.Length - 1)]);
}

/// <summary>
/// The Windows proxy for each request, read when it is needed instead of once per process. A VPN or
/// proxy app switched on (or off) after the workbench started is used within seconds, without a restart.
/// Static WinINet settings, the bypass list, a PAC address and automatic detection are all honoured.
/// </summary>
internal sealed class WindowsSystemProxy : IWebProxy, IDisposable
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(20);
    private readonly Lock gate = new();
    private readonly Dictionary<string, (DateTime At, Uri? Proxy)> cache = new(StringComparer.OrdinalIgnoreCase);
    private IntPtr session;
    private bool disposed;
    public ICredentials? Credentials { get; set; }

    public Uri? GetProxy(Uri destination) => Resolve(destination);
    public bool IsBypassed(Uri host) => Resolve(host) is null;

    /// <summary>Forget earlier answers, for example after a network or VPN change.</summary>
    internal void Invalidate() { lock (gate) cache.Clear(); }

    private Uri? Resolve(Uri destination)
    {
        var key = destination.Scheme + "://" + destination.Authority;
        lock (gate)
        {
            if (cache.TryGetValue(key, out var known) && DateTime.UtcNow - known.At < Fresh) return known.Proxy;
        }
        Uri? proxy;
        try { proxy = Lookup(destination); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ExternalException or UriFormatException)
        { proxy = null; }
        lock (gate) cache[key] = (DateTime.UtcNow, proxy);
        return proxy;
    }

    private Uri? Lookup(Uri destination)
    {
        var config = new IeProxyConfig();
        if (!OperatingSystem.IsWindows() || !WinHttpGetIEProxyConfigForCurrentUser(ref config)) return null;
        try
        {
            var pac = Marshal.PtrToStringUni(config.AutoConfigUrl);
            var manual = Marshal.PtrToStringUni(config.Proxy);
            var bypass = Marshal.PtrToStringUni(config.ProxyBypass);
            if ((config.AutoDetect || !string.IsNullOrEmpty(pac)) && Automatic(destination, config.AutoDetect, pac, out var found))
                return found;
            if (string.IsNullOrEmpty(manual) || Bypassed(destination, bypass)) return null;
            return PickStatic(manual, destination);
        }
        finally
        {
            Free(config.AutoConfigUrl); Free(config.Proxy); Free(config.ProxyBypass);
        }
    }

    /// <summary>Evaluate the PAC script or WPAD answer. Returns false when neither produced an answer,
    /// so the static settings still apply (the same order Windows uses).</summary>
    private bool Automatic(Uri destination, bool detect, string? pac, out Uri? proxy)
    {
        proxy = null;
        IntPtr handle;
        lock (gate)
        {
            if (disposed) return false;
            if (session == IntPtr.Zero)
            {
                session = WinHttpOpen("Haoduoyu", 1 /* NO_PROXY */, null, null, 0);
                if (session == IntPtr.Zero) return false;
                WinHttpSetTimeouts(session, 4000, 4000, 4000, 4000);
            }
            handle = session;
        }
        var options = new AutoProxyOptions
        {
            Flags = (detect ? 1u : 0u) | (string.IsNullOrEmpty(pac) ? 0u : 2u),
            AutoDetectFlags = detect ? 3u /* DHCP | DNS_A */ : 0u,
            AutoConfigUrl = string.IsNullOrEmpty(pac) ? null : pac,
            AutoLogonIfChallenged = true,
        };
        if (!WinHttpGetProxyForUrl(handle, destination.AbsoluteUri, ref options, out var info)) return false;
        try
        {
            if (info.AccessType != 3 /* NAMED_PROXY */) return true; // PAC said DIRECT.
            var list = Marshal.PtrToStringUni(info.Proxy);
            proxy = string.IsNullOrWhiteSpace(list) ? null : PickStatic(list, destination);
            return true;
        }
        finally { Free(info.Proxy); Free(info.ProxyBypass); }
    }

    /// <summary>WinINet's manual proxy text: <c>host:port</c>, or per-scheme entries such as
    /// <c>http=host:port;https=host:port;socks=host:port</c>. A PAC answer is a list of <c>host:port</c>.</summary>
    internal static Uri? PickStatic(string text, Uri destination)
    {
        string? generic = null, http = null, https = null, socks = null;
        foreach (var raw in text.Split([';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = raw.IndexOf('=');
            if (equals < 0) { generic ??= raw; continue; }
            var scheme = raw[..equals].Trim().ToLowerInvariant();
            var value = raw[(equals + 1)..].Trim();
            if (value.Length == 0) continue;
            if (scheme == "http") http ??= value;
            else if (scheme == "https") https ??= value;
            else if (scheme == "socks") socks ??= value;
        }
        var chosen = destination.Scheme == "https" ? https ?? generic ?? http : http ?? generic;
        var prefix = "http://";
        if (chosen is null && socks is not null) { chosen = socks; prefix = "socks5://"; }
        if (chosen is null) return null;
        if (chosen.Contains("://", StringComparison.Ordinal)) prefix = "";
        return Uri.TryCreate(prefix + chosen, UriKind.Absolute, out var uri) && uri.Host.Length > 0 &&
            uri.Scheme is "http" or "socks4" or "socks4a" or "socks5" ? uri : null;
    }

    /// <summary>The WinINet bypass list: <c>&lt;local&gt;</c> for dot-less names, otherwise wildcard host patterns.</summary>
    internal static bool Bypassed(Uri destination, string? list)
    {
        if (string.IsNullOrWhiteSpace(list)) return false;
        var host = destination.Host;
        foreach (var raw in list.Split([';', ' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = raw.Trim();
            if (entry.Equals("<local>", StringComparison.OrdinalIgnoreCase)) { if (!host.Contains('.')) return true; continue; }
            var schemeEnd = entry.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd >= 0) entry = entry[(schemeEnd + 3)..];
            var pattern = "^" + Regex.Escape(entry).Replace("\\*", ".*", StringComparison.Ordinal) + "$";
            if (Regex.IsMatch(host, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)) ||
                Regex.IsMatch(destination.Authority, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)))
                return true;
        }
        return false;
    }

    private static void Free(IntPtr value) { if (value != IntPtr.Zero) GlobalFree(value); }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            if (session != IntPtr.Zero) WinHttpCloseHandle(session);
            session = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IeProxyConfig
    {
        [MarshalAs(UnmanagedType.Bool)] public bool AutoDetect;
        public IntPtr AutoConfigUrl, Proxy, ProxyBypass;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AutoProxyOptions
    {
        public uint Flags, AutoDetectFlags;
        [MarshalAs(UnmanagedType.LPWStr)] public string? AutoConfigUrl;
        public IntPtr Reserved1;
        public uint Reserved2;
        [MarshalAs(UnmanagedType.Bool)] public bool AutoLogonIfChallenged;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProxyInfo { public uint AccessType; public IntPtr Proxy, ProxyBypass; }
    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpGetIEProxyConfigForCurrentUser(ref IeProxyConfig config);
    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr WinHttpOpen(string? agent, uint accessType, string? proxy, string? bypass, uint flags);
    [DllImport("winhttp.dll", SetLastError = true)]
    private static extern bool WinHttpSetTimeouts(IntPtr session, int resolve, int connect, int send, int receive);
    [DllImport("winhttp.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool WinHttpGetProxyForUrl(IntPtr session, string url, ref AutoProxyOptions options, out ProxyInfo info);
    [DllImport("winhttp.dll")]
    private static extern bool WinHttpCloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr memory);
}

internal sealed partial class ReadOnlySyncTransport
{
    private readonly WindowsSystemProxy systemProxy = new();
    private readonly Func<HttpMessageHandler>? injectedHandlers;
    private readonly Lock connectionGate = new();
    private HttpClient client;
    private int consecutiveFailures;
    private ProxyChoice proxyChoice = ProxyChoice.Default;

    /// <summary>Called with true after any answer from the website, false after a network failure.</summary>
    internal Action<bool>? Reachability { get; set; }
    internal string? LastNetworkFailure { get; private set; }
    internal int Generation { get; private set; }
    internal ProxyChoice Proxy => proxyChoice;

    /// <summary>Tests and the installed-window harness supply every new connection's handler.</summary>
    internal static ReadOnlySyncTransport WithHandlers(Func<HttpMessageHandler> handlers) => new(null, handlers);

    private HttpClient NewClient()
    {
        Generation++;
        if (injectedHandlers is not null)
            return new HttpClient(injectedHandlers(), disposeHandler: false) { Timeout = TimeSpan.FromSeconds(25) };
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, Credentials = null,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            // Never keep a connection made before a network, VPN or proxy change for long.
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            UseProxy = proxyChoice.Mode != ProxyMode.None,
            Proxy = proxyChoice.Mode switch
            {
                ProxyMode.Manual when ProxyChoice.TryParseAddress(proxyChoice.Address, out var manual) => new WebProxy(manual),
                ProxyMode.System => systemProxy,
                _ => null,
            },
        };
        return new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(25) };
    }

    /// <summary>Drop pooled connections and re-read the proxy. Requests already running finish on the old client.</summary>
    internal void ResetConnections()
    {
        systemProxy.Invalidate();
        HttpClient previous;
        lock (connectionGate)
        {
            previous = client;
            client = NewClient();
        }
        _ = Task.Delay(TimeSpan.FromSeconds(60)).ContinueWith(_ => previous.Dispose(), TaskScheduler.Default);
    }

    internal void UseProxy(ProxyChoice choice)
    {
        proxyChoice = choice.Normalized();
        ResetConnections();
    }

    /// <summary>Every website request goes through here, so reachability is known from real traffic.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        HttpClient current;
        lock (connectionGate) current = client;
        try
        {
            var response = await current.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            // A local proxy answers 502/504 when it cannot reach the website.
            Report((int)response.StatusCode is not (502 or 504), response.StatusCode.ToString());
            return response;
        }
        catch (Exception error) when (error is HttpRequestException or IOException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            Report(false, error is OperationCanceledException ? "Timeout" : error.GetBaseException().Message);
            throw;
        }
    }

    private void Report(bool reached, string detail)
    {
        if (reached)
        {
            Interlocked.Exchange(ref consecutiveFailures, 0);
            LastNetworkFailure = null;
        }
        else
        {
            LastNetworkFailure = detail;
            // Stale pooled connections or a proxy decision made before a VPN change: start afresh.
            if (Interlocked.Increment(ref consecutiveFailures) % 2 == 0) ResetConnections();
        }
        try { Reachability?.Invoke(reached); }
        catch (Exception) { /* A status observer never breaks a website request. */ }
    }
}
#endif
