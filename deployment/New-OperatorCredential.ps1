#requires -Version 7
param([Parameter(Mandatory)][ValidatePattern('^[a-z0-9-]+$')][string]$Name,
      [Parameter(Mandatory)][string]$Username)
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:LOCALAPPDATA 'AdminCore/operator'
New-Item -ItemType Directory -Force $dir | Out-Null
$path = Join-Path $dir "$Name.xml"
if (Test-Path -LiteralPath $path) { throw 'Credential already exists.' }
$password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
$secret = ConvertTo-SecureString $password -AsPlainText -Force
[pscredential]::new($Username,$secret) | Export-Clixml -LiteralPath $path
