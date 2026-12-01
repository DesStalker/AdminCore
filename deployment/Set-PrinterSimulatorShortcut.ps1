#requires -Version 5.1
param([string]$Directory,[string]$Config,[string]$CredentialFile)
$ErrorActionPreference='Stop'
if (!$Directory) {
    $Directory=$PSScriptRoot
    if (!(Test-Path -LiteralPath (Join-Path $Directory 'AdminCore.PrinterSimulator.exe'))) {
        $Directory=Join-Path (Split-Path $PSScriptRoot) 'artifacts/final/printer-tools-2.1.0-win-x64'
    }
}
$exe=(Get-Item -LiteralPath (Join-Path $Directory 'AdminCore.PrinterSimulator.exe')).FullName
if(!$Config){$Config=Join-Path $Directory 'fleet.oci.json'}
$settings=(Get-Item -LiteralPath $Config).FullName
$origin=([uri](Get-Content -Raw -LiteralPath $settings | ConvertFrom-Json).server).GetLeftPart([UriPartial]::Authority)
if(!$CredentialFile -and $origin -eq 'https://130.61.220.57'){$CredentialFile=Join-Path $env:LOCALAPPDATA 'AdminCore/operator/oci-collector.xml'}
$launcher=(Get-Item -LiteralPath (Join-Path $Directory 'Start-PrinterSimulator.ps1')).FullName
$ps=(Get-Command powershell.exe -ErrorAction Stop).Source
$path=Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'AdminCore Printer Simulator.lnk'
$shell=New-Object -ComObject WScript.Shell
$link=$shell.CreateShortcut($path)
$link.TargetPath=$ps
$link.Arguments='-NoProfile -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File "'+$launcher+'" -Executable "'+$exe+'" -Config "'+$settings+'" -ExpectedServer "'+$origin+'"'
if($CredentialFile){ $link.Arguments+=' -CredentialFile "'+$CredentialFile+'"' }
$link.WorkingDirectory=Split-Path $exe
$link.IconLocation="$exe,0"
$link.Description='AdminCore Printer Simulator'
$link.Save()
$check=$shell.CreateShortcut($path)
if($check.TargetPath -ne $ps -or $check.Arguments -ne $link.Arguments){throw 'Shortcut verification failed.'}
Write-Output $path
