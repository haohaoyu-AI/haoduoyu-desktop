[CmdletBinding()]param([Parameter(Mandatory)][string]$Package,[Parameter(Mandatory)][string]$Evidence,[Parameter(Mandatory)][string]$ToastXml,
    [ValidateSet('all','layout','shell')][string]$Checks='all')
# Each machine repeats the installation, retention and removal contract.
# Keep stateful sequences together, including the 3.6 seed and recorder migration.
$layoutChecks=$Checks -ne 'shell'
$shellChecks=$Checks -ne 'layout'
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Use an ephemeral Windows Actions runner.'}
$msi = (Get-ChildItem -LiteralPath $Package -Filter '*.msi').FullName
if (@($msi).Count -ne 1) {throw 'Expected one MSI'}
$info=Get-Content (Join-Path $Package 'installer-input.json') -Raw | ConvertFrom-Json
if ($info.delivery_kind -cne 'windows_desktop_preview') {throw 'Expected the preview family'}
New-Item -ItemType Directory -Path $Evidence -Force | Out-Null
$markers=@()
foreach ($name in @('HaoduoyuDesktop','HaoduoyuDesktopPreview')) {
    $dir=Join-Path $env:LOCALAPPDATA "$name/v1"
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    $file=Join-Path $dir ("ci-" + [guid]::NewGuid() + ".txt")
    [IO.File]::WriteAllText($file,'synthetic queue/draft marker')
    $markers+=$file
}
function Invoke-Installer($verb,$installer=$msi) {
    $log=Join-Path $Evidence ("$verb-" + [IO.Path]::GetFileName($installer) + ".log")
    $process=Start-Process msiexec.exe -Wait -PassThru -ArgumentList "/$verb `"$installer`" /qn /norestart /l*v `"$log`""
    if ($process.ExitCode -ne 0) {throw "msiexec /$verb failed: $($process.ExitCode)"}
}
# Keep independent fresh, upgrade and login evidence even if one layout check fails.
$failedLayouts=[Collections.Generic.List[string]]::new()
function Test-InstalledLayout($appDir,$phase) {
    try {
        & "$PSScriptRoot/Test-LatestWebsite.ps1" -AppDir $appDir -Phase $phase -Evidence "$env:RUNNER_TEMP/window-evidence/$phase"
    } catch {
        if ($_.Exception.Message -ne 'Latest website walkthrough failed') {throw}
        $failedLayouts.Add($phase)
        Write-Warning "Layout walkthrough failed in $phase. The job will fail after collecting the other phases."
    }
}
# Measure the published host against the old website and its style restriction first.
$baseline='Haoduoyu.Desktop-3.11.0-win-x64.msi'
gh release download v3.11.0 --repo $env:GITHUB_REPOSITORY --pattern $baseline --dir $env:RUNNER_TEMP
$baseline=Join-Path $env:RUNNER_TEMP $baseline
if ($LASTEXITCODE -or (Get-FileHash $baseline).Hash -ine '0c8fa172371ae7a1152c0b5840ede4fd80e4c94a2e8a7bdd4d824dc6c82ab045') {throw 'Unexpected baseline MSI'}
Invoke-Installer i $baseline
$activation=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
if ($activation -notmatch '^"([^"]+)"') {throw 'Baseline executable missing'}
if ($layoutChecks) {
    Test-InstalledLayout (Split-Path -Parent $Matches[1]) layout-before
}
Invoke-Installer x $baseline
$programs=[Environment]::GetFolderPath('Programs')
$link=Join-Path $programs '好多鱼工作台 体验版/好多鱼工作台 体验版.lnk'
# A tiny registered product with the real 3.0.5 upgrade family exercises MSI's
# related-product detection without launching an older app on the network.
$fixture=Join-Path $Evidence 'stable-family.msi'
$wxs=Join-Path $Evidence 'stable-family.wxs'
@'
<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">
  <Package Name="Haoduoyu stable family test fixture" Manufacturer="CI" Version="3.0.5" Scope="perUser" UpgradeCode="C5979D93-B039-5389-8F05-872676F842A3">
    <StandardDirectory Id="LocalAppDataFolder"><Component Id="StableMarker" Guid="1D760680-E0CE-476B-848F-A885B88B208C">
      <RegistryValue Root="HKCU" Key="Software\HaoduoyuCiFixture" Name="Stable305" Type="integer" Value="1" KeyPath="yes" />
    </Component></StandardDirectory>
    <Feature Id="Main"><ComponentRef Id="StableMarker" /></Feature>
  </Package>
