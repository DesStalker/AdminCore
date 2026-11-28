#requires -Version 7
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path (Split-Path $PSScriptRoot)
$output=Join-Path $root 'artifacts/rc3.2/printer-tools-2.1.0-win-x64'
dotnet publish "$PSScriptRoot/collector/PrinterCollector.csproj" -c Release -r win-x64 --self-contained true -o $output
dotnet publish "$PSScriptRoot/simulator/PrinterSimulator.csproj" -c Release -r win-x64 --self-contained true -o $output
foreach ($name in 'ipp.example.json','simulator.local.json','simulator.oci.json','fleet.local.json','fleet.oci.json') {
    Copy-Item -LiteralPath "$PSScriptRoot/collector/$name" -Destination $output
}
Copy-Item -LiteralPath "$PSScriptRoot/README.md" -Destination $output
Copy-Item -LiteralPath "$PSScriptRoot/COLLECTOR-FIELD-GUIDE.md" -Destination $output
foreach($name in 'Initialize-PrinterSimulatorFleet.ps1','Start-PrinterSimulator.ps1','Set-PrinterSimulatorShortcut.ps1'){
    Copy-Item -LiteralPath "$root/deployment/$name" -Destination $output
}
$zip=Join-Path $root 'artifacts/rc3.2/AdminCore-PrinterCollector-2.1.0-win-x64.zip'
Compress-Archive -Path "$output/*" -DestinationPath $zip -Force
Write-Output $zip
