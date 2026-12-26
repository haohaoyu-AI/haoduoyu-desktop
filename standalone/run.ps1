$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Windows Actions only'}
$evidence="$env:RUNNER_TEMP/entry"
New-Item -ItemType Directory -Force $evidence | Out-Null
Get-CimInstance -ClassName Win32_VideoController | Select-Object Name,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution | ConvertTo-Json | Set-Content "$evidence/display.json"
Copy-Item -LiteralPath ./desktop/original-web-workbench/global.json -Destination ./global.json
$sdk=(& dotnet --version).Trim()
"SDK $sdk" | Tee-Object -FilePath "$evidence/sdk.txt"
if($sdk -ne '10.0.403'){throw 'Incorrect SDK'}
dotnet --list-runtimes | Where-Object {$_ -match '^Microsoft[.](NETCore|WindowsDesktop)[.]App 10[.]'} | ForEach-Object {($_ -split ' \[')[0]} | Tee-Object -FilePath "$evidence/sdk.txt" -Append
dotnet build ./standalone/Probe.csproj -c Release
if($LASTEXITCODE){throw 'Independent build failed'}
$base=Resolve-Path ./standalone/bin/Release/net10.0-windows10.0.17763.0/win-x64
if(Get-ChildItem "$base/Haoduoyu*"){throw 'Application dependency'}
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Input {
  public struct Bounds {public int Left,Top,Right,Bottom;}
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd,out Bounds bounds);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
}
"@
$failed=$false
foreach($mode in @('composition-last','composition-overlay-caption','composition-explicit','composition-dotnet-explicit','plain-last')){
  $case=(New-Item -ItemType Directory -Path "$evidence/$mode").FullName
  $start=Get-Date
  if($mode -like '*dotnet*'){
    $p=Start-Process -FilePath dotnet -ArgumentList @("$base/IndependentClose.dll",$case,$mode) -NoNewWindow -PassThru
  }else{
    $p=Start-Process -FilePath "$base/IndependentClose.exe" -ArgumentList @($case,$mode) -PassThru
  }
  $handle=$p.Handle
  $deadline=[DateTime]::UtcNow.AddSeconds(45)
  while(!(Test-Path "$case/ready.txt") -and !$p.HasExited -and [DateTime]::UtcNow -lt $deadline){Start-Sleep -Milliseconds 200}
  $accepted=$false
  $front=$false
  if(!$p.HasExited -and (Test-Path "$case/ready.txt")){
    $p.Refresh()
    $hwnd=$p.MainWindowHandle
    $front=([Input]::GetForegroundWindow() -eq $hwnd)
    if($mode -like '*caption' -and $front){
      $rect=New-Object 'Input+Bounds'
      if(![Input]::GetWindowRect($hwnd,[ref]$rect)){throw 'Window bounds unavailable'}
      [void][Input]::SetCursorPos($rect.Right-27,$rect.Top+15)
      Start-Sleep -Milliseconds 200
      [Input]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
      Start-Sleep -Milliseconds 80
      [Input]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
      $accepted=$true
    }else{$accepted=$p.CloseMainWindow()}
  }
  if(!$p.WaitForExit(35000)){throw "Process timeout $mode"}
  $line="$mode foreground=$front accepted=$accepted actual process exit=$($p.ExitCode)"
  $line | Tee-Object -FilePath "$case/exit.txt"
  if(!$accepted -or !$front -or $p.ExitCode -ne 0){$failed=$true}
  Start-Sleep -Seconds 2
  Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$start;Id=1000,1026} -ErrorAction SilentlyContinue | Where-Object {$_.Message -match 'dotnet.exe|IndependentClose'} | ForEach-Object {
    $_.Message.Split([char]10) | Where-Object {$_ -match '^(Exception code|Exception Code|Faulting application name|Faulting module name|Application:|Exception type:|Framework Version:|CoreCLR Version:)'} | ForEach-Object {$_.Trim()}
  } | Tee-Object -FilePath "$case/application-events.txt"
}
if($failed){throw 'One or more independent controls failed'}
