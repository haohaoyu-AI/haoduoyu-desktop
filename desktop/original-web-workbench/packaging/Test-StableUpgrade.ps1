[CmdletBinding()]param([Parameter(Mandatory)][string]$Bundle,[Parameter(Mandatory)][ValidateSet("3.8","3.9")][string]$From)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Ephemeral Windows runner required'}
$installer = New-Object -ComObject WindowsInstaller.Installer
$isPreview=$From -eq '3.8'
$previousTag=if($isPreview){'v3.8.0-preview'}else{'v3.9.0'}
$previousHash=if($isPreview){'9af42ddcb68c701cf54732ffe7acb0fc1c6eac5ff1787a1f3895e6d279071805'}else{'cf600c4d243d5b4bd5799ed7c626a7c93dd7e8ce10eeed71ac2b10629d4e9db7'}
$previous=if($isPreview){'Haoduoyu.DesktopPreview-3.8.0-preview-win-x64.msi'}else{'Haoduoyu.Desktop-3.9.0-win-x64.msi'}
gh release download $previousTag --repo $env:GITHUB_REPOSITORY --pattern $previous --dir $env:RUNNER_TEMP
if ($LASTEXITCODE) {throw 'Could not download the released 3.9.0 installer'}
$previous = Join-Path $env:RUNNER_TEMP $previous
if ((Get-FileHash $previous).Hash -ine $previousHash) {throw 'Unexpected 3.9.0 installer'}
$current = (Get-ChildItem -LiteralPath $Bundle -Filter 'Haoduoyu.Desktop-*.msi').FullName
function Install($path) {
    $p=Start-Process msiexec -ArgumentList "/i `"$path`" /qn /norestart /l*v `"$env:RUNNER_TEMP/upgrade.log`"" -Wait -PassThru
    if ($p.ExitCode) {Get-Content "$env:RUNNER_TEMP/upgrade.log" -Tail 50; throw "msiexec failed: $($p.ExitCode)"}
}
Install $previous
$previewCode='{83ED3759-2397-5AC6-8A0F-8AE30817D7BF}'
$oldCode=if($isPreview){$previewCode}else{'{C5979D93-B039-5389-8F05-872676F842A3}'}
if (@($installer.RelatedProducts($oldCode)).Count -ne 1) {throw "Old MSI not installed: $previousTag"}
$family=if($isPreview){'HaoduoyuDesktopPreview'}else{'HaoduoyuDesktop'}
$dataRoot=Join-Path $env:LOCALAPPDATA "$family/v1"
$oldWorkspace=Join-Path $dataRoot 'Haoduoyu/OriginalWebWorkbench/v1'
New-Item -ItemType Directory -Path $oldWorkspace -Force | Out-Null
$draft=Join-Path $oldWorkspace 'widget-note-draft.txt'
[IO.File]::WriteAllText($draft,'upgrade-draft-38')
$offlineDraft=@{Id=[guid]::NewGuid();Date=[DateTime]::UtcNow.AddHours(8).ToString('yyyy-MM-dd');Text='retained-offline-draft-38'}
[IO.File]::WriteAllText((Join-Path $oldWorkspace '断网草稿.json'),($offlineDraft | ConvertTo-Json))
# Seed synthetic old-format files in the released application's actual workspace.
$before=@{}
function Remember([string]$file){$before[$file]=(Get-FileHash -LiteralPath $file).Hash}
Remember $draft
Remember (Join-Path $oldWorkspace '断网草稿.json')
$jobId=[guid]::NewGuid().ToString('N')
$jobDir=Join-Path $dataRoot "WidgetRecordings/$jobId"
New-Item -ItemType Directory -Path $jobDir -Force | Out-Null
$job=@{Id=$jobId;Started='2026-12-03T17:30:00+08:00';Seconds=1;Phase='queued';Status='已存本机 · 等待联网';RetryAfter=[DateTimeOffset]::UtcNow.AddDays(1).ToString('o')}
$jobFile=Join-Path $jobDir 'job.json'
[IO.File]::WriteAllText($jobFile,($job|ConvertTo-Json))
Remember $jobFile
# Silent, complete MPEG-1 Layer III frames (64 kbps, 44100 Hz, mono).
[byte[]]$frames=New-Object byte[] (208*39)
for($i=0;$i -lt $frames.Length;$i+=208){$frames[$i]=0xff;$frames[$i+1]=0xfb;$frames[$i+2]=0x50;$frames[$i+3]=0xc0}
$audio=Join-Path $jobDir '音频.mp3'
[IO.File]::WriteAllBytes($audio,$frames)
Remember $audio
$queueDir=Join-Path $oldWorkspace '挂件待确认'
New-Item -ItemType Directory -Path $queueDir -Force|Out-Null
foreach($d in @(2,3)){
    $id=[guid]::NewGuid().ToString()
    $note=@{id=$id;version=1;date="2026-12-0$d";created_at="2026-12-0${d}T12:00:00+08:00";category='life';labels=@('生活');text="旧碎碎念合成样本 $d";autoUpload=$false}
    $file=Join-Path $queueDir "$id.json"
    [IO.File]::WriteAllText($file,($note|ConvertTo-Json))
    Remember $file
}
function VerifyData([string]$stage){
    foreach($file in $before.Keys){
        if(!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $before[$file]){throw "$stage data mismatch: $file"}
    }
    Write-Host "$stage verified two drafts, queued recording index and MP3, two pending note JSON files byte-for-byte."
}
$run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-Item -Path $run -Force | Out-Null
Set-ItemProperty -Path $run -Name "$family.Widget" -Value 'old enabled widget'
Install $current
VerifyData "After real MSI upgrade"
$stable=@($installer.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
if ($stable.Count -ne 1 -or $installer.ProductInfo($stable[0],'VersionString') -ne '3.9.1' -or @($installer.RelatedProducts($previewCode)).Count) {
    throw 'Expected only stable 3.9.1 after the in-place upgrade'
}
$programs=[Environment]::GetFolderPath('Programs')
$link=Join-Path $programs '好多鱼工作台/好多鱼工作台.lnk'
if (!(Test-Path $link) -or (Test-Path (Join-Path $programs '好多鱼工作台 体验版/好多鱼工作台 体验版.lnk'))) {throw 'Upgrade did not replace the shortcut'}
$command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
if ($command -notmatch '^"([^"]+Haoduoyu\.OriginalUi\.exe)" "%1"$') {throw "Invalid installed activation command: $command"}
$exe=$Matches[1]
$fileVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion
if ($fileVersion -ne "3.9.1.0"){throw "Unexpected executable file version: $fileVersion"}
Write-Host "Installed executable version $fileVersion"
$widget=(Get-Item $run).GetValue('HaoduoyuDesktop.Widget')
if (!(Test-Path $exe) -or $widget -ine ('"'+$exe+'" --widget')) {
    Select-String -Path "$env:RUNNER_TEMP/upgrade.log" -Pattern 'PREVIEWWIDGETLOGIN|Component: WidgetLogin' | ForEach-Object Line
    throw "Widget sign-in target differs from installed executable: '$widget' versus '$exe'"
}
if ([IO.File]::ReadAllText($draft) -cne 'upgrade-draft-38') {throw 'Old draft changed'}
# The installed process uses the real startup path and an empty loopback endpoint.
Add-Content "$env:SystemRoot/System32/drivers/etc/hosts" -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz`r`n::1 haoduoyu.xyz"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'Test domain not isolated'}
$p=Start-Process $exe -PassThru
try {
    # UIAutomationClient uses the Windows Desktop framework in Windows PowerShell.
    & {
        $epoch=git for-each-ref --format='%(creatordate:unix)' 'refs/tags/v3.9.1'
        $env:HAODUOYU_RELEASE_MINUTE=[DateTimeOffset]::FromUnixTimeSeconds([long]$epoch).ToOffset([TimeSpan]::FromHours(8)).ToString('yyyy-MM-dd HH:mm')
    }
    $env:HAODUOYU_TEST_PID=[string]$p.Id
    $verify = {
        $ErrorActionPreference='Stop'
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        $process=Get-Process -Id $env:HAODUOYU_TEST_PID
        $deadline=[DateTime]::UtcNow.AddSeconds(75)
        do {
            Start-Sleep -Milliseconds 500
            $process.Refresh()
            if ($process.HasExited) {throw 'Installed application exited'}
            if (!$process.MainWindowHandle.ToInt64()) {continue}
            $window=[Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            $elements=$window.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)
            $names=$elements | ForEach-Object {$_.Current.Name}
            $editors=$elements | Where-Object {$_.Current.ControlType -eq [Windows.Automation.ControlType]::Edit}
            $oldDraftShown=$editors | Where-Object {
                $pattern=$null
                $_.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$pattern) -and $pattern.Current.Value -ceq 'retained-offline-draft-38'
            }
            $caption=$names | Where-Object {$_ -match '3\.9\.1 · \d{4}-\d{2}-\d{2} \d{2}:\d{2} 北京时间'}
            if ($oldDraftShown -and $caption -and (!$env:HAODUOYU_RELEASE_MINUTE -or $caption -like "*$env:HAODUOYU_RELEASE_MINUTE 北京时间*") -and $window.Current.Name -ceq '好多鱼工作台') {Write-Output $caption; exit 0}
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "Expected formal release caption and retained offline draft, visible controls: $names"
    }
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($verify.ToString()))
    powershell.exe -NoProfile -EncodedCommand $encoded
    if ($LASTEXITCODE) {throw 'Installed window title check failed'}
} finally {if (!$p.HasExited) {Stop-Process -Id $p.Id -Force}}
VerifyData "After first launch while website is offline"
Write-Output "From $previousTag -> 3.9.1 passed: one installed product, stable title and release time, original workspace, retained draft and widget startup."
