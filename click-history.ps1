param([int]$appId,[string]$out)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner only'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms,System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class CursorInput {
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd,IntPtr hdc,uint flags);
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
$uia=[Windows.Automation.AutomationElement]
$all=[Windows.Automation.Condition]::TrueCondition
$scope=[Windows.Automation.TreeScope]::Descendants
$root=$uia::FromHandle($handle)
function Screenshot([string]$name) {
  Start-Sleep -Milliseconds 350
  $r=[Windows.Forms.Screen]::PrimaryScreen.Bounds
  $image=New-Object Drawing.Bitmap $r.Width,$r.Height
  $g=[Drawing.Graphics]::FromImage($image)
  try {$g.CopyFromScreen($r.Location,[Drawing.Point]::Empty,$r.Size); $image.Save("$out/$name.png",[Drawing.Imaging.ImageFormat]::Png)}
  finally {$g.Dispose();$image.Dispose()}
}
function Find-Visible([string]$pattern,[int]$seconds=23) {
  $end=[DateTime]::UtcNow.AddSeconds($seconds)
  do {
    Start-Sleep -Milliseconds 400
    $elements=@($root.FindAll($scope,$all))
    foreach($el in $elements){
      try {
        if($el.Current.Name -match $pattern -and !$el.Current.IsOffscreen -and $el.Current.BoundingRectangle.Width -gt 0 -and $el.Current.BoundingRectangle.Height -gt 0){return $el}
      }catch{}
    }
  }while([DateTime]::UtcNow -lt $end)
  Screenshot 'timeout'
  "UIA count: $($elements.Count)" | Write-Host
  $elements | Where-Object {$_.Current.Name -match '录音库|历史录音|日记|待办|检查更新|登录|讲座|要点|摘要|转写全文|重新连接|好多鱼工作台|设置'} | Select-Object -First 20 | ForEach-Object {Write-Host ($_.Current.ControlType.ProgrammaticName+' '+$_.Current.Name.Substring(0,[Math]::Min(45,$_.Current.Name.Length)))}
  throw "missing control $pattern"
}
function Click-Visible([string]$pattern) {
  $ctrl=Find-Visible $pattern
  $rect=$ctrl.Current.BoundingRectangle
  $x=[int]($rect.Left + $rect.Width/2); $y=[int]($rect.Top + $rect.Height/2)
  if(![Windows.Forms.Screen]::PrimaryScreen.Bounds.Contains($x,$y)){throw 'control inaccessible'}
  if(![CursorInput]::SetCursorPos($x,$y)){throw 'no pointer'}
  Start-Sleep -Milliseconds 200
  [CursorInput]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 70
  [CursorInput]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
  Write-Host "Ordinary click $pattern at $x $y"
}
function Check-Trace([int]$expected) {
  $trace=Get-Content "$env:RUNNER_TEMP/history-count.json" -Raw | ConvertFrom-Json
  if($trace.indexCount -ne 1 -or $trace.status -ne 200 -or $trace.audioCount -ne 0 -or $trace.detailCount -ne $expected -or $trace.bodyReads -ne $expected -or !$trace.ownerCheck){throw 'unexpected history request counts'}
  Write-Host "List=1, detail=$expected, result body=$expected, audio=0. HTTP 200. Owner header present."
}
Start-Sleep -Seconds 4
$caption=Find-Visible '3\.11\.8 · 2026-12-26 15:38$'
Write-Host "Shortcut caption $($caption.Current.Name)"
$null=Find-Visible '^将断网草稿交给网站'
Screenshot '00-retained-confirmation'
Click-Visible '^(&?No|否.*)$'
Start-Sleep -Seconds 3
if(!(Test-Path "$env:LOCALAPPDATA/HaoduoyuDesktop/v1/Haoduoyu/OriginalWebWorkbench/v1/断网草稿.json")){throw 'synthetic draft not retained'}
$bounds=$root.Current.BoundingRectangle
if([Math]::Abs($bounds.Width-976) -gt 18 -or [Math]::Abs($bounds.Height-672) -gt 18){throw 'unexpected temporary Windows geometry'}
function Press-At([int]$x,[int]$y,[string]$expected) {
  if(![Windows.Forms.Screen]::PrimaryScreen.Bounds.Contains($x,$y) -or $proc.HasExited){throw 'no app in test bounds'}
  if(![CursorInput]::SetCursorPos($x,$y)){throw 'no pointer'}
  Start-Sleep -Milliseconds 200
  [CursorInput]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 80
  [CursorInput]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
  "Ordinary click $expected at $x $y"
}
function Wait-Trace([int]$expected) {
  $deadline=[DateTime]::UtcNow.AddSeconds(20)
  do {
    Start-Sleep -Milliseconds 350
    if(Test-Path "$env:RUNNER_TEMP/history-count.json"){
      try {$t=Get-Content "$env:RUNNER_TEMP/history-count.json" -Raw | ConvertFrom-Json; if($t.detailCount -ge $expected){return}}catch{}
    }
  }while([DateTime]::UtcNow -lt $deadline)
  Screenshot 'timeout'
  throw "No expected list or single-item response $expected"
}
function Capture-Window([string]$name) {
  $rect=$root.Current.BoundingRectangle
  $image=[Drawing.Bitmap]::new([int]$rect.Width,[int]$rect.Height,[Drawing.Imaging.PixelFormat]::Format24bppRgb)
  $g=[Drawing.Graphics]::FromImage($image)
  try {
    $dc=$g.GetHdc()
    try {$ok=[CursorInput]::PrintWindow($handle,$dc,2)}finally{$g.ReleaseHdc($dc)}
    if($ok){$image.Save("$out/$name-window.png",[Drawing.Imaging.ImageFormat]::Png)}
    else {Write-Host 'PrintWindow unavailable'}
  }finally{$g.Dispose();$image.Dispose()}
}
function Capture-Pair([string]$name) {
  [void][CursorInput]::DwmFlush()
  Screenshot "$name-screen"
  Capture-Window $name
  Write-Host "Desktop and HWND sampled $name"
}
function Move-OverWindow {
  # Ordinary pointer motion, no click or wheel. Do not edit the page or its scroll position.
  for($y=625;$y -ge 184;$y-=9){[void][CursorInput]::SetCursorPos(785,$y);Start-Sleep -Milliseconds 30}
  for($y=185;$y -le 629;$y+=9){[void][CursorInput]::SetCursorPos(287,$y);Start-Sleep -Milliseconds 30}
  [void][CursorInput]::SetCursorPos(684,106)
  Start-Sleep -Seconds 1
}
function Stable-View([string]$name) {
  Start-Sleep -Seconds 3
  Capture-Pair "$name-a-still"
  Move-OverWindow
  Capture-Pair "$name-b-pointer"
  Start-Sleep -Seconds 2
  Capture-Pair "$name-c-still"
  # Separate normal-resize control to distinguish a hosted desktop repaint from content in the page.
  $original=$root.Current.BoundingRectangle
  [void][CursorInput]::SetWindowPos($handle,[IntPtr]::Zero,0,0,([int]$original.Width+4),([int]$original.Height+4),22)
  Start-Sleep -Milliseconds 900
  [void][CursorInput]::SetWindowPos($handle,[IntPtr]::Zero,0,0,([int]$original.Width),([int]$original.Height),22)
  Start-Sleep -Seconds 2
  Capture-Pair "$name-d-restored"
  if($proc.HasExited){throw 'installed app exited'}
}
Screenshot '01-website-307'
Press-At 79 450 'recording library'
Start-Sleep -Seconds 4
Screenshot '02-library'
Press-At 302 199 'history'
Wait-Trace 0
Stable-View '03-index'
Check-Trace 0
Press-At 175 440 'readable title'
Wait-Trace 1
Start-Sleep -Seconds 4
Stable-View '04-top'
Check-Trace 1
Press-At 877 482 'jump to full transcript'
Stable-View '05-transcript'
Check-Trace 1
[void][CursorInput]::SetCursorPos(962,193)
Start-Sleep -Milliseconds 300
[CursorInput]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
for($y=193;$y -le 665;$y+=8){[void][CursorInput]::SetCursorPos(962,$y); Start-Sleep -Milliseconds 35}
[CursorInput]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
Stable-View '06-bottom'
Check-Trace 1
Press-At 662 617 'back to top'
Stable-View '07-return'
Check-Trace 1
'ENTRY PASS: compare paired unmodified screen and native window captures before and after pointer motion, settling and restoring geometry.'
