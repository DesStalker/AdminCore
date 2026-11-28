#requires -Version 5.1
param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][uri]$Server,
    [Parameter(Mandatory)][pscredential]$Admin,[Parameter(Mandatory)][string]$EvidenceDirectory,[switch]$PointerHover)
$ErrorActionPreference='Stop'
if(!$Server.IsLoopback){throw 'Use a local restored installation with the RC3 packages.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
Add-Type -Path (Join-Path $PSScriptRoot 'NativeWindowProbe.cs') -ReferencedAssemblies System.Drawing
[NativeWindowProbe]::PerMonitor()
$ae=[Windows.Automation.AutomationElement]; $desc=[Windows.Automation.TreeScope]::Descendants
$out=New-Item -ItemType Directory -Force $EvidenceDirectory
function Wait($probe,$label){
    $until=[datetime]::UtcNow.AddSeconds(24)
    do{try{$v=& $probe;if($v){return $v}}catch [Windows.Automation.ElementNotAvailableException]{};Start-Sleep -Milliseconds 100}while([datetime]::UtcNow -lt $until)
    throw "Missing $label"
}
function Windows {
    $where=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
    $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$where)
}
function Element($id) {
    $byId=New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)
    Wait {foreach($r in Windows){$e=$r.FindFirst($desc,$byId);if($e){return $e}}} $id
}
function TypeValue($id,$v){(Element $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($v)}
function Click($id){(Element $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function SelectTab($id){(Element $id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()}
function Hwnd {$process.Refresh();$process.MainWindowHandle}
function Save($name){Start-Sleep -Milliseconds 170;[NativeWindowProbe]::Capture((Hwnd),(Join-Path $out.FullName "$theme-$name.png"))}
function CaptureControl($name,$control,[int]$maxWidth=450) {
    $hwnd=Hwnd
    $file=Join-Path $out.FullName 'frame.png';Start-Sleep -Milliseconds 175;[NativeWindowProbe]::Capture($hwnd,$file)
    $r=$control.Current.BoundingRectangle;$w=[NativeWindowProbe]::Bounds($hwnd)
    $whole=[Drawing.Bitmap]::FromFile($file)
    try {
        $region=[Drawing.Rectangle]::new([int]($r.Left-$w.Left),[int]($r.Top-$w.Top),[int][math]::Min($maxWidth,$r.Width),[int][math]::Min(125,$r.Height))
        if($region.Width -lt 2 -or $region.Height -lt 2 -or $region.Y -lt 0 -or $region.Bottom -gt $whole.Height){throw "Control outside native surface: $name"}
        $snippet=$whole.Clone($region,$whole.PixelFormat)
        try{$snippet.Save((Join-Path $out.FullName "$theme-$name.png"),[Drawing.Imaging.ImageFormat]::Png)}
        finally{$snippet.Dispose()}
    }finally{$whole.Dispose()}
}
function ScrollTo($element){
    $walker=[Windows.Automation.TreeWalker]::ControlViewWalker;$parent=$walker.GetParent($element)
    while($parent){
        $pattern=$null
        if($parent.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$pattern) -and $pattern.Current.VerticallyScrollable){
            $pattern.SetScrollPercent(-1,0);Start-Sleep -Milliseconds 120
            $height=$parent.Current.BoundingRectangle.Height;$extent=$height * 100 / $pattern.Current.VerticalViewSize
            $offset=$element.Current.BoundingRectangle.Top-$parent.Current.BoundingRectangle.Top-100
            if($extent -gt $height){$pattern.SetScrollPercent(-1,[math]::Min(100,[math]::Max(0,100*$offset/($extent-$height))))}
            return
        }
        $parent=$walker.GetParent($parent)
    }
}
function Pointer($element,$message,$down){
    $r=$element.Current.BoundingRectangle
    [NativeWindowProbe]::PointerMessage((Hwnd),$message,[int]($r.Left+10),[int]($r.Top+$r.Height/2),$down)
}
foreach($theme in 'light','dark'){
    $env:ADMINCORE_DESKTOP_DATA=Join-Path $env:TEMP ('ac-rc3-control-'+[Guid]::NewGuid().ToString('N'))
    $null=New-Item -ItemType Directory -Path $env:ADMINCORE_DESKTOP_DATA
    [IO.File]::WriteAllText((Join-Path $env:ADMINCORE_DESKTOP_DATA 'appearance.txt'),$theme)
    $process=Start-Process (Resolve-Path $Executable) -ArgumentList '--server',$Server.GetLeftPart([UriPartial]::Authority) -PassThru -WindowStyle Hidden
    try{
        $inputField=Element Username;$inputField.SetFocus();CaptureControl 'focused-input' $inputField
        TypeValue Username $Admin.UserName;TypeValue Password $Admin.GetNetworkCredential().Password;Click Login;$null=Element Home
        [NativeWindowProbe]::Show((Hwnd),9);[NativeWindowProbe]::Place((Hwnd),70,55,1280,860)
        Click Admin;SelectTab AdminGroupsTab;Click AdminGroupPermissionsTab
        $box=Element 'GroupGrant-printers.ingest'
        $checked=$box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        if($checked.Current.ToggleState -ne 'On'){$checked.Toggle()}
        ScrollTo $box
        $r=$box.Current.BoundingRectangle
        [NativeWindowProbe]::PointerMessage((Hwnd),0x200,[int]$r.Right+5,[int]$r.Top-5,$false)
        CaptureControl 'checked' $box
        $hover=$null
        try{
            if($PointerHover){$hover=[NativeWindowProbe+HoverScope]::new((Hwnd),[int]($r.Left+10),[int]($r.Top+$r.Height/2))}
            else{Pointer $box 0x200 $false}
            CaptureControl 'hover' $box
            Pointer $box 0x201 $true
            try{CaptureControl 'pressed' $box}finally{Pointer $box 0x202 $false}
        }finally{if($hover){$hover.Dispose()}}
        $checked=$box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        if($checked.Current.ToggleState -ne 'On'){$checked.Toggle()}
        Click AdminGroupProfileTab
        $first=Element AdminGroupName;ScrollTo $first;Save 'groups'
        if((Element AdminGroupDiscard).Current.IsEnabled){Click AdminGroupDiscard;Start-Sleep -Milliseconds 150}
        SelectTab AdminUsersTab;Click AdminUserVisibilityTab
        $combo=Element 'FeatureChoice-tasks.create-entry';ScrollTo $combo
        CaptureControl 'combo' $combo
        $exp=$combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern);$exp.Expand()
        try {
            $byName=New-Object Windows.Automation.PropertyCondition($ae::NameProperty,'Приховати')
            $last=Wait {foreach($w in Windows){$option=$w.FindFirst($desc,$byName);if($option){return $option}}} 'last option in open popup'
            $r=$last.Current.BoundingRectangle
            $overlay=[NativeWindowProbe]::PopupAt((Hwnd),[int]($r.Left+10),[int]($r.Top+10))
            if($overlay -ne [IntPtr]::Zero){
                [NativeWindowProbe]::Capture($overlay,(Join-Path $out.FullName "$theme-popup.png"))
            }else{
                $list=[Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($last)
                CaptureControl 'popup' $list
            }
        }finally{$exp.Collapse()}
        Click Module-printers;Click PrinterDevice-demo-lab-01
        $expander=Element PrinterStateEditor
        $header=$expander.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,'ExpanderHeader')))
        ScrollTo $header
        $toggle=$header.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
        if($toggle.Current.ToggleState -ne 'On'){$toggle.Toggle()}
        ScrollTo $header;CaptureControl 'expander' $header 1350
        Click Profile;$null=Element ThemeLight;$null=Element ThemeDark
        $work=@(Windows)[0]
        $themeKey=New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,'Theme')
        if($work.FindFirst($desc,$themeKey)){throw 'Duplicate topbar theme action'}
        $expected=if($theme -eq 'light'){'dark'}else{'light'}
        $pick=if($expected -eq 'dark'){'ThemeDark'}else{'ThemeLight'}
        (Element $pick).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $null=Wait {[IO.File]::ReadAllText((Join-Path $env:ADMINCORE_DESKTOP_DATA 'appearance.txt')) -eq $expected} 'saved theme'
        Write-Output "PASS $theme native focus, checked/hover/down frames, popup HWND, printer expander, profile theme preference"
    }finally{
        if(!$process.HasExited){$process.Refresh();$null=$process.CloseMainWindow();if(!$process.WaitForExit(3000)){$process.Kill()}}
        $process.Dispose()
    }
}
