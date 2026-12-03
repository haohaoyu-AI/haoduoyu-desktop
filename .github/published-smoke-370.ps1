# Read-only smoke of the published 3.7.0-preview MSI against the live https://haoduoyu.xyz.
# It never types into an editor and never presses save, complete or delete. Opening today's to-do page
# lets the website run its own once-a-day carry (POST /todo-carry), as on any of the owner's devices.
# The repository is public: print fixed labels, versions, yes/no and counts of change only, never the
# text of a to-do, a note or any page content. No screenshots and no artifacts.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$OutputEncoding = [Text.Encoding]::UTF8
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows') { throw 'Temporary GitHub Windows runner required' }

$Tag = 'v3.7.0-preview'
$MsiName = 'Haoduoyu.DesktopPreview-3.7.0-preview-win-x64.msi'
$MsiSha = '7e2b23ba65a2844cf8e0e7769f3c3e281cb13599cb89207ed923e6bb22594b87'
$Release = "https://github.com/haohaoyu-AI/haoduoyu-desktop/releases/download/$Tag"
$Site = 'https://haoduoyu.xyz'
$MainTitle = '好多鱼工作台 体验版'
$WidgetTitle = '好多鱼 · 桌面挂件'

$checks = New-Object 'System.Collections.Generic.List[object]'
function Record([string]$id, [bool]$ok, [string]$text) {
    $checks.Add([pscustomobject]@{ Id = $id; Ok = $ok; Text = $text })
    Write-Host ($(if ($ok) { 'PASS' } else { 'FAIL' }) + " [$id] $text")
}
function Info([string]$text) { Write-Host "INFO $text" }

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -Namespace Smoke -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
[DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint dx, uint dy, uint data, System.UIntPtr extra);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr hwnd);
'@
$AE = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
$Types = [System.Windows.Automation.ControlType]
$script:app = $null
$script:main = $null
$script:probeError = ''

