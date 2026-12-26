$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or [Environment]::OSVersion.Version.Build -ne 20348){throw 'Temporary Windows Server 2022 required'}
if((git rev-parse HEAD^1) -ne '77d3e6f7dc609377ab557948e795e9cf7202b3aa'){throw 'Unexpected product revision'}
$temp=$env:RUNNER_TEMP
$artifact=Join-Path $temp 'checked-release/Haoduoyu.Desktop-3.11.9-win-x64.msi'
if((Get-FileHash $artifact).Hash -ine 'bd29d59c2320c35f2070421d6e534a40033b39070dcc16acc8067d1ce13da533'){throw 'Unexpected installer digest'}
if((Test-Path "$env:LOCALAPPDATA/HaoduoyuDesktop/v1") -or (Test-Path "$env:LOCALAPPDATA/HaoduoyuDesktopPreview/v1") -or (Get-Process Haoduoyu.OriginalUi -ErrorAction SilentlyContinue)){throw 'Pre-existing profile or process'}
$wi=New-Object -ComObject WindowsInstaller.Installer
$upgrade='{C5979D93-B039-5389-8F05-872676F842A3}'
if(@($wi.RelatedProducts($upgrade)).Count){throw 'Not a clean runner'}
$report=(New-Item -ItemType Directory "$temp/evidence").FullName
function Record([string]$line){$line | Tee-Object -FilePath "$report/runtime.txt" -Append}
function Get-MicrosoftRuntime {
  $installerName='MicrosoftEdgeWebView2RuntimeInstallerX64.exe'
  $download=Join-Path $temp $installerName
  $source=[Uri]'https://go.microsoft.com/fwlink/?linkid=2124701'
  $handler=[Net.Http.HttpClientHandler]::new()
  $handler.AllowAutoRedirect=$false
  $client=[Net.Http.HttpClient]::new($handler)
  $client.Timeout=[TimeSpan]::FromSeconds(140)
  try {
    for($n=0;$n -lt 6;$n++){
      if(!$source.IsAbsoluteUri -or $source.Scheme -ne 'https' -or !$source.IsDefaultPort -or $source.UserInfo -or
        !$source.IdnHost.EndsWith('.microsoft.com',[StringComparison]::OrdinalIgnoreCase)){throw 'Not a Microsoft HTTPS source'}
      Record "Source $($source.IdnHost)"
      $response=$client.GetAsync($source,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
      try {
        if([int]$response.StatusCode -in @(301,302,303,307,308)){
          $source=[Uri]::new($source,$response.Headers.Location)
          continue
        }
        if([int]$response.StatusCode -ne 200 -or $response.Content.Headers.ContentType.MediaType -like 'text/*'){
          throw 'Direct Microsoft runtime download unavailable. No prompts or terms accepted.'
        }
        if([Uri]::UnescapeDataString($source.Segments[-1]) -ine $installerName){throw 'Unexpected source filename'}
        $stream=[IO.File]::Open($download,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try{$response.Content.CopyToAsync($stream).GetAwaiter().GetResult() | Out-Null}
        finally{$stream.Dispose()}
        break
      }finally{$response.Dispose()}
    }
  }finally{$client.Dispose()}
  if(!(Test-Path $download)){throw 'No direct Microsoft installer'}
  $webview=Get-Item -LiteralPath $download
  $signature=Get-AuthenticodeSignature -LiteralPath $webview.FullName
  if($webview.Name -cne $installerName -or $signature.Status -ne 'Valid' -or
     $signature.SignerCertificate.GetNameInfo('SimpleName',$false) -cne 'Microsoft Corporation'){throw 'Installer signature or signer mismatch'}
  $script:updateHash=(Get-FileHash -LiteralPath $webview.FullName).Hash
  Record "File $installerName Authenticode Valid Microsoft Corporation SHA256 $script:updateHash"
  $script:runtimeExe=$webview.FullName
}
function Measure-NormalClose([string]$mode) {
  if((Test-Path $profileRoot) -or (Test-Path "$env:LOCALAPPDATA/HaoduoyuDesktopPreview/v1") -or
    (Get-Process Haoduoyu.OriginalUi -ErrorAction SilentlyContinue)){throw 'Existing profile or process. Skipped.'}
  if((Get-FileHash -LiteralPath $target).Hash -cne $programHash){throw 'Application changed'}
  $nonce=[Guid]::NewGuid().ToString()
  New-Item -ItemType Directory -Force $profileRoot | Out-Null
  Set-Content "$profileRoot/synthetic-201" $nonce
  foreach($key in @('index','bundle','synthetic-auth','business')){
    if(Test-Path "$loop/$key.ok"){Rename-Item -LiteralPath "$loop/$key.ok" -NewName "initial-$key.ok"}
  }
  if(![Net.Dns]::GetHostAddresses('haoduoyu.xyz').Length -or
    @([Net.Dns]::GetHostAddresses('haoduoyu.xyz')|Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count){throw 'Isolation unavailable'}
  $start=Get-Date
  $app=Start-Process -FilePath $target -PassThru
  $hold=$app.Handle
  $deadline=[DateTime]::UtcNow.AddSeconds(70)
  do{
    Start-Sleep -Milliseconds 350
    $app.Refresh()
    $loaded=(Test-Path "$loop/index.ok") -and (Test-Path "$loop/bundle.ok") -and (Test-Path "$loop/synthetic-auth.ok") -and (Test-Path "$loop/business.ok")
  }until(($loaded -and $app.MainWindowHandle -ne 0) -or $app.HasExited -or [DateTime]::UtcNow -ge $deadline)
  if($app.HasExited -or !$loaded -or $app.MainWindowHandle -eq 0 -or $app.Path -ine $target -or $app.FileVersion -ne '3.11.9.0'){
    throw 'Required app version, window or loopback readiness missing'
  }
  Start-Sleep -Seconds 10
  $children=@(Get-CimInstance Win32_Process -Filter "ParentProcessId=$($app.Id) AND Name='msedgewebview2.exe'" | ForEach-Object {Get-Process -Id $_.ProcessId})
  $childHandles=@($children | ForEach-Object {$_.Handle})
  $versions=@($children | ForEach-Object {$_.FileVersion} | Sort-Object -Unique)
  if($versions.Count -ne 1 -or $versions[0] -notmatch '^\d+\.\d+\.\d+\.\d+$'){throw 'Runtime version not observable'}
  $script:actualVersion=[Version]$versions[0]
  Record "$mode EXE 3.11.9.0 child WebView2 $script:actualVersion loopback307 index=200 bundle=200 syntheticIdentity=200 data=200"
  if(!$app.CloseMainWindow()){throw 'Normal close rejected'}
  if(!$app.WaitForExit(45000)){throw 'Normal close timeout'}
  $result=$app.ExitCode
  $code='0x{0:x8}' -f $result
  Record "$mode exit $result $code"
  if($result -ne 0){$script:failed=$true}
  Start-Sleep -Seconds 5
  $found=0
  $same=$false
  foreach($event in @(Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$start;Id=1000} -ErrorAction SilentlyContinue)){
    $data=$event.Properties
    if($data.Count -lt 9 -or $data[0].Value -ine 'Haoduoyu.OriginalUi.exe'){continue}
    $procHex=([string]$data[8].Value) -replace '^0x',''
    if([Convert]::ToInt64($procHex,16) -ne $app.Id -and "$($data[8].Value)" -ne "$($app.Id)"){continue}
    $found++
    $module=[IO.Path]::GetFileName([string]$data[3].Value)
    $exception=(([string]$data[6].Value) -replace '^0x','').ToLowerInvariant()
    $offset=(([string]$data[7].Value) -replace '^(?:0x)?0*','').ToLowerInvariant()
    if($event.Message -match '(?im)^Exception code: 0x([0-9a-f]{8})'){$exception=$Matches[1].ToLowerInvariant()}
    if($event.Message -match '(?im)^Fault offset: 0x0*([0-9a-f]+)'){$offset=$Matches[1].ToLowerInvariant()}
    if($module -match '^[A-Za-z0-9_.-]+$' -and $exception -match '^[0-9a-f]{8}$' -and $offset -match '^[0-9a-f]+$'){
      Record "$mode ApplicationError $module 0x$exception +0x$offset"
    }
    if($module -ieq 'textinputframework.dll' -and $exception -eq 'e0464645' -and $offset -eq '19617'){$same=$true}
  }
  Record "$mode applicationErrors=$found matching=$same"
  if($found){$script:failed=$true}
  foreach($child in $children){if(!$child.HasExited -and !$child.WaitForExit(15000)){throw 'Old WebView2 process still present'}}
  if((Get-Content "$profileRoot/synthetic-201" -Raw).Trim() -ne $nonce){throw 'Unexpected synthetic workspace'}
  # Preserve the entire temporary profile unchanged. Neither pass opens an existing workspace.
  Rename-Item -LiteralPath $profileRoot -NewName "retained-synthetic-$mode"
}
$profileRoot="$env:LOCALAPPDATA/HaoduoyuDesktop/v1"
$failed=$false
Get-MicrosoftRuntime
# Fresh Actions worker only. Keep the existing 307 loopback fixture temporary.
$hostsFile="$env:SystemRoot/System32/drivers/etc/hosts"
$previous=[IO.File]::ReadAllBytes($hostsFile)
$loop=(New-Item -ItemType Directory "$temp/local-307").FullName
$root=$env:GITHUB_WORKSPACE
$site=Join-Path $root 'live-website'
$cert=$null
$server=$null
try {
  Add-Content $hostsFile -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz generativelanguage.googleapis.com`r`n::1 haoduoyu.xyz generativelanguage.googleapis.com"
  ipconfig /flushdns | Out-Null
  if(@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count){throw 'Not isolated'}
  $cert=New-SelfSignedCertificate -DnsName 'haoduoyu.xyz' -CertStoreLocation Cert:\CurrentUser\My
  $password=ConvertTo-SecureString 'runner-fixture' -AsPlainText -Force
  Export-PfxCertificate -Cert $cert -FilePath "$loop/website-test.pfx" -Password $password | Out-Null
  Export-Certificate -Cert $cert -FilePath "$loop/website-test.cer" | Out-Null
  Import-Certificate -FilePath "$loop/website-test.cer" -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
  Set-Content "$loop/website-version.txt" 'B'
  # The readiness marker is set only from completed HTTP responses on this local synthetic server.
  $inject=@'
    const localClient=req.socket.remoteAddress==='127.0.0.1';
    res.once('finish',()=>{
      if(!localClient||res.statusCode!==200||req.method!=='GET')return;
      const label=url.pathname==='/'?'index':url.pathname==='/app.js'?'bundle':
        url.pathname==='/api/v1/auth/me'?'synthetic-auth':
        url.pathname.startsWith('/api/v1/')&&!url.pathname.startsWith('/api/v1/auth/')?'business':null;
      if(label)void writeFile(resolve(temp,label+'.ok'),'ok');
    });
'@
  $fixture=Join-Path $root 'desktop/screenshots/latest-website-fixture.mjs'
  $copy=Join-Path $root 'desktop/screenshots/temporary-close-fixture.mjs'
  $code=Get-Content -Raw $fixture
  $needle="    if (req.headers.host !== 'haoduoyu.xyz') {res.writeHead(403).end(); return;}"
  if(!$code.Contains($needle)){throw 'Local readiness check unavailable'}
  $code.Replace($needle,$needle+[Environment]::NewLine+$inject) | Set-Content -Encoding utf8NoBOM $copy
  $server=Start-Process node -WindowStyle Hidden -PassThru -ArgumentList @($copy,$site,"$site/public",$loop,"layout-bridge")
  $deadline=[DateTime]::UtcNow.AddSeconds(70)
  while(!(Test-Path "$loop/website-ready.txt")){
    if($server.HasExited -or [DateTime]::UtcNow -gt $deadline){throw 'Fixture not ready'}
    Start-Sleep -Milliseconds 250
  }
$msi=(Get-Item -LiteralPath $artifact).FullName
$setup=Start-Process msiexec.exe -ArgumentList ('/i "'+$msi+'" /qn /norestart') -Wait -PassThru
$installed=@($wi.RelatedProducts($upgrade))
if($setup.ExitCode -ne 0 -or $installed.Count -ne 1 -or $wi.ProductInfo($installed[0],"VersionString") -ne '3.11.9'){throw 'Clean install failed'}
try{
  $command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
  if($command -notmatch '^"([^"]+Haoduoyu[.]OriginalUi[.]exe)" "%1"$'){throw 'Unrecognized installed app'}
  $target=(Get-Item -LiteralPath $Matches[1]).FullName
  if([Diagnostics.FileVersionInfo]::GetVersionInfo($target).FileVersion -ne '3.11.9.0'){throw 'Wrong executable version'}
  $programHash=(Get-FileHash -LiteralPath $target).Hash
  Record "Client MSI SHA256 $((Get-FileHash $msi).Hash)"
  Record "Client EXE SHA256 $programHash"
  Measure-NormalClose 'before'
  $baseline=$script:actualVersion
  if($baseline.Major -ne 131){throw 'The old 131 runtime was not observed. Stop without changing it.'}
  if((Get-FileHash -LiteralPath $script:runtimeExe).Hash -cne $script:updateHash){throw 'Microsoft installer changed'}
  # Microsoft's standard Evergreen update command from DesktopSetup.wxs. Never accept or click a prompt.
  $update=Start-Process -FilePath $script:runtimeExe -ArgumentList '/silent /install' -PassThru
  if(!$update.WaitForExit(145000)){throw 'No unattended Microsoft update available'}
  Record "Official installer exit $($update.ExitCode)"
  if($update.ExitCode -ne 0){throw 'Microsoft update unavailable on this runner'}
  Start-Sleep -Seconds 5
  $clientKey='Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
  $versions=@(foreach($key in @("HKLM:\SOFTWARE\WOW6432Node\$clientKey","HKLM:\SOFTWARE\$clientKey","HKCU:\Software\$clientKey")){
     if(!(Test-Path -LiteralPath $key)){continue}
     $pv=(Get-Item -LiteralPath $key).GetValue("pv")
     if($pv -match '^\d+\.\d+\.\d+\.\d+$'){[Version]$pv}
  })
  Record "Post-update registered versions $($versions -join ',')"
  if(!@($versions | Where-Object {$_ -gt $baseline}).Count){throw 'No updated runtime is registered'}
  Measure-NormalClose 'after'
  if($script:actualVersion -le $baseline){throw 'Child process did not use a newer version'}
  if((Get-FileHash -LiteralPath $target).Hash -cne $programHash){throw 'Installed application changed'}
  Record "Paired observation complete. Same executable and local fixture. Runtime $baseline -> $script:actualVersion"
  if($script:failed){throw 'Preserved non-zero application close or Windows event'}
}finally{
  if(!(Get-Process Haoduoyu.OriginalUi -ErrorAction SilentlyContinue)){
    $uninstall=Start-Process msiexec.exe -ArgumentList "/x $($installed[0]) /qn /norestart" -Wait -PassThru
    if($uninstall.ExitCode -ne 0){Write-Warning 'Synthetic MSI uninstall did not complete'}
  }
}
}finally{
  if($server -and !$server.HasExited){Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue}
  [IO.File]::WriteAllBytes($hostsFile,$previous)
  ipconfig /flushdns | Out-Null
  if($cert){
    Remove-Item -LiteralPath ("Cert:\LocalMachine\Root\"+$cert.Thumbprint) -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath ("Cert:\CurrentUser\My\"+$cert.Thumbprint) -DeleteKey -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath "$loop/website-test.cer","$loop/website-test.pfx" -ErrorAction SilentlyContinue
  }
}
