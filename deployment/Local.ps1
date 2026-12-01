#requires -Version 7
param([ValidateSet('Prepare','Run','CreateAdmin','RotateAdmin')][string]$Action = 'Run')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$storage = Join-Path $env:LOCALAPPDATA 'AdminCore/operator'
$database = Join-Path $storage 'local-db.xml'
$clusters = @(wsl -d Ubuntu -u root --exec pg_lsclusters --no-header | ForEach-Object {
    $values = $_.Trim() -split '\s+'
    if ($values.Count -ge 4) {
        [pscustomobject]@{Version=$values[0]; Name=$values[1]; Port=$values[2]; Status=$values[3]}
    }
})
$existing = @($clusters | Where-Object Name -eq 'admincore_dev')
if ($existing.Count -gt 1 -or ($existing.Count -eq 1 -and $existing[0].Port -ne '55432')) {
    throw 'Expected one admincore_dev cluster on port 55432.'
}
if ($existing.Count -eq 0 -and ($clusters | Where-Object Port -eq '55432')) {
    throw 'The local AdminCore port is already assigned to a different PostgreSQL cluster.'
}
if ($existing.Count -eq 1 -and $existing[0].Status -notlike 'online*') {
    wsl -d Ubuntu -u root --exec pg_ctlcluster $existing[0].Version admincore_dev start
}

if ($Action -eq 'Prepare') {
    New-Item -ItemType Directory -Force $storage | Out-Null
    if (!(Test-Path -LiteralPath $database)) {
        $bytes = [System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        $secret = ConvertTo-SecureString ([Convert]::ToHexString($bytes)) -AsPlainText -Force
        [pscredential]::new('local-db',$secret) | Export-Clixml $database
    }
    $secret = (Import-Clixml $database).GetNetworkCredential().Password
    # Dedicated WSL cluster; leave the distribution's main cluster untouched.
    if (!$existing.Count) {
        $v = (wsl -d Ubuntu -- sh -c 'ls -1 /usr/lib/postgresql | sort -V | tail -1').Trim()
        if ($v -notmatch '^\d+$' -or [int]$v -lt 16) { throw 'Install PostgreSQL 16+ in WSL Ubuntu first.' }
        wsl -d Ubuntu -u root --exec pg_createcluster $v admincore_dev -p 55432 --start
    }
    $sql = Get-Content -LiteralPath "$PSScriptRoot/db/setup.sql" -Raw
    $sql += "`nALTER ROLE admincore PASSWORD '$secret';`nALTER ROLE admincore_provisioner PASSWORD '$secret';"
    $sql | wsl -d Ubuntu -u root --exec /usr/sbin/runuser -u postgres -- psql -X -p 55432 -d postgres -v ON_ERROR_STOP=1
    return
}
if (!$existing.Count) { throw 'Initialize the local cluster with Local.ps1 Prepare first.' }
$secret = (Import-Clixml $database).GetNetworkCredential().Password
$env:AdminCore__CoreConnection = "Host=127.0.0.1;Port=55432;Database=admincore;Username=admincore;Password=$secret"
$env:AdminCore__ProvisionerConnection = "Host=127.0.0.1;Port=55432;Database=postgres;Username=admincore_provisioner;Password=$secret"
$env:AdminCore__ModuleRoot = Join-Path $env:LOCALAPPDATA 'AdminCore/local/modules'
$env:ASPNETCORE_URLS = 'http://127.0.0.1:5080'
$hostDll = Join-Path $root 'artifacts/patch211/local/AdminCore.Server.dll'
if (!$env:AdminCore__DesktopDistribution) {
    $env:AdminCore__DesktopDistribution = Join-Path $root 'artifacts/patch211/native-server/desktop-download'
}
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
