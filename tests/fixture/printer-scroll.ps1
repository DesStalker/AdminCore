#requires -Version 5.1
param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][string]$Server,
    [Parameter(Mandatory)][pscredential]$Credential,[Parameter(Mandatory)][string]$EvidenceDirectory,[switch]$Legacy)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/../printers-ui-automation.ps1"
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class PrinterInput {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr wParam,IntPtr lParam);
    public static void Wheel(IntPtr w, int x,int y,int delta){
        PostMessage(w,0x020A,new IntPtr(delta<<16),new IntPtr((y<<16)|(x & 0xffff)));
    }
}
'@
$process=Start-Process -FilePath (Resolve-Path $Executable).Path -ArgumentList '--server',$Server -PassThru
try {
    $window=Wait-Window
    Write-Output 'Native sign-in window ready'
    Fill Username $Credential.UserName
    Fill Password $Credential.GetNetworkCredential().Password
    Click Login
    $window=Wait-WindowWithControl Home
    Write-Output 'Authenticated workspace ready'
    $native=$window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    if($native.Current.WindowVisualState -ne 'Normal'){$native.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)}
    $sizing=$window.GetCurrentPattern([Windows.Automation.TransformPattern]::Pattern)
    $sizing.Resize(845,575)
    Click Module-printers
    Click PrinterDevice-sim-archive-02
    $box=Control PrinterStateEditor
    $toggle=$box.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,'ExpanderHeader')))
    if($toggle){
        $pattern=$null
        if($toggle.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)){$pattern.Toggle()}
        elseif($toggle.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)){$pattern.Invoke()}
    }
    $reason=Control PrinterReason
    Fill PrinterReason 'Незбережена причина для перевірки прокручування'
    if(!$Legacy){Click RefreshModules;Start-Sleep -Milliseconds 700
        $value=(Control PrinterReason).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        if($value -ne 'Незбережена причина для перевірки прокручування'){throw 'Manual refresh discarded the state draft'}
    }
    $hit=$window.Current.BoundingRectangle
    $handle=[IntPtr]$window.Current.NativeWindowHandle
    $first=(Control PrinterSearch).Current.BoundingRectangle.Top
    $bars=@($window.FindAll($desc,(New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ScrollBar)))|Where-Object {!$_.Current.IsOffscreen})
    for($step=0;$step -lt 35;$step++){
        [PrinterInput]::Wheel($handle,[int]($hit.X+$hit.Width*0.6),[int]($hit.Y+$hit.Height*0.55),-120)
        Start-Sleep -Milliseconds 30
    }
    Start-Sleep -Milliseconds 450
    $second=(Control PrinterSearch).Current.BoundingRectangle.Top
    $delta=[int]($first-$second)
    $size=$window.Current.BoundingRectangle
    $save=(Control PrinterSetState).Current.BoundingRectangle
    Write-Output "Native viewport $([int]$hit.Width)x$([int]$hit.Height), window $([int]$size.Width)x$([int]$size.Height), visible scrollbar peers $($bars.Count), wheel displacement $delta px"
    if($Legacy){Capture rc1-printer-scroll;return}
    if($delta -lt 60){throw 'Mouse wheel did not move printer content'}
    $viewport=Control PrinterViewport
    $scroll=$null
    if($viewport.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$scroll)){
        if(!$scroll.Current.VerticallyScrollable -or $scroll.Current.HorizontallyScrollable){throw 'Unexpected scroll directions'}
        $scroll.SetScrollPercent(-1,100)
    }
    Capture printer-scroll-bottom
    if($save.Bottom -lt $hit.Top -or $save.Top -gt $hit.Bottom){
        (Control PrinterReason).SetFocus();Start-Sleep -Milliseconds 250
    }
    $draft=(Control PrinterReason).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
    if($draft -ne 'Незбережена причина для перевірки прокручування'){throw 'Draft changed during scrolling'}
    Write-Output 'PASS native manual refresh, scroll and retained state editor'
} finally {
    if(!$process.HasExited){
        $null=$process.CloseMainWindow()
        if(!$process.WaitForExit(5000)){try{$process.Kill()}catch [System.ComponentModel.Win32Exception]{}}
    }
    $process.Dispose()
}
