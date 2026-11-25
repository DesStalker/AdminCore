#requires -Version 7
param([Parameter(Mandatory)][pscredential]$Admin,[Parameter(Mandatory)][pscredential]$User,
      [uri]$Server='http://127.0.0.1:5086')
$ErrorActionPreference='Stop'
if(!$Server.IsLoopback){throw 'Use a local, disposable server. This scenario temporarily restricts ordinary access.'}
$base=$Server.GetLeftPart([UriPartial]::Authority)
function Call($Method,$Path,$Expected,$Token=$null,$Data=$null,$Version=$null,[string]$Api='2') {
    $headers=@{'X-AdminCore-Api'=$Api}
    if($Token){$headers.Authorization="Bearer $Token"}
    if($Version){$headers['X-AdminCore-Module-Version']=$Version}
    $argsHttp=@{Method=$Method;Uri="$base$Path";Headers=$headers;SkipHttpErrorCheck=$true;MaximumRedirection=0}
    if($null -ne $Data){$argsHttp.ContentType='application/json';$argsHttp.Body=ConvertTo-Json $Data}
    $reply=Invoke-WebRequest @argsHttp
    if([int]$reply.StatusCode -ne $Expected){throw "$Method $Path returned $($reply.StatusCode), expected $Expected"}
    if($reply.Content){return $reply.Content|ConvertFrom-Json -NoEnumerate}
}
function Login([pscredential]$Account,$Code){Call POST '/api/auth/login' $Code $null @{username=$Account.UserName;password=$Account.GetNetworkCredential().Password}}
$a=(Login $Admin 200).token
$u=$null
try{
    $initial=(Call GET '/api/admin/access' 200 $a).restricted
    if($initial){throw 'Run on an unrestricted fixture.'}
    $u=(Login $User 200).token
    $m=(Call GET '/api/modules' 200 $u)|Where-Object id -EQ 'tasks'
    if(!$m){throw 'Fixture requires Task Manager granted to the ordinary user.'}
    $null=Call PUT '/api/admin/access' 401 $null @{restricted=$true}
    $null=Call PUT '/api/admin/access' 403 $u @{restricted=$true}
    $null=Call PUT '/api/admin/access' 400 $a @{}
    $null=Call PUT '/api/admin/access' 200 $a @{restricted=$true}
    try {
        if((Login $User 503).code -ne 'access_restricted'){throw 'Expected maintenance reason for authenticated user.'}
        $null=Call POST '/api/auth/login' 401 $null @{username=$User.UserName;password='invalid-test-password'}
        foreach($route in '/api/heartbeat','/api/modules','/api/modules/tasks/assets/web','/api/modules/tasks/assets/desktop'){
            if((Call GET $route 503 $u $null $m.version).code -ne 'access_restricted'){throw "Wrong reason on $route"}
        }
        $null=Call POST '/api/modules/tasks/actions/create' 503 $u @{description='Denied';priority='normal'} $m.version
        $null=Call POST '/api/broker/tasks/tasks.prefill' 503 $u @{} $m.version
        $null=Call GET '/api/admin/users' 200 $a
        $session=(Login $Admin 200).token
        $null=Call POST '/api/auth/logout' 204 $session
        $null=Call POST '/api/auth/logout' 204 $u
        $u=$null
        'PASS temporary restriction blocked existing user reads, writes, assets, broker and new user logins, with admin login, management and logout available.'
    } finally { $null=Call PUT '/api/admin/access' 200 $a @{restricted=$false} }
    $u=(Login $User 200).token
    $null=Call POST '/api/modules/tasks/actions/list' 426 $u @{} $null '1'
    $null=Call POST '/api/modules/tasks/actions/list' 409 $u @{} '0.0.1'
    $null=Call POST '/api/modules/tasks/actions/list' 200 $u @{} $m.version
    'PASS service resumed, and server still required compatible client and module versions.'
} finally {
    if($u){$null=Call POST '/api/auth/logout' 204 $u}
    $null=Call POST '/api/auth/logout' 204 $a
}
