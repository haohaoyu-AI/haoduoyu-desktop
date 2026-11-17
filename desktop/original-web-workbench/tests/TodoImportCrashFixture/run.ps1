param(
    [Parameter(Mandatory)][string]$DotNetPath,
    [Parameter(Mandatory)][string]$AssemblyPath,
    [Parameter(Mandatory)][string]$FixtureDirectory,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$ExpectedRuntime = ''
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'The crash fixture requires native Windows and PowerShell 7.' }
$dotnet = (Resolve-Path -LiteralPath $DotNetPath).Path
$assembly = (Resolve-Path -LiteralPath $AssemblyPath).Path
$fixture = (Resolve-Path -LiteralPath $FixtureDirectory).Path
$page = Get-Content -LiteralPath (Join-Path $fixture 'index.html') -Raw
if (!$page.Contains('SYNTHETIC TODO CRASH TEST') -or (Split-Path -Leaf $assembly) -ne 'Haoduoyu.OriginalUi.IntegrationTests.dll') {
    throw 'Use the dedicated synthetic crash fixture and WindowsIntegration assembly.'
}
$evidencePath = [IO.Path]::GetFullPath($EvidenceDirectory)
$evidence = (New-Item -ItemType Directory -Path $evidencePath).FullName
$shortTemp = (Resolve-Path -LiteralPath (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Temp')).Path

function Start-Fixture([string]$phase, [string]$profile) {
    $info = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($argument in @($assembly, $phase, $profile, $fixture)) { $info.ArgumentList.Add($argument) }
    $info.Environment['TEMP'] = $shortTemp
    $info.Environment['TMP'] = $shortTemp
    $info.Environment['DOTNET_ROOT'] = Split-Path -Parent $dotnet
    $info.Environment['DOTNET_ROOT_X64'] = Split-Path -Parent $dotnet
    $info.Environment['DOTNET_CLI_HOME'] = Join-Path $evidence 'dotnet-home'
    $info.Environment['DOTNET_ADD_GLOBAL_TOOLS_TO_PATH'] = '0'
    $info.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $info.Environment['DOTNET_NOLOGO'] = '1'
    $info.Environment['DOTNET_GENERATE_ASPNET_CERTIFICATE'] = 'false'
    $info.Environment['HAODUOYU_TEST_EXPECTED_WEBVIEW2_VERSION'] = $ExpectedRuntime
    $process = [Diagnostics.Process]::Start($info)
    @{
        Process = $process
        Stdout = $process.StandardOutput.ReadToEndAsync()
        Stderr = $process.StandardError.ReadToEndAsync()
    }
}

function Save-ProcessEvidence($run, [string]$phase, [string]$profile) {
    try {
        if (!$run.Process.HasExited) {
            $run.Process.Kill($true)
            if (!$run.Process.WaitForExit(10000)) { throw "Synthetic process did not terminate: $phase" }
        }
        $timeout = [TimeSpan]::FromSeconds(5)
        $run.Stdout.WaitAsync($timeout).GetAwaiter().GetResult() |
            Set-Content -LiteralPath (Join-Path $evidence ($phase + '-stdout.log')) -Encoding utf8
        $run.Stderr.WaitAsync($timeout).GetAwaiter().GetResult() |
            Set-Content -LiteralPath (Join-Path $evidence ($phase + '-stderr.log')) -Encoding utf8
    } finally {
        foreach ($suffix in @('-kill-fence.json', '-checkpoint.json', '-result.json', '-failure.txt')) {
            $name = $phase + $suffix
            $path = Join-Path $profile $name
            if (Test-Path -LiteralPath $path -PathType Leaf) {
                Copy-Item -LiteralPath $path -Destination (Join-Path $evidence $name)
            }
        }
        $run.Process.Dispose()
    }
}

function Invoke-CrashCase([string]$name, [string]$reopen) {
    $profileName = 'HaoduoyuOriginalUiTest-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
    $profile = Join-Path $shortTemp $profileName
    if ($profile.Length -gt 95) { throw 'Synthetic WebView2 profile path is too long.' }
    New-Item -ItemType Directory -Path $profile | Out-Null
    $phase = 'import-crash-' + $name
    $run = Start-Fixture $phase $profile
    $browser = $null
    try {
        $fencePath = Join-Path $profile ($phase + '-kill-fence.json')
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath $fencePath -PathType Leaf)) {
            if ($run.Process.WaitForExit(20)) { throw "Fixture exited without its kill fence: $phase" }
            if ($clock.Elapsed.TotalSeconds -gt 40) { throw "Timed out waiting for the kill fence: $phase" }
        }
        $fence = Get-Content -LiteralPath $fencePath -Raw | ConvertFrom-Json
        if ($fence.phase -ne $phase -or $fence.processId -ne $run.Process.Id -or
            $fence.stopwatchFrequency -ne [Diagnostics.Stopwatch]::Frequency -or $run.Process.HasExited) {
            throw "Kill fence did not identify the live synthetic process: $phase"
        }
        # The browser process is only observed; the owned host process tree is the sole kill target.
        $browser = [Diagnostics.Process]::GetProcessById([int]$fence.browserProcessId)
        if ($browser.ProcessName -ne 'msedgewebview2' -or $browser.StartTime -lt $run.Process.StartTime) {
            throw "Kill fence did not identify a new WebView2 browser process: $phase"
        }
        $ageMs = [Diagnostics.Stopwatch]::GetElapsedTime([long]$fence.observedTicks).TotalMilliseconds
        if ($ageMs -lt 0 -or $ageMs -gt 2500) { throw "Kill fence is stale: $phase" }
        if ($name -eq 'pending' -and
            ($fence.checkpoint.committed -ne $false -or $fence.checkpoint.requests -ne 5 -or
             ($ageMs + $fence.checkpoint.transactionAgeMs) -ge 5000)) {
            throw 'The uncommitted transaction fence is absent or too close to its ten-second timeout.'
        }
        $run.Process.Kill($true)
        if (!$run.Process.WaitForExit(5000) -or !$browser.WaitForExit(5000) -or $run.Process.ExitCode -eq 0) {
            throw "Forced termination of the synthetic host and WebView2 was not proven: $phase"
        }
        $exitAgeMs = [Diagnostics.Stopwatch]::GetElapsedTime([long]$fence.observedTicks).TotalMilliseconds
        if ($name -eq 'pending' -and ($exitAgeMs + $fence.checkpoint.transactionAgeMs) -ge 8000) {
            throw 'Synthetic host and browser did not both exit before the pending transaction could time out.'
        }
        @{
            phase = $phase
            hostExitCode = $run.Process.ExitCode
            hostExited = $true
            browserExited = $true
            markerToKillMs = $ageMs
            markerToExitMs = $exitAgeMs
            profile = $profileName
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence ($phase + '-termination.json')) -Encoding utf8
    } finally {
        if ($browser) { $browser.Dispose() }
        Save-ProcessEvidence $run $phase $profile
    }

    $run = Start-Fixture $reopen $profile
    try {
        if (!$run.Process.WaitForExit(45000) -or $run.Process.ExitCode -ne 0) {
            throw "Reopen process failed: $reopen"
        }
        $checkpoint = Get-Content -LiteralPath (Join-Path $profile ($reopen + '-checkpoint.json')) -Raw | ConvertFrom-Json
        $result = Get-Content -LiteralPath (Join-Path $profile ($reopen + '-result.json')) -Raw | ConvertFrom-Json
        if (!$checkpoint.verified -or !$result.passed) { throw "Reopen verification did not pass: $reopen" }
        Write-Output "PASS $phase forced termination and $reopen IndexedDB verification"
    } finally {
        Save-ProcessEvidence $run $reopen $profile
    }
}

Invoke-CrashCase 'pending' 'import-reopen-empty'
Invoke-CrashCase 'applied' 'import-reopen-committed'
Write-Output "Synthetic forced termination evidence: $evidence"
