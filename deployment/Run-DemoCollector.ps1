#requires -Version 7
param([switch]$Once, [ValidateSet('oci','local')][string]$Profile='oci')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$cred=Import-Clixml "$env:LOCALAPPDATA/AdminCore/operator/$Profile-collector.xml"
$start=[Diagnostics.ProcessStartInfo]::new((Join-Path $root 'artifacts/printer-tools-2.1.0-win-x64/AdminCore.PrinterCollector.exe'))
$start.UseShellExecute=$false
$start.ArgumentList.Add('simulate')
$start.ArgumentList.Add((Join-Path $root "modules/Printers/collector/simulator.$Profile.json"))
if($Once){$start.ArgumentList.Add('--once')}
$start.Environment['ADMINCORE_COLLECTOR_USER']=$cred.UserName
$start.Environment['ADMINCORE_COLLECTOR_PASSWORD']=$cred.GetNetworkCredential().Password
$child=[Diagnostics.Process]::Start($start)
try {$child.WaitForExit(); if($child.ExitCode -ne 0){throw "Collector exited with $($child.ExitCode)."}}
finally {if(!$child.HasExited){$child.Kill()};$child.Dispose()}
