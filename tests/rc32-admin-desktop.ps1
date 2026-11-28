#requires -Version 5.1
param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][uri]$Server,
      [Parameter(Mandatory)][pscredential]$Admin,[Parameter(Mandatory)][string]$OutputDirectory,[switch]$ProbeLists)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
if (!$Server.IsLoopback) { throw 'This acceptance creates synthetic records. Use a disposable loopback database.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'NativeWindowProbe.cs') -ReferencedAssemblies System.Drawing
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class EditorDpiProbe {
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,uint msg,IntPtr w,ref Rect r);
    [DllImport("user32.dll",EntryPoint="SendMessageW")] static extern IntPtr SendKey(IntPtr h,uint msg,IntPtr w,IntPtr l);
    public static void Space(IntPtr h){SendKey(h,0x100,(IntPtr)32,(IntPtr)1);SendKey(h,0x101,(IntPtr)32,(IntPtr)unchecked((int)0xC0000001));}
    public static void Notify(IntPtr h,int dpi) {Rect r;GetWindowRect(h,out r);SendMessage(h,0x02E0,new IntPtr(dpi | (dpi<<16)),ref r);}
}
public sealed class AdminLoopbackRelay : IDisposable {
    readonly System.Net.Sockets.TcpListener listener;
    readonly System.Collections.Concurrent.ConcurrentBag<System.Net.Sockets.TcpClient> sockets = new System.Collections.Concurrent.ConcurrentBag<System.Net.Sockets.TcpClient>();
    readonly int port;
    public readonly string Origin;
    public AdminLoopbackRelay(int port) {
        this.port = port;
        listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        Origin = "http://127.0.0.1:" + ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        Accept();
    }
    async void Accept() {
        try {while(true){var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);sockets.Add(client);Forward(client);}}
        catch (InvalidOperationException) {} catch (System.Net.Sockets.SocketException) {}
    }
    async void Forward(System.Net.Sockets.TcpClient client) {
        using(client) using(var peer = new System.Net.Sockets.TcpClient()){
            try {
                sockets.Add(peer);
                await peer.ConnectAsync(System.Net.IPAddress.Loopback,port).ConfigureAwait(false);
                var a=client.GetStream();var b=peer.GetStream();
                await System.Threading.Tasks.Task.WhenAny(a.CopyToAsync(b),b.CopyToAsync(a)).ConfigureAwait(false);
            } catch(System.IO.IOException){} catch(System.Net.Sockets.SocketException){} catch(ObjectDisposedException){}
        }
    }
    public void Dispose(){listener.Stop();foreach(var s in sockets)s.Close();}
}

