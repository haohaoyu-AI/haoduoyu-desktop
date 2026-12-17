param([Parameter(Mandatory)][string]$AppDir,[Parameter(Mandatory)][string]$Evidence)
# 3.10 验收：安装好的桌面端打开最新网站；网站从旧版（素描皮肤之前）发到最新版后，窗口最小化时自动换上。
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner required'}
$root=$env:GITHUB_WORKSPACE
$temp=$env:RUNNER_TEMP
$site=Join-Path $root 'latest-website'
git -C $site archive -o "$temp/website-old.zip" 78ef63a07564c650c682045957cfdfdeb052dced public
if($LASTEXITCODE){throw 'Cannot prepare the previous website'}
Expand-Archive "$temp/website-old.zip" "$temp/website-old" -Force
Set-Content "$temp/website-version.txt" 'A'
New-Item -ItemType Directory -Force $Evidence | Out-Null
Remove-Item "$temp/website-ready.txt" -ErrorAction SilentlyContinue
$p=Start-Process node -PassThru -ArgumentList @("$root/desktop/screenshots/latest-website-fixture.mjs",$site,"$temp/website-old/public",$temp) -RedirectStandardError "$temp/latest-fixture-errors.txt" -RedirectStandardOutput "$temp/latest-fixture-log.txt"
try {
    $deadline=[DateTime]::UtcNow.AddMinutes(2)
    while (!(Test-Path "$temp/website-ready.txt")) {
        if($p.HasExited){throw (Get-Content "$temp/latest-fixture-errors.txt" -Raw)}
        if([DateTime]::UtcNow -gt $deadline){throw ('Latest website fixture did not start: '+(Get-Content "$temp/latest-fixture-errors.txt" -Raw))}
        Start-Sleep -Milliseconds 300
    }
    dotnet run --project (Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj') -c Release "-p:AppDir=$AppDir" -- $AppDir latest-website $Evidence "$temp/window-seed.js"
    if($LASTEXITCODE){throw 'Latest website walkthrough failed'}
} finally {
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Copy-Item "$temp/latest-fixture-errors.txt" (Join-Path $Evidence 'fixture-errors.txt') -ErrorAction SilentlyContinue
}