function Is($property, $value) { New-Object System.Windows.Automation.PropertyCondition($property, $value) }
function Both($a, $b) { New-Object System.Windows.Automation.AndCondition($a, $b) }
function Until([int]$seconds, [scriptblock]$probe) {
    $deadline = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        try { $value = & $probe; if ($value) { return $value } }
        catch { $script:probeError = $_.Exception.GetType().Name }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    return $null
}
function Inside($root, $condition) { $root.FindFirst($Scope::Descendants, $condition) }
function Named($root, [string]$name) { Inside $root (Is $AE::NameProperty $name) }
function ById($root, [string]$id) { Inside $root (Is $AE::AutomationIdProperty $id) }
function Shown($element) { [bool]($element -and -not $element.Current.BoundingRectangle.IsEmpty) }
function AppWindow([string]$name) {
    $condition = Both (Is $AE::ProcessIdProperty $script:app.Id) (Is $AE::NameProperty $name)
    $found = $AE::RootElement.FindFirst($Scope::Children, $condition)
    if (-not $found -and $script:main) { try { $found = $script:main.FindFirst($Scope::Children, $condition) } catch { } }
    return $found
}
function Press($element) {
    $pattern = $null
    if ($element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke(); return }
    if ($element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pattern)) { $pattern.Toggle(); return }
    throw 'The control cannot be pressed'
}
function Click($element) {
    [Smoke.Native]::SetForegroundWindow([IntPtr]$script:main.Current.NativeWindowHandle) | Out-Null
    Start-Sleep -Milliseconds 300
    $point = $element.GetClickablePoint()
    [Smoke.Native]::SetCursorPos([int]$point.X, [int]$point.Y) | Out-Null
    [Smoke.Native]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    [Smoke.Native]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
}
function SelectTab($widget, [string]$id) {
    (ById $widget $id).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
# The number shown beside 待办 / 碎碎念 in the widget tabs. Only this number is read, never a row.
function TabCount($widget, [string]$id) {
    $tab = ById $widget $id
    if (-not $tab) { return $null }
    foreach ($text in $tab.FindAll($Scope::Descendants, (Is $AE::ControlTypeProperty $Types::Text))) {
        $number = 0
        if ([int]::TryParse($text.Current.Name, [ref]$number)) { return $number }
    }
    return $null
}

function Invoke-Smoke {
    # 1. The live website and the public Release, as an anonymous visitor.
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    $page = Invoke-WebRequest -UseBasicParsing -Uri "$Site/"
    $match = [regex]::Match($page.Content, 'name="haoduoyu-shell-version" content="([0-9a-f]{64})"')
    if (-not $match.Success) { throw 'The live page has no shell version' }
    $liveShell = $match.Groups[1].Value
    $me = (Invoke-RestMethod -UseBasicParsing -Uri "$Site/api/v1/auth/me").data
    Record 'site' ($me.publicBusiness -eq $true) "haoduoyu.xyz answers the runner; shell version $liveShell; public workspace = $($me.publicBusiness -eq $true)"

    $work = Join-Path $env:RUNNER_TEMP 'published-370'
    New-Item -ItemType Directory -Force -Path $work | Out-Null
    $msi = Join-Path $work $MsiName
    $sums = Join-Path $work 'SHA256SUMS.txt'
    curl.exe --fail --silent --show-error --location --output $msi "$Release/$MsiName"
    if ($LASTEXITCODE) { throw 'Anonymous MSI download failed' }
    curl.exe --fail --silent --show-error --location --output $sums "$Release/SHA256SUMS.txt"
    if ($LASTEXITCODE) { throw 'Anonymous SHA256SUMS.txt download failed' }
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $msi).Hash.ToLowerInvariant()
    $listed = (Get-Content -LiteralPath $sums -Raw).Trim()
    Record 'download' ($actual -eq $MsiSha -and $listed -eq "$MsiSha  $MsiName") "anonymous Release download, MSI SHA-256 $actual, SHA256SUMS.txt matches"
    if ($actual -ne $MsiSha) { throw 'Unexpected MSI' }
    Info ('MSI Authenticode status: ' + (Get-AuthenticodeSignature -LiteralPath $msi).Status)

    # 2. Per-user installation, as the owner would run it.
    $log = Join-Path $work 'install.log'
    $setup = Start-Process msiexec.exe -Wait -PassThru -ArgumentList "/i `"$msi`" /qn /norestart /l*v `"$log`""
    Record 'install' ($setup.ExitCode -eq 0) "msiexec /i /qn exit code $($setup.ExitCode)"
    if ($setup.ExitCode -ne 0) { throw 'Installation failed' }
    $product = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -like '好多鱼*' } | Select-Object -First 1
    if ($product) { Info "installed product: $($product.DisplayName) $($product.DisplayVersion)" }
    $apps = @(Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Programs\Haoduoyu\DesktopPreview') -Recurse -Filter Haoduoyu.OriginalUi.exe)
    if ($apps.Count -ne 1) { throw "Expected one installed preview, found $($apps.Count)" }
    $exe = $apps[0].FullName
    Info "installed program: %LOCALAPPDATA%$($exe.Substring($env:LOCALAPPDATA.Length)), product version $($apps[0].VersionInfo.ProductVersion)"
    $wsh = New-Object -ComObject WScript.Shell
    $links = @(Get-ChildItem ([Environment]::GetFolderPath('Programs')) -Recurse -Filter *.lnk -ErrorAction SilentlyContinue |
        Where-Object { $wsh.CreateShortcut($_.FullName).TargetPath -eq $exe })
    $arguments = if ($links.Count) { $wsh.CreateShortcut($links[0].FullName).Arguments } else { '' }
    Info "Start menu shortcuts to it: $($links.Count) ($(($links | ForEach-Object { $_.BaseName }) -join ', ')); arguments '$arguments'"
    $webView = Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}' -ErrorAction SilentlyContinue
    Info "WebView2 runtime $($webView.pv)"

    # 3. Start it like the shortcut and wait for the live website inside it.
    $script:app = if ($arguments) { Start-Process -FilePath $exe -ArgumentList $arguments -PassThru } else { Start-Process -FilePath $exe -PassThru }
    $script:main = Until 60 { AppWindow $MainTitle }
    if (-not $script:main) { throw "The installed program did not open its main window (process exited = $($script:app.HasExited))" }
    $main = $script:main
    Record 'launch' $true "the installed program opened its main window ($MainTitle)"

    $dataRoot = Join-Path $env:LOCALAPPDATA 'HaoduoyuDesktopPreview\v1'
    # The host writes this file only after the page shows a signed-in shell and its version meta.
    $versionFile = Until 90 { Get-ChildItem -LiteralPath $dataRoot -Recurse -Filter '上次网站版本.txt' -ErrorAction SilentlyContinue | Select-Object -First 1 }
    $loadedShell = if ($versionFile) { (Get-Content -LiteralPath $versionFile.FullName -Raw).Trim() } else { '' }
    $recovery = Named $main '网站暂时打不开'
    Record 'website' ($loadedShell -eq $liveShell -and -not $recovery) "the installed program reported the live website ready (shell $loadedShell); offline page shown = $([bool]$recovery)"
    if ($loadedShell -ne $liveShell) { throw "The live website did not become ready in the installed program (last probe error: $script:probeError)" }

    # 4. Desktop commands in the title bar.
    $settingsButton = Until 30 { Named $main '桌面设置' }
    $dictation = Named $main 'Windows 听写'
    $widgetButton = Named $main '挂件'
    $legacy = Named $main '旧资料待处理'
    Record 'caption' ([bool]($settingsButton -and $dictation -and $widgetButton -and -not $legacy)) "title bar shows 挂件, 桌面设置 and Windows 听写; 旧资料待处理 shown = $([bool]$legacy)"

    # 5. Desktop settings: installed version and the website version read from the live page.
    if ($settingsButton) {
        Press $settingsButton
        $dialog = Until 20 { AppWindow '桌面设置' }
        if ($dialog) {
            $texts = @($dialog.FindAll($Scope::Descendants, (Is $AE::ControlTypeProperty $Types::Text)) | ForEach-Object { $_.Current.Name })
            $package = @($texts | Where-Object { $_ -like '安装包 *' })[0]
            $website = @($texts | Where-Object { $_ -like '当前网站版本 *' })[0]
            Record 'settings' ($package -like '安装包 3.7.0-preview*' -and $website -eq "当前网站版本 $liveShell") "桌面设置 shows '$package' and '$website'"
            $dialog.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
            Until 10 { -not (AppWindow '桌面设置') } | Out-Null
        } else { Record 'settings' $false '桌面设置 did not open' }
    }

    # 6. Widget: today's lists come from the live page through window.haoduoyuDesktop.
    $widget = AppWindow $WidgetTitle
    if (-not $widget -and $widgetButton) { Press $widgetButton; $widget = Until 30 { AppWindow $WidgetTitle } }
    $pendingBefore = $null
    if (-not $widget) { Record 'widget' $false 'the desktop widget did not open' }
    else {
        $beijing = [DateTime]::UtcNow.AddHours(8)
        $expectedDate = '{0}月{1}日 {2}' -f $beijing.Month, $beijing.Day, @('周日', '周一', '周二', '周三', '周四', '周五', '周六')[[int]$beijing.DayOfWeek]
        # 保存 is enabled only after today's to-dos were read through the website bridge.
        $save = Until 45 { $button = ById $widget 'SaveDraft'; if ($button -and $button.Current.IsEnabled) { $button } }
        $dateText = (ById $widget 'DateText').Current.Name
        $notice = ById $widget 'NoticeIcon'
        $noticeText = if (Shown $notice) { $notice.Current.Name } else { '' }
        $todoEmpty = Shown (ById $widget 'TodoEmpty')
        $pendingBefore = TabCount $widget 'TodoTab'
        $list = if (-not $save) { 'not read' } elseif ($todoEmpty) { 'empty' } else { 'has items' }
        Record 'widget-todos' ([bool]($save -and $dateText -eq $expectedDate -and -not $noticeText)) "widget read today's to-dos ($dateText, list $list) from the live page; warning icon shown = $([bool]$noticeText)"
        if ($noticeText) { Info "widget warning: $noticeText" }

        SelectTab $widget 'NoteTab'
        Start-Sleep -Seconds 2
        $notes = TabCount $widget 'NoteTab'
        if ($notes -gt 0) { Record 'widget-notes' $true "widget 碎碎念 tab read today's notes from the live page (count > 0)" }
        elseif (Shown (ById $widget 'NoteEmpty')) { Info "widget 碎碎念 tab shows 今天还没有碎碎念 (an empty day and a quiet read failure look the same)" }
        else { Info 'widget 碎碎念 tab state unclear' }
        SelectTab $widget 'TodoTab'
    }

    # 7. Today's page (每日待办) on the live website inside the installed program.
    $navigation = Until 60 { Inside $main (Both (Is $AE::ControlTypeProperty $Types::Hyperlink) (Is $AE::NameProperty '每日待办')) }
    if (-not $navigation) { Record 'today' $false "the website navigation 每日待办 was not exposed (last probe error: $script:probeError)" }
    else {
        $composer = (Both (Is $AE::ControlTypeProperty $Types::Edit) (Is $AE::NameProperty '今天想完成什么？'))
        try { Press $navigation } catch { Click $navigation }
        $found = Until 30 { Inside $main $composer }
        if (-not $found) { Click $navigation; $found = Until 30 { Inside $main $composer } }
        Record 'today' ([bool]$found) "opened 每日待办 for today on the live website; composer 今天想完成什么？ present = $([bool]$found)"
        if ($widget -and $null -ne $pendingBefore) {
            Start-Sleep -Seconds 8
            $pendingAfter = TabCount $widget 'TodoTab'
            if ($null -ne $pendingAfter) { Info "widget open to-do count change after opening today's page (the website's own daily carry): $($pendingAfter - $pendingBefore)" }
        }
    }

    # 8. Close: the host takes the page snapshot and flushDrafts through the bridge, then exits.
    $closing = [DateTime]::UtcNow
    try { $main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() } catch { Info "close request: $($_.Exception.GetType().Name)" }
    # Fixed titles of every dialog the close path can show instead of exiting.
    $closeDialogs = @('关窗草稿', '还有未保存的输入', '暂未关闭', '本机保存失败', '断网草稿尚未保存')
    $question = ''
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while (-not $script:app.HasExited -and [DateTime]::UtcNow -lt $deadline) {
        foreach ($title in $closeDialogs) { try { if (AppWindow $title) { $question = $title; break } } catch { } }
        if ($question) { break }
        Start-Sleep -Milliseconds 300
    }
    $elapsed = ([DateTime]::UtcNow - $closing).TotalSeconds
    $shown = if ($question) { $question } else { 'none' }
    Record 'close' ([bool]($script:app.HasExited -and -not $question)) ("closing the main window confirmed drafts through the website and exited in {0:N1} s; close dialog shown: {1}" -f $elapsed, $shown)
    $drafts = Join-Path $versionFile.DirectoryName '关窗草稿'
    $draftFiles = @(Get-ChildItem -LiteralPath $drafts -File -ErrorAction SilentlyContinue).Count
    Info "close drafts kept on this runner: $draftFiles"
}

try { Invoke-Smoke }
catch { Record 'error' $false $_.Exception.Message }
finally {
    if ($script:app -and -not $script:app.HasExited) { Stop-Process -Id $script:app.Id -Force -ErrorAction SilentlyContinue }
}

$lines = @('## 3.7.0-preview 线上只读冒烟', '', '| 检查 | 结果 | 说明 |', '| --- | --- | --- |')
foreach ($check in $checks) { $lines += "| $($check.Id) | $(if ($check.Ok) { '通过' } else { '未通过' }) | $($check.Text.Replace('|', '/')) |" }
if ($env:GITHUB_STEP_SUMMARY) { [IO.File]::AppendAllText($env:GITHUB_STEP_SUMMARY, ($lines -join "`n") + "`n", (New-Object Text.UTF8Encoding($false))) }
if (@($checks | Where-Object { -not $_.Ok }).Count) { exit 1 }
