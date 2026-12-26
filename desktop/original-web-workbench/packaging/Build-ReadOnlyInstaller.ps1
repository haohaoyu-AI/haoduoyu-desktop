#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [string]$DotnetPath = 'dotnet',
    [string]$WixPath = 'wix',
    [string]$NugetConfig,
    [DateTimeOffset]$ReleaseTime,
    [switch]$Production,
    [switch]$Preview
)
if ($Preview -and !$Production) { throw 'Preview requires the production feature set.' }
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell 7 on Windows.' }
$hostSource = Split-Path -Parent $PSScriptRoot
$repo = (Resolve-Path (Join-Path $hostSource '../..')).Path
$DotnetPath = (Get-Command $DotnetPath -CommandType Application).Source
$WixPath = (Get-Command $WixPath -CommandType Application).Source
$sdkRoot = Split-Path -Parent $DotnetPath
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
if ((Test-Path -LiteralPath $OutputRoot) -or $OutputRoot.StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Use a fresh build directory outside the source checkout.'
}
if (!$NugetConfig) { $NugetConfig = Join-Path $hostSource 'NuGet.Config' }
$NugetConfig = (Resolve-Path -LiteralPath $NugetConfig).Path
function RequireSuccess([string]$step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed with exit code $LASTEXITCODE." }
}
function Hash([string]$path) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }

