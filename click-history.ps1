param([int]$appId,[string]$out)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner only'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms,System.Drawing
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
$uia=[Windows.Automation.AutomationElement]
$all=[Windows.Automation.Condition]::TrueCondition
$scope=[Windows.Automation.TreeScope]::Descendants
$root=$uia::FromHandle($handle)
function Screenshot([string]$name) {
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
function Check-Trace([int]$expected) {
  $trace=Get-Content "$env:RUNNER_TEMP/history-count.json" -Raw | ConvertFrom-Json
  if($trace.indexCount -ne 1 -or $trace.status -ne 200 -or $trace.audioCount -ne 0 -or $trace.detailCount -ne $expected -or $trace.bodyReads -ne $expected -or !$trace.ownerCheck){throw 'unexpected history request counts'}
  Write-Host "List=1, detail=$expected, result body=$expected, audio=0. HTTP 200. Owner header present."
}
Start-Sleep -Seconds 4
$caption=Find-Visible '3\.11\.10 · [0-9-]+ [0-9:]+$'
Write-Host "Shortcut caption $($caption.Current.Name)"
$bounds=$root.Current.BoundingRectangle
if([Math]::Abs($bounds.Width-976) -gt 18 -or [Math]::Abs($bounds.Height-672) -gt 18){throw 'unexpected temporary Windows geometry'}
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
function Observe-Stationary([string]$name,[int]$x,[int]$y,[string]$expected='') {
  Press-At $x $y $name
  $click=$script:releaseTime
  $maxDelta=0
  $samples=0
  foreach($sec in @(3,12,20)){
    while(([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()-$click) -lt 1000*$sec){
      $cursor=[Windows.Forms.Cursor]::Position
      $maxDelta=[Math]::Max($maxDelta,[Math]::Max([Math]::Abs($cursor.X-$x),[Math]::Abs($cursor.Y-$y)))
      $samples++
      Start-Sleep -Milliseconds 40
    }
    $time=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'not foreground'}
    Screenshot "$name-static-$sec"
    $row=@{name=$name;clickAt=$click;sampledAt=$time;elapsed=$time-$click;maxPointerDelta=$maxDelta;pointerChecks=$samples}
    $log=$row|ConvertTo-Json -Compress
    Add-Content -LiteralPath "$out/clicks.ndjson" -Value $log -Encoding ascii
    Write-Host "Stationary sample $log"
  }

  if($maxDelta -gt 0){throw 'pointer moved during stationary check'}
  if($expected){
    $trace=Get-Content "$out/response.ndjson" | ForEach-Object { $_ | ConvertFrom-Json } | Select-Object -Last 1
    if(!$trace -or $trace.status -ne 200 -or $trace.kind -ne $expected -or $trace.finishedAt -lt $click){throw "no expected response for $name"}
    "Response $name characters $($trace.characters) finished after $($trace.finishedAt-$click) ms, service $($trace.finishedAt-$trace.requestAt) ms"
  }
}
Start-Sleep -Seconds 6
if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'not foreground'}
Screenshot '00-home'
function Take-Step([int]$x,[int]$y,[string]$name) {
  if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'lost foreground'}
  Press-At $x $y $name
  Start-Sleep -Milliseconds 5900
  if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'lost foreground'}
  Screenshot $name
}
Take-Step 79 640 '01-settings-home'
Take-Step 79 276 '02-todos'
Take-Step 79 640 '03-settings-todos'
Take-Step 79 450 '04-library'
Start-Sleep -Seconds 6
Screenshot '04-library-ready'
Take-Step 302 199 '05-history'
Take-Step 175 467 '06-first'
Take-Step 175 369 '07-second'
Press-At 175 467 'A'
Press-At 175 369 'B'
Start-Sleep -Seconds 3
Screenshot '08-rapid-B'
Start-Sleep -Seconds 9
Screenshot '09-rapid-B-rest'
Take-Step 175 467 '10-rapid-A'
Take-Step 108 292 '11-months'
Take-Step 652 502 '11-cancel'
Take-Step 944 110 '12-return'
Take-Step 79 640 '13-settings-return'
if(!(Test-Path "$out/response.ndjson")){throw 'no history request'}
$events=@(Get-Content "$out/response.ndjson" | ForEach-Object {$_ | ConvertFrom-Json})
if($events[0].kind -ne 'index' -or $events[0].detailCount -ne 0 -or $events[0].audioCount -ne 0){throw 'list preloaded details'}
$kinds=$events.kind -join ','
if($kinds -notmatch 'index,ordinary,long,.*long,ordinary$'){throw "Verify history interaction: $kinds"}
'Review foreground pixels before release.'
