param([string]$AppDir)
$ErrorActionPreference='Stop'
$temp=$env:RUNNER_TEMP
$evidence="$temp/login-evidence"
Remove-Item "$temp/login-ready.txt" -ErrorAction SilentlyContinue
$p=Start-Process node -PassThru -ArgumentList "$env:GITHUB_WORKSPACE/desktop/screenshots/login-fixture.mjs" -RedirectStandardError "$temp/login-fixture-errors.txt"
try {
    $deadline=[DateTime]::UtcNow.AddSeconds(30)
    while (!(Test-Path "$temp/login-ready.txt")) {
        if($p.HasExited -or [DateTime]::UtcNow -gt $deadline){throw ('Login fixture failed: '+(Get-Content "$temp/login-fixture-errors.txt" -Raw))}
        Start-Sleep -Milliseconds 200
    }
    foreach($phase in 'login-widget','login-cold'){
        dotnet run --project "$PSScriptRoot/../tests/WindowEvidence" -c Release "-p:AppDir=$AppDir" -p:LoginAcceptance=true -- $AppDir $phase $evidence "$temp/window-seed.js"
        if($LASTEXITCODE){throw "Login check failed: $phase"}
    }
} finally {
    if(!$p.HasExited){Stop-Process -Id $p.Id -Force}
}
