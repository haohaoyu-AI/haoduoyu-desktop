#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$MsiDirectory,
    [Parameter(Mandatory)][string]$WebView2Installer,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$BalExtension,
    [Parameter(Mandatory)][string]$UtilExtension,
    [string]$WixPath = 'wix'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$wix = (Get-Command $WixPath -CommandType Application).Source
$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $MsiDirectory 'installer-input.json') | ConvertFrom-Json
if ($manifest.delivery_kind -cne 'windows_desktop' -or $manifest.data_directory_owned) {
    throw 'A production per-user desktop MSI is required.'
}
$msi = (Get-Item -LiteralPath (Join-Path $MsiDirectory "Haoduoyu.Desktop-$($manifest.identity)-win-x64.msi")).FullName
$webview = Get-Item -LiteralPath $WebView2Installer
$signature = Get-AuthenticodeSignature -LiteralPath $webview.FullName
if ($webview.Name -cne 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe' -or $signature.Status -ne 'Valid' -or
    $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -cne 'Microsoft Corporation') {
    throw 'Select the Microsoft-signed x64 Evergreen standalone installer.'
}
$output = [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDirectory)).FullName
$art = Join-Path $PSScriptRoot 'windows-setup'
$artwork = Join-Path $output 'obj/artwork'
& node (Join-Path $art 'render-app-icon.mjs') $artwork
if ($LASTEXITCODE) { throw 'Icon rendering failed.' }
Copy-Item (Join-Path $art 'Installer.zh-CN.wxl') $artwork
$exe = Join-Path $output "Haoduoyu-win32-x64-user-$($manifest.version)-setup.exe"
& $wix build (Join-Path $art 'DesktopSetup.wxs') -arch x64 -pdbtype none -ext $BalExtension -ext $UtilExtension `
    -d "ProductVersion=$($manifest.version)" -d "DesktopMsi=$msi" -d "BrowserInstaller=$($webview.FullName)" `
    -d "Artwork=$artwork" -intermediateFolder (Join-Path $output 'obj') -out $exe
if ($LASTEXITCODE -ne 0) { throw 'Setup build failed.' }
Get-Item -LiteralPath $exe | Select-Object FullName,Length
Get-FileHash -LiteralPath $exe -Algorithm SHA256
