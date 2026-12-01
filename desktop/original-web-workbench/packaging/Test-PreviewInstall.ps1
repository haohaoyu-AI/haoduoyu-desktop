[CmdletBinding()]param([Parameter(Mandatory)][string]$Package,[Parameter(Mandatory)][string]$Evidence,[Parameter(Mandatory)][string]$ToastXml)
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
$previousName='Haoduoyu.DesktopPreview-3.2.0-preview-win-x64.msi'
$previous=Join-Path $env:RUNNER_TEMP $previousName
gh release download v3.2.0-preview --repo $env:GITHUB_REPOSITORY --pattern $previousName --dir $env:RUNNER_TEMP
if ($LASTEXITCODE) {throw 'Could not download the previous preview from this repository'}
if ((Get-FileHash $previous -Algorithm SHA256).Hash -ine '7e40734b88dd827045a5e4c8cae788372967637d434bb572311a8013c6b52e1a') {
    throw 'Previous preview checksum mismatch'
}
Invoke-Installer i $previous
& (Join-Path $PSScriptRoot 'Capture-WindowEvidence.ps1') -Phase before -Evidence "$env:RUNNER_TEMP/window-evidence" -Link $link
Invoke-Installer i
& (Join-Path $PSScriptRoot 'Capture-WindowEvidence.ps1') -Phase after -Evidence "$env:RUNNER_TEMP/window-evidence" -Link $link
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
    Copy-Item $ToastXml (Join-Path $Evidence 'toast.xml')
    & powershell.exe -NoProfile -File (Join-Path $PSScriptRoot 'Capture-PreviewToast.ps1') -Evidence $Evidence
    if ($LASTEXITCODE -ne 0) {throw 'Toast check failed'}
} finally {Invoke-Installer x}
$remaining=Get-Item -LiteralPath $handler -ErrorAction SilentlyContinue
if ((Test-Path -LiteralPath $link) -or ($remaining -and $remaining.GetValue(''))) {throw 'Preview shell registration remains'}
if ((Get-Item -LiteralPath 'HKCU:\Software\HaoduoyuCiFixture').GetValue('Stable305') -ne 1) {throw 'The old MSI family was removed'}
Invoke-Installer x $fixture
foreach ($file in $markers) {
    if ([IO.File]::ReadAllText($file) -cne 'synthetic queue/draft marker') {throw 'A data marker changed'}
}
'Preview installed and uninstalled with msiexec. The released 3.2.0 preview upgraded in place, the installed synthetic 3.0.5 family survived, and both user-data roots kept their synthetic markers.' | Set-Content (Join-Path $Evidence 'install-result.txt')
