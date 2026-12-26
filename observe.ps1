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
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs=& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if(!$vs -or !(Test-Path "$env:SystemRoot/System32/dbghelp.dll")){throw 'Required Microsoft C++ SDK or Windows DbgHelp unavailable'}
$vc=Join-Path $vs 'VC/Auxiliary/Build/vcvars64.bat'
$compiler='call "'+$vc+'" >nul 2>&1 && cl /nologo /W3 /EHsc /std:c++20 /D_CRT_SECURE_NO_WARNINGS close-stack.cpp /Fe:CloseSymbols.exe /link /SUBSYSTEM:CONSOLE'
$compilerOutput=& cmd.exe /d /c $compiler 2>&1
if($LASTEXITCODE -ne 0){
  $codes=[regex]::Matches(($compilerOutput -join ' '),'(?:LNK|C)[0-9]{4}') | ForEach-Object {$_.Value} | Sort-Object -Unique
  throw "Windows SDK build failed $codes"
}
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
  $evidence=(New-Item -ItemType Directory "$temp/evidence").FullName
  $start=[Diagnostics.ProcessStartInfo]::new((Join-Path $PWD 'CloseSymbols.exe'))
  $start.UseShellExecute=$false
  $start.CreateNoWindow=$true
  $start.RedirectStandardOutput=$true
  $start.RedirectStandardError=$true
  $start.Environment['CHECKED_HISTORY_DESKTOP']=$target
  $start.Environment.Remove('_NT_SYMBOL_PATH') | Out-Null
  $start.Environment.Remove('_NT_ALT_SYMBOL_PATH') | Out-Null
  $observer=[Diagnostics.Process]::Start($start)
  $lines=$observer.StandardOutput.ReadToEndAsync()
  $deadline=[DateTime]::UtcNow.AddSeconds(70)
  do{
    Start-Sleep -Milliseconds 300
    $app=Get-Process Haoduoyu.OriginalUi -ErrorAction SilentlyContinue | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1
  }until($app -or $observer.HasExited -or [DateTime]::UtcNow -gt $deadline)
  if(!$app -or $app.Path -ine $target -or $app.FileVersion -ne '3.11.9.0'){throw 'No matching candidate main window'}
  $hold=$app.Handle
  $deadline=[DateTime]::UtcNow.AddSeconds(55)
  $loaded=$false
  do {
    Start-Sleep -Milliseconds 250
    $loaded=(Test-Path "$loop/index.ok") -and (Test-Path "$loop/bundle.ok") -and (Test-Path "$loop/synthetic-auth.ok") -and (Test-Path "$loop/business.ok")
  }until($loaded -or $app.HasExited -or [DateTime]::UtcNow -gt $deadline)
  if($loaded){
    Write-Host 'Loopback 307 served the document, script, synthetic identity and authenticated app data successfully before close.'
    Start-Sleep -Seconds 10
  }
  if($app.HasExited -or !$app.CloseMainWindow()){throw 'Unable to request a normal close'}
  if(!$observer.WaitForExit(60000) -or !$app.WaitForExit(5000)){throw 'Close did not finish'}
  if(!$loaded){throw 'The synthetic application did not finish loading. No stack accepted.'}
  $saved=@($lines.GetAwaiter().GetResult() -split '[\r\n]+' | Where-Object {
    $_ -cmatch '^(?:exception 0x[0-9a-f]{8}|[A-Za-z0-9_.$:@?~<>-]{1,160}\+0x[0-9a-f]{1,8}(?: [A-Za-z0-9_.$:@?~<>-]{1,160}\+0x[0-9a-f]{1,8})?)$'
  })
  $saved | Set-Content "$evidence/close-symbols.txt"
  $saved | ForEach-Object {Write-Host $_}
  if($observer.ExitCode -ne $app.ExitCode){throw 'Unexpected observation result'}
  if($app.ExitCode -ne 0){throw ('Original application exit 0x{0:x8}' -f $app.ExitCode)}
  if(!$saved.Count){Write-Host 'No matching exception occurred while observing the loaded fixture close.'}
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
