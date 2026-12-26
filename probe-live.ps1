$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Isolated Windows CI only'}
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Content "$env:SystemRoot/System32/drivers/etc/hosts" -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz generativelanguage.googleapis.com`r`n::1 haoduoyu.xyz generativelanguage.googleapis.com"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'not isolated'}
$temp=$env:RUNNER_TEMP
$out=New-Item -ItemType Directory -Force "$temp/entry"
$previous="$temp/Haoduoyu.Desktop-3.11.8-win-x64.msi"
if ((Get-FileHash $previous).Hash -ine '7e645f602427524cc2cfd29a4b640ce8ebe2c24b0af946d14ed29bf9ab644c8f') {throw 'Unexpected 3.11.8 installer'}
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
Install-Candidate $previous '3.11.8'
$workspace=Join-Path $env:LOCALAPPDATA 'HaoduoyuDesktop/v1/Haoduoyu/OriginalWebWorkbench/v1'
New-Item -ItemType Directory -Path $workspace -Force | Out-Null
$widget=Join-Path $workspace 'widget-note-draft.txt'
$offline=Join-Path $workspace '断网草稿.json'
if((Test-Path $widget) -or (Test-Path $offline)){throw 'not a clean fixture workspace'}
[IO.File]::WriteAllText($widget,'upgrade-draft-38')
$draft=@{Id=[guid]::NewGuid();Date=[DateTime]::UtcNow.AddHours(8).ToString('yyyy-MM-dd');Text='retained-offline-draft-38'}
[IO.File]::WriteAllText($offline,($draft | ConvertTo-Json))
$before=@((Get-FileHash $offline).Hash,(Get-FileHash $widget).Hash)
Install-Candidate $msi '3.11.10'
if((Get-FileHash $offline).Hash -ne $before[0] -or (Get-FileHash $widget).Hash -ne $before[1]){throw 'upgraded draft changed'}
"3.11.8 -> 3.11.10. Synthetic widget and offline draft bytes retained. SHA256 $hash. Product $env:PRODUCT_HEAD, package $env:PACKAGE_RUN" | Tee-Object -FilePath "$out/upgrade.txt"
Get-CimInstance -ClassName Win32_VideoController | Select-Object Name,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution | ConvertTo-Json | Set-Content "$out/display.json"
Write-Host "IMAGE $env:ImageOS version $env:ImageVersion"
