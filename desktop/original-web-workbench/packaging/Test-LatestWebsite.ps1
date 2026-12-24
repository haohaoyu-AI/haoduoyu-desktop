param([Parameter(Mandatory)][string]$AppDir,[Parameter(Mandatory)][string]$Evidence,
      [ValidateSet('latest-website','layout-before','layout-fresh','layout-upgrade','layout-stable','layout-bridge','layout-import')][string]$Phase='latest-website')
# 3.10 验收：安装好的桌面端打开最新网站；网站从旧版（素描皮肤之前）发到最新版后，窗口最小化时自动换上。
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') {throw 'Temporary Windows runner required'}
$root=$env:GITHUB_WORKSPACE
$temp=$env:RUNNER_TEMP
$site=Join-Path $root 'latest-website'
$old='78ef63a07564c650c682045957cfdfdeb052dced'
if ($Phase -like 'layout-*') {
    # layout-import：配带录音库导入、来源、标签的那版网站（事项 193），在装好的窗口里联测。
    $site=Join-Path $root $(if($Phase -eq 'layout-bridge'){'bridge-website'}elseif($Phase -eq 'layout-import'){'import-website'}else{'feedback-website'})
    $old='1ba15bdff3a21439e64bd6a167a9551bbef5cd53'
}
# Use the committed build 211 shell byte-for-byte, including its original manifest.
if ($Phase -eq 'layout-bridge') { $old='0cba31e1b2ea282c4e0f3aa16eca27962091b43b' }
git -C $site archive -o "$temp/$Phase-old.zip" $old public
if($LASTEXITCODE){throw 'Cannot prepare the previous website'}
Expand-Archive "$temp/$Phase-old.zip" "$temp/$Phase-old" -Force
Set-Content "$temp/website-version.txt" $(if ($Phase -in 'layout-fresh','layout-upgrade','layout-stable','layout-import') {'B'} else {'A'})
Remove-Item "$temp/import-unexpected-upload","$temp/import-labels-fail" -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $Evidence | Out-Null
Remove-Item "$temp/website-ready.txt" -ErrorAction SilentlyContinue
$p=Start-Process node -PassThru -ArgumentList @("$root/desktop/screenshots/latest-website-fixture.mjs",$site,"$temp/$Phase-old/public",$temp,$Phase) -RedirectStandardError "$temp/latest-fixture-errors.txt" -RedirectStandardOutput "$temp/latest-fixture-log.txt"
try {
    $deadline=[DateTime]::UtcNow.AddMinutes(2)
    while (!(Test-Path "$temp/website-ready.txt")) {
        if($p.HasExited){throw (Get-Content "$temp/latest-fixture-errors.txt" -Raw)}
        if([DateTime]::UtcNow -gt $deadline){throw ('Latest website fixture did not start: '+(Get-Content "$temp/latest-fixture-errors.txt" -Raw))}
        Start-Sleep -Milliseconds 300
    }
    # This EXE uses the runner's default preview workspace. LayoutEvidence below
    # deliberately loads installed assemblies with a separate profile for each phase.
    if ($Phase -eq 'layout-fresh' -and $env:GITHUB_EVENT_NAME -eq 'pull_request') {
        if (@([Net.Dns]::GetHostAddresses('haoduoyu.xyz') | Where-Object {!([Net.IPAddress]::IsLoopback($_))}).Count) {throw 'Expected isolated website'}
        $start=[Diagnostics.ProcessStartInfo]::new((Join-Path $AppDir 'Haoduoyu.OriginalUi.exe'))
        $start.UseShellExecute=$false
        [void]$start.Environment.Remove('GH_TOKEN')
        $desktop=[Diagnostics.Process]::Start($start)
        try {
            $deadline=[DateTime]::UtcNow.AddSeconds(60)
            do {
                Start-Sleep -Milliseconds 300
                $desktop.Refresh()
                if ($desktop.HasExited -or [DateTime]::UtcNow -gt $deadline) {throw 'Installed preview did not open'}
            } until ($desktop.MainWindowHandle.ToInt64())
            Start-Sleep -Seconds 8
            if ($desktop.HasExited -or $p.HasExited) {throw 'Preview or loopback website exited'}
            Add-Type -AssemblyName System.Windows.Forms,System.Drawing
            $bounds=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds
            $image=[Drawing.Bitmap]::new($bounds.Width,$bounds.Height)
            $graphics=[Drawing.Graphics]::FromImage($image)
            try {
                $graphics.CopyFromScreen($bounds.Location,[Drawing.Point]::Empty,$bounds.Size)
                $image.Save((Join-Path $Evidence 'direct-fresh.png'),[Drawing.Imaging.ImageFormat]::Png)
            } finally {$graphics.Dispose();$image.Dispose()}
        } finally {
            if (!$desktop.HasExited) {Stop-Process -Id $desktop.Id -Force; $desktop.WaitForExit()}
            $desktop.Dispose()
        }
    }
    dotnet run --project (Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj') -c Release "-p:AppDir=$AppDir" -- $AppDir $Phase $Evidence "$temp/window-seed.js"
    if($LASTEXITCODE){throw 'Latest website walkthrough failed'}
    if ($Phase -eq 'layout-bridge') {
        # Restart the installed host against its existing profile without any HTTP responses.
        Set-Content "$temp/bridge-offline" 'offline'
        try {
            dotnet run --no-build --project (Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj') -c Release "-p:AppDir=$AppDir" -- $AppDir $Phase "$Evidence/restart" "$temp/window-seed.js"
            if($LASTEXITCODE){throw 'Cold offline restart or reconnection failed'}
        } finally { Remove-Item "$temp/bridge-offline" -ErrorAction SilentlyContinue }
        # Separate empty WebView2 profile. The same loopback fixture still serves the candidate.
        dotnet run --no-build --project (Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj') -c Release "-p:AppDir=$AppDir" -- $AppDir layout-bridge-clean "$Evidence/clean" "$temp/window-seed.js"
        if($LASTEXITCODE){throw 'Fresh website profile failed'}
    }
} finally {
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    Copy-Item "$temp/latest-fixture-errors.txt" (Join-Path $Evidence 'fixture-errors.txt') -ErrorAction SilentlyContinue
}
