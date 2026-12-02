param([Parameter(Mandatory)][string]$AppDir,[Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner required'}
$root=$env:GITHUB_WORKSPACE
$temp=$env:RUNNER_TEMP
$site=Join-Path $root 'live-website'
$hostsFile="$env:SystemRoot/System32/drivers/etc/hosts"
Add-Content -LiteralPath $hostsFile -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz`r`n::1 haoduoyu.xyz"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'Test domain not isolated'}
$cert=New-SelfSignedCertificate -DnsName 'haoduoyu.xyz' -CertStoreLocation Cert:\CurrentUser\My
$password=ConvertTo-SecureString 'runner-fixture' -AsPlainText -Force
Export-PfxCertificate -Cert $cert -FilePath "$temp/website-test.pfx" -Password $password | Out-Null
Export-Certificate -Cert $cert -FilePath "$temp/website-test.cer" | Out-Null
Import-Certificate -FilePath "$temp/website-test.cer" -CertStoreLocation Cert:\CurrentUser\Root | Out-Null
$project=Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj'
function Capture($phase) {
    dotnet run --project $project -c Release "-p:AppDir=$AppDir" -- $AppDir "website-$phase" $Evidence "$temp/window-seed.js"
    if($LASTEXITCODE){throw "Installed live website scenario failed: $phase"}
}
function Start-Fixture {
    Remove-Item "$temp/website-ready.txt" -ErrorAction SilentlyContinue
    $p=Start-Process node -PassThru -ArgumentList @("$root/desktop/screenshots/live-website-fixture.mjs",$site,"$temp/website-A/public",$temp) -RedirectStandardError "$temp/fixture-errors.txt" -RedirectStandardOutput "$temp/fixture-log.txt"
    for ($i=0;$i -lt 100;$i++) {
        if(Test-Path "$temp/website-ready.txt"){return $p}
        if($p.HasExited){throw (Get-Content "$temp/fixture-errors.txt" -Raw)}
        Start-Sleep -Milliseconds 300
    }
    throw 'Synthetic HTTPS server did not start'
}
git -C $site archive -o "$temp/website-A.zip" 03495dd public
if($LASTEXITCODE){throw 'Cannot prepare previous website'}
Expand-Archive "$temp/website-A.zip" "$temp/website-A"
Set-Content "$temp/website-version.txt" 'A'
Capture 'first-offline'
$p=Start-Fixture
try {
    Capture 'online'
    Set-Content "$temp/website-offline" 'disconnect'
    Capture 'offline-reopen'
    Remove-Item "$temp/website-offline"
    Capture 'refresh'
    Capture 'update-check'
    Capture 'updated'
    Capture 'replay'
    Capture 'bad-update-check'
    Capture 'cached-recovery'
} finally { Stop-Process -Id $p.Id -Force }
