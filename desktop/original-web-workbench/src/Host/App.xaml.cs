using System.IO;
using System.Reflection;
using System.Windows;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

public partial class App : Application
{
#if DESKTOP_PRODUCTION
#if DESKTOP_PREVIEW
    internal const string ProductionWorkspaceName = "HaoduoyuDesktopPreview";
    internal const string ProductTitle = "好多鱼工作台 体验版";
#else
    internal const string ProductionWorkspaceName = "HaoduoyuDesktop";
    internal const string ProductTitle = "好多鱼工作台";
#endif
    // A single owner opens the profile and runs its sync loop.
    private Mutex? productionInstance;
    private EventWaitHandle? showRequested;
    private RegisteredWaitHandle? showListener;
#endif
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // No command line URL, profile override, remote content or installer entry points.
        try
        {
            using var manifest = Assembly.GetExecutingAssembly().GetManifestResourceStream("HostAssetManifest")
                ?? throw new InvalidDataException("此版本尚未装入经过核验的网页资源。请使用完整的离线构建包。");
            using var buffer = new MemoryStream(); manifest.CopyTo(buffer);
            var assets = AssetCatalog.Load(Path.Combine(AppContext.BaseDirectory, "site"), buffer.ToArray());
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            OriginalUiWindow window;
#if DESKTOP_PRODUCTION
            var root = Path.Combine(localAppData, ProductionWorkspaceName, "v1");
            var rootKey = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant()));
            var sessionName = @"Local\HaoduoyuDesktop." + Convert.ToHexString(rootKey) + ".";
            showRequested = new EventWaitHandle(false, EventResetMode.AutoReset, sessionName + "Show");
            productionInstance = new Mutex(false, sessionName + "Instance", out var firstInstance);
            if (!firstInstance)
            {
                showRequested.Set();
                Shutdown();
                return;
            }
            FileSystemTrust.RejectLinksInExistingPath(root);
            window = new OriginalUiWindow(assets, FileSystemTrust.PrepareProfile(root), Path.Combine(root, "Recovery"))
                { Title = ProductTitle };
            void ShowWindow()
            {
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
            }
            showListener = ThreadPool.RegisterWaitForSingleObject(showRequested,
                (_, _) => Dispatcher.InvokeAsync(ShowWindow), null, Timeout.Infinite, false);
            window.EnableWebsiteSync(new ReadOnlySyncTransport());
#else
            if (SyntheticTrial.Enabled)
            {
                var (profile, recovery) = SyntheticTrial.PrepareWorkspace(localAppData);
                window = new OriginalUiWindow(assets, profile, recovery);
            }
            else
            {
                window = new OriginalUiWindow(assets, FileSystemTrust.PrepareProfile(localAppData));
            }
#endif
            MainWindow = window; window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法启动本机网页工作台。未删除或重置任何已有数据。\n\n" + ex.Message,
                "好多鱼 · 本机网页工作台", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
#if DESKTOP_PRODUCTION
    protected override void OnExit(ExitEventArgs e)
    {
        showListener?.Unregister(null);
        showRequested?.Dispose();
        productionInstance?.Dispose();
        base.OnExit(e);
    }
#endif
}