</Wix>
'@ | Set-Content -LiteralPath $wxs
& "$env:RUNNER_TEMP/wix/wix.exe" build $wxs -arch x64 -o $fixture
if ($LASTEXITCODE) {throw 'Stable-family fixture build failed'}
Invoke-Installer i $fixture
# Reuse the published preview without starting either desktop client.
$previousName='Haoduoyu.DesktopPreview-3.6.0-preview-win-x64.msi'
$previous=Join-Path $env:RUNNER_TEMP $previousName
gh run download 46943838494 --repo $env:GITHUB_REPOSITORY --name windows-integration-installer --dir $env:RUNNER_TEMP
if ($LASTEXITCODE) {throw 'Could not download the previous preview from this repository'}
if ((Get-FileHash $previous -Algorithm SHA256).Hash -ine 'd32e58b2da0dbe22274aa82abadb10c0caa240d691c6db6ab4e2c39e24e89d76') {
    throw 'Previous preview checksum mismatch'
}
Invoke-Installer i $previous
if ($shellChecks) {
    & (Join-Path $PSScriptRoot 'Capture-WindowEvidence.ps1') -Phase before -Evidence "$env:RUNNER_TEMP/window-evidence" -Link $link
}
$previousCommand=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktoppreview\shell\open\command').GetValue('')
if ($previousCommand -notmatch '^"([^"]+)"') {throw 'Missing installed 3.6 executable'}
$previousApp=Split-Path -Parent $Matches[1]
dotnet run --project (Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj') -c Release "-p:AppDir=$previousApp" -- $previousApp legacy-seed "$env:RUNNER_TEMP/window-evidence/live" "$env:RUNNER_TEMP/window-seed.js"
if ($LASTEXITCODE) {throw 'Could not seed 3.6 data before upgrade'}
$releasedName='Haoduoyu.DesktopPreview-3.8.0-preview-win-x64.msi'
gh release download v3.8.0-preview --repo $env:GITHUB_REPOSITORY --pattern $releasedName --dir $env:RUNNER_TEMP
if ($LASTEXITCODE) {throw 'Could not download released 3.8 preview'}
$released=Join-Path $env:RUNNER_TEMP $releasedName
if ((Get-FileHash $released -Algorithm SHA256).Hash -ine '9af42ddcb68c701cf54732ffe7acb0fc1c6eac5ff1787a1f3895e6d279071805') {throw 'Released 3.8 preview checksum mismatch'}
Invoke-Installer i $released
# An owner who turned on 「登录 Windows 时只显示桌面挂件」 keeps it across updates, although every
# build installs into its own versioned folder and the old one is removed.
$runPath='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$staleWidget='"' + (Join-Path $env:LOCALAPPDATA 'Programs\Haoduoyu\DesktopPreview\3.6.0-preview-000000000000\App\Haoduoyu.OriginalUi.exe') + '" --widget'
Set-ItemProperty -LiteralPath $runPath -Name 'HaoduoyuDesktopPreview.Widget' -Value $staleWidget
Invoke-Installer i
$widgetLogin=(Get-Item -LiteralPath $runPath).GetValue('HaoduoyuDesktopPreview.Widget')
if ($widgetLogin -notmatch '^"([^"]+\\App\\Haoduoyu\.OriginalUi\.exe)" --widget$' -or !(Test-Path -LiteralPath $Matches[1] -PathType Leaf) -or
    $Matches[1].IndexOf($info.identity,[StringComparison]::OrdinalIgnoreCase) -lt 0) {
    throw "The widget sign-in entry did not follow the update: $widgetLogin"
}
$activation=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktoppreview\shell\open\command').GetValue('')
if ($activation -notmatch '^"([^"]+)"') {throw 'Installed executable missing'}
$installedApp=Split-Path -Parent $Matches[1]
if ($layoutChecks) {
    Test-InstalledLayout $installedApp layout-upgrade
    & (Join-Path $PSScriptRoot "Test-Login.ps1") -AppDir $installedApp
}
if ($shellChecks) {
    & (Join-Path $PSScriptRoot 'Capture-WindowEvidence.ps1') -Phase after -Evidence "$env:RUNNER_TEMP/window-evidence" -Link $link
    & (Join-Path $PSScriptRoot 'Test-LiveWebsite.ps1') -AppDir $installedApp -Evidence "$env:RUNNER_TEMP/window-evidence/live"
}
if ($layoutChecks) {
    & (Join-Path $PSScriptRoot 'Test-LatestWebsite.ps1') -AppDir $installedApp -Evidence "$env:RUNNER_TEMP/window-evidence/latest"
}
$windowsInstaller=New-Object -ComObject WindowsInstaller.Installer
$related=@($windowsInstaller.RelatedProducts('{'+$info.upgrade_code.Trim('{}').ToUpperInvariant()+'}'))
if ($related.Count -ne 1 -or $windowsInstaller.ProductInfo($related[0],'VersionString') -ne $info.version) {
    throw 'Expected exactly one upgraded preview of the current version'
}
try {
    if (!(Test-Path -LiteralPath $link)) {throw 'Start menu entry missing'}
    $handler='HKCU:\Software\Classes\haoduoyudesktoppreview\shell\open\command'
    if ((Get-Item -LiteralPath $handler).GetValue('') -notmatch 'DesktopPreview.*Haoduoyu\.OriginalUi\.exe" "%1"') {throw 'Protocol registration differs'}
    $run=Get-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if ($run.GetValue('HaoduoyuDesktopPreview')) {throw 'New preview must start with login launch disabled'}
    if ($shellChecks) {
        & powershell.exe -NoProfile -File (Join-Path $PSScriptRoot 'Capture-FocusNotification.ps1') -Evidence $Evidence -WidgetEvidence "$env:RUNNER_TEMP/window-evidence/after"
        if ($LASTEXITCODE -ne 0) {throw 'Focus notification capture failed'}
        Copy-Item $ToastXml (Join-Path $Evidence 'toast.xml')
        & powershell.exe -NoProfile -File (Join-Path $PSScriptRoot 'Capture-PreviewToast.ps1') -Evidence $Evidence
        if ($LASTEXITCODE -ne 0) {throw 'Toast check failed'}
    }
} finally {Invoke-Installer x}
$remaining=Get-Item -LiteralPath $handler -ErrorAction SilentlyContinue
if ((Test-Path -LiteralPath $link) -or ($remaining -and $remaining.GetValue(''))) {throw 'Preview shell registration remains'}
# Uninstall may remove the whole Run key once it is empty.
$runAfter=Get-Item -LiteralPath $runPath -ErrorAction SilentlyContinue
if ($runAfter -and $runAfter.GetValue('HaoduoyuDesktopPreview.Widget')) {throw 'The widget sign-in entry remains after uninstall'}
# Turned on only after installing (no earlier choice to carry over): uninstall must still remove it.
Remove-ItemProperty -LiteralPath $runPath -Name 'HaoduoyuDesktopPreview.Widget' -ErrorAction SilentlyContinue
Invoke-Installer i
$fresh=Get-Item -LiteralPath $runPath -ErrorAction SilentlyContinue
if ($fresh -and $fresh.GetValue('HaoduoyuDesktopPreview.Widget')) {throw 'A fresh install turned on the widget sign-in entry'}
$freshActivation=(Get-Item -LiteralPath $handler).GetValue('')
if ($freshActivation -notmatch '^"([^"]+)"') {throw 'Fresh installation lacks executable'}
$freshApp=Split-Path -Parent $Matches[1]
if ($layoutChecks) {
    Test-InstalledLayout $freshApp layout-fresh
    # 事项 193：装好的窗口配带导入、来源、标签的那版网站，原生录音页和网站一起走一遍（合成数据，不传录音）。
    Test-InstalledLayout $freshApp layout-import
}
if ($shellChecks) {
    dotnet run --project (Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj') -c Release "-p:AppDir=$freshApp" -- $freshApp website-clean-install "$env:RUNNER_TEMP/window-evidence/live" "$env:RUNNER_TEMP/window-seed.js"
    if ($LASTEXITCODE) {throw 'Fresh offline installation did not preserve the first local draft'}
    & (Join-Path $PSScriptRoot 'Test-LiveWebsite.ps1') -AppDir $freshApp -Evidence "$env:RUNNER_TEMP/window-evidence/fresh-recorder" -FreshRecorder
}
$freshCommand=(Get-Item -LiteralPath $handler).GetValue('') -replace ' "%1"$',' --widget'
Set-ItemProperty -LiteralPath $runPath -Name 'HaoduoyuDesktopPreview.Widget' -Value $freshCommand
Invoke-Installer x
$freshAfter=Get-Item -LiteralPath $runPath -ErrorAction SilentlyContinue
if ($freshAfter -and $freshAfter.GetValue('HaoduoyuDesktopPreview.Widget')) {throw 'A widget sign-in entry turned on after installing remains after uninstall'}
if ((Get-Item -LiteralPath 'HKCU:\Software\HaoduoyuCiFixture').GetValue('Stable305') -ne 1) {throw 'The old MSI family was removed'}
Invoke-Installer x $fixture
foreach ($file in $markers) {
    if ([IO.File]::ReadAllText($file) -cne 'synthetic queue/draft marker') {throw 'A data marker changed'}
}
'Preview installed and uninstalled with msiexec. The tested 3.6.0 preview upgraded via released 3.8.0 in place, a widget sign-in entry turned on after installing was removed on uninstall, the installed synthetic 3.0.5 family survived, and both user-data roots kept their synthetic markers.' | Set-Content (Join-Path $Evidence 'install-result.txt')
if ($failedLayouts.Count) {throw ('Installed walkthrough failed in ' + ($failedLayouts -join ', '))}
