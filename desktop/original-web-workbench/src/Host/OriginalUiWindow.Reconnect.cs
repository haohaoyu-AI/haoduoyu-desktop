#if DESKTOP_PRODUCTION
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Haoduoyu.OriginalUi;

/// <summary>开屏等得久了说一声；网站打不开时说清楚什么时候再试，网络回来马上重试。</summary>
internal sealed partial class OriginalUiWindow
{
    private static readonly int[] RetrySeconds = [5, 15, 30, 60, 120, 300];
    private readonly DispatcherTimer reconnectTimer = new();
    private TextBlock? reconnectStatus;
    private TextBox? recoveryEditor;
    private DateTime recoveryEditedAt;
    private int reconnectAttempts, failedGeneration = -1;

    private void InstallReconnect()
    {
        reconnectTimer.Tick += (_, _) => { reconnectTimer.Stop(); RetryWebsite(byOwner: false); };
        NetworkChange.NetworkAddressChanged += OnNetworkReturned;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkReturned;
        Closed += (_, _) => {
            NetworkChange.NetworkAddressChanged -= OnNetworkReturned;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkReturned;
            reconnectTimer.Stop();
        };
        _ = ExplainSplashAsync();
    }

    private async Task ExplainSplashAsync()
    {
        foreach (var (seconds, text) in new[] { (3, "正在连接网站…"), (12, "网站还没回应，再等一会儿…") })
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            if (surfaceClosed || revealed) return;
            splashText.Text = text;
            splashText.Visibility = Visibility.Visible;
        }
    }

    // 系统在别的线程通知，而且一次联网会连着通知几回，等两秒稳定了再试。
    private void OnNetworkReturned(object? sender, EventArgs args)
    {
        if (Dispatcher.HasShutdownStarted || !NetworkInterface.GetIsNetworkAvailable()) return;
        Dispatcher.BeginInvoke(new Action(() => {
            if (surfaceClosed || websiteError is null) return;
            reconnectAttempts = 0;
            if (reconnectStatus is not null) reconnectStatus.Text = "网络有变化，马上重试…";
            ScheduleReconnect(TimeSpan.FromSeconds(2));
        }));
    }

    private void ScheduleReconnect(TimeSpan delay)
    {
        reconnectTimer.Stop();
        reconnectTimer.Interval = delay;
        reconnectTimer.Start();
    }

    /// <summary>这一次没打开：说没成功，再说下次几点试。同一次失败只说一遍。</summary>
    private void WebsiteAttemptFailed()
    {
        if (reconnectStatus is null || failedGeneration == websiteGeneration) return;
        failedGeneration = websiteGeneration;
        var delay = TimeSpan.FromSeconds(RetrySeconds[Math.Min(reconnectAttempts, RetrySeconds.Length - 1)]);
        var next = DateTime.Now + delay;
        reconnectStatus.Text = (reconnectAttempts == 0 ? "" : $"{DateTime.Now:HH:mm:ss} 又试了一次，还是连不上。") +
            $"{next:HH:mm:ss} 自动再试，网络恢复后会马上试。";
        reconnectAttempts++;
        ScheduleReconnect(delay);
    }

    private void RetryWebsite(bool byOwner)
    {
        if (surfaceClosed || websiteError is null || websiteReady) return;
        // 草稿没存进本机，或主人正在写，都不换页。
        if (offlineDraftUnsaved) { if (!byOwner) ScheduleReconnect(TimeSpan.FromSeconds(15)); return; }
        if (!byOwner && recoveryEditor?.IsKeyboardFocusWithin == true && DateTime.UtcNow - recoveryEditedAt < TimeSpan.FromSeconds(20))
        {
            if (reconnectStatus is not null) reconnectStatus.Text = "先等你写完，过一会儿再自动重试。";
            ScheduleReconnect(TimeSpan.FromSeconds(10));
            return;
        }
        reconnectTimer.Stop();
        if (reconnectStatus is not null) reconnectStatus.Text = "正在重新连接网站…";
        try { Core.Navigate(WebsiteHome); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (reconnectStatus is not null) reconnectStatus.Text = "网页组件已停止，请退出后重新打开好多鱼工作台。草稿和录音都在本机。";
        }
    }

    private void ClearWebsiteRecovery()
    {
        reconnectTimer.Stop();
        reconnectAttempts = 0;
        failedGeneration = -1;
        reconnectStatus = null;
        recoveryEditor = null;
        if (websiteError is not null) windowSurface.Children.Remove(websiteError);
        websiteError = null;
    }
}
#endif
