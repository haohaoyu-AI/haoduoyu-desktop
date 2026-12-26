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
function Save-Line($obj) {
  $obj | ConvertTo-Json -Compress | Out-File "$out/foreground.ndjson" -Append -Encoding UTF8
}
Start-Sleep -Seconds 8
if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'not foreground'}
Screenshot '01-home'
Press-At 127 222 'todos'
Start-Sleep -Milliseconds 7700
if([CursorInput]::GetForegroundWindow() -ne $handle){throw 'not foreground'}
Screenshot '02-before-settings'
Press-At 127 647 'settings'
$cursor=[Windows.Forms.Cursor]::Position
$still=$true
$bad=$false
$times=@(2200,3000,12000,20000)
foreach($t in $times){
  do {
    $point=[Windows.Forms.Cursor]::Position
    if($point -ne $cursor -or [CursorInput]::GetForegroundWindow() -ne $handle){$still=$false}
    $ms=[DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()-$releaseTime
    if($ms -lt $t){Start-Sleep -Milliseconds ([Math]::Min(40, [int]($t-$ms)))}
  }while($ms -lt $t)
  Screenshot "03-settings-$t"
  Save-Line ([ordered]@{stage='screen';t=$t;elapsed=$ms;still=$still;foreground=([CursorInput]::GetForegroundWindow() -eq $handle);x=$point.X;y=$point.Y})
}
# Only count after final screen copy. Bounds match the 75% DOM regions of the same pinned fixture.
Add-Type -ReferencedAssemblies System.Drawing @"
using System.Drawing;
public static class RegionCount {
  public static int Pixels(Bitmap screen,int top,int bottom) {
    int n=0;
    for(int y=top;y<bottom;y++)
      for(int x=257;x<926;x++){var c=screen.GetPixel(x,y); if(c.R<135 && c.G<135 && c.B<135)n++;}
    return n;
  }
}
"@
foreach($t in $times){
  $bitmap=[Drawing.Bitmap]::FromFile("$out/03-settings-$t.png")
  try {
    $title=[RegionCount]::Pixels($bitmap,333,351)
    $items=[RegionCount]::Pixels($bitmap,415,517)
    $footer=[RegionCount]::Pixels($bitmap,526,559)
    $visible=([Math]::Abs($title-198) -le 20 -and [Math]::Abs($items-589) -le 59 -and [Math]::Abs($footer-1503) -le 150)
    Save-Line ([ordered]@{stage='pixels';t=$t;title=$title;items=$items;footer=$footer;visible=$visible})
    if(!$visible){$bad=$true}
  }finally{$bitmap.Dispose()}
}
Get-Content "$out/foreground.ndjson" -Encoding UTF8
if(!$still -or $bad){throw 'foreground settings controls incomplete or pointer moved'}
