param([Parameter(Mandatory)][string]$AppDir,[Parameter(Mandatory)][string]$Evidence,[switch]$AcceptanceOnly,[switch]$FreshRecorder)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner required'}
$root=$env:GITHUB_WORKSPACE
$temp=$env:RUNNER_TEMP
$site=Join-Path $root 'live-website'
$project=Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj'
function Capture($phase) {
    dotnet run --project $project -c Release "-p:WidgetAcceptance=$($AcceptanceOnly.IsPresent)" "-p:AppDir=$AppDir" -- $AppDir "website-$phase" $Evidence "$temp/window-seed.js"
    if($LASTEXITCODE){throw "Installed live website scenario failed: $phase"}
}
function Start-Fixture {
    Remove-Item "$temp/website-ready.txt" -ErrorAction SilentlyContinue
    $p=Start-Process node -PassThru -ArgumentList @("$root/desktop/screenshots/live-website-fixture.mjs",$site,"$temp/website-A/public",$temp) -RedirectStandardError "$temp/fixture-errors.txt" -RedirectStandardOutput "$temp/fixture-log.txt"
    # Cold Worker/D1 startup can exceed 30 s on the shared Windows image. Keep polling the ready file.
    $deadline=[DateTime]::UtcNow.AddMinutes(2)
    while ([DateTime]::UtcNow -lt $deadline) {
        if(Test-Path "$temp/website-ready.txt"){return $p}
        if($p.HasExited){throw (Get-Content "$temp/fixture-errors.txt" -Raw)}
        Start-Sleep -Milliseconds 300
    }
    $errors=Get-Content "$temp/fixture-errors.txt" -Raw
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    throw "Synthetic HTTPS server did not become ready within two minutes: $errors"
}
function Recording-Walkthrough {
    $shots=Join-Path (Split-Path $Evidence -Parent) 'recording-setup'
    $workspace=if ($AcceptanceOnly) {Join-Path $env:LOCALAPPDATA 'HaoduoyuDesktop/v1'} else {Join-Path $temp 'preview-recording-walkthrough'}
    dotnet run --project "$PSScriptRoot/../tests/RecordingSetup" -c Release "-p:AppDir=$AppDir" -- $AppDir $shots $workspace
    if ($LASTEXITCODE) {throw 'Recording migration walkthrough failed'}
}
if($FreshRecorder){
    Set-Content "$temp/website-version.txt" 'B'
    $p=Start-Fixture
    try{
        dotnet run --project "$PSScriptRoot/../tests/RecordingSetup" -c Release "-p:AppDir=$AppDir" -- $AppDir $Evidence "$temp/fresh-recorder"
        if($LASTEXITCODE){throw 'Fresh recording walkthrough failed'}
    }finally{Stop-Process -Id $p.Id -Force}
    return
}
if($AcceptanceOnly){
    New-Item -ItemType Directory -Force $Evidence | Out-Null
    Set-Content "$temp/website-version.txt" 'B'
    $p=Start-Fixture
    try{Recording-Walkthrough; Capture 'acceptance'}finally{Stop-Process -Id $p.Id -Force}
    return
}
git -C $site archive -o "$temp/website-A.zip" 03495dd public
if($LASTEXITCODE){throw 'Cannot prepare previous website'}
Expand-Archive "$temp/website-A.zip" "$temp/website-A"
Set-Content "$temp/website-version.txt" 'A'
Capture 'first-offline'
$p=Start-Fixture
try {
    Capture 'backup-failure'
    Capture 'backup-retry'
    Capture 'online'
    Set-Content "$temp/website-offline" 'disconnect'
    Capture 'offline-reopen'
    Remove-Item "$temp/website-offline"
    Capture 'refresh'
    Capture 'update-check'
    Capture 'updated'
    Capture 'replay'
    Recording-Walkthrough
    Capture 'bad-update-check'
    Capture 'cached-recovery'
} finally { Stop-Process -Id $p.Id -Force }
