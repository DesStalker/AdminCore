#requires -Version 7
param([ValidateSet('Prepare','Run','CreateAdmin','RotateAdmin')][string]$Action = 'Run')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$storage = Join-Path $env:LOCALAPPDATA 'AdminCore/operator'
$database = Join-Path $storage 'local-db.xml'

if ($Action -eq 'Prepare') {
    New-Item -ItemType Directory -Force $storage | Out-Null
    if (!(Test-Path -LiteralPath $database)) {
        $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        $secret = ConvertTo-SecureString ([Convert]::ToHexString($bytes)) -AsPlainText -Force
        [pscredential]::new('local-db',$secret) | Export-Clixml $database
    }
    $secret = (Import-Clixml $database).GetNetworkCredential().Password
    # Dedicated WSL cluster; leave the distribution's main cluster untouched.
    $v = (wsl -d Ubuntu -- sh -c 'ls -1 /usr/lib/postgresql | sort -V | tail -1').Trim()
    if ($v -notmatch '^\d+$' -or [int]$v -lt 16) { throw 'Install PostgreSQL 16+ in WSL Ubuntu first.' }
    wsl -d Ubuntu -u root -- bash -c "if ! test -d /etc/postgresql/$v/admincore_dev; then pg_createcluster $v admincore_dev -p 55432; fi; pg_ctlcluster $v admincore_dev status >/dev/null || pg_ctlcluster $v admincore_dev start"
    $sql = Get-Content -LiteralPath "$PSScriptRoot/db/setup.sql" -Raw
    $sql += "`nALTER ROLE admincore PASSWORD '$secret';`nALTER ROLE admincore_provisioner PASSWORD '$secret';"
    $sql | wsl -d Ubuntu -u root -- runuser -u postgres -- psql -X -p 55432 -d postgres -v ON_ERROR_STOP=1
    return
}
$secret = (Import-Clixml $database).GetNetworkCredential().Password
$env:AdminCore__CoreConnection = "Host=127.0.0.1;Port=55432;Database=admincore;Username=admincore;Password=$secret"
$env:AdminCore__ProvisionerConnection = "Host=127.0.0.1;Port=55432;Database=postgres;Username=admincore_provisioner;Password=$secret"
$env:AdminCore__ModuleRoot = Join-Path $env:LOCALAPPDATA 'AdminCore/local/modules'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5080'
$hostDll = Join-Path $root 'artifacts/stage5/local/AdminCore.Server.dll'
wsl -d Ubuntu -u root -- bash -c 'for i in {1..20}; do pg_isready -q -p 55432 && exit 0; sleep 0.5; done; exit 1'
if ($Action -in 'CreateAdmin','RotateAdmin') {
    $credential = Import-Clixml (Join-Path $storage 'local-admin.xml')
    $verb = if ($Action -eq 'CreateAdmin') { 'create-admin' } else { 'rotate-admin' }
    $credential.GetNetworkCredential().Password | dotnet $hostDll $verb $credential.UserName
} else {
    # Keep WSL running while the native Windows server uses its PostgreSQL listener.
    $keepAlive = [Diagnostics.ProcessStartInfo]::new('wsl.exe','-d Ubuntu --exec /bin/cat')
    $keepAlive.UseShellExecute = $false
    $keepAlive.CreateNoWindow = $true
    $keepAlive.RedirectStandardInput = $true
    $wsl = [Diagnostics.Process]::Start($keepAlive)
    try { dotnet $hostDll } finally { $wsl.StandardInput.Close(); $wsl.Dispose() }
}
