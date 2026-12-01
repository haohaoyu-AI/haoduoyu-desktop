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
function Invoke-Installer($verb) {
    $log=Join-Path $Evidence "$verb.log"
    $process=Start-Process msiexec.exe -Wait -PassThru -ArgumentList "/$verb `"$msi`" /qn /norestart /l*v `"$log`""
    if ($process.ExitCode -ne 0) {throw "msiexec /$verb failed: $($process.ExitCode)"}
}
$programs=[Environment]::GetFolderPath('Programs')
$link=Join-Path $programs '好多鱼工作台 体验版/好多鱼工作台 体验版.lnk'
Invoke-Installer i
try {
    if (!(Test-Path -LiteralPath $link)) {throw 'Start menu entry missing'}
    $handler='HKCU:\Software\Classes\haoduoyudesktoppreview\shell\open\command'
    if ((Get-Item -LiteralPath $handler).GetValue('') -notmatch 'DesktopPreview.*Haoduoyu\.OriginalUi\.exe" "%1"') {throw 'Protocol registration differs'}
    $run=Get-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if ($run.GetValue('HaoduoyuDesktopPreview')) {throw 'New preview must start with login launch disabled'}
    Copy-Item $ToastXml (Join-Path $Evidence 'toast.xml')
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Capture-PreviewToast.ps1') -Evidence $Evidence
    if ($LASTEXITCODE -ne 0) {throw 'Toast check failed'}
} finally {Invoke-Installer x}
if ((Test-Path -LiteralPath $link) -or (Test-Path -LiteralPath $handler)) {throw 'Preview shell registration remains'}
foreach ($file in $markers) {
    if ([IO.File]::ReadAllText($file) -cne 'synthetic queue/draft marker') {throw 'A data marker changed'}
}
'Preview installed and uninstalled with msiexec. Both user-data roots kept their synthetic markers.' | Set-Content (Join-Path $Evidence 'install-result.txt')
