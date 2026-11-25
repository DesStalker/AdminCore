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
    dotnet publish src/AdminCore.Server -c Release -r linux-x64 --no-self-contained -o artifacts/server-linux-x64
    dotnet publish src/AdminCore.Server -c Release --no-self-contained -o artifacts/local
    dotnet publish src/AdminCore.Desktop -c Release -r win-x64 --self-contained true -o artifacts/desktop-win-x64
    dotnet msbuild modules/Notes/Notes.Package.proj
} finally { Pop-Location }
