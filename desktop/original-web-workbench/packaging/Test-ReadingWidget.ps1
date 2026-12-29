param([Parameter(Mandatory)][string]$Package,[Parameter(Mandatory)][string]$Website,[Parameter(Mandatory)][string]$Evidence,
    [ValidateSet('3.12.0','3.11.10')][string]$From='3.12.0')
# 阅读小窗验收：全新安装一遍；再从正式发布的 3.12.0 升级一遍，书、进度和小窗的位置都要在；重启核对位置；最后退回 3.12.0，照样接着读。另外核对它和桌面挂件互不影响。
# -From 3.11.10 只走跨版本升级那一段。
# 只在一次性的 Windows runner 上跑，网站是 127.0.0.1 上的隔离副本，书和回答都是合成的。
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner required'}
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'Test domain not isolated'}
$temp=$env:RUNNER_TEMP
$candidate=(Get-ChildItem -LiteralPath $Package -Filter 'Haoduoyu.Desktop-*.msi').FullName
if (@($candidate).Count -ne 1) {throw 'Expected one stable MSI'}
if ((Split-Path -Leaf $candidate) -notmatch '^Haoduoyu\.Desktop-(\d+\.\d+\.\d+)-') {throw 'Unversioned MSI'}
$version=$Matches[1]
$previousName="Haoduoyu.Desktop-$From-win-x64.msi"
$digest=@{'3.12.0'='c7a9509c4a7e7f661f032b10ca63860e12f81985793768a7945c86f0d8d13be6';'3.11.10'='601c3aae9edd3f7eb32be9eecfcd20f0aafb1986b5c6ba4e1a5671d6f31c9abb'}[$From]
gh release download "v$From" --repo $env:GITHUB_REPOSITORY --pattern $previousName --dir $temp
if ($LASTEXITCODE) {throw "Could not download the released $From installer"}
$previous=Join-Path $temp $previousName
if ((Get-FileHash $previous).Hash -ine $digest) {throw "Unexpected $From installer"}
function Invoke-Installer($verb,$msi) {
    $p=Start-Process msiexec.exe -Wait -PassThru -ArgumentList "/$verb `"$msi`" /qn /norestart"
    if ($p.ExitCode) {throw "msiexec /$verb failed: $($p.ExitCode)"}
}
function Get-InstalledApp {
    $command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
    if ($command -notmatch '^"([^"]+Haoduoyu\.OriginalUi\.exe)"') {throw 'No installed stable application'}
    return Split-Path -Parent $Matches[1]
}
function Invoke-Phase($phase) {
    $app=Get-InstalledApp
    # 每一步都先认清装着的是哪一版，走查开头会核对。
    $want=if ($phase -in 'reading-before','reading-back') {$From} else {$version}
    $env:READING_EXPECT_VERSION=$want
    Write-Output "$phase on $want"
    $server=$null
    $account=switch ($phase) {'reading-fresh' {'fresh'} 'reading-draft' {'draft'} 'reading-bars' {'bars'} 'reading-bars-150' {'bars150'} 'reading-two' {'two'} 'reading-two-again' {'two'} default {'upgrade'}}
    Remove-Item "$temp/website-ready.txt" -ErrorAction SilentlyContinue
    try {
        $server=Start-Process node -PassThru -WindowStyle Hidden -ArgumentList @("$env:GITHUB_WORKSPACE/desktop/screenshots/reading-widget-fixture.mjs",$Website,$temp,$account) -RedirectStandardError "$temp/reading-fixture-errors.txt" -RedirectStandardOutput "$temp/reading-fixture-log.txt"
        $deadline=[DateTime]::UtcNow.AddMinutes(2)
        while (!(Test-Path "$temp/website-ready.txt")) {
            if ($server.HasExited -or [DateTime]::UtcNow -gt $deadline) {throw ('Reading website did not start: '+(Get-Content "$temp/reading-fixture-errors.txt" -Raw))}
            Start-Sleep -Milliseconds 300
        }
        $folder=New-Item -ItemType Directory -Force (Join-Path $Evidence $phase)
        dotnet run --project (Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj') -c Release "-p:WidgetAcceptance=$($phase -ne 'reading-before')" "-p:AppDir=$app" -- $app $phase $folder.FullName unused
        if ($LASTEXITCODE) {throw "Reading widget walkthrough failed: $phase"}
    } finally {
        if ($server) {Stop-Process -Id $server.Id -Force -ErrorAction SilentlyContinue}
        Copy-Item "$temp/reading-fixture-errors.txt" (Join-Path $Evidence "$phase-website.txt") -ErrorAction SilentlyContinue
    }
}
$failed=@()
if ($From -eq '3.12.0') {
    Invoke-Installer i $candidate
    $fresh=@('reading-fresh','reading-draft')
    # 网站 348 起阅读页的两条栏会自己收放，另走一遍，系统缩放 150% 再走一遍。
    if (Test-Path (Join-Path $Website 'reading/ui/bars.mjs')) {$fresh+='reading-bars','reading-bars-150'}
    foreach ($phase in $fresh) {try {Invoke-Phase $phase} catch {Write-Warning $_; $failed+=$phase}}
    # 「桌面挂件」和「阅读小窗」一起用，再重启核对各自的位置、置顶和没交出去的字。
    try {
        Invoke-Phase 'reading-two'
        Invoke-Phase 'reading-two-again'
    } catch {Write-Warning $_; $failed+='reading-two'}
    Invoke-Installer x $candidate
}
Invoke-Installer i $previous
Invoke-Phase 'reading-before'
Invoke-Installer i $candidate
try {
    Invoke-Phase 'reading-upgrade'
    Invoke-Phase 'reading-reopen'
} catch {Write-Warning $_; $failed+='reading-upgrade'}
Invoke-Installer x $candidate
# 退回：卸掉新版，装回公开的 3.12.0，书、进度和小窗都还能用。
if ($From -eq '3.12.0') {
    Invoke-Installer i $previous
    try {Invoke-Phase 'reading-back'} catch {Write-Warning $_; $failed+='reading-back'}
    Invoke-Installer x $previous
}
if ($failed.Count) {throw ('Reading widget failed in '+($failed -join ', '))}
