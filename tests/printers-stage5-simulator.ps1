#requires -Version 5.1
param([Parameter(Mandatory)][string]$Server,[Parameter(Mandatory)][pscredential]$Observer,
    [string]$Executable,[string]$Config,[pscredential]$Collector,[string]$Shortcut,
    [switch]$LeaveRunning,[switch]$VerifyArchiveRecovery,[string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/printers-ui-automation.ps1"
$origin=[uri]$Server
if($origin.Scheme -ne 'https' -and !($origin.Scheme -eq 'http' -and $origin.IsLoopback)){throw 'An HTTPS or loopback server is required'}
$h=@{'X-AdminCore-Api'='2'}
$body=@{username=$Observer.UserName;password=$Observer.GetNetworkCredential().Password}|ConvertTo-Json
$session=Invoke-RestMethod "$Server/api/auth/login" -Headers $h -Method Post -ContentType application/json -Body $body -MaximumRedirection 0
$h.Authorization='Bearer '+$session.token
$catalog=Invoke-RestMethod "$Server/api/modules" -Headers $h -MaximumRedirection 0
$h['X-AdminCore-Module-Version']=($catalog|Where-Object id -eq printers).version
function Read-Detail {
    Invoke-RestMethod "$Server/api/modules/printers/actions/detail" -Headers $h -Method Post -ContentType application/json -Body '{"id":"sim-color-03"}' -MaximumRedirection 0
}
function Choose-Scenario($key){
    $choice=Control ('SimScenario-'+$key)
    $choice.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Change-Number($id,$number){
    Fill $id ([string]$number)
}
$running=@((Get-Process -Name 'AdminCore.PrinterSimulator' -ErrorAction SilentlyContinue).Id)
$ok=$false
try {
    if($Shortcut){
        $link=(New-Object -ComObject WScript.Shell).CreateShortcut((Get-Item -LiteralPath $Shortcut).FullName)
        if(!$link.Arguments.Contains(' -ExpectedServer "'+$origin.GetLeftPart([UriPartial]::Authority)+'"')){throw 'Shortcut origin does not match the observer server.'}
        Start-Process -FilePath (Get-Item -LiteralPath $Shortcut).FullName -WindowStyle Hidden
        $until=[datetime]::UtcNow.AddSeconds(20)
        do {
            $process=Get-Process -Name 'AdminCore.PrinterSimulator' -ErrorAction SilentlyContinue|
                Where-Object {$_.Id -notin $running} |Select-Object -First 1
            if(!$process){Start-Sleep -Milliseconds 150}
        } while(!$process -and [datetime]::UtcNow -lt $until)
        if(!$process){throw 'The shortcut did not start its simulator'}
    } else {
        if(!$Config -or !$Executable -or !$Collector){throw 'Specify executable, config, and Collector for direct launch'}
        if(([uri](Get-Content -Raw -LiteralPath $Config|ConvertFrom-Json).server).GetLeftPart([UriPartial]::Authority) -ne $origin.GetLeftPart([UriPartial]::Authority)){throw 'Configuration origin mismatch'}
        $env:ADMINCORE_COLLECTOR_USER=$Collector.UserName
        $env:ADMINCORE_COLLECTOR_PASSWORD=$Collector.GetNetworkCredential().Password
        try {$process=Start-Process -FilePath (Resolve-Path $Executable) -ArgumentList '--config',('"'+(Resolve-Path $Config).Path+'"') -PassThru -WindowStyle Hidden}
        finally {Remove-Item Env:ADMINCORE_COLLECTOR_USER, Env:ADMINCORE_COLLECTOR_PASSWORD}
    }
    $window=Wait-Window
    $null=Control SimToggle
    $null=Wait-For {(Control SimStatus).Current.Name -like '*Надіслано 4*'} 'Fleet was not accepted'
    Click SimToggle
    $list=Control SimDevices
    $entry=$list.FindAll($desc,(New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))) | Where-Object {$_.Current.Name -eq 'Кольоровий МФП' -or $_.Current.Name.EndsWith('(Кольоровий МФП)')}| Select-Object -First 1
    if(!$entry){throw 'Missing configured color MFP'}
    $entry.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $before=Read-Detail
    Choose-Scenario paper_out
    Change-Number SimPages 24567
    Change-Number SimToner 31
    Click SimApply
    $changed=Wait-For { $p=Read-Detail;if(($p.measurements.reasons -contains 'media-empty-error') -and $p.measurements.pagesCompleted -eq 24567 -and $p.measurements.supplies[0].level -eq 31){$p} } 'Paper-out/edited counters were not persisted'
    Capture simulator
    Choose-Scenario silent
    Click SimApply
    $null=Wait-For {(Control SimLast).Current.Name -like '*не надіслано*'} 'Quiet mode did not skip the sample'
    if((Read-Detail).observedAt -ne $changed.observedAt){throw 'Silent mode sent telemetry'}
    Choose-Scenario recovery
    Click SimApply
    $null=Wait-For {$p=Read-Detail; $p.outcome -eq 'observed' -and $p.measurements.printerState -eq 'idle' -and $p.measurements.reasons -contains 'none'} 'Recovery did not clear fault'
    Choose-Scenario low_toner
    Change-Number SimPages $before.measurements.pagesCompleted
    Change-Number SimToner 9
    Click SimApply
    $null=Wait-For { $p=Read-Detail; $p.measurements.reasons -contains 'toner-low-warning' -and $p.measurements.supplies[0].level -eq 9 -and $p.measurements.pagesCompleted -eq $before.measurements.pagesCompleted } 'Original profile was not restored'
    if($VerifyArchiveRecovery){
        $archive=$list.FindAll($desc,(New-Object Windows.Automation.PropertyCondition($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))) | Where-Object {$_.Current.Name -eq 'Архів документів' -or $_.Current.Name.EndsWith('(Архів документів)')}| Select-Object -First 1
        if(!$archive){throw 'Missing archive printer'}
        $archive.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Choose-Scenario recovery
        Click SimApply
        try {
            $null=Wait-For {(Control SimLast).Current.Name -like "*Зв’язок відновлено*"} 'Archive recovery sample not accepted'
            $env:ADMINCORE_TEST_USERNAME=$Observer.UserName
            $env:ADMINCORE_TEST_PASSWORD=$Observer.GetNetworkCredential().Password
            python "$PSScriptRoot/printers-stage5-web.py" --server $Server --archive-recovery --screens $EvidenceDirectory
            if($LASTEXITCODE){throw 'Browser did not confirm archive recovery'}
        } finally {
            Remove-Item Env:ADMINCORE_TEST_USERNAME, Env:ADMINCORE_TEST_PASSWORD -ErrorAction SilentlyContinue
            Choose-Scenario jam
            Click SimApply
            $null=Wait-For {(Control SimLast).Current.Name -like '*Заминання паперу*'} 'Archive fault was not restored'
        }
    }
    Click SimToggle
    $null=Wait-For {(Control SimStatus).Current.Name -like '*Надіслано 4*'} 'Scheduled collection did not resume'
    $ok=$true
    if($LeaveRunning){$window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState([Windows.Automation.WindowVisualState]::Minimized)}
    Write-Output 'PASS actual GUI, independent readback of paper-out and edited counters, silence, recovery, low-toner preset restored, fleet resumed'
} finally {
    if($process -and !($ok -and $LeaveRunning)){
        if(!$process.HasExited){$null=$process.CloseMainWindow();if(!$process.WaitForExit(5000)){$process.Kill()}}
    }
    $null=Invoke-RestMethod "$Server/api/auth/logout" -Headers $h -Method Post -MaximumRedirection 0
}
