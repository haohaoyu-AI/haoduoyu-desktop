$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Isolated Windows CI only'}
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Content "$env:SystemRoot/System32/drivers/etc/hosts" -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz generativelanguage.googleapis.com`r`n::1 haoduoyu.xyz generativelanguage.googleapis.com"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'not isolated'}
$temp=$env:RUNNER_TEMP
$out=New-Item -ItemType Directory -Force "$temp/entry"
$name='Haoduoyu.Desktop-3.11.10-win-x64.msi'
$msi="$temp/checked-release/$name"
$hash=(Get-FileHash $msi).Hash.ToLowerInvariant()
if ($hash -cne $env:MSI_SHA256 -or (Get-Content "$temp/checked-release/SHA256SUMS.txt" -Raw).Trim() -cne "$hash  $name"){throw 'published installer mismatch'}
$installer=New-Object -ComObject WindowsInstaller.Installer
$upgradeCode='{C5979D93-B039-5389-8F05-872676F842A3}'
if(@($installer.RelatedProducts($upgradeCode)).Count){throw 'not clean Windows'}
function Install-Candidate($asset,$version) {
  $asset=(Get-Item -LiteralPath $asset).FullName
  Write-Host "Installing $version from $([IO.Path]::GetFileName($asset))"
  $p=Start-Process msiexec.exe -ArgumentList "/i `"$asset`" /qn /norestart" -WindowStyle Hidden -Wait -PassThru
  if($p.ExitCode){throw "Installer $version returned $($p.ExitCode)"}
  $installed=@($installer.RelatedProducts($upgradeCode))
  if($installed.Count -ne 1 -or $installer.ProductInfo($installed[0],'VersionString') -ne $version){throw "Install $version failed"}
}
Install-Candidate $msi '3.11.10'
"MSI 3.11.10 clean install. SHA256 $hash. Product $env:PRODUCT_HEAD, package $env:PACKAGE_RUN" | Tee-Object -FilePath "$out/install.txt"
Get-CimInstance -ClassName Win32_VideoController | Select-Object Name,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution | ConvertTo-Json | Set-Content "$out/display.json"
Write-Host "IMAGE $env:ImageOS version $env:ImageVersion"