$runtimeVersion = '10.0.14'
$env:DOTNET_ROOT = $sdkRoot
$env:DOTNET_ROOT_X64 = $sdkRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
Push-Location -LiteralPath $hostSource
try {
    $sdkVersion = (& $DotnetPath --version).Trim()
    RequireSuccess 'SDK version check'
    $pinnedSdk = (Get-Content -Raw (Join-Path $hostSource 'global.json') | ConvertFrom-Json).sdk.version
    if ($sdkVersion -cne $pinnedSdk) { throw "Use .NET SDK $pinnedSdk." }
    $wixVersion = (& $WixPath --version).Trim()
    if ($wixVersion -notmatch '^4\.0\.6(?:\+[^\s]+)?$') { throw 'Use WiX 4.0.6.' }
    $native = Join-Path $OutputRoot 'native'
    $stage = Join-Path $native 'desktop/original-web-workbench'
    $package = Join-Path $OutputRoot 'package'
    $msi = Join-Path $OutputRoot 'msi'
    New-Item -ItemType Directory -Path $OutputRoot | Out-Null
    $ui = Join-Path $OutputRoot 'frontend'
    $stickyAddon = Join-Path $OutputRoot 'desktop-import-with-sticky.js'
    $syncAddon = Join-Path $OutputRoot 'desktop-readonly-sync.js'
    & node (Join-Path $repo 'local-ui/scripts/build.mjs') --desktop-sticky-refresh $ui
    RequireSuccess 'Sticky frontend build'
    & node (Join-Path $repo 'local-ui/scripts/build-desktop-import-addon.mjs') $stickyAddon
    RequireSuccess 'Import and sticky bridge build'
    if (!$Production) {
        & node (Join-Path $repo 'local-ui/scripts/build-desktop-import-addon.mjs') $syncAddon --readonly-sync
        RequireSuccess 'Read-only sync bridge build'
    }

    # Stage only versioned native source; the candidate embeds the newly built shared UI.
    $inputs = & git -C $repo -c core.quotepath=false ls-files --eol -- local-ui/frontend/web/core/safe-markdown.mjs local-ui/frontend/web/core/dom.mjs desktop/original-web-workbench/src desktop/original-web-workbench/packaging/windows-setup/mark.svg desktop/original-web-workbench/packaging/windows-setup/render-app-icon.mjs desktop/original-web-workbench/Directory.Build.props desktop/original-web-workbench/global.json desktop/windows/Haoduoyu.Api desktop/windows/Haoduoyu.Core desktop/native-sticky-prototype
    RequireSuccess 'Native source inventory'
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    foreach ($inputFile in $inputs) {
        $lineEndings, $relative = $inputFile -split "`t", 2
        $sourceFile = Join-Path $repo $relative
        $target = Join-Path $native $relative
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        # Stage the working source, including local edits, with the line endings
        # recorded in Git. Byte decoding preserves a UTF-8 BOM when present.
        if ($lineEndings -match '^i/lf\s+w/(?:crlf|mixed)\s+') {
            $sourceText = $utf8.GetString([IO.File]::ReadAllBytes($sourceFile))
            [IO.File]::WriteAllBytes($target, $utf8.GetBytes($sourceText.Replace("`r`n","`n")))
        } else {
            [IO.File]::Copy($sourceFile, $target)
        }
    }
    $toolsDir = New-Item -ItemType Directory -Path (Join-Path $stage 'scripts')
    foreach ($script in 'adopt-shared-bundle.py','verify-shared-bundle.py') {
        Copy-Item -LiteralPath (Join-Path $hostSource "scripts/$script") -Destination $toolsDir.FullName
    }
    $manifest = Join-Path $ui 'manifest.json'
    $pin = (Hash $manifest).ToLowerInvariant()
    & python (Join-Path $toolsDir 'adopt-shared-bundle.py') (Join-Path $ui 'site') $manifest $pin
    RequireSuccess 'Shared frontend adoption'
    & python (Join-Path $toolsDir 'verify-shared-bundle.py') $pin
    RequireSuccess 'Host assets verification'
    $productVersion = if ($Preview) { '3.11.10-preview' } elseif ($Production) { '3.11.10' } else { '3.0.2' }
    $stamp = if ($PSBoundParameters.ContainsKey('ReleaseTime')) { $ReleaseTime } else { [DateTimeOffset]::UtcNow }
    $buildMinute = $stamp.ToOffset([TimeSpan]::FromHours(8)).ToString('yyyyMMddHHmm',[Globalization.CultureInfo]::InvariantCulture)
    $flags = @("-p:DesktopBuildMinute=$buildMinute",'-p:DesktopNativeStickyCandidate=true', "-p:Version=$productVersion",
        "-p:DesktopImportAddonPath=$stickyAddon","-p:PathMap=$native=/_/native")
    if ($Preview) { $flags += '-p:DesktopPreview=true' }
    $verb = 'build'
    if ($Production) {
        $flags += @('-p:DesktopProduction=true','-p:DebugType=None','-p:DebugSymbols=false')
        $verb = 'publish'
    } else {
        $flags += @('-p:DesktopPublicConnectionCandidate=true','-p:DesktopReadOnlySyncCandidate=true',"-p:DesktopReadOnlySyncAddonPath=$syncAddon")
    }
    & $DotnetPath $verb (Join-Path $stage 'src/Host/Host.csproj') -c Release --configfile $NugetConfig @flags |
        Tee-Object -FilePath (Join-Path $OutputRoot 'windows-host-build.log')
    RequireSuccess 'Windows host build'
    $bin = Join-Path $stage 'src/Host/bin/Release/net10.0-windows10.0.17763.0/win-x64'
    if ($Production) { $bin = Join-Path $bin 'publish' }
    $assembly = [Reflection.Assembly]::LoadFile((Join-Path $bin 'Haoduoyu.OriginalUi.dll'))
    $resources = @{DesktopImportAddon=$stickyAddon; HostAssetManifest=(Join-Path $stage 'bundle/host-assets.manifest.json');
        DesktopWorkbenchCss=(Join-Path $stage 'src/Host/DesktopWorkbench.css')}
    if (!$Production) {
        $resources.ReadOnlySyncHtml = Join-Path $stage 'src/Host/ReadOnlySync.html'
        $resources.ReadOnlySyncJs = $syncAddon
    }
    foreach ($entry in $resources.GetEnumerator()) {
        $stream = $assembly.GetManifestResourceStream($entry.Key)
        if (!$stream) { throw "Missing embedded resource $($entry.Key)." }
        try {
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) -ne (Hash $entry.Value)) {
                throw "Embedded resource differs: $($entry.Key)"
            }
        } finally { $stream.Dispose() }
    }
    $assets = (Get-Content -Raw $resources.HostAssetManifest | ConvertFrom-Json).assets
    if ($assets.Count -ne 13 -or @(Get-ChildItem (Join-Path $bin 'site') -File).Count -ne 13) { throw 'Unexpected app UI inventory.' }
    foreach ($asset in $assets) {
        if ((Hash (Join-Path $bin "site/$($asset.path)")) -ine $asset.sha256) { throw "App UI differs: $($asset.path)" }
    }
    $expectedProjections = @{
        'Microsoft.Windows.SDK.NET.dll'='43b12f190d22f258039df567ef407333dc41dc95ac7b232dbf94aab069c65bbb'
        'WinRT.Runtime.dll'='bcf3a14e8712a90837fc5c0d8c8a24696af2bd7f74e9767597ec81ededfb23db'
    }
    foreach ($fileName in $expectedProjections.Keys) {
        if ((Hash (Join-Path $bin $fileName)) -ine $expectedProjections[$fileName]) { throw "Runtime dependency differs: $fileName" }
    }
    [IO.Directory]::CreateDirectory($package) | Out-Null
    $app = Join-Path $package 'App'
    Copy-Item -LiteralPath $bin -Destination $app -Recurse
    if (!$Production) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'TrialFiles') -Destination $app -Recurse }
    $runtime = Join-Path $package 'Runtime'
    foreach ($relative in @('dotnet.exe','LICENSE.txt','ThirdPartyNotices.txt',"host/fxr/$runtimeVersion",
        "shared/Microsoft.NETCore.App/$runtimeVersion","shared/Microsoft.WindowsDesktop.App/$runtimeVersion")) {
        $target = Join-Path $runtime $relative
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        Copy-Item -LiteralPath (Join-Path $sdkRoot $relative) -Destination $target -Recurse
    }
    if (!$Production) {
        $launcher = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'Open-Settings-Candidate.cmd.in')
        $digests = @{HOST="$app/Haoduoyu.OriginalUi.exe";APP="$app/Haoduoyu.OriginalUi.dll";POLICY="$app/Haoduoyu.OriginalUi.Policy.dll";
            FXR="$runtime/host/fxr/$runtimeVersion/hostfxr.dll";CLR="$runtime/shared/Microsoft.NETCore.App/$runtimeVersion/coreclr.dll"}
        foreach ($entry in $digests.GetEnumerator()) { $launcher = $launcher.Replace("@$($entry.Key)@",(Hash $entry.Value)) }
        [IO.File]::WriteAllText((Join-Path $package 'Open-Settings-Candidate.cmd'), $launcher.Replace("`r`n","`n").Replace("`n","`r`n"), [Text.Encoding]::ASCII)
    }
    $files = @(Get-ChildItem -LiteralPath $package -File -Recurse | Sort-Object FullName | ForEach-Object {
        [ordered]@{path=[IO.Path]::GetRelativePath($package,$_.FullName); bytes=$_.Length; sha256=(Hash $_.FullName).ToLowerInvariant()}
    })
    $source = (Get-Content (Join-Path $repo 'local-ui/frontend/source-provenance.json') -Raw | ConvertFrom-Json).sourceCommit
    if ($Production) {
        $profileProduct = $assembly.GetType('Haoduoyu.OriginalUi.App').GetField('ProductionWorkspaceName','Static,NonPublic').GetRawConstantValue()
        $expectedProfile = if ($Preview) { 'HaoduoyuDesktopPreview' } else { 'HaoduoyuDesktop' }
        if ($profileProduct -cne $expectedProfile) { throw 'Compiled production workspace does not match.' }
    } else {
        $profileProduct = $assembly.GetType('Haoduoyu.OriginalUi.SyntheticTrial').GetField('WorkspaceDirectoryName', 'Static,NonPublic').GetRawConstantValue()
        if ($profileProduct -cne 'HaoduoyuWindowsPreview20261118R3.1') { throw 'Compiled candidate profile does not match this installer.' }
    }
    [ordered]@{profileProduct=$profileProduct; version=$productVersion; websiteCommit=$source; uiManifestSha256=$pin;
        explicitReadOnlySnapshotDownload=(!$Production); automaticSync=[bool]$Production; files=$files} |
        ConvertTo-Json -Depth 5 | Set-Content (Join-Path $package 'SHA256-manifest.json') -Encoding utf8NoBOM
    & node (Join-Path $PSScriptRoot 'generate-settings-installer.mjs') $package $msi
    RequireSuccess 'MSI generation'
    $inputManifest = Join-Path $msi 'installer-input.json'
    $identity = (Get-Content -Raw $inputManifest | ConvertFrom-Json).identity
    $family = $profileProduct.Substring('Haoduoyu'.Length)
    $artifact = Join-Path $msi "Haoduoyu.$family-$identity-win-x64.msi"
    & $WixPath build (Join-Path $msi 'SettingsCandidate.wxs') -arch x64 -pdbtype none -intermediateFolder (Join-Path $msi 'obj') -out $artifact
    RequireSuccess 'WiX compilation'
    & (Join-Path $PSScriptRoot 'Readback-SettingsInstaller.ps1') -MsiPath $artifact -InputManifest $inputManifest -EvidenceRoot (Join-Path $msi 'readback') -WixPath $WixPath
    Write-Output "Installer: $artifact"
    Write-Output "SHA256: $(Hash $artifact)"
} finally { Pop-Location }
