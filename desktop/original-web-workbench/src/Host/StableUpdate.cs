#if DESKTOP_PRODUCTION
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using Haoduoyu.OriginalUi.Policy;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace Haoduoyu.OriginalUi;

internal sealed record StableUpdate(Version Version,string FileName,string Digest)
{
    private const string Repository="haohaoyu-AI/haoduoyu-desktop";
    internal const string Receipt="pending.bin";
    internal static (Version Version,string Digest)? ReadReceipt(string directory){
        string path=Path.Combine(directory,Receipt);
        FileSystemTrust.RejectLinksInExistingPath(path);
        if(!File.Exists(path))return null;
        var data=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        var parts=System.Text.Encoding.ASCII.GetString(data).Split(' ');
        return parts.Length==2 && Version.TryParse(parts[0],out var version)?(version,parts[1]):null;
    }
    internal static async Task<StableUpdate?> Pending(string directory,Version installed,CancellationToken cancel){
        if(ReadReceipt(directory) is not {} item || item.Version<=installed)return null;
        var (version,digest)=item;
        string path=Path.Combine(directory,$"Haoduoyu.Desktop-{version}-win-x64.msi");
        FileSystemTrust.RejectLinksInExistingPath(path);
        if(!File.Exists(path))return null;
        using var file=File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file,cancel)).Equals(digest,StringComparison.OrdinalIgnoreCase)
            ?new(version,path,digest):null;
    }
    /// <summary>Follows the Windows system proxy, including PAC, and connects directly when Windows has
    /// none. A bare <see cref="HttpClient"/> would ignore that and can hang with nothing on screen.</summary>
    internal static HttpClient CreateClient(ProxyChoice choice, WindowsSystemProxy system){
        var normalized=choice.Normalized();
        var handler=new SocketsHttpHandler{
            AllowAutoRedirect=true, UseCookies=false, ConnectTimeout=TimeSpan.FromSeconds(10),
            PooledConnectionLifetime=TimeSpan.FromMinutes(2),
            UseProxy=normalized.Mode!=ProxyMode.None,
            Proxy=normalized.Mode switch{
                ProxyMode.Manual when ProxyChoice.TryParseAddress(normalized.Address,out var manual)=>new WebProxy(manual),
                ProxyMode.System=>system,
                _=>null
            }
        };
        var http=new HttpClient(handler,disposeHandler:true){Timeout=Timeout.InfiniteTimeSpan};
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Haoduoyu-Desktop");
        return http;
    }
    /// <summary>A dropped download is an <see cref="HttpIOException"/> or an <see cref="IOException"/>
    /// wrapped around a socket failure. Those are not a full disk.</summary>
    internal static bool BrokeOff(Exception error){
        for(var cursor=error;cursor!=null;cursor=cursor.InnerException)
            if(cursor is HttpIOException or SocketException or AuthenticationException)return true;
        return false;
    }
    internal static bool MentionProxy(Exception error)=>
        error is TimeoutException or OperationCanceledException or HttpRequestException || BrokeOff(error);
    internal static string Explain(Exception error){
        for(var cursor=error;cursor!=null;cursor=cursor.InnerException){
            if(cursor is IOException && (cursor.HResult & 0xffff) is 32 or 33)return "安装包正被其他程序占用。请在文件释放后重试。";
            if(cursor is InvalidDataException data)
                return data.Message.Contains("摘要",StringComparison.Ordinal)
                    ? "安装包校验失败，已丢弃，没有安装。"
                    : "GitHub 上的发布信息不完整，请稍后再试。";
        }
        if(error is TimeoutException) return "下载卡住了，半天没有新数据。请确认代理后重试。";
        if(BrokeOff(error)) return "下载中途网络断了，没有装上。请重试。";
        if(error is OperationCanceledException) return "检查超时，GitHub 没有及时回应。请确认代理已打开后重试。";
        if(error is HttpRequestException http){
            if(http.StatusCode is {} code) return $"GitHub 没有给出安装包（{(int)code}）。请稍后再试。";
            return "连不上 GitHub。请确认代理已打开后重试。";
        }
        if(error is UnauthorizedAccessException)return "没有权限读写更新文件。请检查文件夹权限后重试。";
        if(error is IOException)return "更新文件读写失败。请检查磁盘空间和文件夹权限后重试。";
        if(error is JsonException or KeyNotFoundException or InvalidOperationException)
            return "GitHub 返回的更新信息无法识别，请稍后再试。";
        return "检查更新没有完成，请稍后重试。";
    }
    internal static async Task<StableUpdate?> Check(HttpClient http,string directory,Version installed,CancellationToken cancel,Action<Version,int>? progress=null,Version? suppressed=null){
        using var request=new HttpRequestMessage(HttpMethod.Get,$"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("Haoduoyu-Desktop/"+installed);
        using var apiLimit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        apiLimit.CancelAfter(TimeSpan.FromSeconds(25));
        using var response=await http.SendAsync(request,apiLimit.Token);
        response.EnsureSuccessStatusCode();
        var release=await response.Content.ReadFromJsonAsync<JsonElement>(apiLimit.Token);
        var tag=release.GetProperty("tag_name").GetString();
        if(release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag==null || !tag.StartsWith('v') || !Version.TryParse(tag[1..],out var version) ||
            version.Build<0 || version.Revision>=0 || tag!="v"+version || version<=installed || (suppressed!=null && version<=suppressed))return null;
        var name=$"Haoduoyu.Desktop-{version}-win-x64.msi";
        var asset=release.GetProperty("assets").EnumerateArray().Single(a=>a.GetProperty("name").GetString()==name);
        var digest=asset.GetProperty("digest").GetString();
        if(digest?.Length!=71 || !digest.StartsWith("sha256:",StringComparison.Ordinal) || !digest[7..].All(Uri.IsHexDigit))
            throw new InvalidDataException("发布包缺少 SHA-256");
        var path=Path.Combine(directory,name);
        FileSystemTrust.RejectLinksInExistingPath(path);
        Directory.CreateDirectory(directory);
        async Task<bool> Matches(string file){
            using var stream=File.OpenRead(file);
            return Convert.ToHexString(await SHA256.HashDataAsync(stream,cancel)).Equals(digest[7..],StringComparison.OrdinalIgnoreCase);
        }
        bool verified=File.Exists(path) && await Matches(path);
        var temp=Path.Combine(directory,Guid.NewGuid()+".partial");
        try{
            if(!verified){
                // Remove the invalid destination before downloading: a sharing violation
                // should not be discovered only after another full MSI has arrived.
                File.Delete(path);
                progress?.Invoke(version,0);
                // A local proxy accepts TCP at once. Give up when GitHub sends nothing for 40 seconds,
                // instead of leaving the button disabled until the 15-minute overall cap.
                var idle=TimeSpan.FromSeconds(40);
                using var headers=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                headers.CancelAfter(idle);
                HttpResponseMessage download;
                try{ download=await http.GetAsync($"https://github.com/{Repository}/releases/download/{tag}/{name}",HttpCompletionOption.ResponseHeadersRead,headers.Token); }
                catch(OperationCanceledException) when(!cancel.IsCancellationRequested){ throw new TimeoutException("下载长时间没有新数据"); }
                using(download){
                    download.EnsureSuccessStatusCode();
                    await using(var network=await download.Content.ReadAsStreamAsync(cancel))
                    await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        var buffer=new byte[128*1024];
                        long total=download.Content.Headers.ContentLength??-1, got=0;
                        int last=-1;
                        while(true){
                            int n;
                            using(var read=CancellationTokenSource.CreateLinkedTokenSource(cancel)){
                                read.CancelAfter(idle);
                                try{ n=await network.ReadAsync(buffer,read.Token); }
                                catch(OperationCanceledException) when(!cancel.IsCancellationRequested){ throw new TimeoutException("下载长时间没有新数据"); }
                            }
                            if(n==0)break;
                            await file.WriteAsync(buffer.AsMemory(0,n),cancel);
                            got+=n;
                            int pct=total>0?(int)Math.Min(99,got*100/total):0;
                            if(pct!=last){last=pct;progress?.Invoke(version,pct);}
                        }
                    }
                }
                if(!await Matches(temp))throw new InvalidDataException("安装包摘要不符");
                File.Move(temp,path,true);
            }
            var receipt=Path.Combine(directory,Receipt);
            FileSystemTrust.RejectLinksInExistingPath(receipt);
            var data=System.Text.Encoding.ASCII.GetBytes(version+" "+digest[7..]);
            await File.WriteAllBytesAsync(temp,ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser),cancel);
            File.Move(temp,receipt,true);
            return new(version,path,digest[7..]);
        }finally{File.Delete(temp);}
    }

    internal void InstallAfterExit(int pid){
        new UpdateInstallFailure(Version,"incomplete").Write(Path.GetDirectoryName(FileName)!);
        // Inputs are process environment values, never interpolated into executable script text.
        const string install="""
            $ErrorActionPreference='Stop'
            $path=$env:HdyUpdateMsi
            $log=Join-Path ([IO.Path]::GetDirectoryName($path)) 'install.log'
            try {
              Wait-Process -Id ([int]$env:HdyUpdatePid) -ErrorAction SilentlyContinue
              $sha=[Security.Cryptography.SHA256]::Create()
              $stream=[IO.File]::OpenRead($path)
              try {$digest=[BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')}
              finally {$stream.Dispose();$sha.Dispose()}
              if ($digest -ine $env:HdyUpdateDigest){throw 'Invalid installer digest'}
              $result=Start-Process "$env:SystemRoot/System32/msiexec.exe" -ArgumentList ('/i "'+$path+'" /qn /norestart /l*v "'+$log+'"') -Wait -PassThru
              if($result.ExitCode -notin 0,3010){throw "Installer failed ($($result.ExitCode))"}
              Remove-Item -LiteralPath $path -ErrorAction SilentlyContinue
              Remove-Item -LiteralPath ($log+'.error') -ErrorAction SilentlyContinue
            } catch {
              $reason=$_.Exception.Message
              for($e=$_.Exception; $e; $e=$e.InnerException){
                if(($e.HResult -band 65535) -in 32,33){$reason='busy';break}
                if($e -is [UnauthorizedAccessException]){$reason='access';break}
              }
              [IO.File]::WriteAllLines(($log+'.error'),[string[]]@($env:HdyUpdateVersion,$reason))
              if(Test-Path -LiteralPath $path){Move-Item -LiteralPath $path -Destination ($path+'.failed') -Force}
            } finally {
              $shortcut=Join-Path ([Environment]::GetFolderPath('Programs')) '好多鱼工作台/好多鱼工作台.lnk'
              try {Start-Process -FilePath $shortcut}
              catch {if(Test-Path -LiteralPath $env:HdyOldExe){Start-Process -FilePath $env:HdyOldExe}else{throw}}
            }
            """;
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe")){
            UseShellExecute=false,CreateNoWindow=true
        };
        start.ArgumentList.Add("-NoProfile");start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(install)));
        start.Environment["HdyUpdatePid"]=pid.ToString();
        start.Environment["HdyUpdateMsi"]=FileName;
        start.Environment["HdyUpdateDigest"]=Digest;
        start.Environment["HdyOldExe"]=Environment.ProcessPath;
        start.Environment["HdyUpdateVersion"]=Version.ToString();
        using var helper=Process.Start(start)??throw new InvalidOperationException("安装程序没有启动。");
    }
}

