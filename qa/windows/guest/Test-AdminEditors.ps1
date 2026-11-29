#requires -Version 5.1
# Executed by Test-Desktop.ps1 after its guest identity and interactive console checks.
[CmdletBinding()]
param([guid]$RunId,[string]$Executable,[string]$OutputDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
if ($env:COMPUTERNAME -cne 'AC-QA-W11' -or $null -eq ('GuestDesktopProbe' -as [type]) -or
    [Security.Principal.WindowsIdentity]::GetCurrent().Name -ine 'AC-QA-W11\qa-runner') {
    throw 'Run this test from the verified Hyper-V guest runner.'
}
Assert-Session
$server=[uri][IO.File]::ReadAllText((Join-Path $PSScriptRoot 'test-server.txt'))
$gateway=@([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
    Where-Object OperationalStatus -eq Up | ForEach-Object {
        foreach ($route in $_.GetIPProperties().GatewayAddresses) { $route.Address.ToString() }
    })
if ($server.Host -notin $gateway -or $server.Scheme -ne 'http' -or $server.Port -lt 1024) { throw 'Unexpected disposable API endpoint.' }
$admin=Import-Clixml -LiteralPath (Join-Path $PSScriptRoot 'test-admin.xml')
if ($admin.UserName -notmatch '^qa-[a-z0-9._-]+$') { throw 'Expected an isolated QA account.' }
Add-Type -Path (Join-Path $PSScriptRoot 'QAApiRelay.cs')
$relay=[QaApiRelay]::new($server.Host,$server.Port)
$origin=$relay.Origin
$headers=@{'X-AdminCore-Api'='2'}
$ae=[Windows.Automation.AutomationElement]
$desc=[Windows.Automation.TreeScope]::Descendants
$native=$null
$userCreated=$false
$group=$null
$subject='qa-card-'+$RunId.ToString('N').Substring(0,8)
$samplePassword=[guid]::NewGuid().ToString('N')
$privateProfile=Join-Path $env:TEMP ('AdminCore-QA-Editor-'+$RunId.ToString('D'))
function Api($method,$path,$body) {
    $request=@{Method=$method;Uri=($origin+$path);Headers=$headers;UseBasicParsing=$true;TimeoutSec=20;ErrorAction='Stop'}
    if ($null -ne $body) {
        $request.ContentType='application/json; charset=utf-8'
        $request.Body=[Text.Encoding]::UTF8.GetBytes(($body|ConvertTo-Json -Compress -Depth 6))
    }
    $response=Invoke-WebRequest @request
    if ($response.Content) { return ($response.Content|ConvertFrom-Json) }
}
function SearchWindow($key,$topOnly=$false) {
    Assert-Session
    $processCondition=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$native.Id)
    $controlCondition=[Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty,$key)
    foreach ($top in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$processCondition)) {
        try {
            $found=$top.FindFirst($desc,$controlCondition)
            if ($found) { if ($topOnly) {return $top};return $found }
        } catch [Windows.Automation.ElementNotAvailableException] {}
    }
}
function Wait-For([scriptblock]$check,[string]$label,[int]$seconds=15) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        Assert-Session
        if ($native.HasExited) {throw "Test application closed during $label."}
        try { $v=& $check; if ($v) {return $v} } catch [Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 100
    } while ($timer.Elapsed.TotalSeconds -lt $seconds)
    throw "Timed out waiting for $label."
}
function El($key){Wait-For {SearchWindow $key} $key}
function Hit($key){(El $key).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Toggle($key){(El $key).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()}
function Select-Tab($key){(El $key).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()}
function Set-Text($key,$value){(El $key).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function Read-Text($key){(El $key).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value}
function Name-Has($key,$value) {
    $null=Wait-For { $e=SearchWindow $key; $e -and $e.Current.Name.Contains($value) } "visible label $key"
}
function No-Marker($key) {
    $null=Wait-For { $e=SearchWindow $key; !$e -or !$e.Current.Name } "cleared $key"
}
function Count($prefix,$expected) {
    $null=Wait-For {
        $e=SearchWindow ($prefix+'Pending')
        $save=SearchWindow ($prefix+'Save')
        $e -and $save -and $e.Current.Name -ne 'Виконання…' -and ($save.Current.IsEnabled -eq ($expected -gt 0)) -and
            ($expected -eq 0 -or $e.Current.Name -eq "Незбережені зміни: $expected")
    } "$prefix unsaved count $expected"
}
function Hwnd($key) {
    if ($key -like 'AdminGuard*') {
        $button=(El $key).Current.BoundingRectangle
        $native.Refresh()
        return [GuestDesktopProbe]::DialogAt([int]($button.Left+$button.Width/2),[int]($button.Top+$button.Height/2),$native.Id,$native.MainWindowHandle)
    }
    $root=Wait-For {SearchWindow $key $true} "window containing $key"
    [IntPtr]$root.Current.NativeWindowHandle
}
function Take($file,$key) {
    $handle=Hwnd $key
    Assert-Session
    Start-Sleep -Milliseconds 280
    [void][GuestDesktopProbe]::Capture($handle,$native.Id,(Join-Path $OutputDirectory $file))
    $record.screenshots+=@($file)
}
function Resize-Shell($width,$height) {
    [GuestDesktopProbe]::Place((Hwnd Home),$native.Id,$width,$height)
    Start-Sleep -Milliseconds 350
}
function Choose-Subject {
    Set-Text AdminUserSearch $subject
    $list=El AdminUserChoice
    $type=[Windows.Automation.PropertyCondition]::new($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
    $item=Wait-For {$items=$list.FindAll($desc,$type); if ($items.Count -eq 1) {return $items[0]}} 'isolated test user'
    $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Hit AdminUserProfileTab
    $null=Wait-For {(Read-Text AdminUserLogin) -eq $subject} 'selected user'
}
function Hide-Entry {
    $combo=El 'FeatureChoice-tasks.create-entry'
    $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $byName=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,'Приховати')
    $byPid=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$native.Id)
    $choice=Wait-For {foreach ($top in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$byPid)) {
        foreach ($item in $top.FindAll($desc,$byName)) { if ($item.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem) {return $item} }
    }} 'visibility option'
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Snapshot-User { Api Get '/api/admin/users' | Where-Object username -eq $subject }
function Confirm-Profile($width,$height) {
    Resize-Shell $width $height
    $light=(El ThemeLight).Current.BoundingRectangle
    $dark=(El ThemeDark).Current.BoundingRectangle
    if ($light.Width -lt 80 -or $dark.Width -lt 80 -or $light.IntersectsWith($dark) -or $light.Y -ne $dark.Y) {throw 'Overlapping or clipped native appearance tiles.'}
    Take ("editor-profile-{0}x{1}.png" -f $width,$height) ThemeLight
    Record-Check 'profile-frame' 'passed' ("Captured {0}x{1} profile; native theme tile widths {2} / {3}." -f $width,$height,$light.Width,$dark.Width)
}
try {
    $headers.Authorization='Bearer '+(Api Post '/api/auth/login' @{username=$admin.UserName;password=$admin.GetNetworkCredential().Password}).token
    $group=Api Post '/api/admin/groups' @{name=('Лабораторія '+$RunId.ToString('N').Substring(0,6));color='#316B96';permissions=@('tasks.view')}
    $null=Api Post '/api/admin/users' @{username=$subject;password=[guid]::NewGuid().ToString('N');displayName='Навчальний профіль';contact='Початковий контакт';
        permissions=@('tasks.view');groupIds=@($group.id)}
    $userCreated=$true
    Record-Check 'isolated-api' 'passed' 'Authenticated to the isolated installation and created a unique synthetic group and user for this run.'
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.FileName=$Executable
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($Executable)
    $start.UseShellExecute=$false
    $start.Arguments='--server '+$origin
    $start.EnvironmentVariables['ADMINCORE_DESKTOP_DATA']=$privateProfile
    $native=[Diagnostics.Process]::Start($start)
    $null=Wait-For {SearchWindow Username} 'native login startup' 240
    Set-Text Username $admin.UserName
    Set-Text Password $admin.GetNetworkCredential().Password
    Hit Login
    $null=Wait-For {SearchWindow Home} 'authenticated native shell' 60
    Hit Profile
    Confirm-Profile 990 690
    Confirm-Profile 750 610
    Record-Check 'authenticated-login' 'passed' 'Native sign-in reached the profile of a disposable administrator on the isolated real API.'
    Resize-Shell 1000 716
    Hit Admin
    Choose-Subject
    Count AdminUser 0
    $footer=(El AdminUserSave).Current.BoundingRectangle
    Hit AdminUserPermissionsTab
    No-Marker 'Changed-AdminGrant-tasks.view'
    Toggle 'AdminGrant-tasks.view'
    Count AdminUser 1
    Name-Has 'Changed-AdminGrant-tasks.view' '→'
    Name-Has 'Effective-tasks.view' $group.name
    Name-Has 'Effective-tasks.view' ('Після збереження: Надано · '+$group.name)
    Toggle 'AdminGrant-tasks.create'
    Count AdminUser 2
    Name-Has 'Changed-AdminGrant-tasks.create' '→'
    Toggle 'AdminGrant-tasks.create'
    Count AdminUser 1
    No-Marker 'Changed-AdminGrant-tasks.create'
    Toggle 'AdminGrant-tasks.create'
    Take 'editor-grants.png' AdminUserSave
    Hit AdminUserProfileTab
    Set-Text AdminUserContact 'Контакт QA'
    Count AdminUser 3
    Name-Has 'Changed-AdminUserContact' 'Початковий контакт → Контакт QA'
    Hit AdminUserVisibilityTab
    Hide-Entry
    Count AdminUser 4
    Name-Has 'Changed-FeatureChoice-tasks.create-entry' 'Приховати'
    foreach ($tab in 'Profile','Permissions','Visibility') {
        Hit ('AdminUser'+$tab+'Tab')
        $now=(El AdminUserSave).Current.BoundingRectangle
        if ([math]::Abs($footer.Top-$now.Top) -gt 2 -or $now.Height -ne $footer.Height){throw 'The save footer moved between tabs.'}
    }
    Hit Home
    $null=El AdminGuardStay
    Name-Has AdminGuardCount '4'
    foreach ($action in 'AdminGuardStay','AdminGuardDiscard','AdminGuardSave','AdminGuardDetails') {
        if (!(El $action).Current.IsKeyboardFocusable) {throw "Native modal action cannot receive keyboard focus: $action."}
    }
    No-Marker 'AdminGuardDiff-AdminUserContact'
    Take 'editor-collapsed.png' AdminGuardStay
    Hit AdminGuardDetails
    Name-Has 'AdminGuardDiff-AdminUserContact' 'Початковий контакт → Контакт QA'
    Name-Has 'AdminGuardContext-AdminGrant-tasks.view' $group.name
    Name-Has 'AdminGuardDiff-FeatureChoice-tasks.create-entry' 'Приховати'
    Take 'editor-expanded.png' AdminGuardSave
    $listScroll=$null
    if ((El AdminGuardList).TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$listScroll) -and $listScroll.Current.VerticallyScrollable) {
        $before=(El AdminGuardSave).Current.BoundingRectangle
        $listScroll.SetScrollPercent(-1,100)
        $null=Wait-For {$listScroll.Current.VerticalScrollPercent -gt 95} 'scrolling modal detail list'
        if ([Math]::Abs((El AdminGuardSave).Current.BoundingRectangle.Top-$before.Top) -gt 2) {throw 'Dialog action moved when scrolling differences.'}
        $listScroll.SetScrollPercent(-1,0)
        Record-Check 'scrolling-dialog' 'passed' 'Scrolled the differences to the last row with fixed modal actions.'
    }
    Hit AdminGuardStay
    Count AdminUser 4
    Select-Tab AdminGroupsTab
    Hit AdminGuardSave
    $null=El AdminGroupSave
    $saved=Snapshot-User
    if ($saved.contact -ne 'Контакт QA' -or $saved.permissions -contains 'tasks.view' -or $saved.permissions -notcontains 'tasks.create' -or
        $saved.effectivePermissions -notcontains 'tasks.view' -or $saved.featureVisibility.'tasks.create-entry' -ne $false) {
        throw 'The retained group grant or confirmed user values did not match the API.'
    }
    Record-Check 'direct-and-effective' 'passed' 'Revocation of a direct grant retained actual access from the group. New direct grant, contact and visibility were read back from PostgreSQL via API.'
    Record-Check 'dialog-and-footer' 'passed' 'Four pending parameters survived tab navigation and Stay. Reverting one toggle cleared only its marker. Stable footer coordinates; collapsed and expanded dialog, then Save and continue.'
    Hit ('AdminGroup-'+$group.id)
    Hit AdminGroupProfileTab
    Set-Text AdminGroupName 'Тестова група'
    Name-Has Changed-AdminGroupName $group.name
    Hit AdminGroupPermissionsTab
    Toggle 'GroupGrant-tasks.create'
    Count AdminGroup 2
    Name-Has 'Changed-GroupGrant-tasks.create' '→'
    Hit Home
    Hit AdminGuardDiscard
    if ((Api Get '/api/admin/groups'|Where-Object id -eq $group.id).name -ne $group.name) {throw 'Discard modified the group on the server.'}
    Hit Profile
    Select-Tab ThemeDark
    Confirm-Profile 1000 716
    Take 'editor-profile-dark.png' ThemeDark
    Hit Admin
    Select-Tab AdminGroupsTab
    Hit ('AdminGroup-'+$group.id)
    Hit AdminGroupProfileTab
    Resize-Shell 650 540
    Set-Text AdminGroupName 'Навчальна група'
    Hit AdminGroupPermissionsTab
    Toggle 'GroupGrant-tasks.create'
    Hit Home
    Hit AdminGuardDetails
    Name-Has 'AdminGuardDiff-AdminGroupName' 'Навчальна група'
    Name-Has 'AdminGuardDiff-GroupGrant-tasks.create' '→'
    $top=$ae::FromHandle((Hwnd AdminGuardStay))
    $buttons=@('AdminGuardStay','AdminGuardDiscard','AdminGuardSave')|ForEach-Object {(El $_).Current.BoundingRectangle}
    foreach($b in $buttons){if(!$top.Current.BoundingRectangle.Contains($b)){throw 'Clipped dialog action in narrow native window.'}}
    Take 'editor-group-dark.png' AdminGuardSave
    Hit AdminGuardSave
    $null=El Home
    $updatedGroup=Api Get '/api/admin/groups'|Where-Object id -eq $group.id
    if ($updatedGroup.name -ne 'Навчальна група' -or $updatedGroup.permissions -notcontains 'tasks.create') {throw 'Group save was not confirmed.'}
    Resize-Shell 1000 716
    Record-Check 'group-editing' 'passed' 'Group name and permission markers, discard, save, expanded narrow dark dialog and visible actions verified.'
    Hit Admin
    Select-Tab AdminUsersTab
    Choose-Subject
    Hit ('MemberRemove-'+$group.id)
    Name-Has Changed-Membership 'Без груп'
    Toggle AdminUserIsAdmin
    Set-Text AdminUserPassword $samplePassword
    Count AdminUser 3
    Hit AdminUserPermissionsTab
    Name-Has 'Effective-tasks.view' 'адміністратор'
    Hit Home
    Hit AdminGuardDetails
    Name-Has 'AdminGuardDiff-AdminUserPassword' 'пароль'
    $modal=SearchWindow AdminGuardStay $true
    foreach ($item in $modal.FindAll($desc,[Windows.Automation.Condition]::TrueCondition)) {
        if (([string]$item.Current.Name).Contains($samplePassword) -or ([string]$item.Current.HelpText).Contains($samplePassword)) {throw 'A draft secret appeared in the dialog.'}
    }
    Hit AdminGuardDiscard
    Hit Admin
    Select-Tab AdminUsersTab
    Choose-Subject
    Count AdminUser 0
    $baseline=Snapshot-User
    if($baseline.isAdmin -or $baseline.groupIds -notcontains $group.id){throw 'Discarded group or role escaped the local editor.'}
    Set-Text AdminUserNotes 'Незбережена локальна примітка'
    $remote=Api Put ('/api/admin/users/'+$subject) @{revision=$baseline.revision;notes='Паралельна примітка API'}
    Hit Home
    Hit AdminGuardSave
    $null=El AdminUserError
    Count AdminUser 1
    if ((Read-Text AdminUserNotes) -ne 'Незбережена локальна примітка') {throw 'Save conflict lost the local form.'}
    Hit AdminUserDiscard
    Count AdminUser 0
    if ((Read-Text AdminUserNotes) -ne $remote.notes) {throw 'Discard did not restore the confirmed revision.'}
    Record-Check 'secrets-and-concurrency' 'passed' 'Membership and admin sources changed locally. Password difference remained value-free. An actual conflicting API revision blocked navigation, kept the draft, and discard loaded the confirmed revision.'
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'test-restriction.flag')) {
        $originalPolicy=Api Get '/api/admin/access'
        try {
            $null=Api Put '/api/admin/access' @{restricted=$true}
            Hit Home
            Hit Admin
            Choose-Subject
            Hit AdminUserPermissionsTab
            Name-Has 'Effective-tasks.view' 'Тимчасово обмежено доступ користувачів'
            Hit AdminUserVisibilityTab
            Name-Has 'VisibleState-tasks.create-entry' 'Тимчасово обмежено доступ користувачів'
            Hit AdminUserProfileTab
            Toggle AdminUserIsAdmin
            Hit AdminUserPermissionsTab
            Name-Has 'Effective-tasks.view' 'Підтверджено: Тимчасово обмежено доступ користувачів'
            Name-Has 'Effective-tasks.view' 'Після збереження: Надано'
            Name-Has 'Effective-tasks.view' 'адміністратор'
            Hit AdminUserDiscard
            Count AdminUser 0
        } finally {
            $null=Api Put '/api/admin/access' @{restricted=[bool]$originalPolicy.restricted}
            if ((Api Get '/api/admin/access').restricted -ne $originalPolicy.restricted) {throw 'Could not restore disposable server access policy.'}
        }
        Record-Check 'global-access-policy' 'passed' 'Restricted ordinary access and visibility, prospective administrative exception, and restoration of the original isolated server policy were verified.'
    }
} catch {
    $failure=$_
    if ($native -and !$native.HasExited) {
        try {
            $native.Refresh()
            if ($native.MainWindowHandle -ne [IntPtr]::Zero) {
                Assert-Session
                [void][GuestDesktopProbe]::Capture($native.MainWindowHandle,$native.Id,(Join-Path $OutputDirectory 'editor-failed.png'))
            }
        } catch { }
    }
    throw $failure
} finally {
    if($native){try{if(!$native.HasExited){$native.Kill();$null=$native.WaitForExit(5000)}}finally{$native.Dispose()}}
    try {
        if($userCreated){$null=Api Put ('/api/admin/users/'+$subject) @{active=$false;groupIds=@()}}
        if($group){
            $final=Api Get '/api/admin/groups'|Where-Object id -eq $group.id
            if($final){$headers['X-Confirm-Group']=$final.id;$headers['X-Group-Revision']=[string]$final.revision;$null=Api Delete ('/api/admin/groups/'+$final.id)}
        }
        if($headers.ContainsKey('Authorization')){$null=Api Post '/api/auth/logout' @{}}
    } finally { $relay.Dispose() }
}
