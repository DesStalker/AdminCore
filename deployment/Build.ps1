#requires -Version 7
param()
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
Push-Location $root
try {
    npm.cmd --prefix src/AdminCore.Web ci --ignore-scripts --no-audit --no-fund
    npm.cmd --prefix src/AdminCore.Web run build
    dotnet build AdminCore.slnx -c Release
    dotnet publish src/AdminCore.Server -c Release -r linux-x64 --no-self-contained -o artifacts/stage5/server-linux-x64
    dotnet publish src/AdminCore.Server -c Release --no-self-contained -o artifacts/stage5/local
    dotnet publish src/AdminCore.Desktop -c Release -r win-x64 --self-contained true -o artifacts/stage5/desktop-win-x64
    dotnet msbuild modules/Notes/Notes.Package.proj
    dotnet msbuild modules/Tasks/Tasks.Package.proj
    dotnet msbuild modules/Printers/Printers.Package.proj
    & "$root/modules/Printers/Build-Collector.ps1"
} finally { Pop-Location }
