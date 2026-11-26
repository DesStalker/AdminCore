#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Server,
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][pscredential]$Credential,
    [Parameter(Mandatory)][ValidateSet('Create','Process','Read','Queue','Draft')][string]$Mode,
    [string]$Description,
    [string]$Query,
    [string]$PriorityLabel,
    [string]$StatusLabel,
    [switch]$DraftCheck,
    [int]$Width=1250,
    [int]$Height=950,
    [switch]$SwitchTheme,
    [long]$TicketId,
    [string]$Comment,
    [switch]$Complete,
    [string]$FromPrinter,
    [string]$MentionQuery,
    [string]$MentionCategory,
    [switch]$MentionKeyboard,
    [string]$CategoryScreenshot,
    [string]$MentionModule,
    [string]$MentionId,
    [string]$SuggestionScreenshot,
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
function Save-Card($button) {
    $old=(ById TasksTicketDescription).GetRuntimeId() -join ','
    Click $button
    $message=if($button -eq 'TasksUpdate'){'Зміни збережено.'}else{'Коментар додано.'}
    $null=Find $window $ae::NameProperty $message
    $end=[DateTime]::UtcNow.AddSeconds(10)
    while(!(ById $button).Current.IsEnabled) {
        if([DateTime]::UtcNow -gt $end){throw 'Native mutation did not finish.'}
        Start-Sleep -Milliseconds 100
    }
    if(((ById TasksTicketDescription).GetRuntimeId() -join ',') -cne $old){throw 'Ticket details were remounted on save.'}
}
function Wait-Host($targetId){
    $match=New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$targetId)
    $until=[DateTime]::UtcNow.AddSeconds(18)
    do{
        foreach($wnd in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$cond)){
            try{if($wnd.FindFirst($desc,$match)){return $wnd}}catch{}
        }
        Start-Sleep -Milliseconds 100
    }while([DateTime]::UtcNow -lt $until)
    throw "Workspace did not expose $targetId."
}
function Choose($id,[string]$label) {
    $box=ById $id
    $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $processCondition=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
    $condition=New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem)
    $until=[DateTime]::UtcNow.AddSeconds(10)
    do {
        $popups=$ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$processCondition)
        foreach($popup in $popups) {
          try {$items=$popup.FindAll($desc,$condition)} catch {continue}
          foreach($item in $items) {
            if ($item.Current.Name -eq $label -or $item.Current.Name.EndsWith("($label)")) {
                $item.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
                if ($box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Current.ExpandCollapseState -eq 'Expanded') {
                    $box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
                }
                return
            }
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
    $process.Refresh()
    $rect=New-Object TasksScreenshot+Rect
    if (![TasksScreenshot]::GetWindowRect(([IntPtr]$window.Current.NativeWindowHandle),[ref]$rect)) {throw 'Window bounds unavailable.'}
    $bitmap=New-Object Drawing.Bitmap(($rect.Right-$rect.Left),($rect.Bottom-$rect.Top))
    try {
        $g=[Drawing.Graphics]::FromImage($bitmap)
        try {
            $dc=$g.GetHdc()
            try {if (![TasksScreenshot]::PrintWindow(([IntPtr]$window.Current.NativeWindowHandle),$dc,2)) {throw 'Window capture failed.'}}
            finally {$g.ReleaseHdc($dc)}
        } finally {$g.Dispose()}
        $bitmap.Save([IO.Path]::GetFullPath($destination),[Drawing.Imaging.ImageFormat]::Png)
    } finally {$bitmap.Dispose()}
}
if ($Server -notmatch '^https?://[A-Za-z0-9._:\[\]-]+/?$') {throw 'Expected server origin.'}
if ($Mode -ne 'Queue' -and [string]::IsNullOrWhiteSpace($Description)) {throw 'Description is required for this mode.'}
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
    $window=Wait-Host Username
    if ($SwitchTheme) { Click Theme }
    $user=(ById Username).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $user.SetValue($Credential.UserName)
    $until=[DateTime]::UtcNow.AddSeconds(5)
    while ($user.Current.Value -cne $Credential.UserName) {
        if ([DateTime]::UtcNow -gt $until) {throw 'Native username entry failed.'}
        Start-Sleep -Milliseconds 100
        $user.SetValue($Credential.UserName)
    }
    Fill Password $Credential.GetNetworkCredential().Password
    (ById Login).SetFocus()
    Start-Sleep -Milliseconds 220
    Click Login
    $window=Wait-Host Module-tasks
    if ($Width -gt 0 -and $Height -gt 0) {
        $windowControl=$window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
        if($windowControl.Current.WindowVisualState -eq 'Maximized'){
            $windowControl.SetWindowVisualState([Windows.Automation.WindowVisualState]::Normal)
            Start-Sleep -Milliseconds 200
        }
        $sizing=$null
        if ($window.TryGetCurrentPattern([Windows.Automation.TransformPattern]::Pattern,[ref]$sizing) -and $sizing.Current.CanResize) {
            $sizing.Resize($Width,$Height)
        }
    }
    if ($FromPrinter) {
        if ($Mode -notin 'Create','Draft') {throw 'FromPrinter requires Create or Draft mode.'}
        Click Module-printers
        $name=($FromPrinter -split ' · ')[0]
        $printer=Find $window $ae::NameProperty $name
        $id=$printer.Current.AutomationId
        if (!$id.StartsWith('PrinterDevice-')) {throw 'Expected the named printer selector.'}
        $printer.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        $deviceId=$id.Substring('PrinterDevice-'.Length)
        $textType=New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::Text)
        $end=[DateTime]::UtcNow.AddSeconds(12)
        do {
            try {$selected=$window.FindAll($desc,$textType) | Where-Object {$_.Current.Name -eq $deviceId -or $_.Current.Name.EndsWith(" · $deviceId")} | Select-Object -First 1}
            catch {$selected=$null}
            if ($selected) {break}
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $end)
        if (!$selected) {throw 'Selected printer was not shown in details.'}
        Click PrinterReport
        $preselected=ById ("TasksSelectedReference-printers-"+$deviceId)
        if (!$preselected.Current.Name.Contains(($FromPrinter -split ' · ')[0])) {throw 'Incorrect prefilled printer.'}
        $null=ById TasksSubmit
        Write-Output 'PASS native Printers report navigated to the common prefilled Tasks form'
    } else {Click Module-tasks}
    if ($Mode -eq 'Queue') {
        if ($DraftCheck) {
            Click TasksNew
            Fill TasksDescription 'Чернетка для перевірки'
            Click TasksPriority-high
            Click TasksBack
            Click TasksNew
            $draft=(ById TasksDescription).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($draft -cne 'Чернетка для перевірки') {throw 'Native draft text lost on return.'}
            Click TasksBack
        }
        if ($Query) { Fill TasksQuery $Query }
        if ($StatusLabel) { Choose TasksStatusFilter $StatusLabel }
        if ($PriorityLabel) { Choose TasksPriorityFilter $PriorityLabel }
        if ($TicketId) { $null=ById "TasksOpen-$TicketId" }
        foreach ($line in $ExpectedFields) { $null=Find $window $ae::NameProperty $line }
        if ($Screenshot) { Snapshot $Screenshot }
        Write-Output 'PASS native Tasks Queue'
        Click Logout
        $window=Wait-Host Login
        return
    }
    if ($Mode -in 'Create','Draft') {
        if (!$FromPrinter) {Click TasksNew}
        Fill TasksDescription $Description
        if ($MentionQuery) {
            if (!$MentionId -or !$MentionModule) {throw 'MentionModule and MentionId are required.'}
            if (!('TaskEditorInput' -as [type])) {
                Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class TaskEditorInput {
 [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr window,uint message,IntPtr w,IntPtr l);
}
"@
            }
            $editor=ById TasksDescription
            $editor.SetFocus()
            $hwnd=[IntPtr]$window.Current.NativeWindowHandle
            [void][TaskEditorInput]::SendMessage($hwnd,0x100,[IntPtr]0x23,[IntPtr]0)
            [void][TaskEditorInput]::SendMessage($hwnd,0x101,[IntPtr]0x23,[IntPtr]0)
            foreach($char in " @".ToCharArray()){
                [void][TaskEditorInput]::SendMessage($hwnd,0x102,[IntPtr][int]$char,[IntPtr]1)
            }
            if($MentionCategory) {
                $category=ById "TasksCategory-$MentionModule-$MentionCategory"
                if($CategoryScreenshot){Snapshot $CategoryScreenshot}
                $category.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                $null=ById TasksCategoriesBack
            }
            foreach($char in $MentionQuery.ToCharArray()){
                [void][TaskEditorInput]::SendMessage($hwnd,0x102,[IntPtr][int]$char,[IntPtr]1)
            }
            $option=ById "TasksMention-$MentionModule-$MentionId"
            if ($SuggestionScreenshot) {Snapshot $SuggestionScreenshot}
            if($MentionKeyboard){
                foreach($key in 0x28,0x0d){
                    [void][TaskEditorInput]::SendMessage($hwnd,0x100,[IntPtr]$key,[IntPtr]0)
                    [void][TaskEditorInput]::SendMessage($hwnd,0x101,[IntPtr]$key,[IntPtr]0)
                }
            }else{$option.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
            $selected=ById "TasksSelectedReference-$MentionModule-$MentionId"
            $Description=$editor.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if(!$Description.Contains($selected.Current.Name)){throw 'Chosen object was not inserted at the caret.'}
        }
        if ($Mode -eq 'Draft') {
            Click TasksBack
            Click TasksNew
            $draft=(ById TasksDescription).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($draft -cne $Description) {throw 'Returned native draft differs from entered text.'}
            if ($Screenshot) { Snapshot $Screenshot }
            Write-Output 'PASS native Tasks draft retained without submission'
            Click Logout
            $window=Wait-Host Login
            return
        }
        Click TasksSubmit
    } else {
        if (!$TicketId) {throw 'TicketId required for Read and Process.'}
        Click "TasksOpen-$TicketId"
    }
    $descriptionControl=ById TasksTicketDescription
    if ($descriptionControl.Current.Name -cne $Description) {throw 'Native ticket description mismatch.'}
    foreach($line in $ExpectedFields) {$null=Find $window $ae::NameProperty $line}
    if ($Mode -eq 'Process') {
        Click TasksEditStatus-in_progress
        Click TasksEditPriority-high
        Choose TasksAssignee $Credential.UserName
        Save-Card TasksUpdate
        Fill TasksComment $Comment
        Save-Card TasksAddComment
    }
    if ($Comment) {
        $condition=New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::Text)
        $until=[DateTime]::UtcNow.AddSeconds(12)
        do {
            try {$event=$window.FindAll($desc,$condition) | Where-Object {$_.Current.Name.EndsWith($Comment)} | Select-Object -First 1}
            catch {$event=$null}
            if ($event) {break}
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $until)
        if (!$event) {throw 'Native history does not include submitted comment.'}
    }
    if ($Mode -eq 'Process' -and $Complete) {
        Click TasksEditStatus-completed
        Save-Card TasksUpdate
        $null=Find $window $ae::NameProperty 'Статус · У роботі → Завершена'
        Write-Output 'PASS native staff completed the ticket'
    }
    if ($Screenshot) {Snapshot $Screenshot}
    Write-Output "PASS native Tasks $Mode"
    Click Logout
    $window=Wait-Host Login
} finally {
    if ($SwitchTheme -and !$process.HasExited -and $window) { try {Click Theme} catch {} }
    if (!$process.HasExited) {$null=$process.CloseMainWindow(); if (!$process.WaitForExit(3500) -and !$process.HasExited) {$process.Kill()}}
    $process.Dispose()
}
