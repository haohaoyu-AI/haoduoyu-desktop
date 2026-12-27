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
  Click-Point $name $x $y $mode $delay
}
function Click-Point([string]$name,[int]$x,[int]$y,[string]$mode,[int]$delay){
  Foreground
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
function Visible([string]$name,[string]$role='',[switch]$pattern){
  $deadline=[DateTime]::UtcNow.AddSeconds(9)
  $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name)
  if($pattern){$condition=[Windows.Automation.Condition]::TrueCondition}
  do {
    Foreground
    foreach($node in $root.FindAll($scope,$condition)){
      try {
        $info=$node.Current
        if($role -and $info.ControlType.ProgrammaticName -ne "ControlType.$role"){continue}
        if($pattern -and $info.Name -notmatch $name){continue}
        $b=$info.BoundingRectangle
        if(!$info.IsOffscreen -and $b.Width -gt 0 -and $b.Height -gt 0 -and
          $rect.Contains([int]($b.Left+$b.Width/2),[int]($b.Top+$b.Height/2))){return $b}
      }catch [Windows.Automation.ElementNotAvailableException]{}
    }
    Start-Sleep -Milliseconds 350
  }until([DateTime]::UtcNow -gt $deadline)
  throw "No visible UIA $role for $name"
}
function Click-Box($b,[string]$name,[double]$fx=0.5,[double]$fy=0.5){
  Click-Point $name ($b.Left+$b.Width*$fx) ($b.Top+$b.Height*$fy) 'UIA' 1150
}
function Open-Control([string]$name){
  Click-Box (Visible $name) $name
}
function Escape-Panel {
  Foreground
  [Windows.Forms.SendKeys]::SendWait('{ESC}')
  Start-Sleep -Milliseconds 900
  Foreground
}
function Check-Draft([string]$field,[string]$value){
  Open-Control $field
  if([Windows.Automation.AutomationElement]::FocusedElement.Current.Name -cne $field){throw 'unexpected draft focus'}
  [Windows.Forms.Clipboard]::Clear()
  try{
    [Windows.Forms.SendKeys]::SendWait('^a')
    Start-Sleep -Milliseconds 180
    [Windows.Forms.SendKeys]::SendWait('^c')
    Start-Sleep -Milliseconds 350
    if([Windows.Forms.Clipboard]::GetText() -cne $value){throw 'draft mismatch'}
  }finally{[Windows.Forms.Clipboard]::Clear()}
  Foreground
  Trace "$field exact unsent draft verified"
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
Type-Synthetic '合成草稿 333'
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
Press '阅读《红楼梦》' 145 580 2000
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

function Month-Label([string]$month){
  return $month.Substring(0,4)+'年'+[int]$month.Substring(5)+'月'
}
function Check-Summary([string]$label,[string]$content,[string]$file){
  [void](Visible $label)
  [void](Visible $content 'Text')
  Shot $file
  Trace "Confirmed $label reader and its exact fixture text."
  Escape-Panel
  [void](Visible '关闭日历')
}
function Check-Diary {
  $dates=Get-Content -Path "$out/calendar.json" -Raw -Encoding UTF8 | ConvertFrom-Json
  $month=Month-Label $dates.month
  $last=Month-Label $dates.last
  $week="$($dates.monday) 至 $($dates.sunday) 周小结"
  $range=$dates.monday.Substring(5).Replace('-','.')+' – '+$dates.sunday.Substring(5).Replace('-','.')
  Open-Control '日记'
  Require-Request 'local-diary' 1
  Require-Request '/api/v1/assistant/day-line' 1
  Require-Request '/api/v1/assistant/monthly' 1
  Start-Sleep -Milliseconds 1200
  Shot '12-diary-list'
  [void](Visible '改小标题：湖畔听风')
  [void](Visible '改分数，现在 8 分')
  $line=Visible '打开今天的日记'
  [void](Visible '微雨散步\s*7\s*分\s*雨刚停，我沿着老街一路走回家。$' 'Button' -pattern)
  # Count actual cream pixels under today's preview in the native screenshot.
  $image=[Drawing.Bitmap]::FromFile("$out/12-diary-list.png")
  try {
    $cream=0
    $ink=0
    for($x=[int]($line.Left-$rect.Left);$x -lt $line.Right-$rect.Left-25;$x++){
      for($y=[int]($line.Top-$rect.Top);$y -lt $line.Bottom-$rect.Top;$y++){
        $pixel=$image.GetPixel($x,$y)
        if($pixel.Name -eq 'fffff5e3'){$cream++}
        if($pixel.G -lt 175){$ink++}
      }
    }
    if($cream -lt 4000 -or $ink -lt 300){throw 'today preview missing text or cream background'}
    Trace "Today title, score and preview ($ink ink, $cream cream pixels), yesterday stripped preview confirmed."
  }finally{$image.Dispose()}
  # Chromium exposes the preview as a button with aria-describedby, not a standalone Text node.
  # Match the exact rendered sentence in the opened day and keep the list for visual comparison.
  Click-Box $line '打开今天的日记'
  [void](Visible '傍晚沿湖散步，看见最后一束阳光落在水面。')
  Shot '12-today-full'
  Open-Control '回到列表'
  $recall='^时光回顾\s*\d+\s*天'
  $story='白鹭归来.*我在湖边散步.*读全文'
  Click-Box (Visible $recall 'Button' -pattern) '时光回顾'
  [void](Visible "$($dates.past) 上周")
  $card=Visible $story 'Button' -pattern
  Shot '13-revisit'
  Click-Box $card '读全文'
  [void](Visible '回到列表')
  [void](Visible '回家后把白鹭画进了速写本。' 'Text')
  Shot '14-full'
  Open-Control '回到列表'
  [void](Visible $story 'Button' -pattern)
  Shot '15-revisit-return'
  Trace 'Previous week opened through the last paragraph beyond the excerpt and returned to the expanded story.'
  Click-Box (Visible $recall 'Button' -pattern) '收起时光回顾'
  Open-Control '打开日历'
  [void](Visible "$month 月小结")
  Shot '16-calendar'
  $fixtureDate=[datetime]::ParseExact($dates.today,'yyyy-MM-dd',[cultureinfo]::InvariantCulture)
  $archiveDate=$fixtureDate.AddDays(-7).ToString('yyyy-MM-dd',[cultureinfo]::InvariantCulture)
  if($dates.past -cne $archiveDate){throw 'Unexpected archive fixture date'}
  Require-Request 'archive-day-no-separate-score' 1
  $archiveDay="$archiveDate 有日记 9分"
  Click-Box (Visible $archiveDay 'Button') $archiveDay 0.5 0.26
  [void](Visible '回到日历')
  [void](Visible '回家后把白鹭画进了速写本。' 'Text')
  [void](Visible '改分数，现在 9 分' 'Button')
  Shot '16a-archive-detail'
  Open-Control '回到日历'
  [void](Visible $archiveDay 'Button')
  Shot '16b-archive-return'
  Open-Control '关闭日历'
  # Closing the calendar scrolls the selected diary into view, below the toolbar.
  Shot '16b-selected-list'
  Foreground
  if(![ReadingInput]::SetCursorPos(($rect.Left+$rect.Width/2),($rect.Top+$rect.Height/2))){throw 'Cannot scroll diary list'}
  Start-Sleep -Milliseconds 180
  Foreground
  [ReadingInput]::mouse_event(0x0800,0,0,1200,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 950
  Open-Control '打开日历'
  [void](Visible "$month 月小结")
  [void](Visible $archiveDay 'Button')
  Shot '16c-archive-reopen'
  Trace "$archiveDate had no separate daily score. Archive score 9 confirmed before selection, in the diary, on return and after reopening the calendar."
  Open-Control "$month 月小结"
  Check-Summary "月小结 · $month" '本月的散步路线绕过了湖心岛。' '17-month'
  Click-Box (Visible '月，选择月份$' 'Button' -pattern) '选择月份'
  if($dates.month.Substring(0,4) -ne $dates.last.Substring(0,4)){Open-Control '上一页'}
  [void](Visible "$last 月小结")
  Shot '18-year'
  Open-Control "$last 月小结"
  Check-Summary "月小结 · $last" '上个月在山脚种下了一棵树。' '19-year-month'
  $tile='^'+[int]$dates.last.Substring(5)+'\s*月\s*\d+\s*篇'
  Click-Box (Visible $tile 'Button' -pattern) '切换至上月'
  Require-Request '/api/v1/assistant/weekly' 1
  [void](Visible $week)
  Shot '20-switched'
  Open-Control "$last 月小结"
  Check-Summary "月小结 · $last" '上个月在山脚种下了一棵树。' '21-switched-month'
  Open-Control $week
  Check-Summary "周小结 · $range" '这一周去书店挑了三本画册。' '22-week'
  $date="$($dates.sunday) 有日记 6分"
  foreach($target in @('date','score')){
    $day=Visible $date
    $tag=Visible $week
    $fy=if($target -eq 'date'){0.26}else{0.71}
    if($tag.Width -lt 24 -or $tag.Height -lt 24 -or $tag.Left -lt $day.Left -or $tag.Right -gt ($day.Right+1) -or
      $tag.Bottom -ge $day.Bottom -or $tag.Contains(($day.Left+$day.Width/2),($day.Top+$day.Height*$fy))){throw 'calendar overlap'}
    Click-Box $day $target 0.5 $fy
    [void](Visible '回到日历')
    [void](Visible '周日我从旧书店带回了一本图册。' 'Text')
    Shot "23-$target"
    Open-Control '回到日历'
    [void](Visible $week)
    Trace "Sunday $target opens the diary independently of the week tag and returns to calendar."
  }
  Shot '24-calendar-return'
  Open-Control '关闭日历'
}
function Check-Buddy {
  Open-Control '鱼搭子'
  Require-Request '/api/v1/buddy/chat/agent-aya' 1
  [void](Visible '跟阿雅说的话')
  Start-Sleep -Milliseconds 850
  Shot '25-buddy'
  $back=Visible '返回' 'Button'
  $aya=Visible '^阿雅' 'TabItem' -pattern
  $erha=Visible '^二哈' 'TabItem' -pattern
  $direct=Visible '模型直连，打开独立对话'
  $more=Visible '更多' 'Button'
  $right=$rect.Left
  foreach($box in @($back,$aya,$erha,$direct,$more)){
    if($box.Left -lt $right-1 -or $box.Right -gt $rect.Right -or $box.Height -lt 34 -or
      [Math]::Abs(($box.Top+$box.Height/2)-($back.Top+$back.Height/2)) -gt 3){throw 'buddy header wraps or overlaps'}
    $right=$box.Right
  }
  $send=Visible '发送' 'Button'
  $mic=Visible '语音输入：先转成字，核对后再发'
  $model=Visible '阿雅下一条消息的模型和强度'
  $field=Visible '跟阿雅说的话'
  if($field.Bottom -gt $mic.Top+1 -or $mic.Right -gt $model.Left+1 -or $model.Right -gt $send.Left+1 -or
    $send.Bottom -gt $rect.Bottom -or $field.Top -le $back.Bottom){throw 'buddy composer overlap'}
  Trace 'Buddy controls in one header row. Input, mic, model and send regions are separated.'
  Click-Box $direct '模型直连'
  Shot '26-direct-options'
  Escape-Panel
  Open-Control '阿雅下一条消息的模型和强度'
  Shot '27-model-options'
  Escape-Panel
  Open-Control '跟阿雅说的话'
  Type-Synthetic '未发出草稿甲 333'
  Shot '28-aya-draft'
  Click-Box (Visible '^二哈' 'TabItem' -pattern) '二哈'
  Require-Request '/api/v1/buddy/chat/agent-erha' 1
  Check-Draft '跟二哈说的话' ''
  Type-Synthetic '未发出草稿乙 333'
  Shot '29-erha-draft'
  Click-Box (Visible '^阿雅' 'TabItem' -pattern) '阿雅'
  Check-Draft '跟阿雅说的话' '未发出草稿甲 333'
  Shot '30-aya-return'
  Open-Control '更多'
  [void](Visible '书房')
  Shot '31-menu'
  Open-Control '书房'
  Require-Request '/api/reading/session' 3
  [void](Visible '返回工作台')
  Shot '32-buddy-reading'
  Open-Control '返回工作台'
  Check-Draft '跟阿雅说的话' '未发出草稿甲 333'
  Shot '33-buddy-return'
  # Keep both unsent drafts until we have revisited the fixed assistants from the new menu.
  Click-Box (Visible '^二哈' 'TabItem' -pattern) '二哈'
  Check-Draft '跟二哈说的话' '未发出草稿乙 333'
  Shot '34-erha-return'
  Open-Control '返回'
  [void](Visible '鱼搭子')
  Shot '35-back'
}
function Scroll-Settings([uint32]$delta){
  Foreground
  if(![ReadingInput]::SetCursorPos(($rect.Left+$rect.Width*0.66),($rect.Top+$rect.Height*0.65))){throw 'Cannot scroll settings'}
  Start-Sleep -Milliseconds 100
  [ReadingInput]::mouse_event(0x0800,0,0,$delta,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds 400
}
function Show-Setting([string]$text){
  for($i=0;$i -lt 30;$i++){
    $line=ByName $text
    if($line -and $line.Top -gt $rect.Top+55 -and $line.Bottom -lt $rect.Bottom-25){
      [void](Visible $text 'Text')
      return
    }
    # One notch down (-120 as the unsigned DWORD used by mouse_event).
    Scroll-Settings 4294967176
  }
  throw "Setting not visible: $text"
}
function Check-AiSettings {
  Click-Box (Visible '^设置(，数据管理中心有.*)?$' 'Hyperlink' -pattern) '设置'
  Click-Box (Visible 'API 管理' 'Button') 'API 管理'
  Require-Request 'synthetic-ai-resources' 1
  [void](Visible '我的钥匙与 AI 资源')
  Show-Setting '直聊已连接 · 自动使用待核实'
  $api=Visible 'API 赠额' 'Text'
  $reference=Visible '每月参考 $17' 'Text'
  $unknown=Visible '待核实 · 余额和有效期未知' 'Text'
  $cli=Visible 'CLI 订阅' 'Text'
  $connected=Visible '直聊已连接 · 自动使用待核实' 'Text'
  if($reference.Top -lt $api.Top-6 -or $unknown.Top -lt $reference.Top-6 -or $unknown.Top -ge $cli.Top -or
     $connected.Top -lt $cli.Top-6 -or $connected.Top -gt $cli.Bottom+35){throw 'Resource lines do not belong to the expected rows'}
  if(ByName '已确认不会额外扣款'){throw 'Connection incorrectly presented as billing evidence'}
  Shot '43-ai-resources'
  Show-Setting '自动选用已暂停 · CLI 直聊没有自动使用的费用凭据'
  [void](Visible '待办和碎碎念识别')
  Shot '44-ai-paused'
  Trace 'API gift reference $17 remains unverified. CLI connected, automatic selection paused for lack of billing evidence.'
  Scroll-Settings 4800
  [void](Visible '鱼搭子')
}
function Check-Transcript([string[]]$expected){
  foreach($line in $expected){[void](Visible $line 'Text')}
  $textNodes=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Text)
  $lines=@($root.FindAll($scope,$textNodes) | ForEach-Object {$_.Current.Name} | Where-Object {$_ -clike '合成样例：*'})
  if($lines.Count -ne $expected.Count -or (Compare-Object $expected $lines -CaseSensitive)){throw 'Missing, repeated, stale or cross-chat line'}
}
function Check-Home([string]$who,[int]$round,[string]$model,[string]$effort,[string]$state,[int]$reads=1){
  $person=if($who -eq 'aya'){'阿雅'}else{'二哈'}
  $site=if($who -eq 'aya'){'阿雅的纸船'}else{'二哈的画册'}
  $recent=if($who -eq 'aya'){'阿雅湖畔'}else{'二哈松林'}
  Require-Request "home-$who-$round-start" $reads
  Require-Request "home-$who-$round-read" $reads
  [void](Visible "^$person\s*$state" 'TabItem' -pattern)
  Check-Transcript @("合成样例：$site。","合成样例：$($recent)近况 $round。")
  Check-Draft "跟$($person)说的话" ''
  $title="$($person)的 Orca 主聊天 · Demo · $model · $effort。请到 Orca 打开$($person)的主聊天，调整模型和推理强度。"
  $summary=Visible $title
  $direct=Visible '模型直连，打开独立对话' 'ComboBox'
  $combos=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::ComboBox)
  foreach($combo in $root.FindAll($scope,$combos)){
    if(!$combo.Current.IsOffscreen -and $combo.Current.Name -cne '模型直连，打开独立对话'){throw 'Unexpected model picker in main chat'}
  }
  $send=Visible '发送' 'Button'
  if($summary.Right -gt $send.Left+1 -or $summary.Top -le $direct.Bottom){throw 'Main chat summary out of place'}
  Shot "45-$who-$round-$reads"
  Click-Box $summary "$person $model $effort"
  [void](Visible "$person · Orca 主聊天")
  [void](Visible "Demo · $model" 'Text')
  [void](Visible "推理强度 · $effort" 'Text')
  [void](Visible "请到 Orca 打开$($person)的主聊天调整。上方「模型直连」只打开独立对话。" 'Text')
  Shot "46-$who-$round-$reads"
  Escape-Panel
  if(ByName "$person · Orca 主聊天"){throw 'Main chat details did not close'}
  Trace "$person $model $effort $state. Verified one shared line, one current sealed line and the Orca-only instructions."
}
function Pick-Chat([string]$name,[int]$up,[string]$shot){
  Click-Box (Visible $name 'ComboBox') $name
  # Count from the last enabled option so the disabled placeholder never counts.
  [Windows.Forms.SendKeys]::SendWait("{END}{UP $up}")
  Start-Sleep -Milliseconds 300
  Shot $shot
  # Never press Enter on a chat field or a button.
  $focus=[Windows.Automation.AutomationElement]::FocusedElement.Current
  if($focus.ControlType.ProgrammaticName -notin @('ControlType.ComboBox','ControlType.ListItem','ControlType.MenuItem') -or
    ($focus.ControlType -eq [Windows.Automation.ControlType]::ComboBox -and $focus.Name -cne $name)){
    throw 'Chat option list lost focus'
  }
  [Windows.Forms.SendKeys]::SendWait('{ENTER}')
  Start-Sleep -Milliseconds 1200
  Foreground
}
function Check-BuddyHome {
  # The fixture announces both homes on the next full snapshot. No settings request.
  New-Item -ItemType File -Path "$env:RUNNER_TEMP/home-enabled" | Out-Null
  Open-Control '鱼搭子'
  [void](Visible '跟二哈说的话')
  Click-Box (Visible '^阿雅' 'TabItem' -pattern) '阿雅主聊天'
  Check-Home 'aya' 1 'Lake-1' '最高' '主聊天'
  Click-Box (Visible '^二哈' 'TabItem' -pattern) '二哈主聊天'
  Check-Home 'erha' 1 'Pine-1' '持续' '在办'
  New-Item -ItemType File -Path "$env:RUNNER_TEMP/home-changed" | Out-Null
  Click-Box (Visible '^阿雅' 'TabItem' -pattern) '阿雅新修订'
  Check-Home 'aya' 2 'Lake-2' '持续' '在办'
  Click-Box (Visible '^二哈' 'TabItem' -pattern) '二哈新版本'
  Check-Home 'erha' 2 'Pine-2' '极高' '主聊天'
  Pick-Chat '模型直连，打开独立对话' 5 '47-cli-list'
  Require-Request '/api/v1/buddy/chat/cli-astra' 1
  Check-Transcript @('合成样例：独立直聊。')
  Check-Draft '跟Codex · GPT-6.3 Astra说的话' ''
  Shot '48-cli'
  Click-Box (Visible '^二哈' 'TabItem' -pattern) '从直聊回到二哈'
  Check-Transcript @('合成样例：二哈的画册。','合成样例：二哈松林近况 2。')
  Open-Control '返回'
  Open-Control '鱼搭子'
  Check-Home 'erha' 2 'Pine-2' '极高' '主聊天' 2
  # The two fixed assistants precede the six independent models in the native list.
  foreach($item in @(
    @{name='阿雅';up=7;line='合成样例：湖边散步。';draft='未发出草稿甲 333'},
    @{name='二哈';up=6;line='合成样例：书店看画册。';draft='未发出草稿乙 333'}
  )){
    Open-Control '更多'
    Pick-Chat 'Orca 工具与原对话' $item.up "49-menu-$($item.name)"
    [void](Visible "$($item.name)下一条消息的模型和强度" 'ComboBox')
    Check-Transcript @($item.line)
    Check-Draft "跟$($item.name)说的话" $item.draft
    Shot "50-fixed-$($item.name)"
    [Windows.Forms.SendKeys]::SendWait('{BACKSPACE}')
    Start-Sleep -Milliseconds 600
  }
  Open-Control '返回'
  [void](Visible '鱼搭子')
  Shot '51-back'
  $views=@(Get-Content -LiteralPath "$out/reading.ndjson" | ForEach-Object {$_ | ConvertFrom-Json} |
    Where-Object {$_.kind -like 'home-*'})
  if($views.Count -ne 10){throw 'Expected exactly five one-shot home start/read pairs'}
}
function Check-NotesAndReports {
  [void](Visible '取消重点：花市挑一束花')
  [void](Visible '开始专注：花市挑一束花')
  Shot '36-star'
  # Both the enclosing list row and the button can expose this label.
  $sourceButton=Visible '来自碎碎念' 'Button'
  Trace "Origin button rectangle $sourceButton"
  Click-Box $sourceButton '来自碎碎念'
  [void](Visible '整理碎碎念')
  [void](Visible '^碎碎念原文' '' -pattern)
  Shot '37-original'
  Escape-Panel
  Open-Control '碎碎念'
  Click-Box (Visible '待办 0/2' 'Button') '待办 0/2'
  [void](Visible '给朋友寄书' '' -pattern)
  Shot '38-note'
  Click-Box (Visible '待办 0/2' 'Button') '待办 0/2'
  Click-Box (Visible '整理' 'Button') '整理'
  [void](Visible '自己划一句')
  Shot '39-pieces'
  Escape-Panel
  Open-Control 'AI 日报'
  [void](Visible '全部月份')
  Open-Control '全部展开'
  [void](Visible '沿河访书，整理了三条阅读心得' '' -pattern)
  Shot '40-expanded'
  Open-Control '全部月份'
  [void](Visible '上月书店走访' '' -pattern)
  Shot '41-months'
  Open-Control '周报'
  [void](Visible '二哈每周日' '' -pattern)
  Shot '42-weekly'
  Trace 'Second batch: focus, starred task, original, two linked tasks, unsaved excerpt picker, daily and weekly panels passed.'
}
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class CompanionInput {
 [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr handle,int command);
 [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr handle);
 [DllImport("user32.dll")] public static extern void keybd_event(byte key,byte scan,uint flags,UIntPtr extra);
}
"@
# One pass over the visible controls. Text and buttons are matched by their exposed name.
function Look([string]$name,[string]$role='',[switch]$pattern){
  $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty,$name)
  if($pattern){$condition=[Windows.Automation.Condition]::TrueCondition}
  foreach($node in $root.FindAll($scope,$condition)){
    try {
      $info=$node.Current
      if($role -and $info.ControlType.ProgrammaticName -ne "ControlType.$role"){continue}
      if($pattern -and $info.Name -notmatch $name){continue}
      $b=$info.BoundingRectangle
      if(!$info.IsOffscreen -and $b.Width -gt 0 -and $b.Height -gt 0){
        return [pscustomobject]@{Box=$b;Name=$info.Name;Enabled=$info.IsEnabled}
      }
    }catch [Windows.Automation.ElementNotAvailableException]{}
  }
}
function Wheel([int]$x,[int]$y,[int]$notches,[int]$delay=350){
  Foreground
  if(!$rect.Contains($x,$y) -or ![ReadingInput]::SetCursorPos($x,$y)){throw 'Cannot scroll outside the application'}
  Start-Sleep -Milliseconds 80
  # mouse_event takes the signed wheel distance as an unsigned DWORD.
  $delta=[long]$notches*120
  if($delta -lt 0){$delta+=4294967296}
  [ReadingInput]::mouse_event(0x0800,0,0,[uint32]$delta,[UIntPtr]::Zero)
  Start-Sleep -Milliseconds $delay
  Foreground
}
# The companion panel scrolls on its own. Wheel over its left padding, never over a text field.
function Panel-Node([string]$name,[string]$role='',[switch]$pattern){
  $x=[int]($rect.Left+$rect.Width/2-243)
  $y=[int]($rect.Top+$rect.Height/2)
  foreach($turn in @(0)+@(-1)*16+@(1)*20){
    if($turn){Wheel $x $y $turn}
    $node=Look $name $role -pattern:$pattern
    if($node -and $node.Box.Top -ge ($rect.Top+52) -and $node.Box.Bottom -le ($rect.Bottom-26)){return $node}
  }
  throw "Not reachable in the companion panel: $role $name"
}
function Panel-Click([string]$name,[string]$role='',[switch]$pattern){
  $node=Panel-Node $name $role -pattern:$pattern
  Click-Box $node.Box $name
}
function Gone([string]$name,[string]$role=''){
  $deadline=[DateTime]::UtcNow.AddSeconds(9)
  while(Look $name $role){
    if([DateTime]::UtcNow -gt $deadline){throw "Still visible: $name"}
    Start-Sleep -Milliseconds 350
  }
}
function Read-Field([string]$label){
  $node=Panel-Node "^$label" 'Edit' -pattern
  Click-Box $node.Box $label
  if([Windows.Automation.AutomationElement]::FocusedElement.Current.Name -notmatch "^$label"){throw "Unexpected focus instead of $label"}
  [Windows.Forms.Clipboard]::Clear()
  try{
    [Windows.Forms.SendKeys]::SendWait('^a')
    Start-Sleep -Milliseconds 180
    [Windows.Forms.SendKeys]::SendWait('^c')
    Start-Sleep -Milliseconds 350
    $value=[Windows.Forms.Clipboard]::GetText()
  }finally{[Windows.Forms.Clipboard]::Clear()}
  Foreground
  return $value
}
function Check-Field([string]$label,[string]$expected){
  $value=Read-Field $label
  if($value -cne $expected){throw "$label differs from the synthetic text"}
  Trace "$label exact text verified"
}
function Request-Count([string]$kind){
  return @(Get-Content -LiteralPath "$out/reading.ndjson" | ForEach-Object {$_ | ConvertFrom-Json} |
    Where-Object {$_.kind -ceq $kind}).Count
}
function No-Writes([string]$stage){
  if(Select-String -Quiet -Path "$out/reading.ndjson" -Pattern 'blocked-|/api/reading/drive'){throw "Unexpected write or cloud request: $stage"}
}
# An ordinary mouse drag over one line of the rendered paragraph.
function Drag-Text([string]$line,[int]$characters){
  $b=(Visible $line 'Text')
  $size=$b.Width/$line.Length
  if($size -lt 15 -or $size -gt 26 -or $b.Height -gt 60){throw "Unexpected text line geometry $b"}
  $x=[int]($b.Left+2)
  $y=[int]($b.Top+$b.Height/2)
  $end=[int]($b.Left+$size*($characters+0.2))
  Foreground
  if(!$rect.Contains($x,$y) -or !$rect.Contains($end,$y)){throw 'Text outside the application'}
  [void][ReadingInput]::SetCursorPos($x,$y)
  Start-Sleep -Milliseconds 180
  [ReadingInput]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
  try{
    foreach($step in 1..8){
      Start-Sleep -Milliseconds 60
      [void][ReadingInput]::SetCursorPos([int]($x+($end-$x)*$step/8),$y)
    }
    Start-Sleep -Milliseconds 150
  }finally{[ReadingInput]::mouse_event(4,0,0,0,[UIntPtr]::Zero)}
  Trace "Mouse drag $x to $end at $y over $characters character(s)"
  Start-Sleep -Milliseconds 500
  Foreground
}
# Percentage plus the first fully visible synthetic paragraph. No data is taken from the WebView.
function Reading-Place {
  Start-Sleep -Milliseconds 1700
  $percent=(Visible '^\d+%$' 'Text' -pattern)
  $text=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Text)
  $place=[pscustomobject]@{Percent='';Line='';Top=0}
  foreach($node in $root.FindAll($scope,$text)){
    try {
      $info=$node.Current
      $b=$info.BoundingRectangle
      if($info.IsOffscreen -or $b.Height -le 0){continue}
      if($info.Name -match '^\d+%$' -and [Math]::Abs($b.Top-$percent.Top) -lt 2){$place.Percent=$info.Name}
      if(!$place.Line -and $info.Name -match '^合成随笔第 \d+ 段' -and $b.Top -gt ($rect.Top+130) -and $b.Bottom -lt ($rect.Bottom-80)){
        $place.Line=$info.Name
        $place.Top=$b.Top
      }
    }catch [Windows.Automation.ElementNotAvailableException]{}
  }
  if(!$place.Percent -or !$place.Line){throw 'Reading position not visible'}
  return $place
}
function Same-Place($expected,[string]$stage){
  $actual=Reading-Place
  Trace "Reading place $stage $($expected.Percent) $($expected.Top) then $($actual.Percent) $($actual.Top)"
  if($actual.Percent -cne $expected.Percent -or $actual.Line -cne $expected.Line -or [Math]::Abs($actual.Top-$expected.Top) -gt 3){
    Shot 'place-differs'
    throw "Reading place changed $stage"
  }
}
function Away-And-Back([switch]$offline){
  Foreground
  [void][CompanionInput]::ShowWindow($handle,6)
  Start-Sleep -Milliseconds 2500
  if(![CompanionInput]::IsIconic($handle)){throw 'Window did not minimize'}
  if($offline){
    New-Item -ItemType File -Force -Path "$env:RUNNER_TEMP/companion-offline" | Out-Null
    Start-Sleep -Milliseconds 800
  }
  [void][CompanionInput]::ShowWindow($handle,9)
  Start-Sleep -Milliseconds 600
  foreach($try in 1..12){
    if([ReadingInput]::GetForegroundWindow() -eq $handle){break}
    # Windows may refuse a background script. Alt is the documented way to allow the switch.
    if($try -gt 3){[CompanionInput]::keybd_event(0x12,0,0,[UIntPtr]::Zero)}
    [void][ReadingInput]::SetForegroundWindow($handle)
    if($try -gt 3){[CompanionInput]::keybd_event(0x12,0,2,[UIntPtr]::Zero)}
    Start-Sleep -Milliseconds 400
  }
  Foreground
  $now=$root.Current.BoundingRectangle
  if([Math]::Abs($now.Left-$bounds.Left) -gt 2 -or [Math]::Abs($now.Top-$bounds.Top) -gt 2 -or
    [Math]::Abs($now.Width-$bounds.Width) -gt 2 -or [Math]::Abs($now.Height-$bounds.Height) -gt 2){throw 'Window geometry changed after restore'}
  Start-Sleep -Milliseconds 1800
}
# The search button stays disabled until the room has confirmed the sign-in and loaded its shelf.
function Open-Library {
  Open-Control '书房'
  $deadline=[DateTime]::UtcNow.AddSeconds(15)
  while(!(Look '搜书' 'Button').Enabled){
    if([DateTime]::UtcNow -gt $deadline){throw 'Bookroom did not finish loading'}
    Start-Sleep -Milliseconds 400
  }
}
# The first cover can reach below the window, so click its upper part.
function Open-Cover([string]$title){
  $deadline=[DateTime]::UtcNow.AddSeconds(9)
  while(!($cover=Look "阅读《$title》" 'Button')){
    if([DateTime]::UtcNow -gt $deadline){throw "No cover for $title"}
    Start-Sleep -Milliseconds 350
  }
  Click-Box $cover.Box "阅读《$title》" 0.5 0.2
}
function Check-Companion {
  $title='浮生六记'
  $sentence='霁，是雨停以后天色转晴。'
  $line=$sentence+'檐下的水滴慢慢停了。'
  $question='「霁」怎么读、什么意思、在这句里怎么讲？'
  $thought='雨停了，心里也亮起来。合成感悟，还没保存'
  $notice='请先登录好多鱼，再打开书房。'
  Open-Library
  Open-Control '搜索书名或作者'
  Type-Synthetic $title
  Open-Control '搜书'
  Open-Cover $title
  Require-Request 'synthetic-lib-25192' 1
  [void](Visible $line 'Text')
  Shot '52-companion-book'

  # Select one character with the mouse, look it up, review, then send once.
  Drag-Text $line 1
  Shot '53-mouse-selection'
  Open-Control '小书童'
  Check-Field '书中原文' '霁'
  Shot '54-companion-panel'
  Panel-Click '查字' 'Button'
  Check-Field '我的问题' $question
  $deadline=[DateTime]::UtcNow.AddSeconds(12)
  do{
    $send=Panel-Node '发送问题' 'Button'
    if($send.Enabled){break}
    if([DateTime]::UtcNow -gt $deadline){throw 'No synthetic model available for the question'}
    Start-Sleep -Milliseconds 400
  }while($true)
  [void](Panel-Node '不使用 API' 'Text' -pattern)
  Panel-Click '将发送：所在句子和这个问题'
  $preview=(Panel-Node '^请按原文回答' 'Text' -pattern).Name
  Shot '55-exact-preview'
  if(!$preview.Contains($sentence) -or !$preview.Contains($question) -or $preview.Contains('檐下') -or $preview.Contains('合成随笔')){throw 'Unexpected text in the preview'}
  if((Request-Count 'reader-ask') -ne 0){throw 'Question sent before the owner clicked send'}
  Panel-Click '发送问题' 'Button'
  Require-Request 'reader-ask' 1
  Require-Request 'reader-pending' 1
  Require-Request 'reader-answer' 1
  $sent=Get-Content -LiteralPath "$out/reader-question.txt" -Raw -Encoding UTF8
  # UI Automation may expose line breaks differently. Every other character must match.
  if(($sent -replace '\s','') -cne ($preview -replace '\s','')){throw 'Preview differs from the sent text'}
  $answer='^AI 整理 · Codex · GPT-6\.3 Astra · [\s\S]+（北京时间）\s*「霁」读 jì，指雨雪停止、天空放晴。这是合成回答，只供走查。$'
  [void](Visible $answer 'Text' -pattern)
  Shot '56-answer'
  Check-Field '我的感悟' ''
  Trace 'Lookup previewed the whole sentence, matched the single sent question and showed the fixed synthetic answer.'
  Panel-Click '存为笔记' 'Button'
  [void](Visible '已保存到本机')
  $source='^《浮生六记》 · 沈复 · 第一回 雨后小院$'
  [void](Panel-Node $source 'Button' -pattern)
  [void](Panel-Node "我的问题 · $question" 'Text')
  [void](Panel-Node $answer 'Text' -pattern)
  Shot '57-saved-note'

  # Tick, review, cancel. The fixture would record any write as blocked.
  Panel-Click '选入生活碎碎念' 'CheckBox'
  Panel-Click '预览入库' 'Button'
  [void](Visible '^确认将以下内容存进生活碎碎念？' 'Text' -pattern)
  Shot '58-review'
  Panel-Click '取消' 'Button'
  Gone '取消' 'Button'
  Start-Sleep -Milliseconds 1200
  No-Writes 'cancelled note'
  if(Look '已入库' 'Text' -pattern){throw 'Cancelled note marked as stored'}
  Trace 'Ticked, reviewed and cancelled. No write request.'
  Escape-Panel
  Gone '本书笔记'

  # Read on, open the note source, return to the same place.
  Open-Control '下一章'
  [void](Visible '第二回 山路来信')
  Wheel ([int]($rect.Left+$rect.Width/2)) ([int]($rect.Top+$rect.Height/2)) -4 900
  $place=Reading-Place
  Shot '59-before-source'
  Open-Control '小书童'
  Panel-Click '本书笔记'
  Panel-Click $source 'Button' -pattern
  [void](Visible '回到刚才读到的地方')
  [void](Visible '从这里继续读')
  [void](Visible $line 'Text')
  Shot '60-source'
  Open-Control '回到刚才读到的地方'
  Gone '回到刚才读到的地方'
  Same-Place $place 'after the source'
  Shot '61-source-return'
  Open-Control '返回书房'
  Open-Cover $title
  Require-Request 'synthetic-lib-25192' 2
  Same-Place $place 'after reopening the book'

  # Keep an unsaved thought through minimize and restore, then through an unreachable site.
  Open-Control '小书童'
  Check-Field '我的感悟' ''
  Type-Synthetic $thought
  Check-Field '我的感悟' $thought
  Shot '62-draft'
  $checks=Request-Count '/api/reading/session'
  Away-And-Back
  Check-Field '我的感悟' $thought
  Shot '63-draft-restored-window'
  Trace "Unsaved thought intact after minimize and restore. Session rechecks $((Request-Count '/api/reading/session')-$checks)."
  $offline="$env:RUNNER_TEMP/companion-offline"
  try{
    Away-And-Back -offline
    $deadline=[DateTime]::UtcNow.AddSeconds(8)
    do{
      $locked=[bool](Look $notice)
      if(!$locked){Start-Sleep -Milliseconds 400}
    }until($locked -or [DateTime]::UtcNow -gt $deadline)
    Shot '64-offline'
    if($locked){
      if(Look '^我的感悟' '' -pattern){throw 'Locked room still shows the note panel'}
    }else{Check-Field '我的感悟' $thought}
  }finally{Remove-Item -LiteralPath $offline -Force -ErrorAction SilentlyContinue}
  Start-Sleep -Milliseconds 1200
  # The runtime decides whether a minimized page counts as hidden. Either way leave and come back.
  Trace "Offline return locked the room: $locked. Dropped requests $(Request-Count 'offline-drop')."
  if(!$locked){
    Escape-Panel
    Panel-Click '保留草稿并关闭' 'Button'
    Gone '保留草稿并关闭' 'Button'
    Open-Control '返回书房'
  }
  Open-Control '返回工作台'
  Open-Library
  Click-Box (Visible '浮生六记[\s\S]*继续阅读' 'Button' -pattern) '继续阅读《浮生六记》'
  Require-Request 'synthetic-lib-25192' 3
  Same-Place $place 'after the offline return'
  Open-Control '小书童'
  [void](Visible '已恢复本机草稿')
  Check-Field '我的感悟' $thought
  Shot '65-draft-recovered'
  Trace 'The same unsaved thought was restored from this device after the offline return.'
  # Discard only this synthetic draft so the application can exit without a pending edit.
  Escape-Panel
  Panel-Click '放弃修改' 'Button'
  Gone '放弃修改' 'Button'
  Open-Control '返回书房'
  Open-Control '返回工作台'
  [void](Visible '鱼搭子')
  Shot '66-companion-back'
  if((Request-Count 'reader-ask') -ne 1){throw 'Expected exactly one synthetic question'}
  No-Writes 'companion'
}
try {
  Check-NotesAndReports
} catch {
  Shot 'failed-notes'
  Trace "Second batch failed on $($_.Exception.Message)"
  throw
}

