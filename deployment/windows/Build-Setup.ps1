#requires -Version 7
param(
    [string]$DesktopDist='artifacts/final/desktop-win-x64',
    [string]$OutputDirectory='artifacts/final',
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version='2.1.0',
    [string]$Compiler
)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
if(!$Compiler){
    $Compiler=@("$env:LOCALAPPDATA/Programs/Inno Setup 6/ISCC.exe","${env:ProgramFiles(x86)}/Inno Setup 6/ISCC.exe") |
        Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
    if(!$Compiler){$Compiler=(Get-Command ISCC.exe -ErrorAction Stop).Source}
}
$payload=(Resolve-Path -LiteralPath $DesktopDist).Path
$output=(New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
$deps=Get-Content "$payload/AdminCore.Desktop.deps.json" -Raw | ConvertFrom-Json
if(!$deps.runtimeTarget.name.EndsWith('/win-x64') -or !(Test-Path "$payload/coreclr.dll")){throw 'Expected a self-contained win-x64 publish.'}
& $Compiler '/Qp' "/DPayload=$payload" "/DOutput=$output" "/DBuildVersion=$Version" "$PSScriptRoot/AdminCore.iss"
$setup=Get-Item -LiteralPath "$output/AdminCore-Desktop-$Version-win-x64-Setup.exe"
if($setup.VersionInfo.ProductVersion.Trim() -ne $Version){throw 'Unexpected installer product version.'}
$setup.FullName
