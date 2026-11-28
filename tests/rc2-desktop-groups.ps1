#requires -Version 5.1
param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][uri]$Server,
    [Parameter(Mandatory)][pscredential]$Admin,[string]$EvidenceDirectory,[switch]$FeatureVisibility)
$ErrorActionPreference='Stop'
if(!$Server.IsLoopback){throw 'Use an isolated local acceptance installation with Notes and Tasks.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'NativeWindowProbe.cs') -ReferencedAssemblies System.Drawing
[NativeWindowProbe]::PerMonitor()
$ae=[Windows.Automation.AutomationElement];$desc=[Windows.Automation.TreeScope]::Descendants
$processes=New-Object 'System.Collections.Generic.List[System.Diagnostics.Process]'
$base=$Server.GetLeftPart([UriPartial]::Authority)
$headers=@{'X-AdminCore-Api'='2'}
$tag=[guid]::NewGuid().ToString('N').Substring(0,8)
$user='rc2-user-'+$tag;$first='QA Tasks '+$tag;$second='QA Printers '+$tag;$password=[guid]::NewGuid().ToString('N')
function Api($method,$url,$data,$extra=@{}){
    $h=$headers.Clone();foreach($key in $extra.Keys){$h[$key]=$extra[$key]}
    $p=@{Uri=$base+$url;Method=$method;Headers=$h;ErrorAction='Stop'}
    if($null -ne $data){$p.ContentType='application/json';$p.Body=[Text.Encoding]::UTF8.GetBytes(($data|ConvertTo-Json -Depth 6 -Compress))}
    Invoke-RestMethod @p
}
function Wait($probe,$errorText){
    $end=[datetime]::UtcNow.AddSeconds(30)
    do{try{$v=& $probe;if($v){return $v}}catch [Windows.Automation.ElementNotAvailableException]{}; Start-Sleep -Milliseconds 160}while([datetime]::UtcNow -lt $end)
    throw $errorText
}
function Find($p,$id){
    $where=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$p.Id)
    $key=New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)
    foreach($w in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$where)){$v=$w.FindFirst($desc,$key);if($v){return $v}}
}
function Elm($p,$id){Wait {Find $p $id} "No control $id"}
function Click($p,$id){(Elm $p $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Tab($p,$id){(Elm $p $id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()}
function Fill($p,$id,$v){(Elm $p $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($v)}
function Value($p,$id){(Elm $p $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value}
function Check($p,$id,$want){
    $toggle=(Elm $p $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if(($toggle.Current.ToggleState -eq [Windows.Automation.ToggleState]::On) -ne $want){$toggle.Toggle()}
}
function Member($p,$g,$on){
    Click $p AdminUserProfileTab
    if(Find $p MembershipAdd){
        if($on){Click $p MembershipAdd;Fill $p MembershipSearch $g.name;Click $p ('MemberAdd-'+$g.id)}
        else{Click $p ('MemberRemove-'+$g.id)}
    }else{Check $p ('UserGroup-'+$g.id) $on}
}
function Choice($p,$key,$name){
    Scroll-To $p ('FeatureChoice-'+$key)
    $item=Elm $p ('FeatureChoice-'+$key)
    $expand=$item.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $expand.Expand()
    $pidCondition=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$p.Id)
    $option=New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
    $selected=Wait {
        foreach($root in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$pidCondition)){
            foreach($child in $root.FindAll($desc,$option)){if($child.Current.Name -eq $name){return $child}}
        }
    } "Missing feature option $name"
    $selected.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    if($expand.Current.ExpandCollapseState -eq 'Expanded'){$expand.Collapse()}
}
function Scroll-To($p,$id){
    $element=Elm $p $id
    $walker=[Windows.Automation.TreeWalker]::ControlViewWalker
    $parent=$walker.GetParent($element)
    while($parent){
        $pattern=$null
        if($parent.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$pattern) -and $pattern.Current.VerticallyScrollable){
            $pattern.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 120
            $extent=$parent.Current.BoundingRectangle.Height * 100 / $pattern.Current.VerticalViewSize
            $offset=$element.Current.BoundingRectangle.Top-$parent.Current.BoundingRectangle.Top-45
            $distance=$extent-$parent.Current.BoundingRectangle.Height
            $pattern.SetScrollPercent(-1,[math]::Min(100,[math]::Max(0,100*$offset/$distance)))
            return
        }
        $parent=$walker.GetParent($parent)
    }
}
function New-Session($name,$secret){
    $p=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$base -PassThru -WindowStyle Hidden
    $processes.Add($p);Fill $p Username $name;Fill $p Password $secret;Click $p Login;$null=Elm $p Home
    $p.Refresh();[NativeWindowProbe]::Show($p.MainWindowHandle,9)
    [NativeWindowProbe]::Place($p.MainWindowHandle,80,60,1270,920)
    return $p
}
function FixtureGroup($name){(Api GET '/api/admin/groups')|Where-Object name -eq $name}
function Account {(Api GET '/api/admin/users')|Where-Object username -eq $user}
function Create-Group($p,$name,$grant,$color){
    Click $p AdminGroupNew;Fill $p AdminGroupName $name;Click $p ('GroupColor-'+$color)
    Click $p AdminGroupPermissionsTab;Check $p ('GroupGrant-'+$grant) $true;Click $p AdminGroupSave
    Wait {$g=FixtureGroup $name;if($g -and $grant -in $g.permissions -and $g.color -eq ('#'+$color)){return $g}} 'Group did not persist'
}
function Select-User($p){
    Fill $p AdminUserSearch $user
    $list=Elm $p AdminUserChoice
    $entry=Wait {$list.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)))} 'User missing from directory'
    $entry.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Capture($p,$name){if($EvidenceDirectory){$dir=New-Item -Path $EvidenceDirectory -ItemType Directory -Force;$p.Refresh();Start-Sleep -Milliseconds 350;[NativeWindowProbe]::Capture($p.MainWindowHandle,(Join-Path $dir.FullName ($name+'.png')))}}
$login=Api POST '/api/auth/login' @{username=$Admin.UserName;password=$Admin.GetNetworkCredential().Password}
$headers.Authorization='Bearer '+$login.token
try{
    $a=New-Session $Admin.UserName $Admin.GetNetworkCredential().Password
    Click $a Admin;Tab $a AdminGroupsTab
    $g1=Create-Group $a $first 'tasks.create' '316B96'
    $g2=Create-Group $a $second 'printers.view' '19734F'
    Click $a ('AdminGroup-'+$g1.id);Capture $a 'group-editor'
    Tab $a AdminUsersTab;Click $a AdminUserNew
    Fill $a AdminUserLogin $user;Fill $a AdminUserDisplayName 'Desktop QA';Fill $a AdminUserPassword $password
    Click $a AdminUserSave
    $null=Wait {$u=Account; $u -and !$u.groupIds.Count -and !$u.effectivePermissions.Count} 'New user inherited unwanted access'
    $e=New-Session $user $password
    if(Find $e Module-tasks){throw 'No-grant employee has Tasks'}
    $null=Elm $a AdminUserLogin
    Member $a $g1 $true;Click $a AdminUserPermissionsTab;Check $a ('AdminGrant-notes.use') $true;Click $a AdminUserSave
    $null=Wait {$u=Account;$u.groupIds.Count -eq 1 -and 'tasks.create' -in $u.effectivePermissions -and 'notes.use' -in $u.permissions} 'First membership failed'
    $null=Elm $e Module-tasks
    Member $a $g2 $true;Click $a AdminUserSave
    $null=Wait {$u=Account;$u.groupIds.Count -eq 2 -and 'printers.view' -in $u.effectivePermissions} 'Second membership failed'
    $null=Elm $e Module-printers
    Click $a AdminUserPermissionsTab
    $evidence=Elm $a 'Effective-tasks.create'
    if(!$evidence.Current.Name.Contains($first)){throw 'Permission source was not rendered'}
    if($FeatureVisibility){
        Click $a AdminUserVisibilityTab
        $null=Elm $a 'FeatureChoice-reference-fixture.room-list'
        Click $e Module-tasks;$null=Elm $e TasksNew
        Fill $e TasksQuery 'keep my query'
        Choice $a 'tasks.create-entry' 'Приховати'
        if(!(Elm $a AdminUserSave).Current.IsEnabled){throw 'No unsaved visibility indicator'}
        Click $a AdminUserSave
        $null=Wait {$u=Account;$u.featureVisibility.'tasks.create-entry' -eq $false} 'Hidden override not persisted'
        $null=Wait {!(Find $e TasksNew)} 'Open native task list kept hidden entry'
        if((Value $e TasksQuery) -ne 'keep my query'){throw 'Visibility heartbeat erased search'}
        Choice $a 'tasks.create-entry' 'За замовчуванням';Click $a AdminUserSave
        $null=Wait {$u=Account;!($u.featureVisibility.PSObject.Properties.Name -contains 'tasks.create-entry')} 'Reset did not remove override'
        $null=Elm $e TasksNew
        Click $a AdminUserPermissionsTab;Scroll-To $a 'Effective-tasks.create';Capture $a 'direct-and-group-rights'
        Click $a AdminUserVisibilityTab;Scroll-To $a 'FeatureChoice-reference-fixture.room-list';Capture $a 'feature-visibility'
        Tab $a AdminModulesTab;Capture $a 'module-lifecycle'
        Tab $a AdminUsersTab
        Write-Output 'PASS ReferenceFixture feature appeared without special UI; per-user visibility hidden/reset via native editor, active second window preserved filter and reflected both changes'
    }
    Click $e Profile;Capture $e 'group-tags'
    Click $e Module-notes;$null=Elm $e NotesText
    $marker='Desktop RC2 refresh '+$tag
    Fill $e NotesText 'unsaved note'
    $m=(Api GET '/api/admin/modules')|Where-Object id -eq notes
    $null=Api POST '/api/modules/notes/actions/create' @{text=$marker} @{'X-AdminCore-Module-Version'=$m.version}
    Click $e RefreshModules
    $null=Wait {
        $n=Elm $e NotesList
        $n.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::NameProperty,$marker)))
    } 'Active Notes failed to reload the server record'
    if((Value $e NotesText) -ne 'unsaved note'){throw 'Topbar refresh discarded draft'}
    Tab $a AdminGroupsTab;Click $a ('AdminGroup-'+$g1.id)
    Click $a AdminGroupPermissionsTab;Check $a GroupGrant-tasks.create $false;Click $a AdminGroupSave
    $null=Wait {$u=Account; 'tasks.create' -notin $u.effectivePermissions -and 'tasks.view' -in $u.effectivePermissions} 'Editing group failed'
    Click $a AdminGroupProfileTab;Click $a AdminGroupDelete;Click $a GroupDeleteCancel
    if(!(FixtureGroup $first)){throw 'Cancel unexpectedly deleted group'}
    Click $a AdminGroupDelete;Click $a GroupDeleteConfirm
    $null=Wait {!(FixtureGroup $first)} 'Confirmed group deletion failed'
    $null=Wait {!(Find $e Module-tasks)} 'Open client kept deleted group module'
    Tab $a AdminUsersTab;Click $a RefreshModules;Select-User $a
    Member $a $g2 $false;Click $a AdminUserSave
    $null=Wait {$u=Account; !$u.groupIds.Count -and $u.effectivePermissions.Count -eq 1 -and 'notes.use' -in $u.effectivePermissions} 'Removal lost independent grants'
    $null=Wait {!(Find $e Module-printers)} 'Open client kept revoked group'
    $null=Elm $e Module-notes
    Write-Output 'PASS native group create/name/color/grants, multiple memberships + individual and effective sources, edits, confirm/cancel/delete, group removal, open client heartbeat and active Notes refresh preserving draft'
} finally {
    try {
        foreach($n in @($first,$second)){$g=FixtureGroup $n;if($g){$null=Api DELETE ('/api/admin/groups/'+$g.id) $null @{'X-Confirm-Group'=$g.id;'X-Group-Revision'=[string]$g.revision}}}
        $u=Account;if($u -and $u.active){$null=Api PUT ('/api/admin/users/'+$user) @{revision=$u.revision;active=$false}}
        $null=Api POST '/api/auth/logout'
    }finally{foreach($p in $processes){if(!$p.HasExited){$p.Refresh();$null=$p.CloseMainWindow();if(!$p.WaitForExit(2500)){$p.Kill()}};$p.Dispose()}}
}
