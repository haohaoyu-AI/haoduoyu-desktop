$ErrorActionPreference = 'Stop'
$dir = New-Item -Type Directory "$env:RUNNER_TEMP/observed"
$root = "$env:LOCALAPPDATA/HaoduoyuDesktop/v1"
$draft = "$root/Haoduoyu/OriginalWebWorkbench/v1/widget-note-draft.txt"
$begin = Get-Date
Add-Type -AssemblyName System.Drawing,System.Windows.Forms
Start-Transcript "$dir/steps.txt"
function Msi($v,$verb,$phase) {
    $msi = Join-Path $env:RUNNER_TEMP "Haoduoyu.Desktop-$v-win-x64.msi"
    $p = Start-Process msiexec -ArgumentList "/$verb `"$msi`" /qn /norestart /l*v `"$dir\$phase.log`"" -Wait -PassThru
    Write-Host "$phase MSI $($p.ExitCode)"
    if ($p.ExitCode -notin 0,3010) { throw "$phase failed" }
}
function Open-Workbench {
    $command = (Get-Item 'HKCU:\Software\Classes\haoduoyudesktop\shell\open\command').GetValue('')
    if ($command -notmatch '^"([^"]+)"') { throw 'No installed executable' }
    Start-Process $Matches[1] -PassThru
}
function Observe($app,$phase) {
    $app.Refresh()
    if ($app.HasExited) { Write-Host "$phase PID $($app.Id) exited $($app.ExitCode)" }
    else { Write-Host "$phase PID $($app.Id) responding=$($app.Responding) window=$($app.MainWindowHandle) title=$($app.MainWindowTitle)" }
    $bounds = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object Drawing.Bitmap $bounds.Width,$bounds.Height
    $g = [Drawing.Graphics]::FromImage($bmp)
    try { $g.CopyFromScreen($bounds.Location,[Drawing.Point]::Empty,$bounds.Size); $bmp.Save("$dir/$phase.png",[Drawing.Imaging.ImageFormat]::Png) }
    finally { $g.Dispose(); $bmp.Dispose() }
}
try {
    gh api "repos/$env:GITHUB_REPOSITORY/releases/latest" --jq .tag_name
    foreach ($v in '3.9.5','3.9.8') {
        $file = "Haoduoyu.Desktop-$v-win-x64.msi"
        gh release download "v$v" --pattern $file --dir $env:RUNNER_TEMP
        if ($LASTEXITCODE) { throw "Download $v failed" }
        $sha = (Get-FileHash "$env:RUNNER_TEMP/$file").Hash
        if ($sha -ne @{'3.9.5'='42ceb53a6f79f0cee664844ec5ed1b924e45443aace8ae6c4200abc53c6272cd';'3.9.8'='72f613e9f1f976815e6bb8961f3cfb2bf5ffabfb4a1e5566307f0244a1d187b9'}[$v]) { throw "$v digest" }
        Write-Host "$file $sha $((Get-AuthenticodeSignature "$env:RUNNER_TEMP/$file").Status)"
    }
    Msi '3.9.5' 'i' 'install-395'
    # Recreate a previously verified pending 3.9.8 download for this runner user.
    $cache = New-Item -Type Directory "$root/Updates" -Force
    $name = 'Haoduoyu.Desktop-3.9.8-win-x64.msi'
    Copy-Item "$env:RUNNER_TEMP/$name" "$cache/$name" -Force
    Add-Type -AssemblyName System.Security
    $receipt = [Text.Encoding]::ASCII.GetBytes('3.9.8 '+(Get-FileHash "$cache/$name").Hash)
    [IO.File]::WriteAllBytes("$cache/pending.bin",[Security.Cryptography.ProtectedData]::Protect($receipt,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser))
    # A directory at the MSI log path deterministically forces a logging error.
    # An open read handle models another program preventing the failed MSI rename.
    New-Item -ItemType Directory (Join-Path $cache 'install.log') | Out-Null
    $held = [IO.File]::Open((Join-Path $cache $name),'Open','Read','Read')
    try {
        foreach ($attempt in 1,2) {
            $old = Open-Workbench
            if (!$old.WaitForExit(20000)) {throw "Attempt $attempt stayed open"}
            Observe $old "blocked-exit-$attempt"
            $errorFile = Join-Path $cache 'install.log.error'
            $limit = (Get-Date).AddSeconds(30)
            while (!(Test-Path $errorFile) -and (Get-Date) -lt $limit) {Start-Sleep -Milliseconds 250}
            if (!(Test-Path $errorFile)) {throw "Missing installer failure for attempt $attempt"}
            $reason = Get-Content $errorFile -Raw
            Write-Host "Attempt $attempt PID $($old.Id) exit=$($old.ExitCode), $reason"
            Copy-Item $errorFile "$dir/attempt-$attempt-error.txt"
            Remove-Item $errorFile
            Start-Sleep 3
            if (Get-Process -Name Haoduoyu.OriginalUi -ErrorAction SilentlyContinue) {throw 'Unexpected relaunch with locked cache'}
            $installer = New-Object -ComObject WindowsInstaller.Installer
            $products = @($installer.RelatedProducts('{C5979D93-B039-5389-8F05-872676F842A3}'))
            $version = $installer.ProductInfo($products[0], 'VersionString')
            Write-Host "Still installed: $version; cached MSI present: $(Test-Path (Join-Path $cache $name))"
            if ($version -ne '3.9.5' -or $reason -notmatch '1622') { throw 'Unexpected installation result' }
        }
    } finally { $held.Dispose() }
} finally {
    Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$begin} -ErrorAction SilentlyContinue |
        Where-Object ProviderName -in 'Application Error','.NET Runtime','Windows Error Reporting','MsiInstaller' |
        Select TimeCreated,ProviderName,Id,Message | Out-File "$dir/application-events.txt"
    Stop-Transcript
}
