#requires -Version 7
param([uri]$Server='https://130.61.220.57',
      [string]$Executable=(Join-Path (Split-Path $PSScriptRoot) 'artifacts/desktop-release-win-x64/AdminCore.Desktop.exe'))
$ErrorActionPreference='Stop'
if ($Server.Scheme -ne 'https' -and !($Server.Scheme -eq 'http' -and $Server.IsLoopback)) {throw 'HTTPS required.'}
if ($Server.PathAndQuery -ne '/' -or $Server.UserInfo -or $Server.Fragment){throw 'Use a server origin.'}
$exe=(Get-Item -LiteralPath $Executable).FullName
$path=Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'AdminCore Desktop.lnk'
$shell=New-Object -ComObject WScript.Shell
$link=$shell.CreateShortcut($path)
$link.TargetPath=$exe
$link.Arguments='--server '+$Server.GetLeftPart([UriPartial]::Authority)
$link.WorkingDirectory=Split-Path $exe
$link.IconLocation="$exe,0"
$link.Description='AdminCore Desktop'
$link.Save()
$check=$shell.CreateShortcut($path)
if($check.TargetPath -ne $exe -or $check.Arguments -ne $link.Arguments){throw 'Shortcut verification failed.'}
Write-Output $path
