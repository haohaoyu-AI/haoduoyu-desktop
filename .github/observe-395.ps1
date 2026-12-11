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
    $app = Open-Workbench
    Start-Sleep 15
    Observe $app '395-clean-15s'
    Start-Sleep 35
    Observe $app '395-clean-50s'
    Get-ChildItem "$root/Updates" -ErrorAction SilentlyContinue | Select Name,Length | Out-Host
    if (!$app.HasExited) { Stop-Process -Id $app.Id -Force; $app.WaitForExit() }
    New-Item -Type Directory (Split-Path $draft) -Force | Out-Null
    [IO.File]::WriteAllText($draft,'retained-395-note')
    Msi '3.9.8' 'i' 'direct-upgrade-398'
    $app = Open-Workbench
    Start-Sleep 18
    Observe $app '398-after-manual-upgrade'
    if ($app.HasExited -or !$app.MainWindowHandle.ToInt64()) {throw '3.9.8 window missing'}
    if ([IO.File]::ReadAllText($draft) -cne 'retained-395-note') {throw 'draft not retained'}
    Write-Host 'Retained synthetic draft identically.'
    Stop-Process -Id $app.Id -Force
    $app.WaitForExit()
    Msi '3.9.8' 'x' 'reset-runner'
    Msi '3.9.5' 'i' 'install-395-again'
    # Recreate a previously verified pending 3.9.8 download for this runner user.
    $cache = New-Item -Type Directory "$root/Updates" -Force
    $name = 'Haoduoyu.Desktop-3.9.8-win-x64.msi'
    Copy-Item "$env:RUNNER_TEMP/$name" "$cache/$name" -Force
    Add-Type -AssemblyName System.Security
    $receipt = [Text.Encoding]::ASCII.GetBytes('3.9.8 '+(Get-FileHash "$cache/$name").Hash)
    [IO.File]::WriteAllBytes("$cache/pending.bin",[Security.Cryptography.ProtectedData]::Protect($receipt,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser))
    $old = Open-Workbench
    Start-Sleep 3
    Observe $old '395-with-pending'
    if (!$old.WaitForExit(45000)) {throw 'Cached update did not exit'}
    Write-Host "Old PID $($old.Id) exited $($old.ExitCode)"
    Start-Sleep 30
    $new = Get-Process -Name Haoduoyu.OriginalUi -ErrorAction SilentlyContinue | Select -First 1
    if ($new) { Observe $new 'after-auto-handoff' }
} finally {
    Copy-Item "$root/Updates/install.log*" $dir -ErrorAction SilentlyContinue
    Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$begin} -ErrorAction SilentlyContinue |
        Where-Object ProviderName -in 'Application Error','.NET Runtime','Windows Error Reporting','MsiInstaller' |
        Select TimeCreated,ProviderName,Id,Message | Out-File "$dir/application-events.txt"
    Stop-Transcript
}
