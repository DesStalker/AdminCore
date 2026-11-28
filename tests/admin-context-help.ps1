#requires -Version 5.1
param([Parameter(Mandatory)][string]$Executable, [Parameter(Mandatory)][uri]$Server,
    [Parameter(Mandatory)][pscredential]$Admin, [Parameter(Mandatory)][string]$FixtureLogin,
    [Parameter(Mandatory)][string]$OutputDirectory, [switch]$PointerHover)
$ErrorActionPreference='Stop'
if (!$Server.IsLoopback) {throw 'Use a disposable local server and synthetic account.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'NativeWindowProbe.cs') -ReferencedAssemblies System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class HelpKeyboard {
    [DllImport("user32")] static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);
    public static void Key(IntPtr hwnd, int key) {
        SendMessage(hwnd, 0x100, new IntPtr(key), new IntPtr(1));
        SendMessage(hwnd, 0x101, new IntPtr(key), new IntPtr(unchecked((int)0xC0000001)));
    }
}
'@
[NativeWindowProbe]::PerMonitor()
$ae=[Windows.Automation.AutomationElement]
$desc=[Windows.Automation.TreeScope]::Descendants
$dir=(New-Item -ItemType Directory -Force $OutputDirectory).FullName
function FindControl($id) {
    $windowCond=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
    $idCond=New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)
    foreach($w in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$windowCond)){
        try{$element=$w.FindFirst($desc,$idCond);if($element){return $element}}catch [Windows.Automation.ElementNotAvailableException]{}
    }
}
function Control($id){
    $until=[datetime]::UtcNow.AddSeconds(12)
    do{$e=FindControl $id;if($e){return $e};Start-Sleep -Milliseconds 90}while([datetime]::UtcNow -lt $until)
    throw "Missing control $id"
}
function Hwnd {$process.Refresh();$process.MainWindowHandle}
function Click($id){(Control $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Fill($id,$value){(Control $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function ScrollTo($e){
    $walker=[Windows.Automation.TreeWalker]::ControlViewWalker
    $parent=$walker.GetParent($e)
    while($parent){
        $scroll=$null
        if($parent.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$scroll) -and $scroll.Current.VerticallyScrollable){
            $scroll.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 100
            $height=$parent.Current.BoundingRectangle.Height
            $extent=$height*100/$scroll.Current.VerticalViewSize
            if($extent -gt $height){
                $offset=$e.Current.BoundingRectangle.Top-$parent.Current.BoundingRectangle.Top-100
                $scroll.SetScrollPercent(-1,[math]::Min(100,[math]::Max(0,100*$offset/($extent-$height))))
            }
            Start-Sleep -Milliseconds 180;return
        }
        $parent=$walker.GetParent($parent)
    }
}
function Pair([int]$width){
    [NativeWindowProbe]::Place((Hwnd),35,35,$width,870);Start-Sleep -Milliseconds 210
    $save=Control AdminUserSave;ScrollTo $save
    $a=$save.Current.BoundingRectangle;$b=(Control AdminUserDiscard).Current.BoundingRectangle
    if($a.Width -lt 100 -or $a.Height -lt 32 -or [math]::Abs($a.Width-$b.Width) -gt 1 -or
        [math]::Abs($a.Height-$b.Height) -gt 1 -or ($a.IntersectsWith($b))){throw "Mismatched or overlapping actions: $a and $b"}
    Write-Output "PASS $theme at ${width}px: Save $($a.Width)x$($a.Height), Cancel $($b.Width)x$($b.Height), positions $($a.X),$($a.Y) and $($b.X),$($b.Y)"
}
function Aligned([string[]]$ids,[switch]$SameWidth){
    $first=$null
    foreach($id in $ids){
        $r=(Control $id).Current.BoundingRectangle
        if($r.Width -lt 20 -or $r.Height -lt 20){throw "Empty bounds for $id"}
        if($first -and ([math]::Abs($first.Y-$r.Y) -gt 1 -or [math]::Abs($first.Height-$r.Height) -gt 1 -or
            ($SameWidth -and [math]::Abs($first.Width-$r.Width) -gt 1))){throw "Misaligned row at $id ($first; $r)"}
        if(!$first){$first=$r}
    }
    Write-Output "PASS $theme $($ids -join ' / ') at y=$($first.Y), h=$($first.Height)"
}
function Capture($path,$popup){
    Start-Sleep -Milliseconds 220
    $hwnd=Hwnd
    [NativeWindowProbe]::Capture($hwnd,$path)
    if(!$popup){return}
    $r=$popup.Current.BoundingRectangle
    $flyout=[NativeWindowProbe]::PopupAt($hwnd,[int]($r.Left+2),[int]($r.Top+2))
    if($flyout -eq [IntPtr]::Zero){return}
    $layer=Join-Path $dir 'popup-pass.png'
    [NativeWindowProbe]::Capture($flyout,$layer)
    $main=[Drawing.Bitmap]::FromFile($path)
    try{$copy=New-Object Drawing.Bitmap($main)}finally{$main.Dispose()}
    $image=[Drawing.Bitmap]::FromFile($layer)
    try{
        $g=[Drawing.Graphics]::FromImage($copy)
        try{
            $p=[NativeWindowProbe]::Bounds($flyout);$m=[NativeWindowProbe]::Bounds($hwnd)
            $g.DrawImageUnscaled($image,$p.Left-$m.Left,$p.Top-$m.Top)
        }finally{$g.Dispose()}
        $copy.Save($path,[Drawing.Imaging.ImageFormat]::Png)
    }finally{$copy.Dispose();$image.Dispose();Remove-Item -LiteralPath $layer}
}
function Dismiss($help,$expanded){
    $rect=$expanded.Current.BoundingRectangle
    $popup=[NativeWindowProbe]::PopupAt((Hwnd),[int]($rect.Left+2),[int]($rect.Top+2))
    if($popup -eq [IntPtr]::Zero){$popup=Hwnd}
    [HelpKeyboard]::Key($popup,0x1b);Start-Sleep -Milliseconds 200
    if(FindControl ($help+'-explanation')){throw "Escape failed for $help"}
}
foreach($theme in 'light','dark'){
    $env:ADMINCORE_DESKTOP_DATA=Join-Path $dir ("profile-"+$theme)
    $null=New-Item -Path $env:ADMINCORE_DESKTOP_DATA -ItemType Directory -Force
    [IO.File]::WriteAllText((Join-Path $env:ADMINCORE_DESKTOP_DATA 'appearance.txt'),$theme)
    $process=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$Server.GetLeftPart([UriPartial]::Authority) -PassThru -WindowStyle Hidden
    try{
        Fill Username $Admin.UserName;Fill Password $Admin.GetNetworkCredential().Password;Click Login
        $null=Control Home;[NativeWindowProbe]::Show((Hwnd),9);[NativeWindowProbe]::Place((Hwnd),35,35,1180,870)
        Click Admin;Fill AdminUserSearch $FixtureLogin
        $box=Control AdminUserChoice
        $condition=New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
        $items=$box.FindAll($desc,$condition)
        if($items.Count -ne 1){throw 'Expected a single synthetic fixture in the filtered directory.'}
        $items[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $null=Control AdminUserSave
        if((Control AdminUserLogin).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne $FixtureLogin){throw 'Wrong profile selected'}
        Pair 1180;Pair 792
        [NativeWindowProbe]::Place((Hwnd),35,35,1180,870)
        Click AdminUserPermissionsTab
        $id='AdminGrant-help-printers.ingest';$trigger=Control $id;ScrollTo $trigger
        if(!$trigger.Current.IsKeyboardFocusable -or !$trigger.Current.HelpText){throw 'Info trigger is not keyboard accessible'}
        $source=(Control 'Effective-printers.ingest').Current.Name
        if(!$source){throw 'Missing always-visible effective access'}
        if(FindControl ($id+'-explanation')){throw 'Permission explanation visible before opening'}
        if($PointerHover){
            $r=$trigger.Current.BoundingRectangle
            $scope=[NativeWindowProbe+HoverScope]::new((Hwnd),[int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2))
            try{
                $until=[datetime]::UtcNow.AddSeconds(3);$hint=$null
                do{$hint=FindControl ($id+'-hover');if(!$hint){Start-Sleep -Milliseconds 75}}while(!$hint -and [datetime]::UtcNow -lt $until)
                # Fluent tooltips may expose their window as HelpText without a separate UIA Text peer.
                $tooltip=[NativeWindowProbe]::PopupAt((Hwnd),[int]($r.X+24),[int]($r.Bottom+14))
                if(!$hint -and $tooltip -eq [IntPtr]::Zero){throw 'Hover did not open the tooltip.'}
                $win=[NativeWindowProbe]::Bounds((Hwnd));$preview=New-Object Drawing.Bitmap(($win.Width-20),($win.Height-16))
                try{$g=[Drawing.Graphics]::FromImage($preview)
                    try{$g.CopyFromScreen($win.Left+10,$win.Top+6,0,0,$preview.Size)}
                    finally{$g.Dispose()}
                    $preview.Save((Join-Path $dir ($theme+'-hover.png')),[Drawing.Imaging.ImageFormat]::Png)
                }finally{$preview.Dispose()}
                Write-Output "PASS $theme physical pointer hover"
            }finally{$scope.Dispose()}
            Start-Sleep -Milliseconds 160
        }
        $trigger.SetFocus();[HelpKeyboard]::Key((Hwnd),0x0D)
        $copy=Control ($id+'-explanation')
        if($copy.Current.Name -ne $trigger.Current.HelpText){throw 'Popup did not expose the permission description'}
        Capture (Join-Path $dir ($theme+'-permission.png')) $copy
        Dismiss $id $copy
        Click AdminUserVisibilityTab
        $id='FeatureHelp-tasks.create-entry';$trigger=Control $id;ScrollTo $trigger
        $r=$trigger.Current.BoundingRectangle
        foreach($message in 0x200,0x201,0x202){[NativeWindowProbe]::PointerMessage((Hwnd),$message,[int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2),$message -eq 0x201)}
        $copy=Control ($id+'-explanation')
        $state=Control 'VisibleState-tasks.create-entry'
        if(!$state.Current.Name){throw 'Missing feature state'}
        Capture (Join-Path $dir ($theme+'-visibility.png')) $copy
        Dismiss $id $copy
        ScrollTo (Control AdminUserSave);Capture (Join-Path $dir ($theme+'-footer.png')) $null
        Click AdminUserProfileTab
        $field=Control AdminUserDisplayName
        $before=$field.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        Fill AdminUserDisplayName ($before + ' · чернетка')
        (Control AdminGroupsTab).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select();Click AdminGuardStay
        if((Control AdminUserDisplayName).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne ($before+' · чернетка')){throw 'Draft lost after keeping edits.'}
        Click AdminUserDiscard;Start-Sleep -Milliseconds 200
        if((Control AdminUserDisplayName).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -cne $before){throw 'Discard failed to restore the original name.'}
        $settings=Control AdminSettingsTab
        $settings.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Click AccessModeHelp;$copy=Control AccessModeHelp-explanation;Dismiss 'AccessModeHelp' $copy
        (Control AdminGroupsTab).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        ScrollTo (Control AdminGroupSave)
        Aligned @('AdminGroupSave','AdminGroupDiscard') -SameWidth
        Click AdminGroupDelete
        Aligned @('GroupDeleteCancel','GroupDeleteConfirm') -SameWidth
        Click GroupDeleteCancel
        (Control AdminModulesTab).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Aligned @('AdminToggle-notes','AdminUpgrade-notes','AdminDelete-notes')
        Click AdminDelete-notes
        Aligned @('AdminDeleteCancel','AdminDeleteConfirm') -SameWidth
        if((Control AdminDeleteConfirm).Current.IsEnabled){throw 'Module deletion must require the confirmation ID'}
        Click AdminDeleteCancel
        Click Module-notes;$null=Control NotesSave;$null=Control NotesList
        Click Module-tasks;Click TasksNew
        Aligned @('TasksPriority-low','TasksPriority-normal','TasksPriority-high')
        Click TasksBack
        Click Module-printers;Click PrinterDevice-sim-color-03;$null=Control PrinterReport;$null=Control PrinterStateEditor
        Click Profile;$null=Control ThemeLight;$null=Control ThemeDark
        Write-Output "PASS $theme read-only Notes, Tasks queue/create, Printer Monitoring card and profile"
        Write-Output "PASS $theme permission help with Enter/Escape, feature help via pointer, settings help, persistent status and sources"
        Click Logout;$null=Control Login
    }finally{
        if(!$process.HasExited){$null=$process.CloseMainWindow();if(!$process.WaitForExit(3000)){$process.Kill()}}
        $process.Dispose()
    }
}