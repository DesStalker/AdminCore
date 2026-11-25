#requires -Version 7
param([Parameter(Mandatory)][pscredential]$Admin,[uri]$Server='http://127.0.0.1:5080')
$ErrorActionPreference='Stop'
if (!$Server.IsLoopback) { throw 'This test creates a disposable local user.' }
$origin=$Server.GetLeftPart([UriPartial]::Authority)
$id='qa-access-'+[guid]::NewGuid().ToString('N').Substring(0,10)
function RandomPassword { [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(20)) }
function Call($method,$path,$code,$token,$body=$null,$version='2') {
    $headers=@{'X-AdminCore-Api'=$version}
    if($token){$headers.Authorization="Bearer $token"}
    $params=@{Uri="$origin$path";Method=$method;Headers=$headers;SkipHttpErrorCheck=$true;MaximumRedirection=0}
    if($null -ne $body){$params.Body=ConvertTo-Json $body -Depth 5;$params.ContentType='application/json'}
    $r=Invoke-WebRequest @params
    if([int]$r.StatusCode -ne $code){throw "$method $path expected $code, got $($r.StatusCode)"}
    if($r.Content){return $r.Content | ConvertFrom-Json -NoEnumerate}
}
function LoginUser($name,$password,$code){Call POST '/api/auth/login' $code $null @{username=$name;password=$password}}
$adminToken=(LoginUser $Admin.UserName $Admin.GetNetworkCredential().Password 200).token
$p1=RandomPassword
$p2=RandomPassword
$path="/api/admin/users/$id"
try {
    $null=Call POST /api/admin/users 201 $adminToken @{username=$id;password=$p1;displayName='Тест дозволів';workplace='Лабораторія'}
    $token=(LoginUser $id $p1 200).token
    $beat=Call GET /api/heartbeat 200 $token
    if($beat.modules.Count -ne 0 -or $beat.profile.workplace -ne 'Лабораторія'){throw 'Unexpected initial profile or catalog'}
    $null=Call PUT $path 403 $token @{isAdmin=$true}
    $u=Call PUT $path 200 $adminToken @{revision=$beat.profile.revision;permissions=@('tasks.view')}
    $null=Call PUT $path 409 $adminToken @{revision=$beat.profile.revision;active=$false}
    $beat=Call GET /api/heartbeat 200 $token
    if('tasks' -notin $beat.modules.id){throw 'Heartbeat did not pick up grant'}
    $null=Call POST /api/modules/tasks/actions/list 426 $token @{} '1'
    $null=Call POST /api/modules/tasks/actions/list 409 $token @{}
    $null=Call PUT $path 200 $adminToken @{isAdmin=$true}
    $null=Call GET /api/admin/users 200 $token
    $null=Call PUT $path 200 $adminToken @{isAdmin=$false;password=$p2}
    $null=Call GET /api/heartbeat 401 $token
    $null=LoginUser $id $p1 401
    $next=(LoginUser $id $p2 200).token
    $null=Call GET /api/admin/users 403 $next
    $null=Call PUT $path 200 $adminToken @{active=$false}
    $null=Call GET /api/heartbeat 401 $next
    $null=LoginUser $id $p2 401
    'PASS default denial, profile, live permission refresh, version gates, revision conflict, admin promotion/demotion, password reset, session revocation and deactivation.'
} finally {
    $users=Call GET /api/admin/users 200 $adminToken
    if($users.username -contains $id){$null=Call PUT $path 200 $adminToken @{active=$false;isAdmin=$false;permissions=@()}}
    $null=Call POST /api/auth/logout 204 $adminToken
}
