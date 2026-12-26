$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:VERIFY_OS -notin @('windows-2022','windows-2025-vs2026')){throw 'Isolated Windows diagnostic required'}
if(@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count){throw 'Not isolated'}
$temp=$env:RUNNER_TEMP
$root=$env:GITHUB_WORKSPACE
$site=Join-Path $root 'live-website'
$wi=New-Object -ComObject WindowsInstaller.Installer
$upgradeCode='{C5979D93-B039-5389-8F05-872676F842A3}'
$profileRoot="$env:LOCALAPPDATA/HaoduoyuDesktop/v1"
$bad=$false
Copy-Item -LiteralPath ./desktop/original-web-workbench/global.json -Destination ./global.json
if((& dotnet --version).Trim() -ne '10.0.403'){throw 'Incorrect SDK'}
dotnet --version
$v='3.11.9'
$out="$temp/entry"
if((Test-Path $profileRoot) -or (Test-Path "$env:LOCALAPPDATA/HaoduoyuDesktopPreview/v1") -or (Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue)){throw 'Not a clean runner'}
  if(@($wi.RelatedProducts($upgradeCode)).Count){throw 'Pre-existing installation'}
  $msi=Join-Path $temp "checked-release/Haoduoyu.Desktop-3.11.9-win-x64.msi"
  $msi=(Get-Item -LiteralPath $msi).FullName
  "Resolved MSI $v digest $((Get-FileHash $msi).Hash)" | Tee-Object -FilePath "$out/setup.txt"
  $setup=Start-Process msiexec.exe -ArgumentList "/i `"$msi`" /qn /norestart" -Wait -PassThru
  $installed=@($wi.RelatedProducts($upgradeCode))
  $registered=if($installed.Count -eq 1){$wi.ProductInfo($installed[0],'VersionString')}else{'unavailable'}
  "Setup exit $($setup.ExitCode) expected $v registered $registered related $($installed.Count)" | Tee-Object -FilePath "$out/setup.txt" -Append
  if($setup.ExitCode -ne 0 -or $installed.Count -ne 1 -or $registered -ne $v){throw 'Clean install failed'}
  $lnk=Get-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Programs')) '好多鱼工作台/好多鱼工作台.lnk')
  $folder=(New-Object -ComObject Shell.Application).Namespace($lnk.DirectoryName)
  $target=$folder.ParseName($lnk.Name).GetLink.Path
  $command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
  if($command -notmatch '^"([^"]+Haoduoyu[.]OriginalUi[.]exe)" "%1"$' -or $target -ine $Matches[1]){throw 'Native link mismatch'}
  $dir=Split-Path -Parent $target
  $runtime=Join-Path (Split-Path -Parent $dir) 'Runtime'
  "Fresh $v verified MSI SHA256 $((Get-FileHash $msi).Hash) OS $env:VERIFY_OS." | Tee-Object -FilePath "$out/product.txt"
  $loop=(New-Item -ItemType Directory -Path "$temp/loop-$v").FullName
  Copy-Item "$temp/website-test.pfx" "$loop/"
  Set-Content "$loop/website-version.txt" 'B'
  $server=Start-Process node -WindowStyle Hidden -PassThru -ArgumentList @("$root/desktop/screenshots/latest-website-fixture.mjs",$site,"$site/public",$loop,"layout-bridge") -RedirectStandardError "$loop/fixture-errors.txt" -RedirectStandardOutput "$loop/fixture-log.txt"
  try {
    $deadline=[DateTime]::UtcNow.AddSeconds(100)
    while(!(Test-Path "$loop/website-ready.txt")){
      if($server.HasExited -or [DateTime]::UtcNow -gt $deadline){throw 'Isolated fixture did not start'}
      Start-Sleep -Milliseconds 350
    }
    $life=$env:VERIFY_OS -eq 'windows-2022'
    $project=if($life){'lifecycle'}else{'verify-desktop'}
    dotnet build "./$project/Probe.csproj" -c Release "-p:AppDir=$dir"
    if($LASTEXITCODE){throw 'Diagnostic build failed'}
    $base=(Resolve-Path "./$project/bin/Release/net10.0-windows10.0.17763.0/win-x64").Path
    $config="$base/Haoduoyu.OriginalUi.IntegrationTests.runtimeconfig.json"
    $json=Get-Content $config -Raw | ConvertFrom-Json
    foreach($framework in $json.runtimeOptions.frameworks){$framework.version='10.0.14'}
    $json.runtimeOptions | Add-Member -Name rollForward -MemberType NoteProperty -Value Disable -Force
    $json | ConvertTo-Json -Depth 20 | Set-Content $config -Encoding utf8NoBOM
    if(!$life){
      foreach($mode in @('control-100','once-100','once-75')){
        $case=(New-Item -ItemType Directory "$out/$mode").FullName
        & "$runtime/dotnet.exe" "$base/Haoduoyu.OriginalUi.IntegrationTests.dll" "$dir" "$case" "$mode" "$v"
        $actual=$LASTEXITCODE
        "$mode exit $actual" | Tee-Object -FilePath "$case/exit.txt"
        if($actual -ne 0){$bad=$true}
        Start-Sleep -Seconds 2
      }
    }else{
      Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Focus {
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
}
"@
      foreach($mode in @('shortcut','app-last','app-explicit','window-last','window-explicit')){
        $case=(New-Item -ItemType Directory "$out/$mode").FullName
        if((Test-Path $profileRoot) -or (Get-Process 'Haoduoyu.OriginalUi*' -ErrorAction SilentlyContinue)){throw 'No clean scope'}
        $nonce=[Guid]::NewGuid().ToString()
        New-Item -ItemType Directory -Force $profileRoot | Out-Null
        Set-Content "$profileRoot/lifetime-marker" $nonce
        $start=Get-Date
        if($mode -eq 'shortcut'){
          Start-Process -FilePath $lnk.FullName
          $deadline=[DateTime]::UtcNow.AddSeconds(50)
          do{
            Start-Sleep -Milliseconds 250
            $p=Get-Process Haoduoyu.OriginalUi -ErrorAction SilentlyContinue | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1
          }until($p -or [DateTime]::UtcNow -ge $deadline)
          if(!$p -or $p.Path -ine $target -or $p.FileVersion -ne '3.11.9.0'){throw 'No matching installed shortcut app'}
        }else{
          $env:DOTNET_ROOT_X64=$runtime
          $env:DOTNET_ROOT=$runtime
          $argsForProbe='"'+$dir+'" "'+$case+'" '+$mode
          $p=Start-Process -FilePath "$base/Haoduoyu.OriginalUi.IntegrationTests.exe" -ArgumentList $argsForProbe -PassThru
        }
        $hold=$p.Handle
        if($mode -ne 'shortcut'){
          $deadline=[DateTime]::UtcNow.AddSeconds(45)
          while(!(Test-Path "$case/ready.txt") -and !$p.HasExited -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 200}
          if(!(Test-Path "$case/ready.txt")){$bad=$true}
        }
        if(!$p.HasExited){Start-Sleep -Seconds 10}
        $at=0
        $front=$false
        $accepted=$false
        if(!$p.HasExited){
          $p.Refresh()
          $front=([Focus]::GetForegroundWindow() -eq $p.MainWindowHandle -and $p.MainWindowHandle -ne 0)
          $webview=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id) AND Name='msedgewebview2.exe'" | ForEach-Object {(Get-Process -Id $_.ProcessId).FileVersion} | Sort-Object -Unique)
          $clr=($p.Modules | Where-Object {$_.ModuleName -eq 'coreclr.dll'} | Select-Object -First 1).FileName
          $bundled=($clr -ieq (Join-Path $runtime 'shared/Microsoft.NETCore.App/10.0.14/coreclr.dll'))
          "$mode version $($p.FileVersion) PID $($p.Id) foreground $front WebView2 $($webview -join ',') bundled 10.0.14 $bundled" | Tee-Object -FilePath "$case/process.txt"
          if(!$webview.Count -or !$bundled){$bad=$true}
          $p.Modules | Where-Object {$_.ModuleName -in @('coreclr.dll','textinputframework.dll','msctf.dll','Windows.UI.dll','WebView2Loader.dll','PresentationFramework.dll','combase.dll','mscoree.dll','WindowsAppRuntime.dll','twinapi.appcore.dll','Windows.UI.Xaml.dll','TextInputHost.dll','UIAutomationCore.dll','WinTypes.dll')} | ForEach-Object {
              [ordered]@{module=$_.ModuleName;version=$_.FileVersionInfo.FileVersion}
          } | ConvertTo-Json | Set-Content "$case/modules.json"
          $at=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
          $accepted=$p.CloseMainWindow()
          if(!$p.WaitForExit(35000)){throw 'Normal close timed out'}
        }
        $exit=$p.ExitCode
        "$mode closeRequested=$at accepted=$accepted foreground=$front exit=$exit finished=$([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds())" | Tee-Object -FilePath "$case/exit.txt"
        if(!$accepted -or !$front -or $exit -ne 0){$bad=$true}
        Start-Sleep -Seconds 3
        if(Test-Path "$case/lifetime.ndjson"){Get-Content "$case/lifetime.ndjson"}
        # Windows Application Error event fields only. Do not create dumps or copy paths, file names of documents, or arguments.
        Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$start;Id=1000} -ErrorAction SilentlyContinue | ForEach-Object {
          $event=$_
          $data=([xml]$event.ToXml()).Event.EventData.Data
          if($data.Count -ge 9 -and $data[0].InnerText -match '^Haoduoyu[.]OriginalUi([.]IntegrationTests)?[.]exe$'){
            [ordered]@{time=([DateTimeOffset]$event.TimeCreated).ToUnixTimeMilliseconds();app=$data[0].InnerText;appVersion=$data[1].InnerText;module=$data[3].InnerText;moduleVersion=$data[4].InnerText;exception=$data[6].InnerText;offset=$data[7].InnerText;process=$data[8].InnerText} | ConvertTo-Json -Compress
          }elseif($event.Message -match 'Haoduoyu[.]OriginalUi'){
            $event.Message.Split([char]10) | Where-Object {$_ -match '^(Exception code|Exception Code|Faulting application name|Faulting module name|Fault offset|Faulting process id):'} | ForEach-Object {$_.Trim()}
          }
        } | Tee-Object -FilePath "$case/events.txt"
        if((Get-Content "$profileRoot/lifetime-marker" -Raw).Trim() -ne $nonce){throw 'Not our temporary scope'}
        Rename-Item -LiteralPath $profileRoot -NewName "retained-$mode"
      }
    }
  }finally{
    if(!$server.HasExited){Stop-Process -Id $server.Id -Force}
  }
if($bad){throw 'The diagnostic found an abnormal process, incomplete observation or missing visible region'}
