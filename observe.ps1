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
  # Process-only offline settings for the empty synthetic installation, no machine configuration changes.
  $start=[Diagnostics.ProcessStartInfo]::new((Join-Path $PWD 'CloseSymbols.exe'))
  $start.UseShellExecute=$false
  $start.CreateNoWindow=$true
  $start.RedirectStandardOutput=$true
  $start.RedirectStandardError=$true
  $start.Environment['CHECKED_HISTORY_DESKTOP']=$target
  $start.Environment['WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS']='--proxy-server=http://127.0.0.1:9 --host-resolver-rules="MAP * ~NOTFOUND"'
  $start.Environment['HTTP_PROXY']='http://127.0.0.1:9'
  $start.Environment['HTTPS_PROXY']='http://127.0.0.1:9'
  $start.Environment['NO_PROXY']=''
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
  Start-Sleep -Seconds 14
  if($app.HasExited -or !$app.CloseMainWindow()){throw 'Unable to request a normal close'}
  if(!$observer.WaitForExit(60000) -or !$app.WaitForExit(5000)){throw 'Close did not finish'}
  $saved=@($lines.GetAwaiter().GetResult() -split '[\r\n]+' | Where-Object {
    $_ -cmatch '^(?:exception 0x[0-9a-f]{8}|[A-Za-z0-9_.$:@?~<>-]{1,160}\+0x[0-9a-f]{1,8}(?: [A-Za-z0-9_.$:@?~<>-]{1,160}\+0x[0-9a-f]{1,8})?)$'
  })
  $saved | Set-Content "$evidence/close-symbols.txt"
  $saved | ForEach-Object {Write-Host $_}
  if($observer.ExitCode -ne $app.ExitCode){throw 'Unexpected observation result'}
  if($app.ExitCode -ne 0){throw ('Original application exit 0x{0:x8}' -f $app.ExitCode)}
  if(!$saved.Count){Write-Host 'No matching exception occurred while observing the offline close.'}
}finally{
  if(!(Get-Process Haoduoyu.OriginalUi -ErrorAction SilentlyContinue)){
    $uninstall=Start-Process msiexec.exe -ArgumentList "/x $($installed[0]) /qn /norestart" -Wait -PassThru
    if($uninstall.ExitCode -ne 0){Write-Warning 'Synthetic MSI uninstall did not complete'}
  }
}
