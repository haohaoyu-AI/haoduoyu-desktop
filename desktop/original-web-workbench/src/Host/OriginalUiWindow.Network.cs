#if DESKTOP_PRODUCTION
using System.IO;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;

namespace Haoduoyu.OriginalUi;

/// <summary>
/// Keeps the workbench connected without a restart. Every website request reports whether the site
/// answered; two failures in a row (or Windows reporting no network) mean offline. A network, VPN or
/// proxy change, waking from sleep, or 「重试」 drops old connections, re-reads the proxy and syncs at
/// once. When the site answers again the page re-reads its website data and queued scores are sent.
/// </summary>
internal sealed partial class OriginalUiWindow
{
    private readonly DispatcherTimer networkSettle = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly DispatcherTimer syncingShown = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private bool offline, syncShown;
    private int networkFailures;
    private DateTime offlineSince;
    /// <summary>For the installed-window harness: how many times the connection came back.</summary>
    internal int ConnectionRestores { get; private set; }
    internal bool Offline => offline;
    private string NetworkFile => Path.Combine(Path.GetDirectoryName(profileDirectory)!, "System", "network.json");
    private static readonly JsonSerializerOptions NetworkJson = new(JsonSerializerDefaults.Web);

    private void InstallNetworkMonitor(ReadOnlySyncTransport transport)
    {
        transport.UseProxy(LoadProxyChoice());
        transport.Reachability = reached =>
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => OnReachability(reached)));
        };
        networkSettle.Tick += (_, _) => { networkSettle.Stop(); Reconnect(); };
        syncingShown.Tick += (_, _) => { syncingShown.Stop(); syncShown = syncing; UpdateConnectionCaption(); };
        caption.RetryRequested += () => Reconnect(byOwner: true);
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(OnPowerBroadcast);
        Closed += (_, _) =>
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            networkSettle.Stop(); syncingShown.Stop();
        };
    }

    // Adapters, VPN tunnels and IP addresses changing all land here; wait for them to settle.
    private void OnNetworkAddressChanged(object? sender, EventArgs args) => SettleThenReconnect();
    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args)
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!args.IsAvailable) MarkOffline();
            SettleThenReconnect();
        }));
    }
    private IntPtr OnPowerBroadcast(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int powerBroadcast = 0x0218, resumeAutomatic = 0x12, resumeSuspend = 0x7;
        if (message == powerBroadcast && wParam.ToInt64() is resumeAutomatic or resumeSuspend) SettleThenReconnect();
        return IntPtr.Zero;
    }
    private void SettleThenReconnect()
    {
        if (Dispatcher.HasShutdownStarted) return;
        Dispatcher.BeginInvoke(new Action(() => { networkSettle.Stop(); networkSettle.Start(); }));
    }

    /// <summary>Drop old connections, re-read the proxy and sync now instead of after the backoff.</summary>
    internal void Reconnect(bool byOwner = false)
    {
        if (websiteSyncTransport is not { } transport || websiteSyncLifetime.IsCancellationRequested || failed) return;
        transport.ResetConnections();
        syncFailures = 0;
        nextBootstrapAttempt = DateTime.MinValue;
        if (byOwner && offline) { syncShown = true; UpdateConnectionCaption(); }
        WakeWebsiteSync();
    }

    private void OnReachability(bool reached)
    {
        if (failed || websiteSyncLifetime.IsCancellationRequested) return;
        if (reached)
        {
            networkFailures = 0;
            if (offline) { offline = false; OnConnectionRestored(); }
        }
        else if (++networkFailures >= 2 || !NetworkInterface.GetIsNetworkAvailable()) MarkOffline();
        UpdateConnectionCaption();
    }

    private void MarkOffline()
    {
        if (offline) return;
        offline = true;
        offlineSince = DateTime.Now;
        PostConnectionState();
        UpdateConnectionCaption();
        NotifyWidgetConnection();
    }

    /// <summary>Tell an open widget whether the website can be reached (a small offline mark there).</summary>
    private void NotifyWidgetConnection()
    {
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        if (stickyWindow is not { } widget) return;
        // GlassTodoWindow.SetOffline(bool, string?) comes with the 3.5 widget layout: bind late so this
        // shell builds on its own, and the call starts working once both parts are together.
        var setOffline = widget.GetType().GetMethod("SetOffline", [typeof(bool), typeof(string)]);
        try
        {
            setOffline?.Invoke(widget, [offline, offline ? $"{offlineSince:HH:mm} 起连不上网站，挂件里的改动已存在本机，联网后自动同步。" : null]);
        }
        catch (System.Reflection.TargetInvocationException) { /* A status mark never breaks the widget. */ }
#endif
    }

    private async void OnConnectionRestored()
    {
        ConnectionRestores++;
        // Download what the first start could not, and let the read-only views refresh straight away.
        nextBootstrapAttempt = DateTime.MinValue;
        nextWebsiteMirror = DateTime.MinValue;
        PostConnectionState();
        NotifyWidgetConnection();
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        refreshWidget?.Invoke();
#endif
        WakeWebsiteSync();
        if (!ready.Task.IsCompletedSuccessfully || flushingClose || !RequestPolicy.IsDocumentNavigation(Core.Source)) return;
        try { await Core.ExecuteScriptAsync("window.dispatchEvent(new Event('haoduoyu:connection-restored'))"); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    private void PostConnectionState()
    {
        if (ready.Task.IsCompletedSuccessfully && !failed && !flushingClose && RequestPolicy.IsDocumentNavigation(Core.Source))
            Core.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "desktop-connection", state = offline ? "offline" : "online" }));
    }

    private void SyncStarted()
    {
        syncingShown.Stop();
        syncingShown.Start();
    }

    private void SyncFinished()
    {
        syncingShown.Stop();
        syncShown = false;
        UpdateConnectionCaption();
    }

    private void UpdateConnectionCaption()
    {
        var proxy = websiteSyncTransport?.Proxy.Mode switch
        {
            ProxyMode.Manual => "代理：手动（" + websiteSyncTransport.Proxy.Address + "）",
            ProxyMode.None => "代理：不使用",
            _ => "代理：跟随系统",
        };
        if (offline)
        {
            var reason = websiteSyncTransport?.LastNetworkFailure is { Length: > 0 } text ? "\n原因：" + (text.Length > 80 ? text[..80] + "…" : text) : "";
            caption.SetConnection(CaptionConnection.Offline,
                $"{offlineSince:HH:mm} 起连不上网站。本机内容都已保存，网络恢复后会自动同步，也可以点「重试」。\n{proxy}{reason}",
                syncShown && syncing);
        }
        else if (syncShown && syncing) caption.SetConnection(CaptionConnection.Syncing, "正在与网站同步。\n" + proxy);
        else caption.SetConnection(CaptionConnection.Online, "");
    }

    private ProxyChoice LoadProxyChoice()
    {
        try
        {
            return File.Exists(NetworkFile) && JsonSerializer.Deserialize<ProxyChoice>(File.ReadAllText(NetworkFile), NetworkJson) is { } saved
                ? saved.Normalized() : ProxyChoice.Default;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return ProxyChoice.Default; }
    }

    /// <summary>「Windows 设置」 reads and changes the proxy here: <c>haoduoyu:proxy:get</c>, or
    /// <c>["proxy-set", "system"|"manual"|"none", address]</c>.</summary>
    private void OnProxyMessage(CoreWebView2 core, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (websiteSyncTransport is not { } transport || args.Source != core.Source || !RequestPolicy.IsDocumentNavigation(core.Source)) return;
        var raw = args.WebMessageAsJson;
        string message;
        if (raw == "\"haoduoyu:proxy:get\"") message = "";
        else if (raw.StartsWith("[\"proxy-set\",", StringComparison.Ordinal) && raw.Length < 400)
        {
            try
            {
                using var json = JsonDocument.Parse(raw);
                var parts = json.RootElement;
                var mode = parts.GetArrayLength() == 3 ? parts[1].GetString() : null;
                var address = parts.GetArrayLength() == 3 && parts[2].ValueKind == JsonValueKind.String ? parts[2].GetString() : null;
                ProxyChoice? choice = mode switch
                {
                    "system" => ProxyChoice.Default,
                    "none" => new ProxyChoice(ProxyMode.None),
                    "manual" when ProxyChoice.TryParseAddress(address, out _) => new ProxyChoice(ProxyMode.Manual, address).Normalized(),
                    _ => null,
                };
                if (choice is null) message = "代理地址无效，请填写如 127.0.0.1:7890 或 socks5://127.0.0.1:7891。原设置已保留。";
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(NetworkFile)!);
                    File.WriteAllText(NetworkFile + ".tmp", JsonSerializer.Serialize(choice, NetworkJson));
                    File.Move(NetworkFile + ".tmp", NetworkFile, true);
                    transport.UseProxy(choice);
                    Reconnect(byOwner: true);
                    message = "已保存，正在重新连接网站。";
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { message = "代理设置未能保存：" + e.Message; }
        }
        else return;
        var current = transport.Proxy;
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            kind = "desktop-proxy",
            mode = current.Mode switch { ProxyMode.Manual => "manual", ProxyMode.None => "none", _ => "system" },
            address = current.Address ?? "",
            message,
        }));
    }
}
#endif
