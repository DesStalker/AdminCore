#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][uri]$Server,
    [Parameter(Mandatory)][pscredential]$AdminCredential
)
# This acceptance test changes platform-wide access on its dedicated local instance.
$ErrorActionPreference = 'Stop'
if (!$Server.IsLoopback) { throw 'Supply a dedicated loopback server.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$ae = [Windows.Automation.AutomationElement]
$desc = [Windows.Automation.TreeScope]::Descendants
$sessions = New-Object 'System.Collections.Generic.List[System.Diagnostics.Process]'
$username = 'ui-' + [guid]::NewGuid().ToString('N').Substring(0,12)
$pass = [guid]::NewGuid().ToString('N')
$prefix = $Server.AbsoluteUri.TrimEnd('/')
$headers = @{'X-AdminCore-Api'='2'}
function Api($method,$path,$body) {
    $params = @{Method=$method; Uri=$prefix+$path; Headers=$headers; ErrorAction='Stop'}
    if ($null -ne $body) {
        $params.ContentType = 'application/json'
        $params.Body = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 6 -Compress))
    }
    Invoke-RestMethod @params
}
function Wait-For($query,$failure) {
    $end = [datetime]::UtcNow.AddSeconds(30)
    do { $result = & $query; if ($result) { return $result }; Start-Sleep -Milliseconds 160 }
    while ([datetime]::UtcNow -lt $end)
    throw $failure
}
function Open-Window {
    $p = Start-Process -FilePath (Resolve-Path $Executable) -ArgumentList '--server',$prefix -PassThru -WindowStyle Hidden
    $sessions.Add($p)
    $cond = New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$p.Id)
    Wait-For { $ae::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$cond) } 'Desktop window missing'
}
function Lookup($w,$id) { $w.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id))) }
function Control($w,$id) { Wait-For { Lookup $w $id } "Native control unavailable: $id" }
function Click($w,$id) { (Control $w $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Fill($w,$id,$value) { (Control $w $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value) }
function Check($w,$id,$target) {
    $toggle = (Control $w $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if (($toggle.Current.ToggleState -eq [Windows.Automation.ToggleState]::On) -ne $target) { $toggle.Toggle() }
}
function Login($w,$who,$password) {
    Fill $w Username $who
    Fill $w Password $password
    Click $w Login
}
function Account { (Api Get '/api/admin/users' $null) | Where-Object username -eq $username }
function Mode($w,$restricted) {
    Check $w AdminAccessRestricted $restricted
    Click $w AdminAccessSave
    $null = Wait-For { (Api Get '/api/admin/access' $null).restricted -eq $restricted } 'Native setting did not reach server'
}
$signedIn = Api Post '/api/auth/login' @{username=$AdminCredential.UserName; password=$AdminCredential.GetNetworkCredential().Password}
$headers.Authorization = 'Bearer ' + $signedIn.token
$initial = (Api Get '/api/admin/access' $null).restricted
if ($initial) { throw 'The dedicated test requires initially unrestricted access.' }
try {
    $admin = Open-Window
    Login $admin $AdminCredential.UserName $AdminCredential.GetNetworkCredential().Password
    Click $admin Admin
    Click $admin AdminUserNew
    Fill $admin AdminUserLogin $username
    Fill $admin AdminUserDisplayName 'Native acceptance'
    Fill $admin AdminUserWorkplace 'UI fixture'
    Fill $admin AdminUserPassword $pass
    Click $admin AdminUserPermissionsTab
    Check $admin 'AdminGrant-tasks.create' $true
    Click $admin AdminUserSave
    $null = Wait-For { $u=Account; $u.active -and 'tasks.view' -in $u.permissions -and 'tasks.create' -in $u.permissions } 'Native account creation or dependent permission failed'

    $employee = Open-Window
    Login $employee $username $pass
    $null = Control $employee 'Module-tasks'
    if (Lookup $employee Admin) { throw 'Employee was shown an administrative section' }
    Check $admin 'AdminGrant-tasks.view' $false
    Click $admin AdminUserProfileTab
    Fill $admin AdminUserDisplayName 'Updated native acceptance'
    Click $admin AdminUserSave
    $null = Wait-For { $u=Account; $u.displayName -eq 'Updated native acceptance' -and !$u.permissions.Count } 'Native profile or permission removal failed'
    $null = Wait-For { !(Lookup $employee 'Module-tasks') } 'Heartbeat did not remove revoked module'
    $null = Control $employee Home

    (Control $admin AdminSettingsTab).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Mode $admin $true
    $null = Control $employee Login
    $interrupted = (Control $employee LoginStatus).Current.Name
    if ([string]::IsNullOrWhiteSpace($interrupted)) { throw 'Restricted heartbeat lacked user feedback' }
    Login $employee $username $pass
    $null = Wait-For {
        $login = Lookup $employee Login
        $message = Lookup $employee LoginStatus
        $login -and $login.Current.IsEnabled -and $message -and $message.Current.Name -ceq $interrupted
    } 'Fresh login during restricted mode did not show the restriction'
    if (!(Lookup $admin Admin) -or (Lookup $employee Home)) { throw 'Incorrect maintenance access by role' }
    Mode $admin $false
    Login $employee $username $pass
    $null = Control $employee Home
    (Control $admin AdminUsersTab).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Check $admin AdminUserActive $false
    Click $admin AdminUserSave
    $null = Wait-For { $u=Account; $u -and !$u.active } 'Native deactivation did not persist'
    $null = Control $employee Login
    Write-Output 'PASS native create/edit/deactivate, grouped grants, permission heartbeat, maintenance heartbeat and login, recovery, administrator access'
} finally {
    try {
        if ((Api Get '/api/admin/access' $null).restricted -ne $initial) {
            $null = Api Put '/api/admin/access' @{restricted=$initial}
        }
        $u=Account
        if ($u -and $u.active) { $null=Api Put ("/api/admin/users/" + $username) @{revision=$u.revision;active=$false} }
        $null=Api Post '/api/auth/logout' $null
    } finally {
        foreach ($p in $sessions) {
            if (!$p.HasExited) { $null=$p.CloseMainWindow(); if (!$p.WaitForExit(2500)) { $p.Kill() } }
            $p.Dispose()
        }
    }
}
