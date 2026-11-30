#requires -Version 5.1
Assert-Session
function Invoke-ModuleAction($token,$module,$action,$data) {
    $headers=$headers.Clone()
    $headers.Authorization=$token
    $headers['X-AdminCore-Module-Version']=$versions[$module]
    Api Post ("/api/modules/{0}/actions/{1}" -f $module,$action) $data
}
function Visible-Frame($file) {
    Assert-Session
    Start-Sleep -Milliseconds 300
    [GuestDesktopProbe]::CaptureVisible((Hwnd Home),$native.Id,$sessionId,(Join-Path $OutputDirectory $file))
    $record.screenshots+=@($file)
}
function Toast-Key([string]$value) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try { ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($value))).Replace('-','').Substring(0,16)).ToLowerInvariant() }
    finally { $sha.Dispose() }
}
function Find-NativeToast($expectedId,$expectedTitle) {
    $tag=Toast-Key $expectedId
    $group=Toast-Key 'notifications'
    $registration='HKCU:\Software\Classes\AppUserModelId'
    if (!(Test-Path -LiteralPath $registration)) { return }
    foreach ($key in Get-ChildItem -LiteralPath $registration) {
        try {
            $history=[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime]::History
            foreach ($toast in $history.GetHistory($key.PSChildName)) {
                if ($toast.Tag -ceq $tag -and $toast.Group -ceq $group -and $toast.Content.GetXml().Contains($expectedTitle)) {
                    return [pscustomobject]@{app=$key.PSChildName;tag=$tag;group=$group;title=$expectedTitle}
                }
            }
        } catch { }
    }
}

function Capture-WindowsCenter([string]$file) {
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class QaNotificationKeys {
    [DllImport("user32")] static extern void keybd_event(byte vk, byte scan, uint flags, System.UIntPtr extra);
    public static void ToggleCenter() {
        keybd_event(0x5B,0,0,System.UIntPtr.Zero); keybd_event(0x4E,0,0,System.UIntPtr.Zero);
        keybd_event(0x4E,0,2,System.UIntPtr.Zero); keybd_event(0x5B,0,2,System.UIntPtr.Zero);
    }
}
'@
Assert-Session
[QaNotificationKeys]::ToggleCenter()
Start-Sleep -Milliseconds 1300
$rect=[Windows.Forms.Screen]::PrimaryScreen.Bounds
$image=[Drawing.Bitmap]::new($rect.Width,$rect.Height)
$graphics=[Drawing.Graphics]::FromImage($image)
try {
    Assert-Session
    $graphics.CopyFromScreen($rect.Location,[Drawing.Point]::Empty,$rect.Size)
    $image.Save((Join-Path $OutputDirectory $file),[Drawing.Imaging.ImageFormat]::Png)
    $record.screenshots+=@($file)
} finally {$graphics.Dispose();$image.Dispose()}
[Windows.Forms.SendKeys]::SendWait('{ESC}')
}
