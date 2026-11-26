#requires -Version 5.1
param([Parameter(Mandatory)][string]$Executable,
      [Parameter(Mandatory)][uri]$Server,
      [pscredential]$Admin,
      [string]$EvidenceDirectory,
      [switch]$PointerEdges,
      [switch]$BaselineLogin,
      [switch]$CloseWindowOnly,
      [switch]$CloseAfterLogoutOnly)
$ErrorActionPreference='Stop'
if(!$Server.IsLoopback){throw 'Use a local acceptance server.'}
if(!$BaselineLogin -and !$CloseWindowOnly -and !$Admin){throw 'Administrator credentials needed for the local workspace.'}
Add-Type -AssemblyName System.Drawing,UIAutomationClient,UIAutomationTypes
Add-Type -Path (Join-Path $PSScriptRoot 'NativeWindowProbe.cs') -ReferencedAssemblies System.Drawing
[NativeWindowProbe]::PerMonitor()
$ae=[Windows.Automation.AutomationElement]
$desc=[Windows.Automation.TreeScope]::Descendants
function Wait($code,$label){
    $stop=[datetime]::UtcNow.AddSeconds(30)
    do{try{$v=& $code;if($v){return $v}}catch [Windows.Automation.ElementNotAvailableException]{};Start-Sleep -Milliseconds 120}while([datetime]::UtcNow -lt $stop)
    throw "Failed: $label"
}
function Root {
    $condition=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
    $ae::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$condition)
}
function Probe($id){
    $root=Root
    if($root){$root.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)))}
}
function Elm($id){Wait {Probe $id} $id}
function Click($id){(Elm $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Fill($id,$value){(Elm $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function Value($id){(Elm $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value}
function Handle { [IntPtr](Root).Current.NativeWindowHandle }
function Close-Login {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    Click LoginClose
    $null=Wait { $process.HasExited -or !(Root) } 'custom close left a visible application window'
    $windowTime=$clock.ElapsedMilliseconds
    $null=Wait { $process.Refresh();$process.HasExited } 'closed application did not exit'
    Write-Output "PASS custom close: HWND absent by ${windowTime}ms; process exited by $($clock.ElapsedMilliseconds)ms"
}
function Tab($id){(Elm $id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()}
function Login {
    Fill Username $Admin.UserName
    Fill Password $Admin.GetNetworkCredential().Password
    Click Login
    $null=Elm Home
}
function Picture($name){
    if($EvidenceDirectory){
        $dir=New-Item -ItemType Directory -Path $EvidenceDirectory -Force
        Start-Sleep -Milliseconds 350
        [NativeWindowProbe]::Capture((Handle),(Join-Path $dir.FullName ($name+'.png')))
    }
}
$process=Start-Process -FilePath (Resolve-Path $Executable) -ArgumentList '--server',$Server.GetLeftPart([UriPartial]::Authority) -PassThru -WindowStyle Hidden
try{
    $null=Elm Login
    $hwnd=Handle
    if($CloseWindowOnly){Close-Login;return}
    if($CloseAfterLogoutOnly){
        Login;Click Logout;$null=Elm Login
        Login;Click Logout;$null=Elm Login
        Close-Login
        return
    }
    if($BaselineLogin){[NativeWindowProbe]::DragEdges($hwnd,540,510);return}
    $r=[NativeWindowProbe]::Bounds($hwnd)
    $dpi=[NativeWindowProbe]::Dpi($hwnd)
    $initial=(Root).GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    $transform=$null
    $transformable=(Root).TryGetCurrentPattern([Windows.Automation.TransformPattern]::Pattern,[ref]$transform)
    if($initial.Current.CanMaximize -or ($transformable -and $transform.Current.CanResize)){throw 'Login still resizable/maximizable'}
    if($r.Width*96/$dpi -gt 821 -or $r.Height*96/$dpi -gt 501){throw 'Login too large'}
    Fill Username ''
    Picture login
    Click LoginMinimize
    $null=Wait {[NativeWindowProbe]::Minimized($hwnd)} 'minimize'
    [NativeWindowProbe]::Show($hwnd,9)
    $null=Wait {![NativeWindowProbe]::Minimized($hwnd)} 'restore'
    if($PointerEdges){
        [NativeWindowProbe]::DragTitle($hwnd,($r.Left+65),($r.Top+85))
    }
    Login
    $work=Handle
    if($hwnd -eq $work){throw 'Login window was reused as workspace'}
    [NativeWindowProbe]::Show($work,9)
    Start-Sleep -Milliseconds 350
    if($PointerEdges){$edges=[NativeWindowProbe]::DragEdges($work,540,440);Write-Output "PASS physical Windows resize edges $edges at $dpi DPI"}
    [NativeWindowProbe]::Place($work,0,0,2560,1400)
    Click Admin
    Tab AdminGroupsTab
    $null=Elm AdminGroupName
    Picture groups-wide
    [NativeWindowProbe]::Place($work,0,0,1920,1030)
    Click Home
    $content=(Elm 'Open-notes').Current.BoundingRectangle
    if($content.Width*96/$dpi -gt 1321){throw 'Work area exceeded maximum width'}
    foreach($size in @(@(1707,960),@(1280,720))){
        $w=$size[0];$h=$size[1]
        [NativeWindowProbe]::Place($work,20,20,$w,$h)
        Start-Sleep -Milliseconds 280
        $entry=(Elm 'Open-notes').Current.BoundingRectangle
        $frame=[NativeWindowProbe]::Bounds($work)
        if($entry.Width -le 0 -or $entry.Left -le $frame.Left -or $entry.Right -ge $frame.Right -or $entry.Bottom -ge $frame.Bottom){throw "Unusable module directory at $w x $h"}
        Write-Output "PASS actual $w x $h window at $dpi DPI (logical viewport approximation)"
    }
    [NativeWindowProbe]::Place($work,180,95,760,610)
    Click Admin
    $null=Elm AdminUserSearch
    $walker=[Windows.Automation.TreeWalker]::ControlViewWalker
    $nearest=Elm AdminUserSave
    $scroll=$null
    while($nearest){ $s=$null; if($nearest.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$s) -and $s.Current.VerticallyScrollable){$scroll=$s;break}; $nearest=$walker.GetParent($nearest) }
    if(!$scroll){throw 'Administrative form has no vertical scrolling at its small size'}
    $scroll.SetScrollPercent(-1,100)
    $null=Wait {!(Elm AdminUserSave).Current.IsOffscreen} 'save button inaccessible after scrolling'
    Start-Sleep -Milliseconds 700
    $last=(Elm AdminUserSave).Current.BoundingRectangle
    $port=$nearest.Current.BoundingRectangle
    Write-Output "Scroll check viewport bottom $($port.Bottom), action bottom $($last.Bottom), percent $($scroll.Current.VerticalScrollPercent)"
    if($last.Bottom -gt $port.Bottom+2){throw 'The bottom action is only partly visible after reaching the end'}
    Picture admin-compact
    $position=[NativeWindowProbe]::Bounds($work)
    Click Logout
    $null=Elm Login
    if((Value Username) -ne $Admin.UserName -or (Value Server).TrimEnd('/') -ne $Server.GetLeftPart([UriPartial]::Authority)){throw 'Login identity was not restored'}
    Login
    $restored=[NativeWindowProbe]::Bounds((Handle))
    foreach($coord in 'Top','Left','Width','Height'){if([Math]::Abs($position.$coord-$restored.$coord) -gt 2){throw "Normal geometry changed: $coord $($position.$coord) => $($restored.$coord)"}}
    [NativeWindowProbe]::Show((Handle),3)
    $null=Wait {[NativeWindowProbe]::Maximized((Handle))} 'maximize'
    Click Logout
    $null=Elm Login
    Login
    $null=Wait {[NativeWindowProbe]::Maximized((Handle))} 'restore maximized state'
    Click Logout
    $null=Elm Login
    Close-Login
    Write-Output "PASS fixed compact login, custom window controls, distinct restored work window, admin scroll, 1920 and 2560 widths ($dpi DPI)"
}finally{
    if(!$process.HasExited){$null=$process.CloseMainWindow();if(!$process.WaitForExit(3000)){$process.Kill()}}
    $process.Dispose()
}
