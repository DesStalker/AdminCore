#requires -Version 7
param([Parameter(Mandatory)][uri]$Server,[Parameter(Mandatory)][pscredential]$Admin,
      [Parameter(Mandatory)][pscredential]$Demo,[Parameter(Mandatory)][pscredential]$Collector)
$ErrorActionPreference='Stop'
if ($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)) {throw 'HTTPS required.'}
if (@($Admin.UserName,$Demo.UserName,$Collector.UserName | Sort-Object -Unique).Length -ne 3){throw 'Use distinct accounts.'}
$base=$Server.GetLeftPart([UriPartial]::Authority)
$headers=@{'X-AdminCore-Api'='2'}
function Send-Json($method,$path,$data) {
    Invoke-RestMethod "$base$path" -Headers $headers -MaximumRedirection 0 -Method $method -ContentType application/json -Body ($data|ConvertTo-Json -Depth 5)
}
$session=Send-Json Post '/api/auth/login' @{username=$Admin.UserName;password=$Admin.GetNetworkCredential().Password}
$headers.Authorization="Bearer $($session.token)"
try {
    $users=Invoke-RestMethod "$base/api/admin/users" -Headers $headers -MaximumRedirection 0
    $operatorDemo=$users | Where-Object username -EQ $Demo.UserName
    $grants=@('notes.use','tasks.view','tasks.create','printers.view','notifications.view')
    if($operatorDemo){
        if($operatorDemo.isAdmin -or !$operatorDemo.active){throw 'Expected an active ordinary demo account.'}
        $edit=@{permissions=@(($grants+$operatorDemo.permissions)|Sort-Object -Unique);revision=$operatorDemo.revision}
        if(!$operatorDemo.displayName){$edit.displayName='Демонстраційний користувач'}
        if(!$operatorDemo.workplace){$edit.workplace='Навчальна лабораторія'}
        $null=Send-Json Put "/api/admin/users/$([uri]::EscapeDataString($Demo.UserName))" $edit
    }else{
        $null=Send-Json Post '/api/admin/users' @{username=$Demo.UserName;password=$Demo.GetNetworkCredential().Password;
            permissions=$grants;displayName='Демонстраційний користувач';workplace='Навчальна лабораторія'}
    }
    $service=$users | Where-Object username -EQ $Collector.UserName
    $ingest=@('printers.view','printers.ingest')
    if(!$service){
        $null=Send-Json Post '/api/admin/users' @{username=$Collector.UserName;password=$Collector.GetNetworkCredential().Password;
            permissions=$ingest;displayName='Printer Collector'}
    }elseif($service.isAdmin -or !$service.active -or (Compare-Object $service.permissions $ingest)){
        throw 'Existing collector account has a different access policy.'
    }
    $modules=Invoke-RestMethod "$base/api/admin/modules" -Headers $headers -MaximumRedirection 0
    $printers=$modules|Where-Object id -CEQ printers
    if(!$printers.available){throw 'Install and enable Printer Monitoring first.'}
    $headers['X-AdminCore-Module-Version']=$printers.version
    $list=Send-Json Post '/api/modules/printers/actions/list' @{}
    if(!($list|Where-Object id -CEQ 'demo-lab-01')){
        $null=Send-Json Post '/api/modules/printers/actions/register' @{id='demo-lab-01';name='Демонстраційний принтер';location='Навчальна лабораторія';source='simulator'}
    }
    'Demo grants and labelled simulator inventory entry are ready.'
}finally{$null=Invoke-RestMethod "$base/api/auth/logout" -Method Post -Headers $headers -MaximumRedirection 0}
