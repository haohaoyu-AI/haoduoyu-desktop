[CmdletBinding()]param([Parameter(Mandatory)][string]$Bundle)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Ephemeral Windows runner required'}
$installer = New-Object -ComObject WindowsInstaller.Installer
$previous = 'Haoduoyu.Desktop-3.12.3-win-x64.msi'
gh release download v3.12.3 --repo $env:GITHUB_REPOSITORY --pattern $previous --dir $env:RUNNER_TEMP
if ($LASTEXITCODE) {throw 'Could not download the released 3.12.3 installer'}
$previous = Join-Path $env:RUNNER_TEMP $previous
if ((Get-FileHash $previous).Hash -ine 'dfcdd02f6098dd5013cd671378d42afdc7408a610ff4e2e2ffa279b3093d8be7') {throw 'Unexpected 3.12.3 installer'}
$current = (Get-ChildItem -LiteralPath $Bundle -Filter 'Haoduoyu.Desktop-*.msi').FullName
function Install($path) {
    $p=Start-Process msiexec -ArgumentList "/i `"$path`" /qn /norestart /l*v `"$env:RUNNER_TEMP/upgrade.log`"" -Wait -PassThru
    if ($p.ExitCode) {Get-Content "$env:RUNNER_TEMP/upgrade.log" -Tail 50; throw "msiexec failed: $($p.ExitCode)"}
}
Install $previous
$previewCode='{83ED3759-2397-5AC6-8A0F-8AE30817D7BF}'
if (@($installer.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}')).Count -ne 1) {throw 'Released stable product not installed'}
$oldWorkspace=Join-Path $env:LOCALAPPDATA 'HaoduoyuDesktop/v1/Haoduoyu/OriginalWebWorkbench/v1'
New-Item -ItemType Directory -Path $oldWorkspace -Force | Out-Null
$draft=Join-Path $oldWorkspace 'widget-note-draft.txt'
[IO.File]::WriteAllText($draft,'upgrade-draft-38')
$offlineDraft=@{Id=[guid]::NewGuid();Date=[DateTime]::UtcNow.AddHours(8).ToString('yyyy-MM-dd');Text='retained-offline-draft-38'}
[IO.File]::WriteAllText((Join-Path $oldWorkspace '断网草稿.json'),($offlineDraft | ConvertTo-Json))
$run='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-Item -Path $run -Force | Out-Null
Set-ItemProperty -Path $run -Name HaoduoyuDesktop.Widget -Value 'old enabled widget'
# Load the candidate UI from its build
# against the installed base, and serve the real candidate MSI via a mock release.
Add-Content "$env:SystemRoot/System32/drivers/etc/hosts" -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz generativelanguage.googleapis.com`r`n::1 haoduoyu.xyz generativelanguage.googleapis.com"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'Test domain not isolated'}
$appDir="$env:RUNNER_TEMP/desktop-package/package/App"
$activation=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
if ($activation -notmatch '^"([^"]+Haoduoyu\.OriginalUi\.exe)"') {throw 'No stable executable'}
$installedExe=$Matches[1]
dotnet run --project "$PSScriptRoot/../tests/WidgetRecorder" -c Release
if ($LASTEXITCODE) {throw 'Synthetic audio fixture failed'}
function Check-RecordingUpgrade($phase,$installed) {
    $workspace=Join-Path $env:LOCALAPPDATA 'HaoduoyuDesktop/v1'
    dotnet run --project "$PSScriptRoot/../tests/StableUpdate" -c Release "-p:AppDir=$appDir" -- (Split-Path -Parent $installed) $phase $workspace "$env:RUNNER_TEMP/recording-tone.mp3"
    if ($LASTEXITCODE) {throw "Installed recording retention check failed: $phase"}
}
Check-RecordingUpgrade 'seed-recording' $installedExe
# The fixture reference is independent of the installed store and survives the real MSI upgrade.
$originalHash=(Get-FileHash "$env:RUNNER_TEMP/recording-tone.mp3").Hash
$recordings=Join-Path $env:LOCALAPPDATA 'HaoduoyuDesktop/v1/WidgetRecordings'
$finished='39200000000040008000000000000001'
$interrupted='39200000000040008000000000000002'
$unreported='39200000000040008000000000000003'
foreach ($id in $interrupted,$unreported) {
    $folder=New-Item -ItemType Directory -Path "$recordings/$id"
    Copy-Item "$env:RUNNER_TEMP/recording-tone.mp3" "$folder/音频.mp3"
    if ($id -eq $interrupted) {
        @{Id=$id;Phase='capturing'} | ConvertTo-Json | Set-Content "$folder/capture.json"
    } else {
        @{Id=$id;Phase='audio';Scope=('3'*64);Mode='diary';Seconds=1} | ConvertTo-Json | Set-Content "$folder/job.json"
    }
}
New-Item -ItemType Directory -Force "$recordings/library-deletes" | Out-Null
@{id=([guid]::NewGuid()).ToString();scope=('3'*64)} | ConvertTo-Json | Set-Content "$recordings/library-deletes/legacy.json"
$receipts=@{}
foreach ($path in "$finished/job.json","$interrupted/capture.json","$unreported/job.json","library-deletes/legacy.json"){
    $receipts[$path]=(Get-FileHash "$recordings/$path").Hash
}
$evidence="$env:RUNNER_TEMP/update-evidence"
dotnet run --project "$PSScriptRoot/../tests/StableUpdate" -c Release "-p:AppDir=$appDir" -- $appDir $current $installedExe $evidence
if ($LASTEXITCODE) {throw 'Update card walkthrough failed'}
dotnet run --project "$PSScriptRoot/../tests/StableUpdate" -c Release "-p:AppDir=$appDir" -- (Split-Path -Parent $installedExe) $current $installedExe $evidence
if ($LASTEXITCODE) {throw 'Published 3.12.3 updater failed'}
$deadline=[DateTime]::UtcNow.AddMinutes(3)
do {
    Start-Sleep -Milliseconds 400
    $p=Get-Process -Name 'Haoduoyu.OriginalUi' -ErrorAction SilentlyContinue | Select-Object -First 1
} until ($p -or [DateTime]::UtcNow -ge $deadline)
$cache=[IO.File]::ReadAllText("$evidence/update-directory.txt")
Remove-Item "$evidence/update-directory.txt"
if (Test-Path "$cache/install.log.error"){
    if(Test-Path "$cache/install.log"){Select-String -Path "$cache/install.log" -Pattern 'Return value 3' -Context 12,2}
    throw (Get-Content "$cache/install.log.error" -Raw)
}
if (!$p) {throw 'Updater did not restart the installed application'}
$stable=@($installer.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
if ($stable.Count -ne 1 -or $installer.ProductInfo($stable[0],'VersionString') -ne '3.13.4' -or @($installer.RelatedProducts($previewCode)).Count) {
    throw 'Expected only stable 3.13.4 after the in-place upgrade'
}
$programs=[Environment]::GetFolderPath('Programs')
$link=Join-Path $programs '好多鱼工作台/好多鱼工作台.lnk'
if (!(Test-Path $link) -or (Test-Path (Join-Path $programs '好多鱼工作台 体验版/好多鱼工作台 体验版.lnk'))) {throw 'Upgrade did not replace the shortcut'}
$command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
if ($command -notmatch '^"([^"]+Haoduoyu\.OriginalUi\.exe)" "%1"$') {throw "Invalid installed activation command: $command"}
$exe=$Matches[1]
$widget=(Get-Item $run).GetValue('HaoduoyuDesktop.Widget')
if (!(Test-Path $exe) -or $widget -ine ('"'+$exe+'" --widget')) {
    Select-String -Path "$env:RUNNER_TEMP/upgrade.log" -Pattern 'PREVIEWWIDGETLOGIN|Component: WidgetLogin' | ForEach-Object Line
    throw "Widget sign-in target differs from installed executable: '$widget' versus '$exe'"
}
if ([IO.File]::ReadAllText($draft) -cne 'upgrade-draft-38') {throw 'Old draft changed'}
try {
    # UIAutomationClient uses the Windows Desktop framework in Windows PowerShell.
    if ($env:GITHUB_REF_TYPE -eq 'tag') {
        $epoch=git for-each-ref --format='%(creatordate:unix)' "refs/tags/$env:GITHUB_REF_NAME"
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
            $caption=$names | Where-Object {$_ -match '3\.13\.4 · \d{4}-\d{2}-\d{2} \d{2}:\d{2}$'}
            if ($oldDraftShown -and $caption -and (!$env:HAODUOYU_RELEASE_MINUTE -or $caption -like "*$env:HAODUOYU_RELEASE_MINUTE") -and $window.Current.Name -ceq '好多鱼工作台') {Write-Output $caption; exit 0}
        } while ([DateTime]::UtcNow -lt $deadline)
        throw "Expected formal release caption and retained offline draft, visible controls: $names"
    }
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($verify.ToString()))
    powershell.exe -NoProfile -EncodedCommand $encoded
    if ($LASTEXITCODE) {throw 'Installed window title check failed'}
    Add-Type -AssemblyName System.Windows.Forms,System.Drawing
    $bounds=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image=New-Object Drawing.Bitmap $bounds.Width,$bounds.Height
    $graphics=[Drawing.Graphics]::FromImage($image)
    try {
        $graphics.CopyFromScreen($bounds.Location,[Drawing.Point]::Empty,$bounds.Size)
        $image.Save("$evidence/10-reopened.png",[Drawing.Imaging.ImageFormat]::Png)
    } finally {$graphics.Dispose();$image.Dispose()}
} finally {if (!$p.HasExited) {Stop-Process -Id $p.Id -Force}}
Check-RecordingUpgrade 'verify-recording' $exe
foreach ($path in $receipts.Keys){
    if ((Get-FileHash "$recordings/$path").Hash -ne $receipts[$path]) {throw 'Legacy receipt changed during upgrade'}
}
if (Test-Path "$recordings/$interrupted/job.json") {throw 'Unowned interrupted audio automatically queued'}
$recovery=Join-Path $PSScriptRoot 'Export-LegacyRecording.ps1'
try {
    & $recovery -Id $finished -ExpectedSha256 ('0'*64) -Confirm:$false
    throw 'Invalid evidence accepted'
} catch { if ($_.Exception.Message -ne '备份校验不符') {throw} }
foreach ($id in $finished,$interrupted,$unreported) {
    $rescued=& $recovery -Id $id -ExpectedSha256 $originalHash -Confirm:$false
    if ((Get-FileHash $rescued).Hash -ne $originalHash -or (Get-FileHash "$recordings/$id/音频.mp3").Hash -ne $originalHash) {
        throw 'Recovered audio or original changed'
    }
    Remove-Item -LiteralPath $rescued
}
'3.12.3 原声、中断件、旧待传、待删回执保留。错误凭据被拒，按独立音轨逐条导出后逐字节校验并撤销副本。' | Set-Content "$evidence/legacy-rescue.txt"
Write-Output '3.12.3 -> 3.13.4 passed: one installed product, stable title and release time, original workspace, retained draft and widget startup.'

