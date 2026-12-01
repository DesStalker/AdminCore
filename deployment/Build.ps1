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
    dotnet publish src/AdminCore.Server -c Release -r linux-x64 --no-self-contained -o artifacts/patch211/server-linux-x64
    dotnet publish src/AdminCore.Server -c Release --no-self-contained -o artifacts/patch211/local
    dotnet publish src/AdminCore.Desktop -c Release -r win-x64 --self-contained true -o artifacts/final/desktop-win-x64
    $packages=Join-Path $root 'artifacts/final/modules'
    foreach ($module in 'Notes','Tasks','Printers','Notifications') {
        dotnet msbuild "modules/$module/$module.Package.proj" "-p:ArtifactDir=$packages"
    }
    dotnet msbuild tests/fixture/ReferenceFixture/ReferenceFixture.Package.proj "-p:PackageOutput=$packages/ReferenceFixture-1.1.0.acmod"
    dotnet msbuild tests/fixture/ShellFixture/ShellFixture.Package.proj "-p:ArtifactDir=$packages"
    & "$root/modules/Printers/Build-Collector.ps1"
} finally { Pop-Location }