internal sealed partial class OriginalUiWindow
{
    private Func<Task>? checkUpdate;
    private Action? installUpdate;
    /// <summary>The verified newer version waiting to be installed, shown in the sidebar and in settings.</summary>
    private string? availableUpdate;
    private string updateCurrent=WorkbenchCaption.ProductVersion;
    private string updatePhase="",updateFound="",updateDetail="",updateCheckedAt="";
    private int updatePercent=-1;
    private string? notifiedUpdate;
    // Win32 toasts need a nonempty group for selective removal from notification history.
    private const string UpdateToastGroup="updates";
    private void PublishUpdateState(){
        try{
            if(!surfaceClosed && websiteReady && browser.CoreWebView2!=null && IsWebsite(Core.Source))
                Core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="desktop-update",version=availableUpdate,current=updateCurrent,
                    phase=updatePhase,found=updateFound,percent=updatePercent,detail=updateDetail,checkedAt=updateCheckedAt}));
        }catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException){}
    }
    private void SetUpdateStatus(string phase,string found="",int percent=-1,string detail="",bool stamp=false){
        updatePhase=phase;updateFound=found;updatePercent=percent;updateDetail=detail;
        if(stamp)updateCheckedAt=DateTime.UtcNow.AddHours(8).ToString("M月d日 HH:mm",System.Globalization.CultureInfo.InvariantCulture);
        PublishUpdateState();
    }
    private void ShowUpdateNotification(Version version){
        var argument=Protocol+":"+UpdateInstallToken.ToString("N");
        var xml=new XElement("toast",new XAttribute("launch",argument),new XAttribute("activationType","protocol"),
            new XElement("visual",new XElement("binding",new XAttribute("template","ToastGeneric"),
                new XElement("text","好多鱼工作台有新版本"),
                new XElement("text",version+" 已核对，点一下就安装。草稿和录音会先保存。"))),
            new XElement("actions",new XElement("action",new XAttribute("content","安装"),
                new XAttribute("arguments",argument),new XAttribute("activationType","protocol"))));
        var doc=new XmlDocument();doc.LoadXml(xml.ToString());
        var toast=new ToastNotification(doc){Tag="desktop-update",Group=UpdateToastGroup,ExpirationTime=DateTimeOffset.UtcNow.AddDays(2)};
        ToastNotificationManager.CreateToastNotifier(App.ProductionWorkspaceName).Show(toast);
    }
    internal void AddUpdateMenuItem(System.Windows.Forms.ContextMenuStrip menu){
        if(checkUpdate==null)return;
        menu.Items.Insert(0,new System.Windows.Forms.ToolStripMenuItem("⟳  检查更新",null,async (_,_)=>{
            ShowWorkspace();await checkUpdate();
        }));
    }
    internal void WatchUpdates(string root,HttpClient? transport=null,Version? installed=null,Action<StableUpdate>? handoff=null){
        var lifetime=new CancellationTokenSource();
        string directory=Path.Combine(root,"Updates");
        StableUpdate? pending=null;
        UpdateInstallFailure? failure=null;
        bool retryCard=false;
        var card=new UpdateCard{Visibility=Visibility.Collapsed};
        card.Resources.MergedDictionaries.Add(caption.Resources);
        Panel.SetZIndex(card,1000);windowSurface.Children.Add(card);
#if DESKTOP_NATIVE_STICKY_CANDIDATE
        // A WebView2 child HWND sits above WPF regardless of ZIndex. Keep its bounds clear
        // of the live update card, including wrapping text and the download progress bar.
        void ReserveUpdateCard() => recordingSurface.Padding=new Thickness(0,0,0,
            card.IsVisible ? card.ActualHeight+card.Margin.Top+card.Margin.Bottom : 0);
        card.IsVisibleChanged+=(_,_)=>ReserveUpdateCard();
        card.SizeChanged+=(_,_)=>ReserveUpdateCard();
#endif
        Version current=installed??Version.Parse(WorkbenchCaption.ProductVersion);
        updateCurrent=current.ToString();
        string? dismissed=null;
        int presentation=0;
        bool downloadHidden=false;
        card.Dismiss.Click+=(_,_)=>{downloadHidden=updatePhase=="downloading";dismissed=pending?.FileName;card.Visibility=Visibility.Collapsed;};
        StableUpdate? installing=null;
        Closed+=(_,_)=>{
            lifetime.Cancel();
            if(installing==null)return;
            try{
                if(handoff!=null)handoff(installing);
                else installing.InstallAfterExit(Environment.ProcessId);
            }catch(Exception ex){
                string reason=ex switch{
                    System.ComponentModel.Win32Exception win32=>"launch "+win32.NativeErrorCode,
                    IOException io when (io.HResult & 0xffff) is 32 or 33=>"busy",
                    IOException or UnauthorizedAccessException=>"access",
                    _=>"launch"
                };
                var blocked=new UpdateInstallFailure(installing.Version,reason);
                string help=blocked.Instructions+" 已保存的草稿和录音仍在。安装包："+installing.FileName;
                try{blocked.Write(directory);}
                catch(Exception saveError) when(saveError is IOException or UnauthorizedAccessException or InvalidDataException){
                    MessageBox.Show(help,"自动更新未完成",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                // App.OnExit releases the single-instance mutex before raising Exit.
                Application.Current.Exit+=(_,_)=>{
                    try{Process.Start(new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false})?.Dispose();}
                    catch(Exception){MessageBox.Show(help,"请从开始菜单重新打开工作台",MessageBoxButton.OK,MessageBoxImage.Warning);}
                };
            }
        };
        void Apply(){
            if(flushingClose || offlineDraftUnsaved)return;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            if(widgetRecorder?.IsRecording==true){MessageBox.Show(this,"请先停止并保存录音，再安装更新。");return;}
#endif
            TakeUpdateInstall();
            ForgetUpdateNotification();
            if(pending==null)return;
            installing=pending;exiting=true;Close();
            _=ResetAfterCancelledClose();
        }
        async Task ResetAfterCancelledClose(){
            while(flushingClose && !surfaceClosed)await Task.Delay(50);
            await Dispatcher.InvokeAsync(()=>{if(!surfaceClosed && !closeAuthorized){installing=null;exiting=false;}});

        }
        var systemProxy=transport==null?new WindowsSystemProxy():null;
        HttpClient? owned=null;
        ProxyChoice? ownedChoice=null;
        HttpClient Client(){
            if(transport!=null)return transport;
            systemProxy!.Invalidate();
            // The live workbench has no proxy setting. A network.json left by 3.5 or 3.6 must not
            // override the Windows proxy, or a person who can already reach GitHub cannot undo it.
            var choice=LiveWebsite?ProxyChoice.Default:LoadProxyChoice().Normalized();
            if(owned==null || ownedChoice!=choice){
                var previous=owned;
                owned=StableUpdate.CreateClient(choice,systemProxy);
                ownedChoice=choice;
                if(previous!=null)_=Task.Delay(TimeSpan.FromSeconds(60)).ContinueWith(_=>previous.Dispose(),TaskScheduler.Default);
            }
            return owned;
        }
        var gate=new SemaphoreSlim(1);
        void Status(string phase,string found="",int percent=-1,string detail="",bool stamp=false){
            void ApplyStatus()=>SetUpdateStatus(phase,found,percent,detail,stamp);
            if(Dispatcher.CheckAccess())ApplyStatus();
            else if(!Dispatcher.HasShutdownStarted)Dispatcher.Invoke(ApplyStatus);
        }
        void ShowInstallFailure(UpdateInstallFailure error,bool showCard,string? retryIssue=null){
            pending=null;
            availableUpdate=null;
            string summary=error.Summary+(retryIssue==null?"":" 重试时："+retryIssue);
            string detail=summary+" "+UpdateInstallFailure.Advice+" 日志："+Path.Combine(directory,UpdateInstallFailure.LogName);
            Status("failed",error.Version.ToString(),detail:detail,stamp:true);
            if(!showCard)return;
            presentation++;
            retryCard=true;
            card.Message.Text=summary+" ";
            var download=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("手动下载 MSI"));
            download.Click+=(_,_)=>OpenExternal("https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/latest");
            card.Message.Inlines.Add(download);
            card.Message.ToolTip=detail;
            card.Install.Content="再试一次";
            card.Install.Visibility=card.Visibility=Visibility.Visible;
        }
        // 手动检查立刻有反馈：后台检查或下载占着时也先亮出「正在检查更新…」，不等它结束。
        int manualWaiting=0;
        void ShowChecking(){
            if(updatePhase=="downloading"){
                // 后台正在下：把收起过的进度重新亮出来，不盖成「正在检查」。
                downloadHidden=false;
                if(Version.TryParse(updateFound,out var downloading))ShowDownload(downloading,Math.Max(0,updatePercent));
                return;
            }
            Status("checking");
            if(card.Visibility==Visibility.Visible && card.Install.Visibility==Visibility.Visible)return;
            presentation++;
            card.Message.Text="正在检查更新…";card.Message.ToolTip=null;
            card.Install.Visibility=Visibility.Collapsed;card.Visibility=Visibility.Visible;
        }
        // 下载进度放在窗口右下角，在哪个页面都看得到（2026-12-23 主人）。点 × 只收起这一次的进度，下好以后照常提示更新。
        void ShowDownload(Version version,int percent){
            void ApplyDownload(){
                if(downloadHidden)return;
                presentation++;
                card.Message.Text=$"正在下载 {version} · {percent}%";card.Message.ToolTip=null;
                card.Progress.Value=percent;card.Progress.Visibility=Visibility.Visible;
                card.Install.Visibility=Visibility.Collapsed;card.Visibility=Visibility.Visible;
            }
            if(Dispatcher.CheckAccess())ApplyDownload();
            else if(!Dispatcher.HasShutdownStarted)Dispatcher.Invoke(ApplyDownload);
        }
        // 后台检查撞上还能点的卡片（装好就能用的「更新」、上次没装成的「再试一次」）：不拿进度盖掉它，下载断了它还在。
        bool Actionable()=>card.Visibility==Visibility.Visible && card.Install.Visibility==Visibility.Visible && (pending!=null || retryCard);
        void EndDownload(){
            if(card.Progress.Visibility!=Visibility.Visible)return;
            presentation++;
            card.Progress.Visibility=card.Visibility=Visibility.Collapsed;
        }
        async Task Check(bool manual,bool first=false){
            if(manual){ShowChecking();manualWaiting++;}
            try{await gate.WaitAsync();}
            finally{if(manual)manualWaiting--;}
            try{
                if(lifetime.IsCancellationRequested)return;
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                deadline.CancelAfter(TimeSpan.FromMinutes(15));
                StableUpdate? cached=null;
                if(first){
                    failure=UpdateInstallFailure.Read(directory,current);
                    try{cached=await StableUpdate.Pending(directory,failure?.Version??current,deadline.Token);}
                    catch(CryptographicException){/* A receipt copied from another profile must be reverified online. */}
                    if(failure!=null && cached==null){
                        ForgetUpdateNotification();
                        ShowInstallFailure(failure,!failure.AlreadyShown(directory));
                    }
                }
                if(!manual && failure==null && manualWaiting==0)HideBrief();
                // A manual retry can leave a verified package ready for the install button.
                // Background checks still skip that failed version and look for a newer one.
                bool keepPrepared=!manual && failure!=null && pending?.Version==failure.Version;
                if(!keepPrepared){pending=null;availableUpdate=null;}
                if(cached==null && (manual || failure==null))Status("checking");
                downloadHidden=false;
                StableUpdate? found;
                try{
                    found=cached??await StableUpdate.Check(Client(),directory,current,deadline.Token,(version,pct)=>{
                        Status("downloading",version.ToString(),pct);
                        if(manual || !Actionable())ShowDownload(version,pct);
                    },manual?null:failure?.Version);
                }finally{EndDownload();}
                if(found==null && keepPrepared)return;
                pending=found;
                if(lifetime.IsCancellationRequested)return;
                availableUpdate=pending?.Version.ToString();
                if(pending!=null){
                    if(failure!=null && pending.Version>failure.Version)failure=null;
                    retryCard=false;
                    card.Install.Content="更新";
                    card.Message.ToolTip=null;
                    Status("ready",pending.Version.ToString(),100,stamp:true);
                    if(manual || dismissed!=pending.FileName){
                        presentation++;card.Message.Text=$"{current} → {pending.Version}";
                        card.Install.Visibility=card.Visibility=Visibility.Visible;
                    }
                    TryNotify(pending);
                }else if(failure!=null && !manual){
                    ShowInstallFailure(failure,false);
                }else{
                    availableUpdate=null;
                    Status("latest",stamp:true);
                    ForgetUpdateNotification();
                    if(manual)Brief("已是最新版");
                    else if(manualWaiting==0)card.Visibility=Visibility.Collapsed;
                }
            }catch(Exception ex){
                if(lifetime.IsCancellationRequested)return;
                var reason=StableUpdate.Explain(ex);
                if(StableUpdate.MentionProxy(ex))reason+="（"+ProxyHint()+"）";
                if(failure!=null){
                    if(!manual && pending?.Version==failure.Version){
                        Status("ready",pending.Version.ToString(),100,stamp:true);return;
                    }
                    ShowInstallFailure(failure,manual,manual?reason:null);
                    return;
                }
                Status("failed",detail:reason,stamp:true);
                if(manual)Brief("检查更新失败，请稍后再试。");
            }finally{gate.Release();}
        }
        void HideBrief(){
            void ApplyHide(){
                if(card.Install.Visibility!=Visibility.Visible){presentation++;card.Visibility=Visibility.Collapsed;}
            }
            if(Dispatcher.CheckAccess())ApplyHide();
            else if(!Dispatcher.HasShutdownStarted)Dispatcher.Invoke(ApplyHide);
        }
        void ForgetUpdateNotification(){
            notifiedUpdate=null;
            try{ToastNotificationManager.History.Remove("desktop-update",UpdateToastGroup,App.ProductionWorkspaceName);}catch(Exception){}
        }
        void TryNotify(StableUpdate update){
            if(notifiedUpdate==update.Version.ToString())return;
            try{
                ShowUpdateNotification(update.Version);
                notifiedUpdate=update.Version.ToString();
            }catch(Exception){
                if(card.Visibility!=Visibility.Visible){
                    presentation++;card.Message.Text=$"{current} → {update.Version}";
                    card.Install.Visibility=card.Visibility=Visibility.Visible;
                }
            }
        }
        string ProxyHint()=>LiveWebsite
            ?"当前跟随系统代理，没有系统代理时直接连接"
            :LoadProxyChoice().Mode switch{
                ProxyMode.None=>"当前设置为不使用代理",
                ProxyMode.Manual=>"当前使用手动代理",
                _=>"当前跟随系统代理，没有系统代理时直接连接"
            };
        async void Brief(string text){
            int epoch=++presentation;
            card.Message.Text=text;card.Install.Visibility=Visibility.Collapsed;card.Visibility=Visibility.Visible;
            await Task.Delay(3500);
            if(epoch==presentation)card.Visibility=Visibility.Collapsed;
        }
        card.Install.Click+=async (_,_)=>{if(retryCard)await Check(true);else Apply();};
        checkUpdate=()=>Check(true);
        installUpdate=()=>{
            if(!IsVisible || WindowState==WindowState.Minimized || loadingOffscreen)ShowWorkspace();
            if(pending!=null)Apply();
            else if(failure!=null)ShowInstallFailure(failure,true);
            else _=Check(true);
        };
        async Task Monitor(){
            try{
                await Check(false,true);
                while(!lifetime.IsCancellationRequested){await Task.Delay(TimeSpan.FromHours(4),lifetime.Token);await Check(false);}
            }catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
            finally{if(transport==null){owned?.Dispose();systemProxy?.Dispose();}}
        }
        _=Monitor();
    }
}
#endif
