#if DESKTOP_PRODUCTION
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Haoduoyu.OriginalUi.Policy;

namespace Haoduoyu.OriginalUi;

internal sealed record StableUpdate(Version Version,string FileName,string Digest)
{
    private const string Repository="haohaoyu-AI/haoduoyu-desktop";
    private const string Receipt="pending.bin";
    internal static async Task<StableUpdate?> Pending(string directory,Version installed,CancellationToken cancel){
        string receipt=Path.Combine(directory,Receipt);
        FileSystemTrust.RejectLinksInExistingPath(receipt);
        if(!File.Exists(receipt))return null;
        var data=ProtectedData.Unprotect(await File.ReadAllBytesAsync(receipt,cancel),null,DataProtectionScope.CurrentUser);
        var parts=System.Text.Encoding.ASCII.GetString(data).Split(' ');
        if(parts.Length!=2 || !Version.TryParse(parts[0],out var version) || version<=installed)return null;
        string path=Path.Combine(directory,$"Haoduoyu.Desktop-{version}-win-x64.msi");
        FileSystemTrust.RejectLinksInExistingPath(path);
        if(!File.Exists(path))return null;
        using var file=File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file,cancel)).Equals(parts[1],StringComparison.OrdinalIgnoreCase)
            ?new(version,path,parts[1]):null;
    }
    internal static async Task<StableUpdate?> Check(HttpClient http,string directory,Version installed,CancellationToken cancel){
        using var request=new HttpRequestMessage(HttpMethod.Get,$"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("Haoduoyu-Desktop/"+installed);
        using var response=await http.SendAsync(request,cancel);
        response.EnsureSuccessStatusCode();
        var release=await response.Content.ReadFromJsonAsync<JsonElement>(cancel);
        var tag=release.GetProperty("tag_name").GetString();
        if(release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            tag==null || !tag.StartsWith('v') || !Version.TryParse(tag[1..],out var version) ||
            version.Build<0 || version.Revision>=0 || tag!="v"+version || version<=installed)return null;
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
                using var download=await http.GetAsync($"https://github.com/{Repository}/releases/download/{tag}/{name}",HttpCompletionOption.ResponseHeadersRead,cancel);
                download.EnsureSuccessStatusCode();
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    await download.Content.CopyToAsync(file,cancel);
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
              Remove-Item -LiteralPath $path
            } catch {
              [IO.File]::WriteAllText(($log+'.error'),$_.Exception.Message)
              if(Test-Path -LiteralPath $path){Move-Item -LiteralPath $path -Destination ($path+'.failed') -Force}
            }
            $shortcut=Join-Path ([Environment]::GetFolderPath('Programs')) '好多鱼工作台/好多鱼工作台.lnk'
            Start-Process -FilePath $shortcut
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
        Process.Start(start)?.Dispose();
    }
}

internal sealed partial class OriginalUiWindow
{
    private Func<Task>? checkUpdate;
    private Action? installUpdate;
    /// <summary>The verified newer version waiting to be installed, shown in the sidebar and in settings.</summary>
    private string? availableUpdate;
    private void PublishUpdateState(){
        try{
            if(!surfaceClosed && websiteReady && browser.CoreWebView2!=null && IsWebsite(Core.Source))
                Core.PostWebMessageAsJson(JsonSerializer.Serialize(new {kind="desktop-update",version=availableUpdate,current=WorkbenchCaption.ProductVersion}));
        }catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.COMException){}
    }
    internal void AddUpdateMenuItem(System.Windows.Forms.ContextMenuStrip menu){
        if(checkUpdate==null)return;
        menu.Items.Insert(0,new System.Windows.Forms.ToolStripMenuItem("⟳  检查更新",null,async (_,_)=>{
            ShowWorkspace();await checkUpdate();
        }));
    }
    internal void WatchUpdates(string root,HttpClient? transport=null,Version? installed=null,Action<StableUpdate>? handoff=null){
        var lifetime=new CancellationTokenSource();
        StableUpdate? pending=null;
        var card=new UpdateCard{Visibility=Visibility.Collapsed};
        card.Resources.MergedDictionaries.Add(caption.Resources);
        Panel.SetZIndex(card,1000);windowSurface.Children.Add(card);
        Version current=installed??Version.Parse(WorkbenchCaption.ProductVersion);
        string? dismissed=null;
        int presentation=0;
        card.Dismiss.Click+=(_,_)=>{dismissed=pending?.FileName;card.Visibility=Visibility.Collapsed;};
        bool install=false;
        Closed+=(_,_)=>{
            lifetime.Cancel();
            if(install && pending!=null){
                if(handoff!=null)handoff(pending);
                else pending.InstallAfterExit(Environment.ProcessId);
            }
        };
        void Apply(){
            if(flushingClose || offlineDraftUnsaved)return;
#if DESKTOP_NATIVE_STICKY_CANDIDATE
            if(widgetRecorder?.IsRecording==true){MessageBox.Show(this,"请先停止并保存录音，再安装更新。");return;}
#endif
            install=true;exiting=true;Close();
            _=ResetAfterCancelledClose();
        }
        async Task ResetAfterCancelledClose(){
            while(flushingClose && !surfaceClosed)await Task.Delay(50);
            await Dispatcher.InvokeAsync(()=>{if(!surfaceClosed && !closeAuthorized){install=false;exiting=false;}});

        }
        card.Install.Click+=(_,_)=>Apply();
        var client=transport??new HttpClient();
        var gate=new SemaphoreSlim(1);
        async Task Check(bool manual,bool first=false){
            await gate.WaitAsync();
            try{
                if(lifetime.IsCancellationRequested)return;
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                deadline.CancelAfter(TimeSpan.FromMinutes(15));
                var directory=Path.Combine(root,"Updates");
                StableUpdate? cached=null;
                if(first){
                    try{cached=await StableUpdate.Pending(directory,current,deadline.Token);}
                    catch(CryptographicException){/* A receipt copied from another profile must be reverified online. */}
                }
                pending=cached??await StableUpdate.Check(client,directory,current,deadline.Token);
                if(lifetime.IsCancellationRequested)return;
                availableUpdate=pending?.Version.ToString();
                PublishUpdateState();
                if(pending!=null){
                    if(manual || dismissed!=pending.FileName){
                        presentation++;card.Message.Text=$"{current} → {pending.Version}";
                        card.Install.Visibility=card.Visibility=Visibility.Visible;
                    }
                    if(first && cached!=null)Apply();
                }else if(manual)Brief("已是最新版");
                else card.Visibility=Visibility.Collapsed;
            }catch(Exception ex) when(ex is HttpRequestException or IOException or InvalidDataException or CryptographicException or JsonException or OperationCanceledException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException){
                if(manual && !lifetime.IsCancellationRequested)Brief("检查更新失败，请稍后再试。");
            }finally{gate.Release();}
        }
        async void Brief(string text){
            int epoch=++presentation;
            card.Message.Text=text;card.Install.Visibility=Visibility.Collapsed;card.Visibility=Visibility.Visible;
            await Task.Delay(3500);
            if(epoch==presentation)card.Visibility=Visibility.Collapsed;
        }
        checkUpdate=()=>Check(true);
        installUpdate=()=>{if(pending!=null)Apply();else _=Check(true);};
        async Task Monitor(){
            try{
                await Check(false,true);
                while(!lifetime.IsCancellationRequested){await Task.Delay(TimeSpan.FromHours(4),lifetime.Token);await Check(false);}
            }catch(OperationCanceledException) when(lifetime.IsCancellationRequested){}
            finally{if(transport==null)client.Dispose();}
        }
        _=Monitor();
    }
}
#endif