$diaryFailure=$null
try {Check-Diary} catch {
  $diaryFailure=$_
  Shot 'failed-diary'
  Trace "Diary check failed: $($_.Exception.Message)"
  # If the header is still available, collect the independent buddy result in this run.
  # Either failure keeps the job red.
  if(!(ByName '鱼搭子')){throw}
}
try {
  Check-Buddy
  if(Select-String -Quiet -Path "$out/reading.ndjson" -Pattern 'blocked-|/api/reading/drive'){throw 'unexpected write, speech or cloud request'}
  Trace 'Read-only loopback. No chat, speech or diary writes and no cloud book access.'
} catch {
  Shot 'failed-buddy'
  throw
}
$aiFailure=$null
try {Check-AiSettings} catch {
  $aiFailure=$_
  Shot 'failed-ai-settings'
  Trace "AI settings check failed: $($_.Exception.Message)"
  Scroll-Settings 4800
  if(!(ByName '鱼搭子')){throw}
}
try {
  Check-BuddyHome
  if(Select-String -Quiet -Path "$out/reading.ndjson" -Pattern 'blocked-|/api/reading/drive'){throw 'unexpected write, speech or cloud request'}
  Trace 'Only synthetic owner home start/read POSTs accepted. No chat sends, model changes, grants, settings saves or Drive access.'
} catch {
  Shot 'failed-home'
  throw
}
try {
  Check-Companion
  Trace 'Only one synthetic reader question accepted. No note, chat, model or cloud writes from the companion.'
} catch {
  Trace "Companion check failed: $($_.Exception.Message)"
  Shot 'failed-companion'
  throw
}
if($aiFailure){throw $aiFailure}
if($diaryFailure){throw $diaryFailure}
