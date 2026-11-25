#requires -Version 7
param([Parameter(Mandatory)][uri]$Server, [Parameter(Mandatory)][ValidateSet('local','oci')][string]$Profile)
$ErrorActionPreference = 'Stop'
if ($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)) { throw 'HTTPS required.' }
$base = $Server.GetLeftPart([UriPartial]::Authority)
$dir = Join-Path $env:LOCALAPPDATA 'AdminCore/operator'
function Open-Session([string]$role) {
    $cred = Import-Clixml -LiteralPath (Join-Path $dir "$Profile-$role.xml")
    $login = @{ username = $cred.UserName; password = $cred.GetNetworkCredential().Password } | ConvertTo-Json
    $session = Invoke-RestMethod "$base/api/auth/login" -Method Post -Body $login -ContentType application/json -MaximumRedirection 0
    @{ Authorization = "Bearer $($session.token)"; 'X-AdminCore-Api' = '1' }
}
function Set-PlatformName($headers, $name, [int]$expected) {
    $response = Invoke-WebRequest "$base/api/admin/settings/platform-name" -Method Put -Headers $headers -ContentType application/json -Body (@{value=$name} | ConvertTo-Json) -SkipHttpErrorCheck -MaximumRedirection 0
    if ([int]$response.StatusCode -ne $expected) { throw "Settings write expected HTTP $expected, got $($response.StatusCode)." }
}
function Read-PlatformName($headers) {
    (Invoke-RestMethod "$base/api/settings" -Headers $headers -MaximumRedirection 0).platformName
}
$admin = $null
$user = $null
try {
    $admin = Open-Session admin
    $user = Open-Session user
    $original = Read-PlatformName $user
    $name = 'Перевірка AdminCore ' + [Guid]::NewGuid().ToString('N')
    Set-PlatformName @{} $name 401
    Set-PlatformName $user $name 403
    foreach ($invalid in @('', '  ', ('x' * 101), "a`nb", 42)) { Set-PlatformName $admin $invalid 400 }
    if ((Read-PlatformName $user) -cne $original) { throw 'A rejected request changed the setting.' }
    try {
        Set-PlatformName $admin $name 204
        if ((Read-PlatformName $user) -cne $name) { throw 'Persisted name missing from authenticated GET.' }
    } finally {
        Set-PlatformName $admin $original 204
        if ((Read-PlatformName $user) -cne $original) { throw 'Original platform name was not restored.' }
    }
    Write-Output 'PASS Admin settings write, user read, input validation, anonymous and ordinary-user denial, and restoration'
} finally {
    foreach ($headers in @($admin, $user)) {
        if ($headers) { $null = Invoke-RestMethod "$base/api/auth/logout" -Method Post -Headers $headers -MaximumRedirection 0 }
    }
}
