#requires -Version 7
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Config,[uri]$Server,[pscredential]$Credential)
$ErrorActionPreference='Stop'
$fleet=Get-Content -Raw -LiteralPath $Config | ConvertFrom-Json
if (!$Server) { $Server=[uri]$fleet.server }
if (($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)) -or
    $Server.PathAndQuery -ne '/' -or $Server.UserInfo -or $Server.Fragment) { throw 'Expected a trusted HTTPS or loopback origin.' }
if (!$Credential) {$Credential=Get-Credential -Message 'Administrator with printers.manage'}
$origin=$Server.GetLeftPart([UriPartial]::Authority)
$h=@{'X-AdminCore-Api'='2'}
$session=Invoke-RestMethod "$origin/api/auth/login" -Method Post -Headers $h -ContentType application/json -MaximumRedirection 0 -Body (@{username=$Credential.UserName;password=$Credential.GetNetworkCredential().Password}|ConvertTo-Json)
$h.Authorization="Bearer $($session.token)"
function Invoke-PrinterAction($action,$data){
    Invoke-RestMethod "$origin/api/modules/printers/actions/$action" -Method Post -Headers $h -MaximumRedirection 0 -ContentType application/json -Body ($data|ConvertTo-Json -Depth 5)
}
try{
    $catalog=Invoke-RestMethod "$origin/api/modules" -Headers $h -MaximumRedirection 0
    $module=$catalog|Where-Object id -eq printers
    $version=$module.version
    if(!$version){throw 'Printers is not installed or not available to this account.'}
    $h['X-AdminCore-Module-Version']=$version
    $existing=Invoke-PrinterAction list @{}
    foreach($d in $fleet.devices) {
        if(!$d.id -or !$d.name -or $d.uri){throw 'Expected explicitly simulated fleet entries.'}
        $found=$existing|Where-Object id -eq $d.id
        if($found){
            if($found.source -ne 'simulator'){throw "ID already belongs to a physical device: $($d.id)"}
            Write-Output "Present $($d.id)"
        } else {
            $null=Invoke-PrinterAction register @{id=$d.id;name=$d.name;location=$d.location;source='simulator'}
            Write-Output "Registered $($d.id)"
        }
        if($d.initialState -and $d.initialState -ne 'in_service'){
            $details=Invoke-PrinterAction detail @{id=$d.id}
            $history=if($module.actionPermissions.history){(Invoke-PrinterAction history @{id=$d.id}).items}else{$details.history}
            if($details.administrativeState -eq 'in_service' -and !$history.Count){
                $null=Invoke-PrinterAction set-state @{id=$d.id;state=$d.initialState;reason=$d.initialReason;expectedReturnAt=$null}
                Write-Output "Initial operational state set for $($d.id)"
            }
        }
    }
} finally {$null=Invoke-RestMethod "$origin/api/auth/logout" -Method Post -Headers $h -MaximumRedirection 0}
