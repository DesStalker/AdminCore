#requires -Version 5.1
# Dot-sourced by the authenticated test harness in the verified interactive Hyper-V guest.
Assert-Session
if ($env:COMPUTERNAME -cne 'AC-QA-W11' -or [Security.Principal.WindowsIdentity]::GetCurrent().Name -ine 'AC-QA-W11\qa-runner') {
    throw 'Requires the designated guest console.'
}
$scope='shellExtensions'
$headers['X-AdminCore-Desktop-Contract']='5'
$catalog=@(Api Get '/api/modules')
$versions=@{}
foreach ($entry in $catalog) { $versions[$entry.id]=$entry.version }
foreach ($required in 'tasks','notifications','shell-fixture') {
    if (!$versions.ContainsKey($required)) { throw "Required disposable QA module missing: $required" }
}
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
$subject='qa-bell-'+$RunId.ToString('N').Substring(0,8)
$base=@('tasks.view','tasks.create')
$all=@($base + @('notifications.view','shell-fixture.view'))
$null=Api Post '/api/admin/users' @{username=$subject;password=$samplePassword;displayName='QA · Центр сповіщень';permissions=$base}
$userCreated=$true
$userAuth='Bearer '+(Api Post '/api/auth/login' @{username=$subject;password=$samplePassword}).token
$adminAuth=$headers.Authorization
$start=[Diagnostics.ProcessStartInfo]::new()
$start.FileName=$Executable
$start.WorkingDirectory=[IO.Path]::GetDirectoryName($Executable)
$start.UseShellExecute=$false
$start.Arguments='--server '+$origin
$start.EnvironmentVariables['ADMINCORE_DESKTOP_DATA']=$privateProfile
$native=[Diagnostics.Process]::Start($start)
$null=Wait-For {SearchWindow Username} 'native login startup' 240
Set-Text Username $subject
Set-Text Password $samplePassword
Hit Login
$null=Wait-For {SearchWindow Home} 'authenticated native shell' 60
Resize-Shell 990 690
if (SearchWindow 'Extension-notifications.bell') { throw 'Unexpected unauthorized global trigger.' }
Hit 'Module-tasks'
$null=El TasksQuery
$null=Api Put ('/api/admin/users/'+$subject) @{permissions=$all}
Hit RefreshModules
$bell='Extension-notifications.bell'
$fixture='Extension-shell-fixture.status'
$null=El $bell
$null=El $fixture
if ((SearchWindow 'Module-notifications') -or (SearchWindow 'Module-shell-fixture')) { throw 'A toolbar-only module created a sidebar item.' }
Hit $fixture
Name-Has ShellFixtureStatus 'Лабораторія доступна'
Visible-Frame 'extensions-fixture.png'
Assert-Session
[Windows.Forms.SendKeys]::SendWait('{ESC}')
Record-Check 'native-extension-lifecycle' 'passed' 'The same signed-in native process received two independent global triggers after grants. The second package returned its own live status. Neither package appeared in the module menu.'
$main=Hwnd Home
$window=[Windows.Automation.AutomationElement]::FromHandle($main)
$winPattern=$window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
# Opening the real panel verifies the component is online before creating a business event.
Hit $bell
$null=El NotificationsReadAll
Assert-Session
[Windows.Forms.SendKeys]::SendWait('{ESC}')
Start-Sleep -Seconds 6
$winPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Minimized)
$taskId=(Invoke-ModuleAction $userAuth 'tasks' 'create' @{description='Перевірка доставки RC.4';priority='normal'}).id
$detail=Invoke-ModuleAction $adminAuth 'tasks' 'get' @{id=$taskId}
$null=Invoke-ModuleAction $adminAuth 'tasks' 'update' @{id=$taskId;revision=$detail.ticket.revision;assignee=$detail.ticket.assignee;status='in_progress'}
$item=Wait-For {
    $result=Invoke-ModuleAction $userAuth 'notifications' 'list' @{filter='personal';limit=100}
    $result.items | Where-Object { $_.source -ceq 'tasks' -and $_.kind -ceq 'started' -and $_.objectId -eq [string]$taskId }
} 'server delivery of this task transition' 100
$observed=Wait-For { Find-NativeToast $item.id $item.title } 'matching real toast in Windows notification history' 95
$record.windowsDelivery=[ordered]@{task=$taskId;message=$item.id;source=$item.source;kind=$item.kind;minimized=$true;os=$observed}
Record-Check 'task-native-toast' 'passed' ("Server task {0} -> inbox {1} -> Windows history tag {2} and matching localized title; Desktop minimized." -f $taskId,$item.id,$observed.tag)
# Photograph the native Windows notification center inside the disposable console.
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
    $image.Save((Join-Path $OutputDirectory 'extensions-toast.png'),[Drawing.Imaging.ImageFormat]::Png)
    $record.screenshots+=@('extensions-toast.png')
} finally {$graphics.Dispose();$image.Dispose()}
[Windows.Forms.SendKeys]::SendWait('{ESC}')
$winPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
[GuestDesktopProbe]::Place($main,$native.Id,990,690)
Hit $bell
$null=El ('NotificationRead-'+$item.id)
Visible-Frame 'extensions-activity.png'
Hit NotificationsHistory
$null=El ('NotificationRead-'+$item.id)
Take 'extensions-history.png' Home
Hit ('NotificationRead-'+$item.id)
$null=Wait-For {
    $result=Invoke-ModuleAction $userAuth 'notifications' 'list' @{filter='all'}
    $result.items | Where-Object { $_.id -ceq $item.id -and $_.read }
} 'read state saved by actual desktop'
Hit ('NotificationOpen-'+$item.id)
$null=El TasksTicketDescription
Hit Profile
Hit 'Extension-notifications.settings'
$null=El NotificationsWindowsMode
$null=Api Put ('/api/admin/users/'+$subject) @{permissions=$base}
Hit RefreshModules
$null=Wait-For {!(SearchWindow $bell) -and !(SearchWindow $fixture) -and !(SearchWindow 'NotificationsWindowsMode')} 'revoked trigger and active settings release'
Record-Check 'native-center' 'passed' 'Read state persisted on the server. The checked object opened from history. Losing access removed both independent triggers and the active extension settings.'
