$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Isolated Windows CI only'}
[Console]::OutputEncoding=[Text.Encoding]::UTF8
Add-Content "$env:SystemRoot/System32/drivers/etc/hosts" -Encoding ascii -Value "`r`n127.0.0.1 haoduoyu.xyz generativelanguage.googleapis.com`r`n::1 haoduoyu.xyz generativelanguage.googleapis.com"
ipconfig /flushdns | Out-Null
if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'not isolated'}
$v=$env:VERIFY_PRODUCT
if ($v -eq '3.11.8'){
  $msi=Join-Path $env:RUNNER_TEMP 'Haoduoyu.Desktop-3.11.8-win-x64.msi'
  Invoke-WebRequest "https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/download/v3.11.8/Haoduoyu.Desktop-3.11.8-win-x64.msi" -OutFile $msi
  if ((Get-FileHash $msi).Hash -ine '7e645f602427524cc2cfd29a4b640ce8ebe2c24b0af946d14ed29bf9ab644c8f'){throw 'unexpected release digest'}
}else{
if($v -ne '3.11.9'){throw 'unexpected version'}
dotnet tool install wix --version 4.0.6 --tool-path "$env:RUNNER_TEMP/wix"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$build=Join-Path $env:RUNNER_TEMP 'desktop-package'
./desktop/original-web-workbench/packaging/Build-ReadOnlyInstaller.ps1 -Production -OutputRoot $build -WixPath "$env:RUNNER_TEMP/wix/wix.exe"
$msi=(Get-ChildItem "$build/msi" -Filter '*.msi' -File).FullName
if(@($msi).Count -ne 1){throw 'missing isolated candidate'}
}
$wi=New-Object -ComObject WindowsInstaller.Installer
$upgradeCode='{C5979D93-B039-5389-8F05-872676F842A3}'
if(@($wi.RelatedProducts($upgradeCode)).Count){throw 'not clean Windows'}
$p=Start-Process msiexec.exe -ArgumentList "/i `"$msi`" /qn /norestart" -Wait -PassThru
if($p.ExitCode){throw $p.ExitCode}
$installed=@($wi.RelatedProducts($upgradeCode))
if($installed.Count -ne 1 -or $wi.ProductInfo($installed[0],'VersionString') -ne $v){throw 'clean install failed'}
"Fresh $v from verified MSI, SHA256 $((Get-FileHash $msi).Hash)"
$command=(Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
if($command -notmatch '^"([^"]+Haoduoyu\.OriginalUi\.exe)" "%1"$'){throw 'bad registration'}
$dir=Split-Path -Parent $Matches[1]
$temp=$env:RUNNER_TEMP
New-Item -ItemType Directory -Force "$temp/entry" | Out-Null
Get-CimInstance -ClassName Win32_VideoController | Select-Object Name,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution | ConvertTo-Json | Set-Content "$temp/entry/display.json"
Write-Host "IMAGE $env:ImageOS version $env:ImageVersion"
if ($env:CLIENT -eq "shortcut") {return}
dotnet build ./verify-desktop/Probe.csproj -c Release "-p:AppDir=$dir"
if($LASTEXITCODE){throw 'diagnostic build failed'}
