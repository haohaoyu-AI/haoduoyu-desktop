$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Isolated Windows CI only'}
[Console]::OutputEncoding=[Text.Encoding]::UTF8
$out="$env:RUNNER_TEMP/live"; New-Item -ItemType Directory -Force $out | Out-Null
Add-Content "$env:SystemRoot/System32/drivers/etc/hosts" -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz generativelanguage.googleapis.com`r`n::1 haoduoyu.xyz generativelanguage.googleapis.com"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'not isolated'}
$feed=Invoke-RestMethod 'https://api.github.com/repos/haohaoyu-AI/haoduoyu-desktop/releases/latest' -UserAgent 'Haoduoyu-Desktop/3.11.7'
$assets=@($feed.assets | Where-Object name -eq 'Haoduoyu.Desktop-3.11.8-win-x64.msi')
if($feed.draft -or $feed.prerelease -or $feed.tag_name -ne 'v3.11.8' -or $assets.Count -ne 1 -or $assets[0].digest -ne 'sha256:7e645f602427524cc2cfd29a4b640ce8ebe2c24b0af946d14ed29bf9ab644c8f' -or $assets[0].browser_download_url -ne 'https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/download/v3.11.8/Haoduoyu.Desktop-3.11.8-win-x64.msi'){throw 'Public release metadata differs'}
"Latest $($feed.tag_name) $($assets[0].browser_download_url) $($assets[0].digest)"
$old=Join-Path $env:RUNNER_TEMP "Haoduoyu.Desktop-3.11.7-win-x64.msi"
Invoke-WebRequest 'https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/download/v3.11.7/Haoduoyu.Desktop-3.11.7-win-x64.msi' -OutFile $old
if ((Get-FileHash $old).Hash -ine '80bbc252723a0f949da96ba83e61c81d3c29143ff6346a110d3be0a0a6b02245') {throw 'unexpected 3.11.7'}
$p=Start-Process msiexec.exe -ArgumentList "/i `"$old`" /qn /norestart" -Wait -PassThru; if($p.ExitCode){throw $p.ExitCode}
$base=Join-Path $env:LOCALAPPDATA 'HaoduoyuDesktop/v1'
$ws=New-Item -ItemType Directory -Force "$base/Haoduoyu/OriginalWebWorkbench/v1"
[IO.File]::WriteAllText("$ws/widget-note-draft.txt",'live-update-draft')
[IO.File]::WriteAllText("$ws/断网草稿.json",(@{Id=[guid]::NewGuid();Date=[DateTime]::UtcNow.AddHours(8).ToString('yyyy-MM-dd');Text='retained-live-draft'}|ConvertTo-Json))
$rec="$base/WidgetRecordings"; $bytes=[byte[]]::new(200000); [Random]::new(7).NextBytes($bytes)
$a=New-Item -ItemType Directory -Force "$rec/39200000000040008000000000000002"; [IO.File]::WriteAllBytes("$a/音频.mp3",$bytes); @{Id=$a.Name;Phase='capturing'}|ConvertTo-Json|Set-Content "$a/capture.json"
$b=New-Item -ItemType Directory -Force "$rec/39200000000040008000000000000003"; [IO.File]::WriteAllBytes("$b/音频.mp3",$bytes); @{Id=$b.Name;Phase='audio';Scope=('3'*64);Mode='diary';Seconds=1}|ConvertTo-Json|Set-Content "$b/job.json"
$files="$ws/widget-note-draft.txt","$a/音频.mp3","$a/capture.json","$b/音频.mp3","$b/job.json"
$hash=@{}; foreach($f in $files){$hash[$f]=(Get-FileHash $f).Hash}
$wi=New-Object -ComObject WindowsInstaller.Installer
$r=@($wi.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
if($r.Count -ne 1 -or $wi.ProductInfo($r[0],'VersionString') -ne '3.11.7'){throw 'old product version'}
"Start 3.11.7 product, official SHA256 $((Get-FileHash $old).Hash)"
$cmd=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue(''); if($cmd -notmatch '^"([^"]+)"'){throw 'no exe'}
$env:GH_TOKEN=$null
Start-Process $Matches[1]
@'
param($phase,$png)
$ErrorActionPreference='Stop'; [Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms,System.Drawing
$A=[Windows.Automation.AutomationElement]; $all=[Windows.Automation.Condition]::TrueCondition
$want=if($phase -eq 'offer'){'3.11.7 '+[char]0x2192+' 3.11.8'}else{'3.11.8'}
$end=[DateTime]::UtcNow.AddMinutes(4); $names=@()
while([DateTime]::UtcNow -lt $end){
  Start-Sleep -Milliseconds 700
  $p=Get-Process Haoduoyu.OriginalUi -ErrorAction SilentlyContinue | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1
  if(!$p){continue}
  try{
    $w=$A::FromHandle($p.MainWindowHandle); $els=@($w.FindAll([Windows.Automation.TreeScope]::Descendants,$all)); $names=@($els|ForEach-Object{$_.Current.Name})
    if($phase -eq 'offer'){
      $btn=$els|Where-Object{$_.Current.Name -eq ([string][char]0x66F4+[char]0x65B0) -and $_.Current.ControlType -eq [Windows.Automation.ControlType]::Button}|Select-Object -First 1
      $ok=($names -contains $want) -and $btn
    } else {
      $draft=$els|Where-Object{$v=$null; $_.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$v) -and $v.Current.Value -ceq 'retained-live-draft'}
      $ok=($names|Where-Object{$_ -match '3\.11\.8 · 2026-12-26 15:38$'}) -and $draft
    }
  }catch{continue}
  if($ok){
    if($phase -eq 'offer'){
      $cached=Join-Path $env:LOCALAPPDATA 'HaoduoyuDesktop/v1/Updates/Haoduoyu.Desktop-3.11.8-win-x64.msi'
      $sha=(Get-FileHash $cached).Hash
      if($sha -ine '7e645f602427524cc2cfd29a4b640ce8ebe2c24b0af946d14ed29bf9ab644c8f'){throw 'unexpected downloaded MSI'}
      "3.11.7 automatic download SHA256 $sha"
    }
    Start-Sleep -Milliseconds 350
    $r=[Windows.Forms.Screen]::PrimaryScreen.Bounds; $i=New-Object Drawing.Bitmap $r.Width,$r.Height; $g=[Drawing.Graphics]::FromImage($i); $g.CopyFromScreen($r.Location,[Drawing.Point]::Empty,$r.Size); $i.Save($png)
    if($phase -eq 'offer'){$x=$null; [void]$btn.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$x); $x.Invoke()}
    "$phase ok: "+(($names|Where-Object{$_ -match '3\.11'}) -join ' | '); exit 0
  }
}
"$phase timeout: "+(($names|Where-Object{$_ -match '3\.11|更新|GitHub'}) -join ' | '); exit 1
'@ | Set-Content "$env:RUNNER_TEMP/ui.ps1" -Encoding utf8BOM
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:RUNNER_TEMP/ui.ps1" offer "$out/live-1-offer.png"; if($LASTEXITCODE){throw 'no in-app offer'}
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:RUNNER_TEMP/ui.ps1" updated "$out/live-2-updated.png"; if($LASTEXITCODE){throw 'not updated'}
$wi=New-Object -ComObject WindowsInstaller.Installer; $r=@($wi.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
if($r.Count -ne 1 -or $wi.ProductInfo($r[0],'VersionString') -ne '3.11.8'){throw 'product version'}
$shortcut=Join-Path ([Environment]::GetFolderPath('Programs')) '好多鱼工作台/好多鱼工作台.lnk'
if(!(Test-Path $shortcut)){throw 'missing stable start menu entry'}
$canonical=(Get-Item -LiteralPath $shortcut).FullName
$shell=New-Object -ComObject WScript.Shell
$original=$shell.CreateShortcut($shortcut).TargetPath
$target=$shell.CreateShortcut($canonical).TargetPath
$command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
if($command -notmatch '^"([^"]+Haoduoyu\.OriginalUi\.exe)" "%1"$'){throw 'bad registered application command'}
$protocol=$Matches[1]
$running=(Get-Process 'Haoduoyu.OriginalUi' | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1).Path
"Raw shortcut matches: $($original -ieq $protocol). Canonical shortcut matches: $($target -ieq $protocol). Process matches: $($running -ieq $protocol)."
"Shortcut=$target | Registered=$protocol | Running=$running"
$lnk=Get-Item -LiteralPath $canonical
if($lnk.Extension -ine '.lnk' -or $lnk.Name -cne '好多鱼工作台.lnk' -or $lnk.PSIsContainer -or $lnk.Length -le 76){throw 'not the start menu .lnk'}
$bytes=[IO.File]::ReadAllBytes($lnk.FullName)
if([BitConverter]::ToUInt32($bytes,0) -ne 76 -or [guid]::new([byte[]]$bytes[4..19]) -ne [guid]'00021401-0000-0000-C000-000000000046'){throw 'not a Shell Link'}
$folder=(New-Object -ComObject Shell.Application).Namespace($lnk.DirectoryName)
$item=$folder.ParseName($lnk.Name)
if(!$item.IsLink){throw 'Windows does not recognize the start menu link'}
$nativeTarget=$item.GetLink.Path
"Start Menu $($lnk.Directory.Name)\$($lnk.Name), Windows type $($item.Type), bytes $($lnk.Length), native shell target $nativeTarget"
$copy=Join-Path $env:RUNNER_TEMP 'launcher.lnk'
Copy-Item -LiteralPath $lnk.FullName -Destination $copy
if((Get-FileHash $copy).Hash -ne (Get-FileHash $lnk.FullName).Hash){throw 'shortcut diagnostic copy mismatch'}
$asciiTarget=$shell.CreateShortcut($copy).TargetPath
"Identical bytes on ASCII-only path, WScript target: $asciiTarget"
$db=$wi.OpenDatabase($wi.ProductInfo($r[0],'LocalPackage'),0)
$view=$db.OpenView("SELECT ``Target`` FROM ``Shortcut`` WHERE ``Shortcut`` = 'LaunchCandidate'")
$view.Execute()
$row=$view.Fetch()
$shortcutSpec=$row.StringData(1)
$view.Close()
"MSI LaunchCandidate raw Target: $shortcutSpec"
if(!$shortcutSpec -or !$protocol -or $protocol -ine $running -or !(Test-Path -LiteralPath $protocol -PathType Leaf)){throw 'registration or process mismatch'}
foreach($value in @($nativeTarget,$asciiTarget,$target)){if($value -and $value -ine $protocol){throw 'resolved link points to another executable'}}
foreach($f in $files){if((Get-FileHash $f).Hash -ne $hash[$f]){throw 'synthetic record or draft changed'}}
'LIVE PASS: published 3.11.7 found, downloaded and installed the public 3.11.8; one product; draft, audio and receipts byte identical'
$app=Get-Process 'Haoduoyu.OriginalUi' | Where-Object {$_.Path -ieq $protocol -and $_.MainWindowHandle -ne 0} | Select-Object -First 1
$oldId=$app.Id
Stop-Process -Id $oldId -Force
$app.WaitForExit()
Start-Sleep -Seconds 2
if(Get-Process 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue){throw 'not a cold start'}
Start-Process -FilePath $lnk.FullName
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:RUNNER_TEMP/ui.ps1" shortcut "$out/live-3-shortcut.png"; if($LASTEXITCODE){throw 'no stable caption after shortcut'}
$p=Get-Process 'Haoduoyu.OriginalUi' | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1
if(!$p -or $p.Id -eq $oldId -or $p.Path -ine $protocol -or $p.MainWindowTitle -cne '好多鱼工作台'){throw 'shortcut did not start expected installed EXE'}
"START MENU PASS: cold launch PID $oldId -> $($p.Id) title $($p.MainWindowTitle) path $($p.Path)"
