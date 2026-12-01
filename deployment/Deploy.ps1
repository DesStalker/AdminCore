#requires -Version 7
param([Parameter(Mandatory)][string]$Target,
      [Parameter(Mandatory)][string]$IdentityFile,
      [Parameter(Mandatory)][string]$KnownHosts,
      [Parameter(Mandatory)][ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$Release,
      [string]$PublishDirectory,
      [switch]$Prepare, [switch]$SwitchCaddy)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
if (!$PublishDirectory) { $PublishDirectory=Join-Path $root 'artifacts/final/server-linux-x64' }
$publish=(Resolve-Path -LiteralPath $PublishDirectory).Path
if (!(Test-Path -LiteralPath "$publish/AdminCore.Server.dll") -or !(Test-Path -LiteralPath "$publish/wwwroot/app.js")) {
    throw 'Expected a published AdminCore server with the web shell.'
}
$sshArgs = @('-o','BatchMode=yes','-o','StrictHostKeyChecking=yes','-o',"UserKnownHostsFile=$KnownHosts",'-i',$IdentityFile)
$upload = (ssh @sshArgs $Target 'mktemp -d /tmp/admincore-deploy.XXXXXXXX').Trim()
if ($upload -notmatch '^/tmp/admincore-deploy\.[a-zA-Z0-9]+$') { throw 'Unexpected staging directory.' }
$bundle = Join-Path ([IO.Path]::GetTempPath()) "admincore-$([guid]::NewGuid()).tar.gz"
try {
    tar -czf $bundle -C $publish .
    scp @sshArgs $bundle "${Target}:$upload/server.tar.gz"
    ssh @sshArgs $Target "mkdir -p '$upload/deployment/db'"
    scp @sshArgs "$PSScriptRoot/activate.sh" "${Target}:$upload/deployment/"
    if ($Prepare) {
        scp @sshArgs "$PSScriptRoot/prepare.sh" "$PSScriptRoot/admincore.service" "$PSScriptRoot/server.env" "${Target}:$upload/deployment/"
        scp @sshArgs "$PSScriptRoot/db/setup.sql" "${Target}:$upload/deployment/db/"
    }
    if ($SwitchCaddy) { scp @sshArgs "$PSScriptRoot/Caddyfile" "${Target}:$upload/deployment/" }
    ssh @sshArgs $Target "mkdir '$upload/server' && tar -xzf '$upload/server.tar.gz' -C '$upload/server'"
    if ($Prepare) { ssh @sshArgs $Target "sudo bash '$upload/deployment/prepare.sh'" }
    ssh @sshArgs $Target "sudo bash '$upload/deployment/activate.sh' '$upload/server' '$Release'"
    if ($SwitchCaddy) {
        # Dedicated OCI host only. Validate the candidate before changing public traffic.
        ssh @sshArgs $Target "sudo caddy validate --adapter caddyfile --config '$upload/deployment/Caddyfile' && sudo cp --backup=numbered /etc/caddy/Caddyfile /etc/caddy/Caddyfile.before-admincore && sudo install -m 0644 '$upload/deployment/Caddyfile' /etc/caddy/Caddyfile && (sudo systemctl reload caddy || { sudo cp /etc/caddy/Caddyfile.before-admincore /etc/caddy/Caddyfile; sudo systemctl reload caddy; exit 1; })"
    }
} finally {
    if (Test-Path -LiteralPath $bundle) { Remove-Item -LiteralPath $bundle }
    ssh @sshArgs $Target "rm -rf -- '$upload'"
}
