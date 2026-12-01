#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BuildRoot,
    [Parameter(Mandatory)][string]$Bundle,
    [string]$Tag
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../../..')).Path
$product = Get-Content -Raw (Join-Path $BuildRoot 'package/SHA256-manifest.json') | ConvertFrom-Json
$installer = Get-Content -Raw (Join-Path $BuildRoot 'msi/installer-input.json') | ConvertFrom-Json
$version = $product.version
if ($version -cnotmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw "Invalid product version: $version" }
if ($Tag -and $Tag -cne "v$version") { throw "Tag $Tag does not match built version $version." }
$isPreview = $version.Contains('-preview')
$family = if ($isPreview) { 'DesktopPreview' } else { 'Desktop' }
$kind = if ($isPreview) { 'windows_desktop_preview' } else { 'windows_desktop' }
if ($product.profileProduct -cne "Haoduoyu$family" -or $installer.delivery_kind -cne $kind -or
    $installer.version -cne $version.Split('-')[0]) { throw 'MSI identity and product version disagree.' }
$files = @(Get-ChildItem -File (Join-Path $BuildRoot 'msi/*.msi'))
if ($files.Count -ne 1 -or $files[0].Name -cne "Haoduoyu.$family-$($installer.identity)-win-x64.msi") {
    throw 'Expected exactly the MSI verified by the packaging script.'
}
if ((Get-AuthenticodeSignature -LiteralPath $files[0].FullName).Status -ne 'NotSigned') {
    throw 'Expected an unsigned MSI.'
}

$changelog = Get-Content -Raw (Join-Path $repo 'CHANGELOG.md')
$headings = [regex]::Matches($changelog, '(?m)^## \[' + [regex]::Escape($version) + '\] - \d{4}-\d{2}-\d{2}[ \t]*\r?$')
if ($headings.Count -ne 1) { throw "Expected one dated CHANGELOG entry for $version." }
$remaining = $changelog.Substring($headings[0].Index + $headings[0].Length)
$notes = ($remaining -split '(?m)^## ', 2)[0].Trim()
if (!$notes -or !(Test-Path (Join-Path $repo 'docs/install-preview.md') -PathType Leaf)) { throw 'Missing release notes or installation guide.' }
$guide = "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/blob/$env:GITHUB_SHA/docs/install-preview.md"

New-Item -ItemType Directory -Path $Bundle | Out-Null
$asset = "Haoduoyu.$family-$version-win-x64.msi"
Copy-Item -LiteralPath $files[0].FullName -Destination (Join-Path $Bundle $asset)
$checksum = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $Bundle $asset)).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $Bundle 'SHA256SUMS.txt'), "$checksum  $asset`n")
[IO.File]::WriteAllText((Join-Path $Bundle 'notes.md'), "$notes`n`n[Windows 安装与回退说明]($guide)`n")
Write-Output "$asset  SHA-256 $checksum"
