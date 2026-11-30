#requires -Version 5.1
# Runs only inside the isolated, interactive console checked by Test-AdminEditors.ps1.
Assert-Session
. (Join-Path $PSScriptRoot 'NotificationProbe.ps1')
$scope='unreadPopover'
$headers['X-AdminCore-Desktop-Contract']='5'
$versions=@{}
foreach ($module in (Api Get '/api/modules')) { $versions[$module.id]=$module.version }
if ($versions['tasks'] -ne '1.4.1' -or $versions['notifications'] -ne '1.0.1') { throw 'Unexpected RC.4.1 module versions.' }
$subject='qa-bell-'+$RunId.ToString('N').Substring(0,8)
$worker=@('tasks.view','tasks.manage')
$account=Api Post '/api/admin/users' @{username=$subject;password=$samplePassword;displayName='Марія Коваль';permissions=$worker}
$userCreated=$true
if ($account.permissions -notcontains 'notifications.view') {throw 'The new technician did not receive the standard inbox grant.'}
$userAuth='Bearer '+(Api Post '/api/auth/login' @{username=$subject;password=$samplePassword}).token
$adminAuth=$headers.Authorization
$settings=Invoke-ModuleAction $adminAuth tasks assignment-settings @{}
if($settings.mode -ne 'manual'){throw 'This scenario requires manual assignment on the disposable server.'}
function Feed($filter) {
    Invoke-ModuleAction $userAuth notifications list @{filter=$filter;limit=100}
}
function TicketEvent($id,$kind) {
    Wait-For { (Feed 'all').items | Where-Object { $_.kind -ceq $kind -and $_.objectId -eq [string]$id } | Select-Object -First 1 } "delivery of $kind for ticket $id" 90
}
function ChangeTicket($id,$status,$assignee) {
    $current=(Invoke-ModuleAction $adminAuth tasks get @{id=$id}).ticket
    $null=Invoke-ModuleAction $adminAuth tasks update @{id=$id;revision=$current.revision;status=$status;assignee=$assignee}
}
function CreateTicket($description) {
    (Invoke-ModuleAction $adminAuth tasks create @{description=$description;priority='normal'}).id
}
function CommentOnTicket($id,$message) {
    $revision=(Invoke-ModuleAction $adminAuth tasks get @{id=$id}).ticket.revision
    $null=Invoke-ModuleAction $adminAuth tasks comment @{id=$id;revision=$revision;text=$message}
}
function FindLabel($label) {
    Assert-Session
    $process=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$native.Id)
    $condition=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,$label)
    foreach($top in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$process)) {
        $found=$top.FindFirst($desc,$condition)
        if($found){return $found}
    }
}
function UnreadCount($id) {
    $element=SearchWindow $id
    if($element -and $element.Current.Name -match '^(?:Непрочитаних:\s*)?(\d+)$') {
        return [int]$Matches[1]
    }
    return -1
}
function VerifyEmpty {
    $null=Wait-For {FindLabel 'Немає нових сповіщень'} 'empty unread popover'
    if((El NotificationsReadAll).Current.IsEnabled){throw 'Read-all should be disabled for an empty feed.'}
    $null=El NotificationsHistory
}
function VerifyCompact {
    foreach($control in 'NotificationsFilter','NotificationsPreferences','NotificationsPrevious','NotificationsNext') {
        if(SearchWindow $control){throw "Unexpected compact popover control $control"}
    }
    $null=El NotificationsClose
    $null=El NotificationsHistory
}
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
$bell='Extension-notifications.bell'
Hit 'Module-tasks'
Hit $bell
VerifyCompact
if((Feed 'unread').unread){Hit NotificationsReadAll}
VerifyEmpty
Visible-Frame 'unread-empty.png'
Hit NotificationsClose
$null=Wait-For {!(SearchWindow NotificationsClose)} 'dismiss through accessible close control'
$main=Hwnd Home
$window=[Windows.Automation.AutomationElement]::FromHandle($main)
$winPattern=$window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
Start-Sleep -Seconds 6
$winPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Minimized)
$ticket=CreateTicket 'Перевірити друк у навчальній лабораторії'
$item=TicketEvent $ticket 'created_unassigned'
if (!$item.personal -or $item.importance -cne 'normal' -or $item.title -cne 'Нова заявка потребує опрацювання') {throw 'Wrong inbox event classification or title.'}
$observed=Wait-For { Find-NativeToast $item.id $item.title } 'matching created_unassigned Windows notification' 100
$record.windowsDelivery=[ordered]@{task=$ticket;message=$item.id;source=$item.source;kind=$item.kind;minimized=$true;os=$observed}
Capture-WindowsCenter 'unread-toast.png'
Record-Check 'created-unassigned-toast' 'passed' ("Task {0}, inbox {1}, matching WinRT tag {2} in minimized Desktop." -f $ticket,$item.id,$observed.tag)
$winPattern.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
[GuestDesktopProbe]::Place($main,$native.Id,990,690)
[GuestDesktopProbe]::ActivateTitleBar($main,$native.Id,$sessionId)
ChangeTicket $ticket 'in_progress' $subject
CommentOnTicket $ticket 'Уточнено місце розташування пристрою.'
$comment=TicketEvent $ticket 'commented'
$assigned=TicketEvent $ticket 'assigned'
Hit $bell
$null=El ('NotificationRead-'+$comment.id)
$null=El ('NotificationRead-'+$item.id)
VerifyCompact
$null=Wait-For {
    $count=UnreadCount NotificationsUnreadCount
    $count -ge 0 -and (UnreadCount NotificationBadge) -eq $count
} 'toolbar and panel unread counters agree'
Visible-Frame 'unread-light.png'
Hit NotificationsClose
Hit Profile
Select-Tab ThemeDark
Hit 'Module-tasks'
Resize-Shell 800 610
Hit $bell
$null=El ('NotificationRead-'+$item.id)
Visible-Frame 'unread-dark.png'
Hit ('NotificationRead-'+$item.id)
$null=Wait-For { (!(SearchWindow ('NotificationRead-'+$item.id))) -and ((Feed 'all').items | Where-Object { $_.id -ceq $item.id -and $_.read }) } 'single confirmed read with no navigation'
$null=El NotificationsClose
if((Feed 'unread').items | Where-Object id -ceq $item.id){throw 'Read item remained unread on the server.'}
Hit ('NotificationOpen-'+$comment.id)
$null=El TasksTicketDescription
$null=Wait-For { !(SearchWindow NotificationsClose) -and ((Feed 'all').items | Where-Object { $_.id -ceq $comment.id -and $_.read }) } 'message opens authorized ticket and is read'
Record-Check 'separate-read-and-open' 'passed' 'The individual check read the row and kept the popover open. The separate message action navigated to the authorized ticket.'
# The oldest unread must remain reachable by scrolling past the first page.
$beforeComments=(Feed 'unread').unread
foreach($number in 1..27){CommentOnTicket $ticket ("Уточнення тестового сценарію " + $number)}
$null=Wait-For { (Feed 'unread').unread -eq ($beforeComments+27) } 'real long inbox' 90
Hit $bell
$null=Wait-For {
    (UnreadCount NotificationsUnreadCount) -eq (Feed 'unread').unread
} 'visible count matches the authorized unread feed'
$scroll=(El NotificationsUnreadList).GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
$null=Wait-For {
    if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,100)}
    $oldest=SearchWindow ('NotificationRead-'+$assigned.id)
    $oldest -and !$oldest.Current.IsOffscreen
} 'reach older unread item beyond first page' 45
Hit NotificationsReadAll
VerifyEmpty
if ((Feed 'unread').unread -ne 0) {throw 'Mark-all did not clear unread items.'}
Hit NotificationsHistory
$null=El NotificationsFilter
$null=El NotificationsNext
Hit NotificationsNext
$null=Wait-For { (SearchWindow ('NotificationOpen-'+$item.id)) -or (SearchWindow NotificationsPrevious) } 'history pagination'
if(!(SearchWindow ('NotificationOpen-'+$item.id))){Hit NotificationsNext}
$null=El ('NotificationOpen-'+$item.id)
if(SearchWindow ('NotificationRead-'+$item.id)){throw 'History displayed an already read item as unread.'}
Visible-Frame 'unread-history.png'
Record-Check 'unread-popover' 'passed' 'Both themes, long-list scrolling, single read, opening a ticket, mark-all, empty state, and the read record in paginated history were verified.'
Hit Profile
Hit 'Extension-notifications.settings'
$null=El NotificationsWindowsMode
[GuestDesktopProbe]::ActivateTitleBar((Hwnd Home),$native.Id,$sessionId)
CommentOnTicket $ticket 'Перевірено маршрутизацію друку.'
$keyboardItem=Wait-For {
    $pending=(Feed 'unread').items
    if(@($pending).Count -eq 1 -and $pending[0].kind -ceq 'commented'){return $pending[0]}
} 'one real event for the keyboard scenario' 60
Focus-GuestField $bell
Assert-Session
[Windows.Forms.SendKeys]::SendWait('{ENTER}')
$null=El ('NotificationRead-'+$keyboardItem.id)
# Windows UI Automation exposes the popup's native proxy as its focused element.
# Starting on Close, one row has two tab stops: open the object, then mark it read.
# Verify the keyboard result using its exact server id and the unchanged workspace.
[Windows.Forms.SendKeys]::SendWait('{TAB}')
[Windows.Forms.SendKeys]::SendWait('{TAB}')
[Windows.Forms.SendKeys]::SendWait(' ')
$null=Wait-For { (Feed 'all').items | Where-Object { $_.id -ceq $keyboardItem.id -and $_.read } } 'real keyboard-only individual write' 15
VerifyEmpty
$null=El NotificationsWindowsMode
[Windows.Forms.SendKeys]::SendWait('{ESC}')
$null=Wait-For {!(SearchWindow NotificationsClose)} 'keyboard dismissal'
Record-Check 'keyboard-popover' 'passed' 'Opened with Enter, used Tab and Space to mark the single real event read, confirmed its UUID on the server and closed with Escape in the guest interactive session.'
Record-Check 'profile-preferences' 'passed' 'The module settings opened in the profile.'
