param([int]$appId,[string]$out)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner only'}
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class CursorInput {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("dwmapi.dll")] public static extern int DwmFlush();
 [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr handle);
 [DllImport("user32.dll")] public static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
}
"@
$proc=Get-Process -Id $appId
$handle=$proc.MainWindowHandle
[void][CursorInput]::SetForegroundWindow($handle)
function Screenshot([string]$name) {
  $r=[Windows.Forms.Screen]::PrimaryScreen.Bounds
  $image=New-Object Drawing.Bitmap $r.Width,$r.Height
  $g=[Drawing.Graphics]::FromImage($image)
  try {$g.CopyFromScreen($r.Location,[Drawing.Point]::Empty,$r.Size); $image.Save("$out/$name.png",[Drawing.Imaging.ImageFormat]::Png)}
  finally {$g.Dispose();$image.Dispose()}
}
function Check-Trace([int]$expected){
  $t=Get-Content "$env:RUNNER_TEMP/history-count.json" -Raw | ConvertFrom-Json
  if($t.indexCount -ne 1 -or $t.audioCount -ne 0 -or $t.detailCount -ne $expected -or $t.bodyReads -ne $expected -or !$t.ownerCheck -or $t.status -ne 200){throw 'incorrect counts'}
}
function Press-At([int]$x,[int]$y,[string]$expected) {
  if(![Windows.Forms.Screen]::PrimaryScreen.Bounds.Contains($x,$y) -or $proc.HasExited){throw 'no app in test bounds'}
  if(![CursorInput]::SetCursorPos($x,$y)){throw 'no pointer'}
  Start-Sleep -Milliseconds 200
  [CursorInput]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 80
  $script:releaseTime=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
  [CursorInput]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
  Write-Host "Ordinary click $expected at $x $y UTCms $script:releaseTime"
}
Start-Sleep -Seconds 7
$case=$env:OBSERVE_CASE
if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'not foreground'}
Screenshot 'home-without-uia'
if ($case -ne 'home') {
  Press-At 79 450 'library'
  Start-Sleep -Seconds 8
  Screenshot "$case-1-library"
  Press-At 302 199 'history'
  Start-Sleep -Seconds 4
  Press-At 175 440 'long'
  Start-Sleep -Seconds 5
  Screenshot "$case-2-long"
  Check-Trace 1
}
if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'not foreground'}
Screenshot "$case-before-exit"
$runtime=Get-Process msedgewebview2 -ErrorAction SilentlyContinue | Select-Object -First 1
"Foreground $case version $($proc.FileVersion) WebView2 $($runtime.FileVersion) with screen copies only" | Tee-Object -FilePath "$out/version.txt"
if($case -eq 'caption'){Press-At 977 40 'window X'}
