$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Isolated Windows CI only'}
$temp=$env:RUNNER_TEMP
New-Item -ItemType Directory -Force "$temp/entry" | Out-Null
Get-CimInstance -ClassName Win32_VideoController | Select-Object Name,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution | ConvertTo-Json | Set-Content "$temp/entry/display.json"
Write-Host "IMAGE $env:ImageOS version $env:ImageVersion"
dotnet build ./verify-desktop/Probe.csproj -c Release
if($LASTEXITCODE){throw 'diagnostic build failed'}
dotnet ./verify-desktop/bin/Release/net10.0-windows10.0.17763.0/win-x64/PartialText.dll "$temp/entry"
Write-Host "Local example exit $LASTEXITCODE"
if($LASTEXITCODE){throw 'local example not complete'}
