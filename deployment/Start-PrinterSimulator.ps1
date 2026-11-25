#requires -Version 5.1
param([Parameter(Mandatory)][string]$Executable,[Parameter(Mandatory)][string]$Config,[string]$CredentialFile,[string]$ExpectedServer)
$ErrorActionPreference='Stop'
$exe=(Get-Item -LiteralPath $Executable).FullName
$settings=(Get-Item -LiteralPath $Config).FullName
$origin=([uri](Get-Content -Raw -LiteralPath $settings | ConvertFrom-Json).server).GetLeftPart([UriPartial]::Authority)
$oldName=$env:ADMINCORE_COLLECTOR_USER
$oldSecret=$env:ADMINCORE_COLLECTOR_PASSWORD
try {
    $env:ADMINCORE_COLLECTOR_USER=$null
    $env:ADMINCORE_COLLECTOR_PASSWORD=$null
    if($CredentialFile -and $origin -ceq $ExpectedServer -and (Test-Path -LiteralPath $CredentialFile)){
        $cred=Import-Clixml -LiteralPath $CredentialFile
        $env:ADMINCORE_COLLECTOR_USER=$cred.UserName
        $env:ADMINCORE_COLLECTOR_PASSWORD=$cred.GetNetworkCredential().Password
    }
    Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList '--config',('"' + $settings + '"')
} finally { $env:ADMINCORE_COLLECTOR_USER=$oldName; $env:ADMINCORE_COLLECTOR_PASSWORD=$oldSecret }
