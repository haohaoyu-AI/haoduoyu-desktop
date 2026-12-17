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
    $fixturePage=Invoke-WebRequest https://127.0.0.1/ -SkipCertificateCheck -NoProxy
    if($fixturePage.Content -notmatch 'id="login-form"'){throw 'Missing loopback login fixture'}
    foreach($phase in 'login-widget','login-cold','login-change','login-setup','login-offline'){
        if($phase -eq 'login-setup'){Invoke-WebRequest https://127.0.0.1/setup -SkipCertificateCheck -NoProxy | Out-Null}
        if($phase -eq 'login-offline'){Stop-Process -Id $p.Id -Force; $p.WaitForExit()}
        dotnet run --project "$PSScriptRoot/../tests/WindowEvidence" -c Release "-p:AppDir=$AppDir" -p:LoginAcceptance=true -- $AppDir $phase $evidence "$temp/window-seed.js"
        if($LASTEXITCODE){throw "Login check failed: $phase"}
    }
} finally {
    if(!$p.HasExited){Stop-Process -Id $p.Id -Force}
}
