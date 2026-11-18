using System.Diagnostics;
using System.Windows.Controls;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class InstalledStartup
{
    internal static async Task WaitForPage(OriginalUiWindow window, Action<string> log)
    {
        if (window.Ready.IsFaulted) await window.Ready;
        var root = (Grid)window.Content;
        var browser = root.Children.OfType<DockPanel>().Single().Children.OfType<WebView2CompositionControl>().Single();
        var clock = Stopwatch.StartNew();
        string stage = "waiting for WebView2 initialization";
        CoreWebView2? attached = null;
        void Mark(string message) => log($"Startup +{clock.ElapsedMilliseconds} ms: {message}");
        void Starting(object? sender, CoreWebView2NavigationStartingEventArgs args)
        {
            if (!RequestPolicy.IsDocumentNavigation(args.Uri)) return;
            stage = "waiting for local navigation to complete";
            Mark("local navigation started");
        }
        void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs args) =>
            Mark($"navigation completed; success={args.IsSuccess}, status={args.WebErrorStatus}");
        void DocumentLoaded(object? sender, CoreWebView2DOMContentLoadedEventArgs args)
        {
            if (!RequestPolicy.IsDocumentNavigation(attached?.Source)) return;
            stage = "waiting for navigation completion after DOMContentLoaded";
            Mark("local DOM loaded");
        }
        void ProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs args) =>
            Mark($"WebView2 process failure: {args.ProcessFailedKind}");
        void Attach()
        {
            if (attached is not null || browser.CoreWebView2 is not { } core) return;
            attached = core;
            stage = "waiting for local navigation";
            Mark($"controller available, browser PID {core.BrowserProcessId}");
            core.NavigationStarting += Starting;
            core.NavigationCompleted += Completed;
            core.DOMContentLoaded += DocumentLoaded;
            core.ProcessFailed += ProcessFailed;
        }
        void Initialized(object? sender, CoreWebView2InitializationCompletedEventArgs args)
        {
            if (args.IsSuccess) Attach();
            else Mark($"controller initialization failed: {args.InitializationException?.GetType().Name}");
        }
        Mark($"native window loaded={window.IsLoaded}, PID {Environment.ProcessId}, UTC {DateTime.UtcNow:O}");
        browser.CoreWebView2InitializationCompleted += Initialized;
        try
        {
            Attach();
            await window.Ready.WaitAsync(TimeSpan.FromSeconds(45));
            Mark("local document ready");
        }
        catch (TimeoutException)
        {
            Mark($"45-second test deadline expired while {stage}");
            throw;
        }
        finally
        {
            browser.CoreWebView2InitializationCompleted -= Initialized;
            if (attached is not null)
            {
                attached.NavigationStarting -= Starting;
                attached.NavigationCompleted -= Completed;
                attached.DOMContentLoaded -= DocumentLoaded;
                attached.ProcessFailed -= ProcessFailed;
            }
        }
        // NavigationCompleted can precede the site's IndexedDB startup and first render.
        Mark("waiting for the workbench");
        using var pageDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            const string rendered = "Boolean(document.querySelector('[data-nav=review]') && window.haoduoyuLocalLifecycle)";
            while (await window.Core.ExecuteScriptAsync(rendered).WaitAsync(pageDeadline.Token) != "true")
                await Task.Delay(100, pageDeadline.Token);
            Mark("workbench navigation and local save lifecycle available");
        }
        catch (OperationCanceledException) when (pageDeadline.IsCancellationRequested)
        {
            throw new TimeoutException("The local document opened, but the workbench did not become usable within 30 seconds.");
        }
    }
}