# Independent 3.13.1 -> 3.13.4 in-place upgrade check (preserving 3.12.3 path above).
$p=Start-Process msiexec -ArgumentList "/x `"$($stable[0])`" /qn /norestart" -Wait -PassThru
if ($p.ExitCode) {throw "Could not uninstall 3.13.4 before 3.13.1 upgrade check: $($p.ExitCode)"}
$prev3131='Haoduoyu.Desktop-3.13.1-win-x64.msi'
gh release download v3.13.1 --repo $env:GITHUB_REPOSITORY --pattern $prev3131 --dir $env:RUNNER_TEMP
if ($LASTEXITCODE) {throw 'Could not download the released 3.13.1 installer'}
$prev3131=Join-Path $env:RUNNER_TEMP $prev3131
if ((Get-FileHash $prev3131).Hash -ine '30c45503e485aba8e99f1acf20f6d8c8c4a5b1de43674c7da9f046398f83b64e') {throw 'Unexpected 3.13.1 installer'}
Install $prev3131
$installed3131=@($installer.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
if ($installed3131.Count -ne 1 -or $installer.ProductInfo($installed3131[0],'VersionString') -ne '3.13.1') {throw 'Expected stable 3.13.1 before in-place upgrade'}
[IO.File]::WriteAllText($draft,'upgrade-draft-3131')
Install $current
$upgraded=@($installer.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
if ($upgraded.Count -ne 1 -or $installer.ProductInfo($upgraded[0],'VersionString') -ne '3.13.4' -or @($installer.RelatedProducts($previewCode)).Count) {
    throw 'Expected only stable 3.13.4 after 3.13.1 in-place upgrade'
}
if ([IO.File]::ReadAllText($draft) -ne 'upgrade-draft-3131') {throw '3.13.1 draft not retained after upgrade to 3.13.4'}
Write-Output '3.13.1 -> 3.13.4 passed: one installed product and retained draft.'

# Independent 3.13.2 -> 3.13.4 in-place upgrade check.
$p=Start-Process msiexec -ArgumentList "/x `"$($upgraded[0])`" /qn /norestart" -Wait -PassThru
if ($p.ExitCode) {throw "Could not uninstall 3.13.4 before 3.13.2 upgrade check: $($p.ExitCode)"}
$prev3132='Haoduoyu.Desktop-3.13.2-win-x64.msi'
gh release download v3.13.2 --repo $env:GITHUB_REPOSITORY --pattern $prev3132 --dir $env:RUNNER_TEMP
if ($LASTEXITCODE) {throw 'Could not download the released 3.13.2 installer'}
$prev3132=Join-Path $env:RUNNER_TEMP $prev3132
if ((Get-FileHash $prev3132).Hash -ine '0f4d3506b8c3787691a7fa107b48a4889d9b5055274d9d36f02b5eaff3526720') {throw 'Unexpected 3.13.2 installer'}
Install $prev3132
$installed3132=@($installer.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
if ($installed3132.Count -ne 1 -or $installer.ProductInfo($installed3132[0],'VersionString') -ne '3.13.2') {throw 'Expected stable 3.13.2 before in-place upgrade'}
[IO.File]::WriteAllText($draft,'upgrade-draft-3132')
Install $current
$upgraded3132=@($installer.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
if ($upgraded3132.Count -ne 1 -or $installer.ProductInfo($upgraded3132[0],'VersionString') -ne '3.13.4' -or @($installer.RelatedProducts($previewCode)).Count) {
    throw 'Expected only stable 3.13.4 after 3.13.2 in-place upgrade'
}
if ([IO.File]::ReadAllText($draft) -ne 'upgrade-draft-3132') {throw '3.13.2 draft not retained after upgrade to 3.13.4'}
Write-Output '3.13.2 -> 3.13.4 passed: one installed product and retained draft.'
