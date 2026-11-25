#requires -Version 7
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path (Split-Path $PSScriptRoot)
$output=Join-Path $root 'artifacts/collector-win-x64'
dotnet publish "$PSScriptRoot/collector/PrinterCollector.csproj" -c Release -r win-x64 --self-contained true -o $output
foreach ($name in 'ipp.example.json','simulator.local.json','simulator.oci.json') {
    Copy-Item -LiteralPath "$PSScriptRoot/collector/$name" -Destination $output
}
Copy-Item -LiteralPath "$PSScriptRoot/README.md" -Destination $output
$zip=Join-Path $root 'artifacts/AdminCore-PrinterCollector-2.0.0-win-x64.zip'
Compress-Archive -Path "$output/*" -DestinationPath $zip -Force
Write-Output $zip
