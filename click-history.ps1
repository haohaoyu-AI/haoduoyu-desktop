param([int]$appId,[string]$out,[string]$phase)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner only'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms,System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class CursorInput {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr parent,int id);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr child,out Rect box);
 public struct Rect { public int left, top, right, bottom; }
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
if($phase -eq 'offline'){
  $none=Find-Visible '网站暂时打不开' 75
  Start-Sleep -Milliseconds 1300
  Screenshot '00-offline-draft'
  $editors=$root.FindAll($scope,$all) | Where-Object {$_.Current.ControlType -eq [Windows.Automation.ControlType]::Edit}
  $restored=$editors | Where-Object {
    $pattern=$null
    $_.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$pattern) -and $pattern.Current.Value -ceq 'retained-offline-draft-38'
  }
  if(!$restored -or [CursorInput]::GetForegroundWindow() -ne $handle){throw 'offline draft was not restored on screen'}
  return
}
# Decline sending this synthetic draft if prompted by the first online launch.
$deadline=[DateTime]::UtcNow.AddSeconds(21)
while([DateTime]::UtcNow -lt $deadline){
  Start-Sleep -Milliseconds 500
  $active=[CursorInput]::GetForegroundWindow()
  if($active -eq [IntPtr]::Zero){continue}
  $dialog=$uia::FromHandle($active)
  if($dialog.Current.ProcessId -ne $appId -or $dialog.Current.Name -notmatch '将断网草稿交给网站'){continue}
  Screenshot '00-keep-draft'
  $no=[CursorInput]::GetDlgItem($active,7)
  $box=New-Object 'CursorInput+Rect'
  if($no -ne [IntPtr]::Zero -and [CursorInput]::GetWindowRect($no,[ref]$box) -and $box.right -gt $box.left){
    Press-At (($box.left+$box.right)/2) (($box.top+$box.bottom)/2) 'No - keep the offline draft'
  }else{
    [Windows.Forms.SendKeys]::SendWait('n')
  }
  Start-Sleep -Milliseconds 1500
  if([CursorInput]::GetForegroundWindow() -eq $active){
    Screenshot '00-popup-still-open'
    Press-At 586 443 'No in foreground prompt on the observed 1024 x 768 desktop'
    Start-Sleep -Milliseconds 1200
  }
  if([CursorInput]::GetForegroundWindow() -ne $active){break}
}
Start-Sleep -Seconds 3
$proc.Refresh()
$handle=$proc.MainWindowHandle
$root=$uia::FromHandle($handle)
$caption=Find-Visible '3\.11\.10 · [0-9-]+ [0-9:]+$'
Write-Host "Shortcut caption $($caption.Current.Name)"
$bounds=$root.Current.BoundingRectangle
if([Math]::Abs($bounds.Width-976) -gt 18 -or [Math]::Abs($bounds.Height-672) -gt 18){throw 'unexpected temporary Windows geometry'}
Start-Sleep -Seconds 6
if([CursorInput]::GetForegroundWindow() -ne $handle){Screenshot '00-not-foreground';throw 'not foreground'}
Screenshot '00-home'
function Take-Step([int]$x,[int]$y,[string]$name,[int]$delay=5200) {
  if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'lost foreground'}
  Press-At $x $y $name
  Start-Sleep -Milliseconds $delay
  if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'lost foreground'}
  Screenshot $name
}
Take-Step 79 640 '01-settings-home'
Take-Step 79 276 '02-todos'
Take-Step 79 640 '03-settings-todos'
Take-Step 79 276 '03-before-library' 3200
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
Press-At 175 467 'A'
Press-At 175 369 'B'
Take-Step 175 467 '10-rapid-A'
Take-Step 108 292 '11-months' 1400
Take-Step 510 254 '12-years' 1400
Take-Step 367 232 '13-previous-decade' 1400
Take-Step 657 232 '14-next-decade' 1400
Take-Step 367 232 '15-back-to-2010' 1400
Take-Step 595 478 '16-select-2019' 1400
Take-Step 512 308 '17-filter-february'
Take-Step 175 369 '18-february-row'
Take-Step 108 292 '19-retained-month' 1400
Take-Step 652 502 '20-cancel' 1400
if(!(Test-Path "$out/response.ndjson")){throw 'no history request'}
$events=@(Get-Content "$out/response.ndjson" | ForEach-Object {$_ | ConvertFrom-Json})
if($events[0].kind -ne 'index' -or $events[0].detailCount -ne 0 -or $events[0].audioCount -ne 0){throw 'list preloaded details'}
$kinds=$events.kind -join ','
if($kinds -notmatch '^index,ordinary,long,.*long,.*ordinary,feb2019,ordinary$'){throw "Verify history interaction: $kinds"}
$trace=Get-Content "$env:RUNNER_TEMP/history-count.json" -Raw | ConvertFrom-Json
if($trace.indexCount -ne 2 -or $trace.status -ne 200 -or $trace.audioCount -ne 0 -or !$trace.ownerCheck){throw 'unexpected list or audio access'}
# Only the filtered synthetic 42-second WAV is playable. Start and pause with real mouse clicks.
Take-Step 425 402 '20a-play' 3500
Start-Sleep -Seconds 5
Screenshot '20b-playing'
Take-Step 425 402 '20c-paused' 1800
$played=@(Get-Content "$out/response.ndjson" | ForEach-Object {$_ | ConvertFrom-Json} | Where-Object {$_.kind -eq 'audio' -and $_.status -eq 206})
if(!$played.Count){throw 'no verified audio range after play'}
$downloads=Join-Path $env:USERPROFILE 'Downloads'
if(Get-ChildItem -LiteralPath $downloads -Filter '*.wav' -ErrorAction SilentlyContinue){throw 'not an empty synthetic audio folder'}
Press-At 433 340 'Download original'
$deadline=[DateTime]::UtcNow.AddSeconds(20)
do {
  Start-Sleep -Milliseconds 450
  $active=[CursorInput]::GetForegroundWindow()
  $save=$null
  if($active -ne [IntPtr]::Zero -and $active -ne $handle){$save=$uia::FromHandle($active)}
} until(($save -and $save.Current.ProcessId -eq $appId -and $save.Current.Name -match '下载历史录音原件') -or [DateTime]::UtcNow -gt $deadline)
Start-Sleep -Seconds 2
Screenshot '20d-save-as'
if(!$save -or $save.Current.ProcessId -ne $appId -or $save.Current.Name -notmatch '下载历史录音原件' -or [CursorInput]::GetForegroundWindow() -ne $active){throw 'save dialog not foreground'}
[Windows.Forms.SendKeys]::SendWait('{ENTER}')
$deadline=[DateTime]::UtcNow.AddSeconds(25)
do {
  Start-Sleep -Milliseconds 450
  $files=@(Get-ChildItem -LiteralPath $downloads -Filter '*.wav' -File -ErrorAction SilentlyContinue)
}until($files.Count -gt 0 -or [DateTime]::UtcNow -gt $deadline)
Start-Sleep -Seconds 2
Screenshot '20e-downloaded'
if($files.Count -ne 1){throw 'missing saved synthetic audio'}
$hash=(Get-FileHash -LiteralPath $files[0].FullName).Hash
if($hash -ine (Get-Content "$env:RUNNER_TEMP/sample.sha256" -Raw).Trim()){throw 'wrong downloaded bytes'}
$served=@(Get-Content "$out/response.ndjson" | ForEach-Object {$_ | ConvertFrom-Json} | Where-Object {$_.kind -eq 'audio' -and $_.status -eq 206})
if($served.Count -le $played.Count){throw 'missing download trace'}
"Playback: $($played.Count) successful WAV ranges. Save: $($served.Count-$played.Count) successful ranges. SHA256 matched, $($files[0].Length) bytes." | Tee-Object -FilePath "$out/audio.txt"
Take-Step 944 110 '21-return'
Take-Step 79 640 '22-settings-return'
Take-Step 79 450 '23-library-again'
Start-Sleep -Seconds 3
if(![CursorInput]::SetCursorPos(658,390)){throw 'no pointer'}
Start-Sleep -Milliseconds 300
[CursorInput]::mouse_event(128,0,0,1,[UIntPtr]::Zero)
Start-Sleep -Milliseconds 80
[CursorInput]::mouse_event(256,0,0,1,[UIntPtr]::Zero)
Start-Sleep -Seconds 4
Screenshot '24-mouse-back'
'Review foreground pixels before release.'
