# Run while the upgraded preview shortcut is registered. The installed widget supplied this toast.
param([Parameter(Mandatory)][string]$Evidence, [Parameter(Mandatory)][string]$WidgetEvidence)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class NotificationCenterKeys {
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    public static void Show() {
        keybd_event(0x5B,0,0,UIntPtr.Zero); keybd_event(0x4E,0,0,UIntPtr.Zero);
        keybd_event(0x4E,0,2,UIntPtr.Zero); keybd_event(0x5B,0,2,UIntPtr.Zero);
    }
}
'@
function Screenshot($file) {
    $screen=[Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bitmap=New-Object Drawing.Bitmap($screen.Width,$screen.Height)
    $graphics=[Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($screen.Location,[Drawing.Point]::Empty,$screen.Size)
        $bitmap.Save((Join-Path $Evidence $file))
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}
$null=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]
$null=[Windows.UI.Notifications.ToastNotification,Windows.UI.Notifications,ContentType=WindowsRuntime]
$null=[Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom.XmlDocument,ContentType=WindowsRuntime]
$xml=New-Object Windows.Data.Xml.Dom.XmlDocument
$xml.LoadXml([IO.File]::ReadAllText((Join-Path $WidgetEvidence 'focus-dark-toast.xml')))
$toast=[Windows.UI.Notifications.ToastNotification]::new($xml)
$toast.Tag='widget-focus'
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('HaoduoyuDesktopPreview').Show($toast)
Start-Sleep -Milliseconds 1000
Screenshot 'focus-shell-banner.png'
[NotificationCenterKeys]::Show()
Start-Sleep -Milliseconds 1200
Screenshot 'focus-shell-center.png'
[Windows.Forms.SendKeys]::SendWait('{ESC}')
