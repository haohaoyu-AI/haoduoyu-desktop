$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner required'}
$temp=$env:RUNNER_TEMP
$out=New-Item -ItemType Directory -Path "$temp/entry" -Force
$root=$env:GITHUB_WORKSPACE
$site=Join-Path $root 'live-website'
$lnk=Get-Item -LiteralPath (Join-Path ([Environment]::GetFolderPath('Programs')) '好多鱼工作台/好多鱼工作台.lnk')
$folder=(New-Object -ComObject Shell.Application).Namespace($lnk.DirectoryName)
$target=$folder.ParseName($lnk.Name).GetLink.Path
$command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
if($command -notmatch '^"([^"]+Haoduoyu\.OriginalUi\.exe)" "%1"$' -or $target -ine $Matches[1]){throw 'native link mismatch'}
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'Test domain not isolated'}
$cert=New-SelfSignedCertificate -DnsName 'haoduoyu.xyz' -CertStoreLocation Cert:\CurrentUser\My
$password=ConvertTo-SecureString 'runner-fixture' -AsPlainText -Force
Export-PfxCertificate -Cert $cert -FilePath "$temp/website-test.pfx" -Password $password | Out-Null
Export-Certificate -Cert $cert -FilePath "$temp/website-test.cer" | Out-Null
Import-Certificate -FilePath "$temp/website-test.cer" -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
$prev=Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue | Where-Object Path -eq $target
foreach($app in $prev){Stop-Process -Id $app.Id -Force; $app.WaitForExit()}
Set-Content "$temp/website-version.txt" 'B'
node ./seed-history.mjs
if($LASTEXITCODE){throw 'synthetic history seed unavailable'}
$server=Start-Process node -PassThru -ArgumentList @("$root/desktop/screenshots/history-live-fixture.mjs",$site,"$site/public",$temp,"layout-bridge") -RedirectStandardError "$temp/fixture-errors.txt" -RedirectStandardOutput "$temp/fixture-log.txt"
try {
  $deadline=[DateTime]::UtcNow.AddSeconds(100)
  while (!(Test-Path "$temp/website-ready.txt")) {
    if($server.HasExited -or [DateTime]::UtcNow -gt $deadline) {Get-Content "$temp/fixture-errors.txt" | Where-Object {$_ -notmatch 'cookie|session|token|[a-f0-9]{48}'} | Select-Object -First 12; throw 'isolated site did not start'}
    Start-Sleep -Milliseconds 350
  }
  if(Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue){throw 'not cold'}
  $env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS='--force-renderer-accessibility --no-proxy-server --host-resolver-rules="MAP haoduoyu.xyz 127.0.0.1, MAP * ~NOTFOUND"'
  Start-Process -FilePath $lnk.FullName
  $deadline=[DateTime]::UtcNow.AddSeconds(50)
  do {
    Start-Sleep -Milliseconds 400
    $p=Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1
  }until($p -or [DateTime]::UtcNow -ge $deadline)
  if(!$p -or $p.Path -ine $target){throw 'shortcut did not launch the registered app'}
  "Actual Start Menu path $($lnk.Directory.Name)\$($lnk.Name) -> $($p.Path)"
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File ./click-history.ps1 -appId $p.Id -out $out.FullName
  if($LASTEXITCODE){throw 'history click path failed'}
}finally{
  if(!$server.HasExited){Stop-Process -Id $server.Id -Force}
  if(Test-Path "$temp/history-count.json"){Get-Content "$temp/history-count.json"}
  Get-Content "$temp/fixture-errors.txt" | Where-Object {$_ -match '^fixture status'} | Select-Object -First 6
}
