param([int]$appId,[string]$out)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.Encoding]::UTF8
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows'){throw 'Temporary Windows runner only'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms,System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class ReadingInput {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr handle);
 [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32.dll")] public static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
}
"@
$proc=Get-Process -Id $appId
Start-Sleep -Seconds 10
$proc.Refresh()
$handle=$proc.MainWindowHandle
[void][ReadingInput]::SetForegroundWindow($handle)
$root=[Windows.Automation.AutomationElement]::FromHandle($handle)
$scope=[Windows.Automation.TreeScope]::Descendants
$bounds=$root.Current.BoundingRectangle
if([Math]::Abs($bounds.Width-976) -gt 18 -or [Math]::Abs($bounds.Height-672) -gt 18){throw 'unexpected temporary Windows geometry'}
$rect=[Drawing.Rectangle]::new([int]$bounds.Left,[int]$bounds.Top,[int]$bounds.Width,[int]$bounds.Height)
function Foreground {
  if($proc.HasExited -or [ReadingInput]::GetForegroundWindow() -ne $handle){throw 'installed app no longer in foreground'}
}
function Shot([string]$name) {
  Foreground
  $image=New-Object Drawing.Bitmap $rect.Width,$rect.Height
  $g=[Drawing.Graphics]::FromImage($image)
  try {
    $g.CopyFromScreen($rect.Location,[Drawing.Point]::Empty,$rect.Size)
    $image.Save("$out/$name.png",[Drawing.Imaging.ImageFormat]::Png)
  }finally{$g.Dispose();$image.Dispose()}
}
function Trace([string]$line){
  Add-Content -Path "$out/interaction.txt" -Encoding UTF8 -Value $line
  Write-Host $line
}
function ByName([string]$name){
  $test=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name)
  $items=$root.FindAll($scope,$test)
  foreach($el in $items){
    try {
      $r=$el.Current.BoundingRectangle
      if(!$el.Current.IsOffscreen -and $r.Width -gt 0 -and $r.Height -gt 0 -and $r.Width -lt 450){return $r}
    }catch{}
  }
}
# Use UI Automation when WebView2 exposes the element. Otherwise click its known
# point on this fixed-size Windows image. Both routes use ordinary OS mouse input.
function Press([string]$name,[int]$x,[int]$y,[int]$delay=1250){
  Foreground
  $x+=$rect.Left-24
  $y+=$rect.Top-24
  $mode='window'
  $box=ByName $name
  if($box){
    $cx=[int]($box.Left+$box.Width/2)
    $cy=[int]($box.Top+$box.Height/2)
    if([Math]::Abs($cx-$x) -lt 120 -and [Math]::Abs($cy-$y) -lt 100 -and $rect.Contains($cx,$cy)){
      $x=$cx; $y=$cy; $mode='UIA'
    }
  }
  if(!$rect.Contains($x,$y) -or ![ReadingInput]::SetCursorPos($x,$y)){throw 'outside application'}
  Start-Sleep -Milliseconds 180
  Foreground
  [ReadingInput]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 80
  [ReadingInput]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
  Trace "Click $mode $name $x $y at $([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds())"
  Start-Sleep -Milliseconds $delay
  Foreground
}
function Type-Synthetic([string]$value){
  Foreground
  [Windows.Forms.Clipboard]::SetText($value)
  [Windows.Forms.SendKeys]::SendWait('^v')
  Start-Sleep -Milliseconds 800
  [Windows.Forms.Clipboard]::Clear()
  Foreground
}
function Require-Request([string]$kind,[int]$number){
  $deadline=[DateTime]::UtcNow.AddSeconds(15)
  do {
    $sent=@(Get-Content -LiteralPath "$out/reading.ndjson" | ForEach-Object {$_ | ConvertFrom-Json} |
      Where-Object {$_.kind -ceq $kind -and $_.status -eq 200})
    if($sent.Count -ge $number){return}
    Start-Sleep -Milliseconds 600
  }until([DateTime]::UtcNow -gt $deadline)
  Shot 'timeout'
  throw "Missing response $kind $number"
}
# Compare the rendered chapter on screen without taking any data from the WebView.
function Chapter([string]$name){
  $bmp=[Drawing.Bitmap]::FromFile("$out/$name.png")
  try {
    $region=$bmp.Clone([Drawing.Rectangle]::new(120,150,720,300),$bmp.PixelFormat)
    $buf=New-Object IO.MemoryStream
    try {
      $region.Save($buf,[Drawing.Imaging.ImageFormat]::Png)
      return [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($buf.ToArray()))
    }finally{$buf.Dispose();$region.Dispose()}
  }finally{$bmp.Dispose()}
}
$stamp=$root.FindAll($scope,[Windows.Automation.Condition]::TrueCondition) | Where-Object {$_.Current.Name -match '3\.11\.10 · [0-9-]+ [0-9:]+$'} | Select-Object -First 1
if(!$stamp){Shot 'caption-error';throw 'missing installed version'}
Trace '3.11.10 caption checked in the foreground'
Shot '00-home'
Press '每日待办' 79 276 3200
Press '今天想完成什么？' 540 274 300
Type-Synthetic '合成草稿 330'
Shot '01-before'
Press '书房' 785 122 2200
Require-Request '/reading/' 1
Require-Request '/reading/app.js' 1
Require-Request '/reading/style.css' 1
Require-Request '/api/reading/session' 1
Require-Request 'drive-and-sync-disabled' 1
Start-Sleep -Milliseconds 700
Shot '02-room'
Press '搜索书名或作者' 258 294 300
Type-Synthetic '石頭記'
Press '搜书' 484 294
Shot '03-search'
if(ByName '阅读《红楼梦》'){Trace 'Search result identified by UIA after 石頭記'}
if(Select-String -Quiet -Path "$out/reading.ndjson" -SimpleMatch 'synthetic-lib-24264'){throw 'book content loaded before selection'}
Press '阅读《红楼梦》' 145 560 2000
Require-Request 'synthetic-lib-24264' 1
Shot '04-reading'
Foreground
[Windows.Forms.SendKeys]::SendWait('{RIGHT}')
Start-Sleep -Milliseconds 1900
Shot '05-next'
Press '返回书房' 99 88
Shot '06-results'
Press '返回工作台' 108 92
Shot '07-return'
Press '书房' 785 122 1800
Require-Request '/api/reading/session' 2
Shot '08-continue'
Press '继续阅读' 245 414 2200
Require-Request 'synthetic-lib-24264' 2
Shot '09-resumed'
Press '返回书房' 99 88
Press '返回工作台' 108 92
Shot '10-return-again'
# Remove only the unsent test text from this disposable VM after capturing both returns.
# Otherwise the app correctly prompts about the pending edit instead of exiting.
Press '今天想完成什么？' 540 274 350
[Windows.Forms.SendKeys]::SendWait('^a')
Start-Sleep -Milliseconds 200
[Windows.Forms.SendKeys]::SendWait('{BACKSPACE}')
Start-Sleep -Milliseconds 1300
Shot '11-cleared-synthetic-only'
if(Select-String -Quiet -Path "$out/reading.ndjson" -SimpleMatch '/api/reading/drive'){throw 'unexpected cloud request with drive disabled'}
Trace 'Session drive=false, sync=false, no cloud book requests.'
if((Chapter '04-reading') -eq (Chapter '05-next')){throw 'next chapter did not change'}
if((Chapter '05-next') -ne (Chapter '09-resumed')){throw 'resume pixels differ from chapter two'}
Trace 'Chapter 2 differs from chapter 1. Reopened chapter matches the chapter 2 viewport. Review foreground screenshots for the title, text and return.'
