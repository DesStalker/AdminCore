#requires -Version 7
param([Parameter(Mandatory)][string]$Target,[Parameter(Mandatory)][string]$IdentityFile,
      [Parameter(Mandatory)][string]$KnownHosts)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$store = Join-Path $env:LOCALAPPDATA 'AdminCore'
$private = Join-Path $store 'operator'
$backups = Join-Path $store 'backups'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
foreach ($dir in @($private,$backups)) {
    New-Item -Force -ItemType Directory $dir | Out-Null
    icacls $dir /inheritance:r /grant:r "*${sid}:(OI)(CI)F" | Out-Null
}
$env:Path += ";$env:LOCALAPPDATA/Microsoft/WinGet/Links"
$identity = Join-Path $private 'backup.agekey'
if (!(Test-Path -LiteralPath $identity)) { age-keygen -o $identity }
$recipient = (age-keygen -y $identity).Trim()
$sshArgs = @('-o','BatchMode=yes','-o','StrictHostKeyChecking=yes','-o',"UserKnownHostsFile=$KnownHosts",'-i',$IdentityFile)
$remote = (ssh @sshArgs $Target 'mktemp -d /tmp/admincore-backup.XXXXXXXX').Trim()
if ($remote -notmatch '^/tmp/admincore-backup\.[a-zA-Z0-9]+$') { throw 'Unexpected remote directory.' }
$archive = Join-Path $backups "admincore-$([DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')).tar.gz"
try {
    scp @sshArgs "$PSScriptRoot/backup.sh" "${Target}:$remote/"
    ssh @sshArgs $Target "sudo bash '$remote/backup.sh' '$remote/backup.tar.gz' && sudo chown --reference='$remote' '$remote/backup.tar.gz'"
    scp @sshArgs "${Target}:$remote/backup.tar.gz" $archive
    age -r $recipient -o "$archive.age" $archive
    Write-Output "$archive.age"
} finally {
    if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive }
    ssh @sshArgs $Target "sudo rm -rf -- '$remote'"
}
