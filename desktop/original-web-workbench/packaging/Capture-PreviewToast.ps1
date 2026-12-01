param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
$result='Windows did not expose an interactive notification surface.'
try {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
    $null=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]
    $null=[Windows.UI.Notifications.ToastNotification,Windows.UI.Notifications,ContentType=WindowsRuntime]
    $null=[Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom.XmlDocument,ContentType=WindowsRuntime]
    $doc=New-Object Windows.Data.Xml.Dom.XmlDocument
    $raw=[IO.File]::ReadAllText((Join-Path $Evidence 'toast.xml'))
    $doc.LoadXml($raw)
    $sample=([xml]$raw).toast.visual.binding.text[1]
    $toast=[Windows.UI.Notifications.ToastNotification]::new($doc)
    $notifier=[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('HaoduoyuDesktopPreview')
    $notifier.Show($toast)
    $result="Windows accepted the synthetic toast. Notification setting: $($notifier.Setting). No visible notification surface was captured."
    for($i=0;$i -lt 6;$i++){
        Start-Sleep -Milliseconds 400
        $root=[System.Windows.Automation.AutomationElement]::RootElement
        $condition=New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty,[string]$sample)
        $hit=$null
        $shells=@(Get-Process ShellExperienceHost,ShellHost,StartMenuExperienceHost,explorer -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
        foreach($window in $root.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.Condition]::TrueCondition)){
            if($shells -notcontains $window.Current.ProcessId){continue}
            $hit=$window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
            if($hit){break}
        }
        if(!$hit){continue}
        $target=$hit
        while($target){
            $rect=$target.Current.BoundingRectangle
            if($rect.Width -ge 280 -and $rect.Width -le 600 -and $rect.Height -ge 90 -and $rect.Height -le 400){break}
            $target=[System.Windows.Automation.TreeWalker]::RawViewWalker.GetParent($target)
        }
        if(!$target){continue}
        $bmp=New-Object Drawing.Bitmap([int]$rect.Width,[int]$rect.Height)
        $g=[Drawing.Graphics]::FromImage($bmp)
        try {
            $g.CopyFromScreen([int]$rect.X,[int]$rect.Y,0,0,$bmp.Size)
            $bmp.Save((Join-Path $Evidence 'toast.png'))
        } finally {$g.Dispose();$bmp.Dispose()}
        $result='Actual Windows shell notification captured as toast.png.'
        break
    }
} catch {$result='Unavailable on this runner: '+$_.Exception.Message}
$result | Set-Content (Join-Path $Evidence 'toast-result.txt')
Write-Host $result
