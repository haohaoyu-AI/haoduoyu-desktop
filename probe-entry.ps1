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
Set-Content "$temp/website-version.txt" 'B'
node ./seed-history.mjs
if($LASTEXITCODE){throw 'synthetic history seed unavailable'}
$server=Start-Process node -WindowStyle Hidden -PassThru -ArgumentList @("$root/desktop/screenshots/history-live-fixture.mjs",$site,"$site/public",$temp,"layout-bridge") -RedirectStandardError "$temp/fixture-errors.txt" -RedirectStandardOutput "$temp/fixture-log.txt"
try {
  $deadline=[DateTime]::UtcNow.AddSeconds(100)
  while (!(Test-Path "$temp/website-ready.txt")) {
    if($server.HasExited -or [DateTime]::UtcNow -gt $deadline) {Get-Content "$temp/fixture-errors.txt" | Where-Object {$_ -notmatch 'cookie|session|token|[a-f0-9]{48}'} | Select-Object -First 12; throw 'isolated site did not start'}
    Start-Sleep -Milliseconds 350
  }
  if(Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue){throw 'not cold'}
  $started=Get-Date
  if($env:CLIENT -eq 'shortcut'){
    $bad=$false
    foreach($case in @($env:OBSERVE_CASE)){
    $env:OBSERVE_CASE=$case
    Start-Process -FilePath $lnk.FullName
    $deadline=[DateTime]::UtcNow.AddSeconds(65)
    do {
      Start-Sleep -Milliseconds 400
      $p=Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1
    }until($p -or [DateTime]::UtcNow -ge $deadline)
    if(!$p -or $p.Path -ine $target){throw 'shortcut did not launch the registered app'}
    $handle=$p.Handle

    Start-Sleep -Seconds 5
    $runtime=Get-Process msedgewebview2 -ErrorAction SilentlyContinue | Select-Object -First 1
    "Case $case actual shortcut to registered $env:VERIFY_PRODUCT process $($p.Id). WebView runtime $($runtime.FileVersion)" | Tee-Object -FilePath "$temp/entry/shortcut.txt" -Append
    powershell.exe -NoProfile -File ./click-history.ps1 -appId $p.Id -out $out.FullName
    $walk=$LASTEXITCODE
    if($case -ne 'caption' -and !$p.CloseMainWindow()){throw 'normal close not accepted'}
    if(!$p.WaitForExit(40000)){throw 'normal close timed out'}
    "$case actual shortcut EXE exit $($p.ExitCode). Interaction exit $walk" | Tee-Object -FilePath "$temp/entry/client-exit.txt" -Append
    if($p.ExitCode -ne 0 -or $walk -ne 0){$bad=$true}
    Start-Sleep -Seconds 4
    }
    if($bad){throw 'at least one installed EXE or interaction failed'}
    return
  }
  $dir=Split-Path -Parent $target
  dotnet ./verify-desktop/bin/Release/net10.0-windows10.0.17763.0/win-x64/Haoduoyu.OriginalUi.IntegrationTests.dll "$dir" "$temp/entry" client "$env:VERIFY_PRODUCT"
  $diagnosticExit=$LASTEXITCODE
  "Installed client exit $diagnosticExit" | Tee-Object -FilePath "$temp/entry/client-exit.txt"
  if($diagnosticExit){throw "installed window diagnostic failed ($diagnosticExit)"}
}finally{
  if($started){
    Start-Sleep -Milliseconds 1200
    Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$started;Id=1000,1026} -ErrorAction SilentlyContinue | Where-Object {$_.Message -match 'dotnet.exe|Haoduoyu.OriginalUi'} | ForEach-Object {
      $_.Message.Split([char]10) | Where-Object {$_ -match '^(Exception code|Exception Code|Faulting application name|Faulting module name|Application:|Exception type:|Framework Version:|CoreCLR Version:|Exception Info: System[.][a-zA-Z.]+Exception| +at (System|Microsoft|Haoduoyu)[.])'} | ForEach-Object {($_ -replace ' in [a-zA-Z]:.*','' -replace '([a-zA-Z]+Exception): .*','$1').Trim()}
    } | Tee-Object -FilePath "$temp/entry/application-events.txt"
  }
  if(!$server.HasExited){Stop-Process -Id $server.Id -Force}
  if(Test-Path "$temp/history-count.json"){Get-Content "$temp/history-count.json" | Tee-Object -FilePath "$temp/entry/counts.json"}
  Get-Content "$temp/fixture-errors.txt" | Where-Object {$_ -match '^fixture status'} | Select-Object -First 6
}
