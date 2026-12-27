$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner required'}
$temp=$env:RUNNER_TEMP
$out=New-Item -ItemType Directory -Path "$temp/entry" -Force
$root=$env:GITHUB_WORKSPACE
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
function Invoke-Installed([string]$phase){
  if(Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue){throw 'not cold'}
  Start-Process -FilePath $lnk.FullName
  $deadline=[DateTime]::UtcNow.AddSeconds(65)
  do {
    Start-Sleep -Milliseconds 400
    $p=Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1
  }until($p -or [DateTime]::UtcNow -ge $deadline)
  if(!$p -or $p.Path -ine $target){throw 'shortcut did not launch the registered app'}
  $handle=$p.Handle
  powershell.exe -STA -NoProfile -File ./click-reading.ps1 -appId $p.Id -out $out.FullName
  $walk=$LASTEXITCODE
  $runtime=Get-Process msedgewebview2 -ErrorAction SilentlyContinue | Select-Object -First 1
  "$phase registered 3.11.10 shortcut EXE $($p.Id). WebView runtime $($runtime.FileVersion)" | Tee-Object -FilePath "$temp/entry/shortcut.txt" -Append
  if($walk -ne 0){ throw "Interaction failed with exit $walk, inspect the foreground screenshots" }
  if(!$p.HasExited -and !$p.CloseMainWindow()){throw 'normal close not accepted'}
  if(!$p.WaitForExit(40000)){throw 'normal close timed out'}
  "$phase actual shortcut EXE exit $($p.ExitCode). Interaction exit $walk" | Tee-Object -FilePath "$temp/entry/client-exit.txt" -Append
  if($p.ExitCode -ne 0 -or $walk -ne 0){throw 'installed EXE or interaction failed'}
}
$started=Get-Date
$server=$null
try {
  $server=Start-Process node -WindowStyle Hidden -PassThru -ArgumentList @("$root/reading-fixture.mjs") -RedirectStandardError "$temp/fixture-errors.txt" -RedirectStandardOutput "$temp/fixture-log.txt"
  $deadline=[DateTime]::UtcNow.AddSeconds(100)
  while (!(Test-Path "$temp/website-ready.txt")) {
    if($server.HasExited -or [DateTime]::UtcNow -gt $deadline) {Get-Content "$temp/fixture-errors.txt" | Where-Object {$_ -match '^(TypeError|Error|RangeError|SyntaxError|ReferenceError):' -and $_ -notmatch 'cookie|session|token|[a-f0-9]{32}'} | Select-Object -First 1; throw 'isolated site did not start'}
    Start-Sleep -Milliseconds 350
  }
  # Keep the desktop updater and cloud services off the network during the isolated test.
  $file="$env:SystemRoot/System32/drivers/etc/hosts"
  $before=[IO.File]::ReadAllBytes($file)
  try {
    $blocked='api.github.com drive.google.com oauth2.googleapis.com www.googleapis.com accounts.google.com mirror.cs.odu.edu mirror.csclub.uwaterloo.ca'
    Add-Content -Path $file -Encoding ascii -Value "`r`n127.0.0.1 $blocked`r`n::1 $blocked"
    ipconfig /flushdns | Out-Null
    foreach($hostName in ('haoduoyu.xyz '+$blocked).Split(' ')){
      if (@([Net.Dns]::GetHostAddresses($hostName) | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'non-loopback destination'}
    }
    Invoke-Installed 'isolated-reading-diary-buddy-companion'
    if(Select-String -Quiet -Path "$temp/entry/reading.ndjson" -Pattern 'blocked-|/api/reading/drive'){
      throw 'unexpected request during interaction or shutdown'
    }
  }finally{
    [IO.File]::WriteAllBytes($file,$before)
    ipconfig /flushdns | Out-Null
  }
}finally{
  if($started){
    Start-Sleep -Milliseconds 1200
    Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$started;Id=1000,1026} -ErrorAction SilentlyContinue | Where-Object {$_.Message -match 'dotnet.exe|Haoduoyu.OriginalUi'} | ForEach-Object {
      $_.Message.Split([char]10) | Where-Object {$_ -match '^(Exception code|Exception Code|Faulting application name|Faulting module name|Application:|Exception type:|Framework Version:|CoreCLR Version:|Exception Info: System[.][a-zA-Z.]+Exception| +at (System|Microsoft|Haoduoyu)[.])'} | ForEach-Object {($_ -replace ' in [a-zA-Z]:.*','' -replace '([a-zA-Z]+Exception): .*','$1').Trim()}
    } | Tee-Object -FilePath "$temp/entry/application-events.txt"
  }
  if($server -and !$server.HasExited){Stop-Process -Id $server.Id -Force}
  if(Test-Path "$temp/fixture-errors.txt"){Get-Content "$temp/fixture-errors.txt" | Where-Object {$_ -match '^fixture status'} | Select-Object -First 6}
}
