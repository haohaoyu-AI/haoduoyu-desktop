using System.IO;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Haoduoyu.OriginalUi;
using Haoduoyu.OriginalUi.Policy;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
    internal static void ValidatePng(FileStream stream)
    {
        stream.Position = 0;
        Span<byte> signature = stackalloc byte[8];
        stream.ReadExactly(signature);
        if (stream.Length < 128 || !signature.SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}))
            throw new InvalidDataException("Candidate window did not produce a PNG frame.");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 3 || args[0] is not ("chrome" or "seed" or "reopen" or "caption-visual" or "caption-proof") || !Path.IsPathFullyQualified(args[1]) || !Path.IsPathFullyQualified(args[2]))
            throw new ArgumentException("Supply chrome/seed/reopen/caption-visual/caption-proof, the installed candidate App directory, and a synthetic evidence directory.");
        var installed = Path.GetFullPath(args[1]);
        var deployment = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Haoduoyu", "WindowsPreview20261118R3.1");
        if (!string.Equals(Directory.GetParent(installed)?.Parent?.FullName, deployment, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(installed) != "App")
            throw new ArgumentException("This test accepts only the isolated WindowsPreview20261118R3.1 MSI.");
        Directory.CreateDirectory(args[2]);
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", installed + Path.DirectorySeparatorChar);
        AssemblyLoadContext.Default.Resolving += (context, name) => {
            var path = Path.Combine(installed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        NativeLibrary.Load(Path.Combine(installed, "WebView2Loader.dll"));
        return InstalledScenario.Run(args[0], installed, args[2]);
    }
}

internal static class InstalledScenario
{
    private const string TodoText = "每周合成候选散步两公里";
    private const string NoteText = "合成候选碎碎念：本机保存与恢复。";
    private static string output = "";
    private static void Log(string message) { Console.WriteLine(message); File.AppendAllText(output, message + Environment.NewLine); }
    private static void Check(bool condition, string label) { if (!condition) throw new InvalidDataException(label); Log("PASS " + label); }

    internal static int Run(string phase, string installed, string evidence)
    {
        output = Path.Combine(evidence, phase + ".log");
        Check(Path.GetFullPath(typeof(App).Assembly.Location) == Path.Combine(installed, "Haoduoyu.OriginalUi.dll"), "loaded the installed application assembly");
        Check(SyntheticTrial.Enabled && typeof(App).Assembly.GetType("Haoduoyu.OriginalUi.SyntheticTrial")!.GetField("WorkspaceDirectoryName", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetRawConstantValue() as string == "HaoduoyuWindowsPreview20261118R3.1", "installed assembly selects the isolated candidate workspace");
        Application app;
        var proof = phase is "caption-visual" or "caption-proof";
        // Chromium's nested IndexedDB paths can exceed Windows path limits under long evidence directories.
        var profileBase = phase == "caption-proof" ? Directory.CreateTempSubdirectory("hdcap-").FullName :
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (phase == "caption-proof") Log("Independent visual fixture: " + profileBase);
        if (proof)
        {
            // A private Win32 desktop does not composite WebView2. Capture this one real
            // window offscreen on the interactive desktop without showing or focusing it for the user.
            app = new Application();
            using var manifest = typeof(App).Assembly.GetManifestResourceStream("HostAssetManifest")!;
            using var bytes = new MemoryStream();
            manifest.CopyTo(bytes);
            var assets = AssetCatalog.Load(Path.Combine(installed, "site"), bytes.ToArray());
            var (profile, recovery) = SyntheticTrial.PrepareWorkspace(profileBase);
            var window = new OriginalUiWindow(assets, profile, recovery) { ShowActivated = false, ShowInTaskbar = false };
            window.Left = SystemParameters.VirtualScreenLeft - window.Width - 100;
            app.MainWindow = window;
            window.Show();
        }
        else
        {
            var installedApp = new App();
            installedApp.InitializeComponent();
            app = installedApp;
        }
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Dispatcher.InvokeAsync(async () => {
            try {
                await NativeTodoRestoreFlow.WaitUntil(() => app.MainWindow is OriginalUiWindow);
                var daily = (OriginalUiWindow)app.MainWindow;
                await daily.Ready.WaitAsync(TimeSpan.FromSeconds(45));
                WebsiteReviewScenario.InstallTransport(daily);
                var actualProfile = daily.Core.Environment.UserDataFolder;
                var expected = Path.Combine(profileBase, "HaoduoyuWindowsPreview20261118R3.1", "v1") + Path.DirectorySeparatorChar;
                Check(Path.GetFullPath(actualProfile).StartsWith(expected, StringComparison.OrdinalIgnoreCase), "WebView2 selected the separate candidate profile");
                Log("WebView2 " + daily.Core.Environment.BrowserVersionString + " | PID " + Environment.ProcessId);
                if (proof)
                {
                    await WebsiteReviewScenario.CheckCaptionFromFixture(daily, evidence);
                    await CloseWorkbench(daily);
                    app.Shutdown();
                    return;
                }
                if (phase == "chrome")
                {
                    await Click(daily.Core, "[data-nav=review]");
                    await Wait(daily.Core, "new URL(location.href).searchParams.get('account')==='V字' && Boolean(document.querySelector('#review-secondary-panel'))", "local review route for window controls");
                    await InstalledCaption.CheckAsync(daily, evidence);
                    Log("PASS chrome closed cleanly");
                    app.Shutdown();
                    return;
                }
                if (phase == "seed")
                {
                    var sticky = await InspectPages(daily, evidence);
                    await CreateRecords(daily.Core);
                    await ImportBackupRestore(daily, installed, evidence);
                    var model = (Haoduoyu.NativeSticky.StickyViewModel)((FrameworkElement)sticky.Content).DataContext;
                    await NativeTodoRestoreFlow.WaitUntil(() => !model.Busy);
                    sticky.Close();
                    Check(!sticky.IsVisible, "native sticky closes after the import workflow");
                    await WebsiteReviewScenario.DownloadAndCheck(daily);
                }
                else
                {
                    await VerifyRecords(daily.Core);
                    await VerifyWorkspaces(daily, evidence);
                    await WebsiteReviewScenario.CheckOffline(daily);
                }
                Check(daily.BlockedDownloads == 0 && daily.BlockedNavigations == 0 && daily.LastFailure is null, "no failed host navigation or browser downloads");
                await CloseWorkbench(daily);
                Log("PASS " + phase + " closed cleanly");
                app.Shutdown();
            } catch (Exception error) { Log(error.ToString()); app.Shutdown(1); }
        });
        return app.Run();
    }

    private static async Task Wait(CoreWebView2 core, string test, string label)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        do {
            if (await core.ExecuteScriptAsync(test) == "true") { Log("PASS " + label); return; }
            await Task.Delay(100);
        } while (DateTime.UtcNow < end);
        throw new TimeoutException(label + " at " + core.Source + " " + await core.ExecuteScriptAsync("document.body?.innerText.slice(0,1100)"));
    }
    private static async Task Click(CoreWebView2 core, string selector)
    {
        var quoted = JsonSerializer.Serialize(selector);
        await Wait(core, $"Boolean(document.querySelector({quoted}) && !document.querySelector({quoted}).disabled)", "available " + selector);
        await core.ExecuteScriptAsync($"document.querySelector({quoted}).click()");
    }
    private static async Task Screenshot(CoreWebView2 core, string file)
    {
        var result = await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{\"format\":\"png\",\"fromSurface\":true}");
        using var response = JsonDocument.Parse(result);
        await File.WriteAllBytesAsync(file, response.RootElement.GetProperty("data").GetBytesFromBase64());
    }
    private static async Task CloseWorkbench(OriginalUiWindow window)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_,_) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(35));
        Check(window.CloseFailure is null, "active page flushed and its actual workbench window closed");
    }
    private static async Task<Window> InspectPages(OriginalUiWindow daily, string dir)
    {
        var core = daily.Core;
        await Wait(core, "Boolean(document.querySelector('#todo-text')?.form?.dataset.date)", "installed application opens on daily todos");
        await core.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", "{\"width\":1280,\"height\":800,\"deviceScaleFactor\":1,\"mobile\":false}");
        await Click(core, "[data-nav=review]");
        await Wait(core, "document.querySelector('#review-secondary-panel')?.textContent.includes('暂无内容复盘数据')", "empty cockpit");
        var address = new Uri(core.Source);
        core.Navigate(address.GetLeftPart(UriPartial.Path) + "?page=review&account=V%E5%AD%97");
        await Wait(core, "new URL(location.href).searchParams.get('account')==='V字' && document.querySelector('#review-secondary-panel')?.textContent.includes('暂无内容复盘数据')", "exact shared review link in offline candidate");
        await Wait(core, "innerWidth===1280 && innerHeight===800 && document.fonts.status==='loaded'", "1280 by 800 CSS parity viewport");
        await Task.Delay(350);
        await Screenshot(core, Path.Combine(dir, "installed-review.png"));
        var geometry = await core.ExecuteScriptAsync("Object.fromEntries([...document.querySelectorAll('#site-nav,#content-review,#content-review [role=tab],#review-secondary-panel')].map(e=>[e.id||e.textContent.trim(),e.getBoundingClientRect().toJSON()]))");
        await File.WriteAllTextAsync(Path.Combine(dir, "installed-review-geometry.json"), geometry);
        var names = JsonSerializer.Deserialize<string[]>(await core.ExecuteScriptAsync("[...document.querySelectorAll('#content-review [role=tab]')].map(t=>t.textContent)"))!;
        Check(names.SequenceEqual(new[]{"驾驶舱","文章详情","对标账号","规则","提示词","爆文库"}), "six site review sections in matching order");
        var keys = JsonSerializer.Deserialize<string[]>(await core.ExecuteScriptAsync("[...document.querySelectorAll('#content-review [role=tab]')].map(t=>t.dataset.reviewSecondary)"))!;
        foreach (var key in keys) {
            await Click(core, "[data-review-secondary=" + key + "]");
            await Wait(core, $"document.querySelector('#review-secondary-{key}')?.getAttribute('aria-selected')==='true' && document.querySelector('#review-secondary-panel')?.getAttribute('aria-labelledby')==='review-secondary-{key}'", "review section " + key);
        }
        await Click(core, "[data-nav=ai-reports]");
        await Click(core, "#ai-experiments .review-weekly-old > summary");
        await Wait(core, "document.querySelector('#ai-experiments .review-weekly-old')?.open===true && document.querySelector('#ai-experiments').innerText.includes('暂无历史周报')", "AI reports opens historical weeklies");
        var readonlyWindow = await NativeTodoBackupFlow.OpenMenuDialog<Window>(daily, "网站资料（只读下载）");
        try {
            var view = (WebView2CompositionControl)readonlyWindow.Content;
            await NativeTodoRestoreFlow.WaitUntil(() => view.CoreWebView2 is not null);
            await Wait(view.CoreWebView2, "document.body?.innerText.includes('请选择下载或查看本机缓存。')", "read-only website window opens at idle");
            await Screenshot(view.CoreWebView2, Path.Combine(dir, "installed-readonly.png"));
        } finally { readonlyWindow.Close(); }
        var layout = ((Grid)daily.Content).Children.OfType<DockPanel>().Single();
        var dataButton = (Button)layout.Children.OfType<Border>().Single().Child;
        dataButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, dataButton));
        Check(dataButton.ContextMenu.IsOpen,"settings menu opened for native sticky");
        var stickyItem = dataButton.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "打开桌面便签");
        dataButton.ContextMenu.IsOpen = false;
        stickyItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,stickyItem));
        await NativeTodoRestoreFlow.WaitUntil(() => Application.Current.Windows.OfType<Window>().Any(w => w.IsVisible && w.GetType().Name == "GlassTodoWindow"));
        var sticky = Application.Current.Windows.OfType<Window>().Single(w => w.IsVisible && w.GetType().Name == "GlassTodoWindow");
        var visual = (FrameworkElement)sticky.Content;
        var model = (Haoduoyu.NativeSticky.StickyViewModel)visual.DataContext;
        if (model.Busy)
        {
            sticky.Close();
            Check(sticky.IsVisible, "initial sticky refresh defers an immediate close request");
        }
        await NativeTodoRestoreFlow.WaitUntil(() => !model.Busy);
        Check(model.Status == "已读取本机待办", "native sticky successfully reads today's synthetic workspace");
        await NativeTodoRestoreFlow.WaitUntil(() =>
            visual.FindName("DraftBox") is TextBox { IsVisible:true } &&
            visual.FindName("PendingTab") is RadioButton { IsVisible:true } &&
            visual.FindName("CompletedTab") is RadioButton { IsVisible:true } &&
            TextBlocks(visual).Any(t => t.IsVisible && t.Text == "今日待办"));
        visual.UpdateLayout();
        var frame = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        frame.Render(visual);
        var pixels = new uint[frame.PixelWidth * frame.PixelHeight];
        frame.CopyPixels(pixels, frame.PixelWidth * 4, 0);
        Check(pixels.Distinct().Take(32).Count() == 32, "rendered sticky contains visible heading, status filters, editable field and multiple colors");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using (var stream = File.Create(Path.Combine(dir,"installed-sticky.png"))) encoder.Save(stream);
        Log("Native acrylic request accepted: " + sticky.GetType().GetProperty("AcrylicRequestAccepted")?.GetValue(sticky));
        Log("PASS actual glass sticky appears from its existing settings menu");
        return sticky;
    }

    private static async Task Future(CoreWebView2 core) { await Click(core,"[data-nav=todos]"); await Click(core,"[data-action=todo-panel][data-panel=future]"); }
    private static string WeeklyRow => $"[...document.querySelectorAll('#todo-future-items .daily-todo-text')].find(t=>t.textContent==={JsonSerializer.Serialize(TodoText)})?.closest('li')";
    private static string Weekly => $"({WeeklyRow})?.querySelector('.todo-future-repeat')?.textContent==='每周'";
    private static string SavedNote => $"[...document.querySelectorAll('#notes-entry-list .note-entry-saved .note-entry-reader')].some(t=>t.textContent==={JsonSerializer.Serialize(NoteText)})";
    private static async Task CreateRecords(CoreWebView2 core)
    {
        await Future(core);
        await Wait(core, "document.querySelector('#todo-future')?.hidden===false && document.querySelector('#todo-future-status')?.textContent.includes('还没有未来待办')", "fresh candidate starts with no future todos");
        await core.ExecuteScriptAsync($"(()=>{{const e=document.querySelector('#todo-future-text');e.value={JsonSerializer.Serialize(TodoText)};e.dispatchEvent(new Event('input',{{bubbles:true}}))}})()");
        await Wait(core,"document.querySelector('#todo-future-period')?.value==='every_week'","raw weekly text recognized");
        await core.ExecuteScriptAsync("document.querySelector('#todo-future-form').requestSubmit()");
        await Wait(core,Weekly,"future task stores weekly recurrence and original wording");
        await Click(core,"[data-nav=notes]");
        await Wait(core,"document.querySelector('[data-notes-action=new]')?.hidden===false","new synthetic note available");
        await Click(core,"[data-notes-action=new]");
        await Wait(core,"document.querySelector('#notes-active-entry [data-note-entry-editor]')?.readOnly===false","note editor ready");
        await core.ExecuteScriptAsync($"(()=>{{const e=document.querySelector('#notes-active-entry [data-note-entry-editor]');e.value={JsonSerializer.Serialize(NoteText)};e.dispatchEvent(new Event('input',{{bubbles:true}}))}})()");
        await Click(core,"#notes-active-entry [data-note-entry-action=save]");
        await Wait(core,SavedNote,"synthetic note saved");
    }
    private static async Task VerifyRecords(CoreWebView2 core)
    {
        await Future(core); await Wait(core,Weekly,"weekly todo and wording persisted");
        await core.ExecuteScriptAsync($"({WeeklyRow}).querySelector('[data-action=todo-future-menu]').click()");
        await Wait(core,$"Boolean(({WeeklyRow})?.querySelector('[data-action=todo-future-period][aria-pressed=true][data-period*=W]'))","stored weekly period selected for this same task");
        await Click(core,"[data-nav=notes]"); await Wait(core,SavedNote,"saved note persists");
    }
    private static IEnumerable<TextBlock> TextBlocks(DependencyObject root)
    {
        if (root is TextBlock text) yield return text;
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in TextBlocks(VisualTreeHelper.GetChild(root,i))) yield return child;
    }
    private static async Task ImportBackupRestore(OriginalUiWindow daily, string installed, string dir)
    {
        var trial = Path.Combine(installed, "TrialFiles");
        var nonce = Guid.NewGuid().ToString("N")[..8];
        var before = Path.Combine(trial,"Acceptance-before-"+nonce+".json");
        var after = Path.Combine(trial,"Acceptance-after-"+nonce+".json");
        var import = await NativeTodoBackupFlow.OpenMenuDialog<TodoImportWindow>(daily,"导入待办（先预览和备份）");
        try {
            await OwnedRestoreDialogs.PickTodoExport(import,Path.Combine(trial,"Synthetic-Import-Todos.json"));
            try {
                await NativeTodoRestoreFlow.WaitUntil(()=>TextBlocks(import).Any(t=>t.Text.Contains("新增：2") && t.Text.Contains("synthetic:desktop-trial-v1") && t.Text.Contains("71000000-0000-4000-8000-000000000001")));
            } catch (TimeoutException error) {
                var visible=string.Join(" | ",TextBlocks(import).Where(t=>t.IsVisible).Select(t=>t.Text));
                throw new InvalidOperationException("Import preview did not settle after the owner-scoped picker. Visible text: "+visible,error);
            }
            Check(!import.CanConfirm,"preview identifies source and owner and requires pre-import backup");
            await OwnedRestoreDialogs.SaveTodoImportBackup(import,before, privateDesktop:true);
            await NativeTodoRestoreFlow.WaitUntil(()=>import.CanConfirm);
            await OwnedRestoreDialogs.ConfirmTodoImport(import,"将从 ",true);
            await NativeTodoRestoreFlow.WaitUntil(()=>TextBlocks(import).Any(t=>t.Text.StartsWith("已提交：新增 2 条")));
            Log("PASS owned JSON picker, source preview, independent backup and explicit import confirmation");
        } finally { import.Close(); }
        var backup = await NativeTodoBackupFlow.OpenMenuDialog<TodoBackupWindow>(daily,"备份本机数据");
        try {
            await OwnedRestoreDialogs.Save(backup,"另存本机逻辑备份",after, privateDesktop:true);
            await NativeTodoRestoreFlow.WaitUntil(()=>backup.StatusText.StartsWith("已保存并校验本机逻辑备份。"));
        } finally { backup.Close(); }
        var bytes = await File.ReadAllBytesAsync(after);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var stores = JsonDocument.Parse(bytes).RootElement.GetProperty("payload").GetProperty("stores");
        var texts = stores.GetProperty("entities").EnumerateArray().SelectMany(Flatten).ToList();
        Check(new[]{TodoText,NoteText,"【合成导入样本】试用网页待办导入","【合成导入样本】试用本机备份"}.All(texts.Contains), "standalone backup contains both imported tasks, weekly todo, and note");
        File.Copy(after,Path.Combine(dir,"synthetic-logical-backup.json"));
        await File.WriteAllTextAsync(Path.Combine(dir,"workspace-id.txt"),sha[..20]);
        var restore = await NativeTodoBackupFlow.OpenMenuDialog<TodoRestoreWindow>(daily,"从本机备份恢复到独立工作区");
        try {
            await OwnedRestoreDialogs.Pick(restore,"选择可信的本机逻辑备份",after);
            await NativeTodoRestoreFlow.WaitUntil(()=>restore.CanConfirm && restore.StatusText.Contains(sha));
            await OwnedRestoreDialogs.Confirm(restore,NativeTodoRestoreFlow.ConfirmationTitle,NativeTodoRestoreFlow.ConfirmationBody,true);
            await NativeTodoRestoreFlow.WaitUntil(()=>restore.LastFailure is not null || restore.StatusText.StartsWith("已恢复到独立工作区。"));
            if(restore.LastFailure is not null) throw restore.LastFailure;
        } finally { restore.Close(); }
        var recovered = NativeTodoRestoreFlow.VisibleRecovery(sha[..20]);
        CheckRecoveryProfile(daily,recovered,sha[..20]);
        await NativeTodoRestoreFlow.VerifyTarget(recovered,stores,sha[..20],allowEmptyComposer:true);
        await CloseWorkbench(recovered);
        Log("PASS standalone backup and complete restoration into its independent workspace");
    }
    private static IEnumerable<string> Flatten(JsonElement v)
    {
        if(v.ValueKind==JsonValueKind.String) yield return v.GetString()!;
        if(v.ValueKind==JsonValueKind.Object) foreach(var p in v.EnumerateObject()) foreach(var s in Flatten(p.Value)) yield return s;
        if(v.ValueKind==JsonValueKind.Array) foreach(var a in v.EnumerateArray()) foreach(var s in Flatten(a)) yield return s;
    }
    private static async Task VerifyWorkspaces(OriginalUiWindow daily,string dir)
    {
        var id=await File.ReadAllTextAsync(Path.Combine(dir,"workspace-id.txt"));
        using var backup=JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(dir,"synthetic-logical-backup.json")));
        var expected=backup.RootElement.GetProperty("payload").GetProperty("stores");
        NativeTodoRestoreFlow.RequireStoresMatch(expected,await NativeTodoRestoreFlow.ReadStores(daily),true);
        var picker=await NativeTodoBackupFlow.OpenMenuDialog<Window>(daily,"打开已恢复的工作区");
        Check(picker.Title=="已恢复的工作区","restored workspace picker opens after restart");
        var layout=(DockPanel)picker.Content;
        var list=layout.Children.OfType<ListBox>().Single();
        list.SelectedItem=id;
        Check(list.SelectedItem as string==id,"recovered workspace id persisted in the list");
        var button=layout.Children.OfType<Button>().Single();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
        await NativeTodoRestoreFlow.WaitUntil(()=>Application.Current.Windows.OfType<OriginalUiWindow>().Any(window=>window.IsVisible && window.Title.Contains("恢复工作区 "+id)));
        var recovered=NativeTodoRestoreFlow.VisibleRecovery(id);
        await recovered.Ready.WaitAsync(TimeSpan.FromSeconds(40));
        CheckRecoveryProfile(daily,recovered,id);
        await NativeTodoRestoreFlow.VerifyTarget(recovered,expected,id,true);
        await VerifyRecords(recovered.Core);
        await CloseWorkbench(recovered);
        Log("PASS separate process reopened the source and restored workspaces with the backed-up records");
    }
    private static void CheckRecoveryProfile(OriginalUiWindow daily,OriginalUiWindow recovered,string id)
    {
        var actual=Path.TrimEndingDirectorySeparator(Path.GetFullPath(recovered.Core.Environment.UserDataFolder));
        var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HaoduoyuWindowsPreview20261118R3.1","v1","Recovery",id,"WebView2");
        Check(actual.Equals(expected,StringComparison.OrdinalIgnoreCase) && !actual.Equals(Path.TrimEndingDirectorySeparator(daily.Core.Environment.UserDataFolder),StringComparison.OrdinalIgnoreCase),"restored WebView2 uses the distinct physical recovery profile");
    }
}
