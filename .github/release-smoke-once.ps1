$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$tree = [Windows.Automation.TreeScope]
$element = [Windows.Automation.AutomationElement]
$root = $element::RootElement

function Find-Control($parentElement, $property, $value, $scope) {
    $cond = New-Object Windows.Automation.PropertyCondition($property, $value)
    return $parentElement.FindFirst($scope, $cond)
}
function Wait-Control($description, [scriptblock]$lookup, $seconds=50) {
    $until = [DateTime]::UtcNow.AddSeconds($seconds)
    do {
        try { $item = & $lookup; if ($item -and $item.Current.IsEnabled) {return $item} } catch [Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 500
    } until ([DateTime]::UtcNow -gt $until)
    throw "Timeout at $description"
}
function NativeControl($parentElement, $name) {
    Find-Control $parentElement $element::AutomationIdProperty $name $tree::Descendants
}
$apps = @(Get-ChildItem "$env:LOCALAPPDATA/Programs/Haoduoyu/DesktopPreview" -Filter Haoduoyu.OriginalUi.exe -Recurse)
if ($apps.Count -ne 1) {throw 'Expected one installed preview'}
$app = Start-Process -FilePath $apps[0].FullName -PassThru
try {
    $main = Wait-Control 'main window' { Find-Control $root $element::ProcessIdProperty $app.Id $tree::Children }
    $today = Wait-Control 'website Today composer' {
        Find-Control $main $element::NameProperty '今天想完成什么？' $tree::Descendants
    }
    Write-Host 'PASS production Today composer rendered in installed application'
    $open = Wait-Control 'caption widget button' { Find-Control $main $element::NameProperty '挂件' $tree::Descendants }
    $win = Find-Control $root $element::NameProperty '好多鱼 · 桌面挂件' $tree::Children
    if (!$win) { $open.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle() }
    $win = Wait-Control 'native widget' { Find-Control $root $element::NameProperty '好多鱼 · 桌面挂件' $tree::Children }
    if ($win.Current.ProcessId -ne $app.Id) {throw 'Wrong widget process'}
    $tab = Wait-Control 'notes tab' { NativeControl $win 'NoteTab' }
    $tab.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $category = Wait-Control 'life category' { Find-Control $win $element::NameProperty '分类：生活' $tree::Descendants }
    $draft = Wait-Control 'native editor' { NativeControl $win 'DraftBox' }
    $value = $draft.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    if ($value.Current.Value) {throw 'The fresh widget has a draft'}
    $value.SetValue("Release 3.7 smoke $env:GITHUB_RUN_ID")
    $save = Wait-Control 'native Save' { NativeControl $win 'SaveDraft' }
    $save.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Write-Host 'Native widget save invoked once'
    $until = [DateTime]::UtcNow.AddSeconds(30)
    while ($value.Current.Value -and [DateTime]::UtcNow -lt $until) { Start-Sleep -Milliseconds 500 }
    if ($value.Current.Value) {throw 'Widget did not acknowledge the save'}
    Write-Host 'PASS native widget accepted Save and cleared editor'
} finally {
    Stop-Process -Id $app.Id -ErrorAction SilentlyContinue
}
