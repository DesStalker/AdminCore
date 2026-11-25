#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Server,
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][pscredential]$Credential,
    [Parameter(Mandatory)][ValidateSet('Create','Process','Read')][string]$Mode,
    [Parameter(Mandatory)][string]$Description,
    [long]$TicketId,
    [string]$Comment,
    [switch]$Complete,
    [string]$FromPrinter,
    [string[]]$ExpectedFields,
    [string]$Screenshot
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$ae=[Windows.Automation.AutomationElement]
$desc=[Windows.Automation.TreeScope]::Descendants
function Find($root,$property,[string]$value) {
    $condition=New-Object Windows.Automation.PropertyCondition($property,$value)
    $until=[DateTime]::UtcNow.AddSeconds(18)
    do {
        $found=$root.FindFirst($desc,$condition)
        if ($found) {return $found}
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until -and !$process.HasExited)
    throw "Missing native control $value."
}
function ById($id) {Find $window $ae::AutomationIdProperty $id}
function Click($id) {(ById $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Fill($id,$value) {(ById $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function Choose($id,[string]$label) {
    $box=ById $id
    $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $criteria=[Windows.Automation.Condition[]]@(
        (New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)),
        (New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)))
    $condition=New-Object Windows.Automation.AndCondition(,$criteria)
    $until=[DateTime]::UtcNow.AddSeconds(10)
    do {
        foreach($item in $ae::RootElement.FindAll($desc,$condition)) {
            if ($item.Current.Name -eq $label -or $item.Current.Name.EndsWith("($label)")) {
                $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
                if ($box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Current.ExpandCollapseState -eq 'Expanded') {
                    $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
                }
                return
            }
        }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    throw "Missing dropdown option for $id."
}
function Snapshot($destination) {
    Add-Type -AssemblyName System.Drawing
    if (!('TasksScreenshot' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TasksScreenshot {
  [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr w,out Rect rect);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr w,IntPtr dc,uint flags);
}
'@
    }
    $rect=New-Object TasksScreenshot+Rect
    if (![TasksScreenshot]::GetWindowRect($process.MainWindowHandle,[ref]$rect)) {throw 'Window bounds unavailable.'}
    $bitmap=New-Object Drawing.Bitmap(($rect.Right-$rect.Left),($rect.Bottom-$rect.Top))
    try {
        $g=[Drawing.Graphics]::FromImage($bitmap)
        try {
            $dc=$g.GetHdc()
            try {if (![TasksScreenshot]::PrintWindow($process.MainWindowHandle,$dc,2)) {throw 'Window capture failed.'}}
            finally {$g.ReleaseHdc($dc)}
        } finally {$g.Dispose()}
        $bitmap.Save([IO.Path]::GetFullPath($destination),[Drawing.Imaging.ImageFormat]::Png)
    } finally {$bitmap.Dispose()}
}
if ($Server -notmatch '^https?://[A-Za-z0-9._:\[\]-]+/?$') {throw 'Expected server origin.'}
$process=Start-Process -FilePath (Resolve-Path $Executable) -ArgumentList '--server',$Server -PassThru -WindowStyle Hidden
try {
    $cond=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
    $until=[DateTime]::UtcNow.AddSeconds(15)
    do {
        $window=$ae::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$cond)
        if ($window) {break}
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    if (!$window) {throw 'Native window did not appear.'}
    if ($Screenshot) {
        $sizing=$null
        if ($window.TryGetCurrentPattern([Windows.Automation.TransformPattern]::Pattern,[ref]$sizing) -and $sizing.Current.CanResize) {
            $sizing.Resize(1250,1150)
        }
    }
    Fill Username $Credential.UserName
    Fill Password $Credential.GetNetworkCredential().Password
    Click Login
    if ($FromPrinter) {
        if ($Mode -ne 'Create') {throw 'FromPrinter requires Create mode.'}
        Click Module-printers
        Choose PrintersDevice $FromPrinter
        Click PrinterReport
        $preselected=ById TasksSelectedPrinter
        if (!$preselected.Current.Name.Contains(($FromPrinter -split ' · ')[0])) {throw 'Incorrect prefilled printer.'}
        $null=ById TasksSubmit
        Write-Output 'PASS native Printers report navigated to the common prefilled Tasks form'
    } else {Click Module-tasks}
    if ($Mode -eq 'Create') {
        if (!$FromPrinter) {Click TasksNew}
        Fill TasksDescription $Description
        Click TasksSubmit
    } else {
        if (!$TicketId) {throw 'TicketId required for Read and Process.'}
        Click "TasksOpen-$TicketId"
    }
    $descriptionControl=ById TasksTicketDescription
    if ($descriptionControl.Current.Name -cne $Description) {throw 'Native ticket description mismatch.'}
    foreach($line in $ExpectedFields) {$null=Find $window $ae::NameProperty $line}
    if ($Mode -eq 'Process') {
        Choose TasksEditStatus 'У роботі'
        Choose TasksAssignee $Credential.UserName
        Click TasksUpdate
        $null=Find $window $ae::NameProperty 'Статус · У роботі'
        Fill TasksComment $Comment
        Click TasksAddComment
    }
    if ($Comment) {
        $condition=New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::Text)
        $until=[DateTime]::UtcNow.AddSeconds(12)
        do {
            $event=$window.FindAll($desc,$condition) | Where-Object {$_.Current.Name.EndsWith($Comment)} | Select-Object -First 1
            if ($event) {break}
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $until)
        if (!$event) {throw 'Native history does not include submitted comment.'}
    }
    if ($Mode -eq 'Process' -and $Complete) {
        Choose TasksEditStatus 'Завершена'
        Click TasksUpdate
        $null=Find $window $ae::NameProperty 'Статус · Завершена'
        $null=ById TasksComment
        Write-Output 'PASS native staff completed the ticket'
    }
    if ($Screenshot) {Snapshot $Screenshot}
    Write-Output "PASS native Tasks $Mode"
    Click Logout
    $null=ById Login
} finally {
    if (!$process.HasExited) {$null=$process.CloseMainWindow(); if (!$process.WaitForExit(3500)) {$process.Kill()}}
    $process.Dispose()
}
