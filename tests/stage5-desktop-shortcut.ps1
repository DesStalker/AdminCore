#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Shortcut,
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][uri]$Server,
    [Parameter(Mandatory)][pscredential]$Administrator,
    [Parameter(Mandatory)][pscredential]$Employee,
    [switch]$KeepEmployee,
    [switch]$CheckModules,
    [string]$EvidenceDirectory
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
if($EvidenceDirectory){
    Add-Type -AssemblyName System.Drawing
    Add-Type -Path (Join-Path $PSScriptRoot 'NativeWindowProbe.cs') -ReferencedAssemblies System.Drawing
    [NativeWindowProbe]::PerMonitor()
    $evidence=New-Item -ItemType Directory -Path $EvidenceDirectory -Force
}
$ae=[Windows.Automation.AutomationElement]
$desc=[Windows.Automation.TreeScope]::Descendants
$target=(Get-Item -LiteralPath $Executable).FullName
$shellLink=(Get-Item -LiteralPath $Shortcut).FullName
$lnk=(New-Object -ComObject WScript.Shell).CreateShortcut($shellLink)
$origin=$Server.GetLeftPart([UriPartial]::Authority)
if($lnk.TargetPath -ne $target -or $lnk.Arguments -ne ('--server '+$origin) -or $lnk.WorkingDirectory -ne (Split-Path $target)){
    throw 'Unexpected AdminCore shortcut target, server, or working directory'
}
function Until($probe,$errorText){
    $deadline=[datetime]::UtcNow.AddSeconds(30)
    do{$found=& $probe;if($found){return $found};Start-Sleep -Milliseconds 150}while([datetime]::UtcNow -lt $deadline)
    throw $errorText
}
function Id($id){
    $window=$ae::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$pidFilter)
    if($window){try{$window.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)))}catch [Windows.Automation.ElementNotAvailableException]{}}
}
function Control($id){Until {Id $id} "No native control $id"}
function Click($id){(Control $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Fill($id,$value){(Control $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
foreach($account in @($Administrator,$Employee)){
    $prior=@(Get-Process AdminCore.Desktop -ErrorAction SilentlyContinue | ForEach-Object Id)
    Start-Process -FilePath $shellLink
    $process=Until {
        Get-Process AdminCore.Desktop -ErrorAction SilentlyContinue | Where-Object {
            $_.Id -notin $prior -and $_.Path -eq $target -and $_.MainWindowHandle -ne 0
        } | Select-Object -First 1
    } 'Shortcut did not start the expected binary'
    $leaveOpen=$false
    try{
        $pidFilter=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
        $window=Until {$ae::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$pidFilter)} 'Native window not found'
        $address=(Control Server).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        if($address -ne $origin){throw 'The shortcut launched with an incorrect server address'}
        Fill Username $account.UserName
        Fill Password $account.GetNetworkCredential().Password
        Click Login
        $null=Control Home
        $null=Control Module-tasks
        $null=Control Module-printers
        $adminMode=($account.UserName -eq $Administrator.UserName)
        if([bool](Id Admin) -ne $adminMode){throw 'Wrong role-specific native navigation'}
        Click Module-notes
        $note=Control NoteBody
        if([string]::IsNullOrWhiteSpace($note.Current.Name)){throw 'Existing Notes data not displayed'}
        if($CheckModules){
            Click Module-tasks;$null=Control TasksQuery
            Click Module-printers;$null=Control PrinterDevice-demo-lab-01
            Click PrinterDevice-demo-lab-01
            if($adminMode){$null=Control PrinterStateEditor}
            if($EvidenceDirectory){
                $process.Refresh();Start-Sleep -Milliseconds 450
                $filename=if($adminMode){'native-admin.png'}else{'native-user.png'}
                [NativeWindowProbe]::Capture($process.MainWindowHandle,(Join-Path $evidence.FullName $filename))
            }
        }
        if($adminMode){Click Admin;$null=Control AdminUserSearch}
        if(!$adminMode -and $KeepEmployee){
            Click Home
            $null=Control Open-tasks
            $leaveOpen=$true
        }else{
            Click Logout
            $null=Control Login
        }
        Write-Output ("PASS actual shortcut, role and saved notes: {0}; Window PID {1}, session {2}, left open {3}" -f $account.UserName,$process.Id,$process.SessionId,$leaveOpen)
    }finally{
        if(!$leaveOpen -and !$process.HasExited){$null=$process.CloseMainWindow();if(!$process.WaitForExit(2500)){$process.Kill()}}
        $process.Dispose()
    }
}
