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
function Draft-Hint([string]$key,[string[]]$parts) {
    $mark=El ('Changed-'+$key)
    if (!$mark.Current.IsKeyboardFocusable -or !$mark.Current.Name.Contains('Змінено')) {throw "Missing accessible change indicator for $key."}
    foreach($fragment in $parts) {
        if (!$mark.Current.HelpText.Contains($fragment)) {throw "Change hint for $key lacks expected meaning: $fragment."}
    }
}
function Confirmed-Only([string]$key,[string[]]$parts) {
    $label=(El $key).Current.Name
    if ($label -match 'Після збереження|→|буде надано|буде відкликано') {throw "Inline confirmed state for $key contains a proposal."}
    foreach ($part in $parts) {if (!$label.Contains($part)){throw "Incorrect confirmed state for $key."}}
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
function Permission-Scroll([int]$percent) {
    $scroller=(El AdminUserPermissionsScroll).GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
    if (!$scroller.Current.VerticallyScrollable){throw 'Expected permissions to exceed the native editor viewport.'}
    $scroller.SetScrollPercent(-1,$percent)
    $null=Wait-For { [Math]::Abs($scroller.Current.VerticalScrollPercent-$percent) -lt 2 } 'permission scroll'
    Start-Sleep -Milliseconds 120
}
function Measure-Grants {
    $rects=@{}
    foreach($key in 'AdminUserHeading','AdminUserPermissionsTab','AdminUserSave','AdminGrant-tasks.view','Effective-tasks.view','AdminGrant-tasks.create','Effective-tasks.create'){
        $rects[$key]=(El $key).Current.BoundingRectangle
    }
    return $rects
}
function Assert-Stable($before,$after,[string[]]$keys) {
    foreach($key in $keys){
        $a=$before[$key];$b=$after[$key]
        if ([Math]::Abs($a.Top-$b.Top) -gt 1 -or [Math]::Abs($a.Height-$b.Height) -gt 1) {
            throw "Native geometry moved for $key from $($a.Top)/$($a.Height) to $($b.Top)/$($b.Height)."
        }
    }
}
function Check-FolderFrame([string]$file,[string]$checkedKey,[string]$uncheckedKey) {
    $handle=Hwnd Home
    $originPixel=[GuestDesktopProbe]::Origin($handle,$native.Id)
    $photo=[Drawing.Bitmap]::FromFile((Join-Path $OutputDirectory $file))
    try {
        # Sample just the control glyph, excluding the label and pencil. The checked
        # control has an amber surface. Its unchecked neighbour has an amber perimeter.
        $samples=@(foreach($key in $checkedKey,$uncheckedKey){
            $rect=(El $key).Current.BoundingRectangle
            $startX=[int]($rect.Left-$originPixel.X)
            $midY=[int]($rect.Top+$rect.Height/2-$originPixel.Y)
            $pixels=0
            for($x=$startX; $x -lt $startX+24; $x++){for($y=$midY-11; $y -le $midY+11; $y++){
                $c=$photo.GetPixel($x,$y)
                if($c.R -gt 115 -and $c.R-$c.G -gt 15 -and $c.G-$c.B -gt 38){ $pixels++ }
            }}
            $pixels
        })
        if($samples[1] -lt 16 -or $samples[0] -lt 90 -or $samples[0] -le $samples[1]*1.3){
            throw "Expected filled and outlined amber checkbox glyphs in $file; measured $($samples -join '/')."
        }
        $tab=(El AdminUserPermissionsTab).Current.BoundingRectangle
        $other=(El AdminUserProfileTab).Current.BoundingRectangle
        $panel=(El AdminUserPermissionsScroll).Current.BoundingRectangle
        $seam=[int]($tab.Bottom-$originPixel.Y)
        $x=[int]($tab.X-$originPixel.X+12)
        $otherX=[int]($other.X-$originPixel.X+12)
        # Verify pixels across the active join, including the outline's exact row.
        # The inactive surface must remain distinct immediately above the same join.
        $surface=$photo.GetPixel($x,$seam+3).ToArgb()
        for($y=$seam-3;$y -le $seam+3;$y++){
            if($photo.GetPixel($x,$y).ToArgb() -ne $surface){throw "Visible separator between selected folder and body in $file, y=$y, tabBottom=$seam."}
        }
        if($photo.GetPixel($otherX,$seam-4).ToArgb() -eq $surface){throw "Inactive folder plate is indistinguishable from active one in $file."}
        if([Math]::Abs($tab.Bottom-$panel.Top) -gt 4){throw "Native tab and body are separated in $file."}
        Record-Check 'folder-render' 'passed' ("{0}: amber pixels in filled/outlined glyph={1}/{2}; continuous active surface, distinct inactive tab; tab/body offset={3}px." -f $file,$samples[0],$samples[1],($panel.Top-$tab.Bottom))
    } finally {$photo.Dispose()}
}
function Focus-GuestField([string]$key) {
    (El $key).SetFocus()
    $null=Wait-For { $f=$ae::FocusedElement; $f -and $f.Current.ProcessId -eq $native.Id -and $f.Current.AutomationId -eq $key } "guest keyboard focus $key"
}
function Check-KeyboardHint {
    $key='AdminGrant-tasks.view'
    $hint=(El $key).Current.HelpText
    if(!$hint.Contains('→') -or !$hint.Contains($group.name)){throw 'Missing permission context on focusable input.'}
    Focus-GuestField $key
    Assert-Session
    [Windows.Forms.SendKeys]::SendWait('{F1}')
    Start-Sleep -Milliseconds 450
    $handle=Hwnd Home
    $name='editor-keyboard-hint.png'
    [GuestDesktopProbe]::CaptureVisible($handle,$native.Id,$sessionId,(Join-Path $OutputDirectory $name))
    $record.screenshots+=@($name)
    [Windows.Forms.SendKeys]::SendWait('{ESC}')
    Start-Sleep -Milliseconds 350
    $closed=Join-Path $privateProfile 'hint-dismissed.png'
    [GuestDesktopProbe]::CaptureVisible($handle,$native.Id,$sessionId,$closed)
    $openPhoto=[Drawing.Bitmap]::FromFile((Join-Path $OutputDirectory $name))
    $closedPhoto=[Drawing.Bitmap]::FromFile($closed)
    try {
        $different=0
        for($y=40;$y -lt $openPhoto.Height-8;$y+=4){for($x=8;$x -lt $openPhoto.Width-8;$x+=4){
            if ($openPhoto.GetPixel($x,$y).ToArgb() -ne $closedPhoto.GetPixel($x,$y).ToArgb()) { $different++ }
        }}
        if ($different -lt 80) { throw "F1 and Escape did not reveal and dismiss a visible native tip ($different changed pixel samples)."}
    } finally { $openPhoto.Dispose();$closedPhoto.Dispose() }
    Focus-GuestField ('Changed-'+$key)
    Draft-Hint $key @('→',$group.name)
    [Windows.Forms.SendKeys]::SendWait('{ESC}')
    Record-Check 'keyboard-hint' 'passed' 'Focused the real grant with Windows UI Automation, pressed F1 and captured the composed guest screen, dismissed with Escape. Focused the independent change marker and read the inherited access explanation from its HelpText.'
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
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'Test-UnreadPopover.ps1')) {
        . (Join-Path $PSScriptRoot 'Test-UnreadPopover.ps1')
        return
    }
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'Test-Extensions.ps1')) {
        . (Join-Path $PSScriptRoot 'Test-Extensions.ps1')
        return
    }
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
    Focus-GuestField AdminUserProfileTab
    [Windows.Forms.SendKeys]::SendWait('{RIGHT}')
    $null=El AdminUserPermissionsScroll
    Permission-Scroll 100
    $layout=Measure-Grants
    $confirmedView=(El 'Effective-tasks.view').Current.Name
    $confirmedCreate=(El 'Effective-tasks.create').Current.Name
    No-Marker 'Changed-AdminGrant-tasks.view'
    Toggle 'AdminGrant-tasks.view'
    Count AdminUser 1
    Draft-Hint 'AdminGrant-tasks.view' @('→',$group.name,'Після збереження')
    Confirmed-Only 'Effective-tasks.view' @($confirmedView,$group.name)
    Toggle 'AdminGrant-tasks.create'
    Count AdminUser 2
    Draft-Hint 'AdminGrant-tasks.create' @('→')
    Confirmed-Only 'Effective-tasks.create' @($confirmedCreate)
    Toggle 'AdminGrant-tasks.create'
    Count AdminUser 1
    No-Marker 'Changed-AdminGrant-tasks.create'
    Toggle 'AdminGrant-tasks.create'
    Permission-Scroll 100
    $dirtyLayout=Measure-Grants
    Assert-Stable $layout $dirtyLayout @($layout.Keys)
    Take 'editor-grants.png' AdminUserSave
    Check-FolderFrame 'editor-grants.png' 'AdminGrant-tasks.create' 'AdminGrant-tasks.view'
    Check-KeyboardHint
    Permission-Scroll 0
    Assert-Stable $dirtyLayout (Measure-Grants) @('AdminUserHeading','AdminUserPermissionsTab','AdminUserSave')
    Record-Check 'compact-row-layout' 'passed' 'Checked and cleared draft controls retain original positions, row labels and heights; pending changes preserve the confirmed source lines. Tabs and footer stayed fixed through scrolling.'
    Hit AdminUserProfileTab
    Set-Text AdminUserContact 'Контакт QA'
    Count AdminUser 3
    Draft-Hint 'AdminUserContact' @('Початковий контакт → Контакт QA')
    Hit AdminUserVisibilityTab
    Hide-Entry
    Count AdminUser 4
    Draft-Hint 'FeatureChoice-tasks.create-entry' @('Приховати')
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
    Draft-Hint 'AdminGroupName' @($group.name)
    Hit AdminGroupPermissionsTab
    Toggle 'GroupGrant-tasks.create'
    Count AdminGroup 2
    Draft-Hint 'GroupGrant-tasks.create' @('→')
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
    Hit AdminUserPermissionsTab
    Toggle 'AdminGrant-tasks.view'
    Toggle 'AdminGrant-tasks.create'
    Count AdminUser 2
    Permission-Scroll 100
    Take 'editor-grants-dark.png' AdminUserSave
    Check-FolderFrame 'editor-grants-dark.png' 'AdminGrant-tasks.view' 'AdminGrant-tasks.create'
    Hit AdminUserDiscard
    Count AdminUser 0
    Hit AdminUserProfileTab
    Hit ('MemberRemove-'+$group.id)
    Draft-Hint 'Membership' @('Без груп')
    Toggle AdminUserIsAdmin
    Set-Text AdminUserPassword $samplePassword
    Count AdminUser 3
    Draft-Hint 'AdminUserPassword' @('пароль')
    foreach ($key in 'Changed-AdminUserPassword','AdminUserPassword') {
        $element=El $key
        if ($element.Current.HelpText.Contains($samplePassword) -or $element.Current.Name.Contains($samplePassword)) {
            throw 'The inline password hint exposed the draft value.'
        }
    }
    Hit AdminUserPermissionsTab
    Confirmed-Only 'Effective-tasks.view' @($updatedGroup.name)
    if (!(El 'AdminGrant-tasks.view').Current.HelpText.Contains('адміністратор')) {throw 'Prospective administrator source missing from keyboard help.'}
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
            Confirmed-Only 'Effective-tasks.view' @('Тимчасово обмежено доступ користувачів')
            if (!(El 'AdminGrant-tasks.view').Current.HelpText.Contains('адміністратор')) {throw 'Prospective administrator bypass missing from keyboard help.'}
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
