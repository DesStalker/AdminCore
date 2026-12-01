#requires -Version 7
param([string]$Publish='artifacts/final/server-linux-x64',
      [string]$Installer='artifacts/final/AdminCore-Desktop-2.1.0-win-x64-Setup.exe',
      [string]$Destination='artifacts/final/native-server')
$ErrorActionPreference='Stop'
$source=Get-Item -LiteralPath $Publish
$setup=Get-Item -LiteralPath $Installer
if(!(Test-Path -LiteralPath (Join-Path $source.FullName 'AdminCore.Server.dll')) -or
   !(Test-Path -LiteralPath (Join-Path $source.FullName 'wwwroot/index.html'))){throw 'Expected a published AdminCore server.'}
if ($setup.Name -cne 'AdminCore-Desktop-2.1.0-win-x64-Setup.exe' -or $setup.VersionInfo.ProductVersion.Trim() -ne '2.1.0'){
    throw 'Expected the stable 2.1.0 Windows installer.'
}
if(Test-Path -LiteralPath $Destination){throw 'Choose a new staging directory to avoid including stale files.'}
$stage=New-Item -ItemType Directory -Path $Destination
foreach($entry in Get-ChildItem -LiteralPath $source.FullName -Force){Copy-Item -LiteralPath $entry.FullName -Destination $stage.FullName -Recurse}
$downloads=New-Item -ItemType Directory -Path (Join-Path $stage.FullName 'desktop-download')
$installed=Copy-Item -LiteralPath $setup.FullName -Destination $downloads.FullName -PassThru
$hash=(Get-FileHash -Algorithm SHA256 -LiteralPath $installed.FullName).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($installed.FullName+'.sha256',$hash+[char]10,[Text.Encoding]::ASCII)
Write-Output $stage.FullName