"@
[NativeWindowProbe]::PerMonitor()
$ae=[Windows.Automation.AutomationElement];$desc=[Windows.Automation.TreeScope]::Descendants
$dir=(New-Item -ItemType Directory -Force $OutputDirectory).FullName
$id=[guid]::NewGuid().ToString('N').Substring(0,8)
$actor="qa-editor-$id";$subject="qa-card-$id";$pwd=[guid]::NewGuid().ToString('N')
$origin=$Server.GetLeftPart([UriPartial]::Authority)
$headers=@{'X-AdminCore-Api'='2'}
function Api($method,$path,$body){
    $args=@{Method=$method;Uri=($origin+$path);Headers=$headers;UseBasicParsing=$true}
    if($null -ne $body){$args.ContentType='application/json; charset=UTF-8';$args.Body=[Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Compress -Depth 7))}
    $reply=Invoke-WebRequest @args
    if($reply.Content){return ($reply.Content|ConvertFrom-Json)}
}
$token=(Api Post '/api/auth/login' @{username=$Admin.UserName;password=$Admin.GetNetworkCredential().Password}).token
$headers.Authorization='Bearer '+$token
$null=Api Post '/api/admin/users' @{username=$actor;password=$pwd;displayName='Тест адміністратора';isAdmin=$true}
$null=Api Post '/api/admin/users' @{username=$subject;password=$pwd;displayName='Навчальний профіль';permissions=@('tasks.view')}
$null=Api Put ("/api/admin/users/"+$subject) @{revision=1;active=$false}
$group=Api Post '/api/admin/groups' @{name=("Практикум "+$id);color='#316B96';permissions=@('tasks.view')}
function Find($key){
    $pidFilter=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,[int]$process.Id)
    $byId=[Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty,$key)
    foreach($w in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$pidFilter)){
        try{$e=$w.FindFirst($desc,$byId);if($e){return $e}}catch [Windows.Automation.ElementNotAvailableException]{}
    }
}
function Until($check,$label){
    $deadline=[datetime]::UtcNow.AddSeconds(12)
    do{try{$v=&$check;if($v){return $v}}catch [Windows.Automation.ElementNotAvailableException]{};Start-Sleep -Milliseconds 70}while([datetime]::UtcNow -lt $deadline)
    throw "Timed out: $label"
}
function El($key){Until {Find $key} $key}
function Click($key){(El $key).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Fill($key,$value){(El $key).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function Value($key){(El $key).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value}
function Toggle($key){(El $key).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()}
function Tab($key){(El $key).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()}
function Hwnd {$process.Refresh();return $process.MainWindowHandle}
function Bounds($key){(El $key).Current.BoundingRectangle}
function Count($prefix,$n){
    $null=Until {$state=(El ($prefix+'Pending')).Current.Name; (El ($prefix+'Save')).Current.IsEnabled -eq ($n -gt 0) -and
        (El ($prefix+'Discard')).Current.IsEnabled -eq ($n -gt 0) -and ($n -eq 0 -or $state -eq "Незбережені зміни: $n")} "$prefix count $n"
}
function ChooseUser($login){
    Fill AdminUserSearch $login
    $list=El AdminUserChoice
    $byType=[Windows.Automation.PropertyCondition]::new($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
    $item=Until {$items=$list.FindAll($desc,$byType);if($items.Count -eq 1){return $items[0]}} "single user $login"
    $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function SwitchChoice($value){
    $el=El 'FeatureChoice-tasks.create-entry'
    $el.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $byName=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,$value)
    $pidFilter=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,[int]$process.Id)
    $choice=Until {foreach($w in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$pidFilter)){
        foreach($o in $w.FindAll($desc,$byName)){if($o.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem){return $o}}}} "option $value"
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Screenshot($file){Start-Sleep -Milliseconds 230;[NativeWindowProbe]::Capture((Hwnd),(Join-Path $dir $file))}
function Geometry($prefix,$pages,$label){
    $ys=@()
    foreach($page in $pages){
        Click ($prefix+$page+'Tab');$scroll=El ($prefix+$page+'Scroll')
        if($scroll.Current.BoundingRectangle.Height -lt 24){throw "No usable scroll viewport: $label $page"}
        $a=Bounds ($prefix+'Save');$b=Bounds ($prefix+'Discard')
        if($a.Width -lt 80 -or $a.Height -lt 30 -or [math]::Abs($a.Width-$b.Width) -gt 1 -or $a.Y -ne $b.Y -or $a.Height -ne $b.Height -or $a.IntersectsWith($b)){throw "Unequal footer: $a vs $b"}
        $pattern=$null
        if($scroll.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$pattern) -and $pattern.Current.VerticallyScrollable){
            $pattern.SetScrollPercent(-1,100);Start-Sleep -Milliseconds 80
            if((Bounds ($prefix+'Save')).Y -ne $a.Y){throw 'Scrolled footer'}
            $pattern.SetScrollPercent(-1,0)
        }
        $ys+=$a.Y
    }
    if(($ys|Sort-Object -Unique).Count -gt 1){throw ("Moving footer: "+($ys -join ','))}
    $win=[NativeWindowProbe]::Bounds((Hwnd))
    if($a.Bottom -gt $win.Bottom -or $b.Left -lt $win.Left){throw 'Footer clipped'}
    Write-Output "PASS $label window $($win.Width)x$($win.Height), footer y=$($a.Y), save/cancel $($a.Width)x$($a.Height)"
}
$env:ADMINCORE_DESKTOP_DATA=Join-Path $env:TEMP ("ac32-editor-"+$id)
$null=New-Item -ItemType Directory $env:ADMINCORE_DESKTOP_DATA
$process=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$origin -PassThru -WindowStyle Hidden
try{
    Fill Username $actor;Fill Password $pwd;Click Login;$null=El Home
    [NativeWindowProbe]::Show((Hwnd),9);[NativeWindowProbe]::Place((Hwnd),25,25,1180,860)
    Click Admin;ChooseUser $subject
    $null=Until {(Value AdminUserLogin) -eq $subject} 'fixture card'
    $catalog=El AdminUserChoice
    foreach($label in @('Навчальний профіль',$subject,'Працівник','Неактивний')){
        $where=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,$label)
        if(!$catalog.FindFirst($desc,$where)){throw "Catalog missing $label"}
    }
    Count AdminUser 0
    foreach($size in @(@(1180,860),@(752,635),@(560,470),@(1470,930))){
        [NativeWindowProbe]::Place((Hwnd),25,25,$size[0],$size[1]);Start-Sleep -Milliseconds 280
        Geometry AdminUser @('Profile','Permissions','Visibility') 'users'
        if($size[0] -eq 752){Screenshot 'desktop-narrow.png'}
    }
    $dpi=[NativeWindowProbe]::Dpi((Hwnd))
    $before=(Bounds AdminUserSave).Height
    [EditorDpiProbe]::Notify((Hwnd),144);Start-Sleep -Milliseconds 350
    $scaled=(Bounds AdminUserSave).Height
    if($dpi -ne 144 -and $scaled -le $before){throw "Window did not relayout after DPI notification ($before / $scaled)"}
    Geometry AdminUser @('Profile','Permissions','Visibility') 'users per-window 144 DPI'
    [EditorDpiProbe]::Notify((Hwnd),$dpi)
    [NativeWindowProbe]::Place((Hwnd),25,25,1180,860);Start-Sleep -Milliseconds 260
    Click AdminUserProfileTab;Fill AdminUserContact 'Навчальний контакт';Count AdminUser 1
    Click AdminUserPermissionsTab;Toggle 'AdminGrant-tasks.create';Count AdminUser 2
    Toggle 'AdminGrant-tasks.create';Count AdminUser 1;Toggle 'AdminGrant-tasks.create'
    Click AdminUserVisibilityTab;SwitchChoice 'Приховати';Count AdminUser 3
    foreach($p in 'Profile','Permissions','Visibility'){if((El ("AdminUser"+$p+"Count")).Current.Name -ne '1'){throw "Missing tab count $p"}}
    Screenshot 'desktop-pending.png'
    Click AdminUserProfileTab;Toggle AdminUserActive;Count AdminUser 4
    $inactive=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,'Неактивний')
    if(!(El AdminUserChoice).FindFirst($desc,$inactive)){throw 'Draft leaked to catalog'}
    Toggle AdminUserActive;Count AdminUser 3
    Tab AdminGroupsTab;$null=El AdminGuardStay;Click AdminGuardStay;Count AdminUser 3
    ChooseUser $actor;$null=El AdminGuardStay;Click AdminGuardStay
    if((Value AdminUserLogin) -ne $subject){throw 'Selection lost on Stay'}
    Click Home;$null=El AdminGuardStay;Click AdminGuardStay;Count AdminUser 3
    Click 'Module-notes';$null=El AdminGuardStay;Click AdminGuardStay
    Click Logout;$null=El AdminGuardStay;Click AdminGuardStay
    $null=$process.CloseMainWindow();$null=El AdminGuardStay;Click AdminGuardStay
    Tab AdminGroupsTab;$null=El AdminGuardSave;Click AdminGuardSave;$null=El AdminGroupSave
    $saved=Api Get '/api/admin/users'|Where-Object username -eq $subject
    if($saved.contact -ne 'Навчальний контакт' -or $saved.permissions -notcontains 'tasks.create' -or $saved.featureVisibility.'tasks.create-entry' -ne $false){throw 'Partial account save'}
    Write-Output 'PASS three-way guard on user, section, Home, module, logout, window close; atomic three-tab readback'
    Tab AdminUsersTab;Click AdminUserProfileTab
    Click MembershipAdd;Fill MembershipSearch $group.name;Click ("MemberAdd-"+$group.id);Count AdminUser 1
    Click AdminUserPermissionsTab
    if(!(El 'Effective-tasks.view').Current.Name.Contains($group.name)){throw 'Inherited permission source is missing'}
    Click AdminUserSave;Count AdminUser 0
    $saved=Api Get '/api/admin/users'|Where-Object username -eq $subject
    if(($saved.groupIds -notcontains $group.id) -or ($saved.effectivePermissions -notcontains 'tasks.view')){throw 'Membership not committed'}
    Tab AdminGroupsTab
    Click ("AdminGroup-"+$group.id);Count AdminGroup 0
    Geometry AdminGroup @('Profile','Permissions') 'groups'
    Click AdminGroupProfileTab;Fill AdminGroupName 'Група для практикуму';Click AdminGroupPermissionsTab
    Toggle 'GroupGrant-tasks.create';Count AdminGroup 2;Screenshot 'desktop-group.png'
    Click AdminGroupNew;$null=El AdminGuardDiscard;Click AdminGuardDiscard;Count AdminGroup 0
    Click ("AdminGroup-"+$group.id);Click AdminGroupProfileTab
    if((Value AdminGroupName) -ne $group.name){throw 'Group discard failed'}
    Fill AdminGroupName 'Оновлена група';Click AdminGroupSave;Count AdminGroup 0
    $savedGroup=Api Get '/api/admin/groups'|Where-Object id -eq $group.id
    if($savedGroup.name -ne 'Оновлена група' -or $savedGroup.revision -le $group.revision){throw 'Group not committed'}
    Tab AdminUsersTab;ChooseUser $subject;Click AdminUserProfileTab
    Fill AdminUserNotes 'Моя локальна правка';Count AdminUser 1
    $remote=Api Put ("/api/admin/users/"+$subject) @{revision=$saved.revision;notes='Паралельна серверна правка'}
    Click Home;$null=El AdminGuardSave;Click AdminGuardSave;$null=El AdminUserError
    if((Value AdminUserNotes) -ne 'Моя локальна правка'){throw 'Conflict lost draft'}
    Count AdminUser 1;Click AdminUserDiscard;Count AdminUser 0
    if((Value AdminUserNotes) -ne $remote.notes){throw 'Discard failed to fetch latest revision'}
    Fill AdminUserNotes 'Повтор після конфлікту';Click AdminUserSave;Count AdminUser 0
    $saved=Api Get '/api/admin/users'|Where-Object username -eq $subject
    if($saved.notes -ne 'Повтор після конфлікту'){throw 'Retry failed'}
    Write-Output 'PASS concurrent revision failure keeps edits and blocks navigation; discard reads newest revision; retry succeeds'
    Click Profile
    $light=El ThemeLight;$dark=El ThemeDark
    $lr=$light.Current.BoundingRectangle;$dr=$dark.Current.BoundingRectangle
    if($lr.Width -lt 100 -or $lr.Height -lt 50 -or $lr.IntersectsWith($dr) -or $lr.Y -ne $dr.Y){throw 'Appearance tiles clipped or misaligned'}
    function Radio($key){(El $key).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern)}
    $appearance=Join-Path $env:ADMINCORE_DESKTOP_DATA 'appearance.txt'
    (Radio ThemeLight).Select();(Radio ThemeDark).Select()
    $null=Until {(Radio ThemeDark).Current.IsSelected -and [IO.File]::ReadAllText($appearance) -eq 'dark'} 'dark theme selected and saved'
    Screenshot 'desktop-appearance.png'
    Click Admin;ChooseUser $subject
    foreach($size in @(@(1180,860),@(752,635),@(560,470),@(1470,930))){
        [NativeWindowProbe]::Place((Hwnd),25,25,$size[0],$size[1]);Start-Sleep -Milliseconds 230
        Geometry AdminUser @('Profile','Permissions','Visibility') 'users dark'
    }
    [NativeWindowProbe]::Place((Hwnd),25,25,1180,860);Start-Sleep -Milliseconds 230
    Click Logout;$null=El Login
    Click LoginClose
    if(!$process.WaitForExit(6000)){throw 'Test client did not close'}
    $process.Dispose()
    $relay=[AdminLoopbackRelay]::new($Server.Port)
    $process=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$relay.Origin -PassThru -WindowStyle Hidden
    Fill Username $actor;Fill Password $pwd;Click Login;$null=El Home;Click Profile
    if(!(Radio ThemeDark).Current.IsSelected -or (Radio ThemeLight).Current.IsSelected){throw 'Restart did not restore checked dark thumbnail'}
    if(!(El ThemeLight).Current.IsKeyboardFocusable){throw 'Appearance input cannot receive keyboard focus'}
    (El ThemeLight).SetFocus();[EditorDpiProbe]::Space((Hwnd))
    $null=Until {(Radio ThemeLight).Current.IsSelected -and [IO.File]::ReadAllText($appearance) -eq 'light'} 'light theme selected and saved'
    Screenshot 'desktop-appearance-light.png'
    function Luma($file){
        $bitmap=[Drawing.Bitmap]::FromFile((Join-Path $dir $file))
        try{return $bitmap.GetPixel(15,[int]($bitmap.Height/2)).GetBrightness()}finally{$bitmap.Dispose()}
    }
    if((Luma 'desktop-appearance-light.png')-(Luma 'desktop-appearance.png') -lt .3){throw 'Native palette did not switch'}
    Write-Output "PASS two native appearance previews $($lr.Width)x$($lr.Height), visible palette switch and saved selection after restarting a real native process"
    if($ProbeLists){
        $long='Координатор мережі міжкафедральної лабораторії дослідження та супроводу друкарського обладнання університету'
        $null=Api Put ("/api/admin/users/"+$actor) @{displayName=$long}
        [NativeWindowProbe]::Place((Hwnd),25,25,752,635);Start-Sleep -Milliseconds 230
        Click Module-tasks;$null=El TasksStatusFilter
        foreach($key in 'TasksScope','TasksStatusFilter','TasksPriorityFilter'){
            $r=Bounds $key
            if($r.Width -lt 125 -or $r.Height -lt 25){throw "Tiny selector: $key $r"}
            Write-Output "PASS $key at 752px: $($r.Width)x$($r.Height)"
        }
        Click TasksOpen-2
        $combo=El TasksAssignee
        $expand=$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern);$expand.Expand()
        $owned=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,[int]$process.Id)
        $where=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,("$long ($actor)"))
        function StaffOption { Until {foreach($w in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$owned)){
            foreach($item in $w.FindAll($desc,$where)){if($item.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem){return $item}}}} 'long assignee option' }
        $option=StaffOption
        $optionLength=$option.Current.Name.Length
        $option.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $parent=[Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($combo)
        while($parent){
            $sc=$null
            if($parent.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$sc) -and $sc.Current.VerticallyScrollable){
                $vp=$parent.Current.BoundingRectangle
                $distance=$vp.Height*(100/$sc.Current.VerticalViewSize-1)
                $target=$sc.Current.VerticalScrollPercent+100*($combo.Current.BoundingRectangle.Y-$vp.Y-75)/$distance
                $sc.SetScrollPercent(-1,[math]::Max(0,[math]::Min(100,$target)));break
            }
            $parent=[Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($parent)
        }
        Screenshot 'desktop-long-assignee.png'
        $closed=$combo.Current.BoundingRectangle
        $expand.Expand()
        $option=StaffOption
        $popupRect=$option.Current.BoundingRectangle
        $overlay=[NativeWindowProbe]::PopupAt((Hwnd),[int]($popupRect.Left+8),[int]($popupRect.Top+8))
        if($overlay -ne [IntPtr]::Zero){[NativeWindowProbe]::Capture($overlay,(Join-Path $dir 'desktop-long-assignee-list.png'))}
        else{Screenshot 'desktop-long-assignee-list.png'}
        $expand.Collapse()
        if($closed.Height -le 38 -or $popupRect.Height -le 36){throw "Expected a wrapped staff name: field $closed list $popupRect"}
        Write-Output "PASS wrapped staff label: selected $($closed.Width)x$($closed.Height), open option $($popupRect.Width)x$($popupRect.Height)"
        Write-Output "OBSERVED long assignee: $($long.Length) characters plus login, selected bounds $($combo.Current.BoundingRectangle), accessible option length $optionLength"
        Click Admin;$null=Until {(Find AdminGuardStay) -or (Find DraftDiscard) -or (Find AdminUserSave)} 'leave draft'
        if(Find DraftDiscard){Click DraftDiscard}
        Click Module-printers;Click PrinterDevice-sim-archive-02
        $editor=El PrinterStateEditor
        $type=[Windows.Automation.PropertyCondition]::new($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ComboBox)
        $expanderId=[Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty,'ExpanderHeader')
        $header=$editor.FindFirst($desc,$expanderId)
        $toggle=$header.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        if($toggle.Current.ToggleState -ne 'On'){$toggle.Toggle()}
        $printerChoice=Until {$editor.FindFirst($desc,$type)} 'printer service state list'
        $r=$printerChoice.Current.BoundingRectangle
        if($r.Width -lt 150){throw 'Tiny printer state list'}
        $printerExpand=$printerChoice.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
        $printerExpand.Expand();Start-Sleep -Milliseconds 120;$printerExpand.Collapse()
        Write-Output "PASS printer operating-state selector at 752px: $($r.Width)x$($r.Height), open/close"
        [NativeWindowProbe]::Place((Hwnd),25,25,1180,860);Start-Sleep -Milliseconds 230
    }
    Click Admin;ChooseUser $subject;Click AdminUserProfileTab
    Fill AdminUserContact 'Локальна правка без мережі';Count AdminUser 1
    $relay.Dispose()
    Click AdminUserDiscard;$null=El AdminUserError;Count AdminUser 1
    Tab AdminGroupsTab;Click AdminGuardDiscard;$null=El AdminGroupSave
    Tab AdminUsersTab;Click AdminUserProfileTab;Count AdminUser 0
    if((Value AdminUserContact) -ne 'Навчальний контакт'){throw 'Leaving the section kept an abandoned draft'}
    Fill AdminUserContact 'Закриття без мережі';Count AdminUser 1
    $process.Refresh();$null=$process.CloseMainWindow();Click AdminGuardDiscard
    if(!$process.WaitForExit(7000)){throw 'Offline discard failed to close window'}
    Write-Output 'PASS disconnected only the test transport: explicit cancel retained draft on read error, global discard restored cached confirmed card and allowed native close offline'
}finally{
    if($relay){$relay.Dispose()}
    if(!$process.HasExited){$null=$process.CloseMainWindow();if(!$process.WaitForExit(1700)){$process.Kill()}}
    $process.Dispose()
    foreach($login in $actor,$subject){$null=Api Put ("/api/admin/users/"+$login) @{active=$false}}
    $g=Api Get '/api/admin/groups'|Where-Object id -eq $group.id
    if($g){$headers['X-Confirm-Group']=$g.id;$headers['X-Group-Revision']=[string]$g.revision;$null=Api Delete ("/api/admin/groups/"+$g.id)}
    $null=Api Post '/api/auth/logout' @{}
    $temp=(Resolve-Path $env:ADMINCORE_DESKTOP_DATA).Path
    if ($temp -eq (Join-Path $env:TEMP ("ac32-editor-"+$id))) {Remove-Item -LiteralPath $temp -Force -Recurse}
}
