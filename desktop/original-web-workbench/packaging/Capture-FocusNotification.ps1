# Capture the installed product's notification in the actual interactive Windows shell.
param([Parameter(Mandatory)][string]$Evidence, [Parameter(Mandatory)][string]$WidgetEvidence,[switch]$RecorderQuota)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing,UIAutomationClient,UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class NotificationCenterMouse {
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags,int dx,int dy,uint data,UIntPtr extra);
    public static void Click(int x,int y) {
        SetCursorPos(x,y); mouse_event(2,0,0,0,UIntPtr.Zero); mouse_event(4,0,0,0,UIntPtr.Zero);
    }
}
'@
$screen=[Windows.Forms.Screen]::PrimaryScreen.Bounds
function Screenshot($file, $rect) {
    $bitmap=New-Object Drawing.Bitmap([int]$rect.Width,[int]$rect.Height)
    $graphics=[Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen([int]$rect.X,[int]$rect.Y,0,0,$bitmap.Size)
        $bitmap.Save((Join-Path $Evidence $file))
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}
$null=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]
$null=[Windows.UI.Notifications.ToastNotification,Windows.UI.Notifications,ContentType=WindowsRuntime]
$null=[Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom.XmlDocument,ContentType=WindowsRuntime]
$prefix=if($RecorderQuota){'quota'}else{'focus'}
$source=if($RecorderQuota){'quota-toast.xml'}else{'focus-dark-toast.xml'}
$raw=[IO.File]::ReadAllText((Join-Path $WidgetEvidence $source))
$xml=New-Object Windows.Data.Xml.Dom.XmlDocument
$xml.LoadXml($raw)
$title=[string]([xml]$raw).toast.visual.binding.text[0]
$toast=[Windows.UI.Notifications.ToastNotification]::new($xml)
$toast.Tag=if($RecorderQuota){'recorder-keys'}else{'widget-focus'}
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('HaoduoyuDesktopPreview').Show($toast)
function Capture-VisibleCard {
    $root=[Windows.Automation.AutomationElement]::RootElement
    $condition=New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty,$title)
    foreach($window in $root.FindAll([Windows.Automation.TreeScope]::Children,[Windows.Automation.Condition]::TrueCondition)){
        $process=Get-Process -Id $window.Current.ProcessId -ErrorAction SilentlyContinue
        if($process.ProcessName -notin @('explorer','ShellHost','ShellExperienceHost','StartMenuExperienceHost')) {continue}
        $node=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
        while($node){
            $rect=$node.Current.BoundingRectangle
            if(!$node.Current.IsOffscreen -and $rect.Width -ge 280 -and $rect.Width -le 610 -and $rect.Height -ge 84 -and $rect.Height -lt 420){
                Screenshot "$prefix-shell-notification.png" $rect
                return $true
            }
            $node=[Windows.Automation.TreeWalker]::RawViewWalker.GetParent($node)
        }
    }
    return $false
}
Start-Sleep -Milliseconds 900
if(Capture-VisibleCard){return}
# Server runners often silence banners. Click the taskbar date/time to open notification history.
[NotificationCenterMouse]::Click($screen.Right-53,$screen.Bottom-22)
Start-Sleep -Seconds 2
if(!(Capture-VisibleCard)){
    # Some shell versions expose the notification as a single accessible node.
    # Save just the notification-center side of the screen for visual inspection.
    $panel=New-Object Drawing.Rectangle(($screen.Right-400),0,400,($screen.Height-48))
    Screenshot "$prefix-shell-inspect.png" $panel
}
[Windows.Forms.SendKeys]::SendWait('{ESC}')
