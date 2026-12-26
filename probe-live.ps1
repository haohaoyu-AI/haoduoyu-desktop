$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Isolated Windows CI only'}
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Content "$env:SystemRoot/System32/drivers/etc/hosts" -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz generativelanguage.googleapis.com`r`n::1 haoduoyu.xyz generativelanguage.googleapis.com"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'not isolated'}
$temp=$env:RUNNER_TEMP
New-Item -ItemType Directory -Force "$temp/entry" | Out-Null
$old=Join-Path $temp 'Haoduoyu.Desktop-3.11.8-win-x64.msi'
Invoke-WebRequest "https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/download/v3.11.8/Haoduoyu.Desktop-3.11.8-win-x64.msi" -OutFile $old
if ((Get-FileHash $old).Hash -ine '7e645f602427524cc2cfd29a4b640ce8ebe2c24b0af946d14ed29bf9ab644c8f'){throw 'unexpected release digest'}
$new=Join-Path $temp 'checked-release/Haoduoyu.Desktop-3.11.9-win-x64.msi'
if ((Get-FileHash $new).Hash -ine 'bd29d59c2320c35f2070421d6e534a40033b39070dcc16acc8067d1ce13da533'){throw 'unexpected PR installer digest'}
Get-CimInstance -ClassName Win32_VideoController | Select-Object Name,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution | ConvertTo-Json | Set-Content "$temp/entry/display.json"
"IMAGE $env:ImageOS version $env:ImageVersion order $env:PAIR_ORDER" | Tee-Object -FilePath "$temp/entry/image.txt"
git rev-parse HEAD^1 | Set-Content "$temp/entry/product-head.txt"
$cert=New-SelfSignedCertificate -DnsName 'haoduoyu.xyz' -CertStoreLocation Cert:\CurrentUser\My
$password=ConvertTo-SecureString 'runner-fixture' -AsPlainText -Force
Export-PfxCertificate -Cert $cert -FilePath "$temp/website-test.pfx" -Password $password | Out-Null
Export-Certificate -Cert $cert -FilePath "$temp/website-test.cer" | Out-Null
Import-Certificate -FilePath "$temp/website-test.cer" -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
