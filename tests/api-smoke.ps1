#requires -Version 7
param([Parameter(Mandatory)][uri]$Server, [Parameter(Mandatory)][ValidateSet('local','oci')][string]$Profile)
$ErrorActionPreference = 'Stop'
$base = $Server.GetLeftPart([UriPartial]::Authority)
if ($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)) { throw 'HTTPS required.' }
$directory = Join-Path $env:LOCALAPPDATA 'AdminCore/operator'
function Login-As([string]$Role) {
    $cred = Import-Clixml -LiteralPath (Join-Path $directory "$Profile-$Role.xml")
    $body = @{username=$cred.UserName; password=$cred.GetNetworkCredential().Password} | ConvertTo-Json
    (Invoke-RestMethod "$base/api/auth/login" -Method Post -ContentType application/json -Body $body).token
}
function Request($Method, $Path, $Expected, $Token, $Body=$null, $Api='1') {
    $headers = @{'X-AdminCore-Api'=$Api}
    if ($Token) { $headers.Authorization="Bearer $Token" }
    $argsMap = @{Uri="$base$Path"; Method=$Method; Headers=$headers; SkipHttpErrorCheck=$true}
    if ($Body -is [byte[]]) { $argsMap.Body=$Body; $argsMap.ContentType='application/octet-stream' }
    elseif ($null -ne $Body) { $argsMap.Body=ConvertTo-Json $Body -Compress; $argsMap.ContentType='application/json' }
    $response = Invoke-WebRequest @argsMap
    if ([int]$response.StatusCode -ne $Expected) { throw "$Method $Path expected $Expected, got $($response.StatusCode)" }
    Write-Host "$Expected $Method $Path"
    return $response.Content
}
$admin = Login-As admin
$demo = Login-As user
$viewer = Login-As viewer
$cap = '/api/broker/notes/notes.count'
$list = '/api/modules/notes/actions/list'
$toggle = '/api/admin/modules/notes/enabled'
try {
    $null = Request GET /healthz 200
    $null = Request POST /api/admin/modules/import 401
    $null = Request PUT $toggle 401
    $null = Request POST /api/modules/notes/actions/create 401 $null @{text='discard'}
    $null = Request GET /api/admin/modules 403 $demo
    $null = Request POST /api/admin/modules/import 403 $demo
    $null = Request PUT $toggle 403 $demo @{enabled=$false}
    $null = Request GET /api/modules 426 $demo $null '99'
    $visible = Request GET /api/modules 200 $viewer
    if ($visible -ne '[]') { throw 'The permissionless viewer sees a module.' }
    $null = Request GET /api/modules/notes/assets/desktop 403 $viewer
    $null = Request POST $list 403 $viewer @{}
    $null = Request POST $cap 403 $viewer @{}
    $before = (Request POST $cap 200 $demo @{} | ConvertFrom-Json).count
    if ($before -lt 2) { throw 'Two client-created notes are required.' }
    $null = Request POST /api/admin/modules/import 400 $admin ([byte[]](1,2,3,4))
    $null = Request POST /api/modules/notes/actions/create 400 $demo @{text=' '}
    $null = Request POST /api/broker/missing/probe 404 $demo @{}
    try {
        $null = Request PUT $toggle 200 $admin @{enabled=$false}
        if ((Request GET /api/modules 200 $demo) -ne '[]') { throw 'Disabled module still visible.' }
        $null = Request POST $cap 503 $demo @{}
        $null = Request POST $list 503 $demo @{}
        $null = Request GET /api/modules/notes/assets/web 503 $demo
    } finally { $null = Request PUT $toggle 200 $admin @{enabled=$true} }
    $after = (Request POST $cap 200 $demo @{} | ConvertFrom-Json).count
    if ($after -ne $before) { throw 'Note count changed.' }
    $null = Request POST /api/auth/logout 204 $viewer
    $null = Request GET /api/modules 401 $viewer
    Write-Host "Verified restore of $after notes after enable."
} finally {
    $null = Request POST /api/auth/logout 204 $admin
    $null = Request POST /api/auth/logout 204 $demo
}
