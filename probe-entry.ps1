$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:PAIR_ORDER -notin @('89','98')){throw 'Isolated Windows crossover required'}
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
function Record-Workspace([string]$phase){
  $live=@(Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue)
  $stable=Test-Path -LiteralPath $profileRoot
  $previous=Test-Path -LiteralPath "$env:LOCALAPPDATA/HaoduoyuDesktopPreview/v1"
  "$phase stable=$stable preview=$previous processes=$($live.Count)" | Tee-Object -FilePath "$out/workspace.txt" -Append
}
foreach($suffix in $env:PAIR_ORDER.ToCharArray()){
  $v="3.11.$suffix"
  $out=(New-Item -ItemType Directory -Path "$temp/entry/$v").FullName
  $exeOut=(New-Item -ItemType Directory -Path "$out/shortcut").FullName
  $probeOut=(New-Item -ItemType Directory -Path "$out/probe").FullName
  Record-Workspace 'pre-install'
  if((Test-Path $profileRoot) -or (Test-Path "$env:LOCALAPPDATA/HaoduoyuDesktopPreview/v1") -or (Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue)){throw 'Pre-existing workspace or running app'}
  if(@($wi.RelatedProducts($upgradeCode)).Count){throw 'Pre-existing installation'}
  $msi=if($v -eq '3.11.8'){"$temp/Haoduoyu.Desktop-3.11.8-win-x64.msi"}else{"$temp/checked-release/Haoduoyu.Desktop-3.11.9-win-x64.msi"}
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
  "Fresh $v verified MSI SHA256 $((Get-FileHash $msi).Hash) order $env:PAIR_ORDER." | Tee-Object -FilePath "$out/product.txt"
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
    # Only create a synthetic viewport in a new temporary worker profile.
    if(Test-Path $profileRoot){throw 'Not a fresh synthetic profile'}
    $sub=(New-Item -ItemType Directory -Force "$profileRoot/Haoduoyu/OriginalWebWorkbench/v1").FullName
    $nonce=[Guid]::NewGuid().ToString()
    Set-Content "$profileRoot/crossover-marker" $nonce
    Set-Content "$sub/window-placement.json" '{"Left":24,"Top":24,"Right":1000,"Bottom":696,"Maximized":false,"Zoom":75}'
    Start-Process -FilePath $lnk.FullName
    $deadline=[DateTime]::UtcNow.AddSeconds(65)
    do {
      Start-Sleep -Milliseconds 400
      $p=Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1
    }until($p -or [DateTime]::UtcNow -ge $deadline)
    if(!$p -or $p.Path -ine $target -or $p.FileVersion -ne "$v.0"){throw 'Shortcut did not launch the matching installed build'}
    $handle=$p.Handle
    Start-Sleep -Seconds 5
    $webview=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($p.Id) AND Name='msedgewebview2.exe'" | ForEach-Object {(Get-Process -Id $_.ProcessId).FileVersion} | Sort-Object -Unique)
    $clr=($p.Modules | Where-Object {$_.ModuleName -eq 'coreclr.dll'} | Select-Object -First 1).FileName
    $bundled=($clr -ieq (Join-Path $runtime 'shared/Microsoft.NETCore.App/10.0.14/coreclr.dll'))
    "Shortcut verified $($p.FileVersion) PID $($p.Id) WebView2 $($webview -join ',') bundled 10.0.14 $bundled" | Tee-Object -FilePath "$out/product.txt" -Append
    if(!$webview.Count -or !$bundled){$bad=$true}
    powershell.exe -NoProfile -File ./click-history.ps1 -appId $p.Id -out $exeOut
    $walk=$LASTEXITCODE
    if(!$p.HasExited -and !$p.CloseMainWindow()){throw 'Normal close not accepted'}
    if(!$p.WaitForExit(40000)){throw 'Normal close timed out'}
    "$v EXE exit $($p.ExitCode) interaction exit $walk" | Tee-Object -FilePath "$out/client-exit.txt"
    if($p.ExitCode -ne 0 -or $walk -ne 0){$bad=$true}
    Start-Sleep -Seconds 4
    Record-Workspace 'after-app'
    # Independent observation of the matching installed DLL on the same bundled runtime.
    dotnet build ./verify-desktop/Probe.csproj -c Release "-p:AppDir=$dir"
    if($LASTEXITCODE){throw 'Diagnostic build failed'}
    $config="./verify-desktop/bin/Release/net10.0-windows10.0.17763.0/win-x64/Haoduoyu.OriginalUi.IntegrationTests.runtimeconfig.json"
    $json=Get-Content $config -Raw | ConvertFrom-Json
    foreach($framework in $json.runtimeOptions.frameworks){$framework.version='10.0.14'}
    $json.runtimeOptions | Add-Member -Name rollForward -MemberType NoteProperty -Value Disable -Force
    $json | ConvertTo-Json -Depth 20 | Set-Content $config -Encoding utf8NoBOM
    & "$runtime/dotnet.exe" ./verify-desktop/bin/Release/net10.0-windows10.0.17763.0/win-x64/Haoduoyu.OriginalUi.IntegrationTests.dll "$dir" "$probeOut" direct "$v"
    $diagnosticExit=$LASTEXITCODE
    "$v probe exit $diagnosticExit" | Tee-Object -FilePath "$out/client-exit.txt" -Append
    if($diagnosticExit -ne 0){$bad=$true}
    Record-Workspace 'after-probe'
  }finally{
    if(!$server.HasExited){Stop-Process -Id $server.Id -Force}
  }
  Start-Sleep -Seconds 3
  $remove=Start-Process msiexec.exe -ArgumentList "/x $($installed[0]) /qn /norestart" -Wait -PassThru
  "MSI uninstall exit $($remove.ExitCode)" | Tee-Object -FilePath "$out/product.txt" -Append
  if($remove.ExitCode -ne 0 -or @($wi.RelatedProducts($upgradeCode)).Count){throw 'Isolated MSI uninstall failed'}
  Record-Workspace 'after-uninstall'
  # The installed component probe uses a private WebView2 directory. App.ActivationDirectory
  # can also create a global workspace marker. Wait for both processes before retaining the tree.
  if(Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue){throw 'Unexpected process after uninstall'}
  if((Get-Content "$profileRoot/crossover-marker" -Raw).Trim() -ne $nonce){throw 'This is not our temporary profile'}
  Rename-Item -LiteralPath $profileRoot -NewName "retained-synthetic-$v"
  Record-Workspace 'retained'
  if(Test-Path $profileRoot){throw 'Synthetic workspace still present'}
}
if($bad){throw 'One or more foreground, process identity, observation or exit assertions failed'}
