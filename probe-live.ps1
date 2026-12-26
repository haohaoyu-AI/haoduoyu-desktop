$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Isolated Windows CI only'}
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Content "$env:SystemRoot/System32/drivers/etc/hosts" -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz generativelanguage.googleapis.com`r`n::1 haoduoyu.xyz generativelanguage.googleapis.com"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'not isolated'}
$v=$env:VERIFY_PRODUCT
if($v -ne '3.11.10'){throw 'unexpected version'}
$msi=(Get-Item -LiteralPath "$env:RUNNER_TEMP/checked-release/Haoduoyu.Desktop-3.11.10-win-x64.msi").FullName
if((Get-FileHash $msi).Hash -ine '3c6b7962f8d407ef86676e0af6ace9c828eed7b1d770964c1055c0460b93d9d0'){throw 'candidate installer mismatch'}
$wi=New-Object -ComObject WindowsInstaller.Installer
$upgradeCode='{C5979D93-B039-5389-8F05-872676F842A3}'
if(@($wi.RelatedProducts($upgradeCode)).Count){throw 'not clean Windows'}
$p=Start-Process msiexec.exe -ArgumentList "/i `"$msi`" /qn /norestart" -Wait -PassThru
if($p.ExitCode){throw $p.ExitCode}
$installed=@($wi.RelatedProducts($upgradeCode))
if($installed.Count -ne 1 -or $wi.ProductInfo($installed[0],'VersionString') -ne $v){throw 'clean install failed'}
"Fresh $v from CI candidate MSI, SHA256 $((Get-FileHash $msi).Hash)"
$command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
if($command -notmatch '^"([^"]+Haoduoyu\.OriginalUi\.exe)" "%1"$'){throw 'bad registration'}
$dir=Split-Path -Parent $Matches[1]
$temp=$env:RUNNER_TEMP
New-Item -ItemType Directory -Force "$temp/entry" | Out-Null
Get-CimInstance -ClassName Win32_VideoController | Select-Object Name,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution | ConvertTo-Json | Set-Content "$temp/entry/display.json"
Write-Host "IMAGE $env:ImageOS version $env:ImageVersion"
