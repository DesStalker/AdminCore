#requires -Version 7
param([Parameter(Mandatory)][uri]$Server, [Parameter(Mandatory)][string]$AdminCredential,
      [Parameter(Mandatory)][string]$UserCredential, [string[]]$Permissions = @())
$ErrorActionPreference = 'Stop'
if ($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)) { throw 'HTTPS required.' }
$admin = Import-Clixml -LiteralPath $AdminCredential
$user = Import-Clixml -LiteralPath $UserCredential
$origin = $Server.GetLeftPart([UriPartial]::Authority)
$login = @{ username=$admin.UserName; password=$admin.GetNetworkCredential().Password } | ConvertTo-Json
$session = Invoke-RestMethod "$origin/api/auth/login" -Method Post -ContentType application/json -Body $login
$headers = @{Authorization="Bearer $($session.token)"; 'X-AdminCore-Api'='1'}
try {
    $body = @{username=$user.UserName; password=$user.GetNetworkCredential().Password; permissions=$Permissions} | ConvertTo-Json
    $response = Invoke-WebRequest "$origin/api/admin/users" -Method Post -Headers $headers -Body $body -ContentType application/json -SkipHttpErrorCheck
    if ($response.StatusCode -ne 201) { throw "Create user returned HTTP $($response.StatusCode)." }
    Write-Output "Created $($user.UserName)."
} finally { Invoke-RestMethod "$origin/api/auth/logout" -Method Post -Headers $headers | Out-Null }
