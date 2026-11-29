#requires -Version 5.1
<#
.SYNOPSIS
Stages Microsoft's x64 en-US Windows 11 Enterprise Evaluation 26H2 ISO for a registered evaluator.
.DESCRIPTION
Run after completing the Evaluation Center registration. This transfers the installation media
only. Windows Setup handles its own sign-in, activation and license terms later, inside the VM.
#>
[CmdletBinding()]
param([string]$Directory = (Join-Path $env:LOCALAPPDATA 'AdminCore\WindowsQA\Media'))
$ErrorActionPreference = 'Stop'
$expected = 'BC3F24086EBADC94489066B5AD78089E2CF5C3491E90E790BB81A2B199C10E38'
$bytes = [int64]8225329152
$uri = 'https://go.microsoft.com/fwlink/?LinkId=2382600&clcid=0x409&culture=en-us&country=us'
$dest = (New-Item -ItemType Directory -Force -Path $Directory).FullName
$path = Join-Path $dest 'Windows11-EnterpriseEval-26H2-x64-en-US.iso'
function Confirm-Media([string]$File) {
    $item = Get-Item -LiteralPath $File
    if ($item.Length -ne $bytes -or (Get-FileHash -Algorithm SHA256 -LiteralPath $File).Hash -ne $expected) {
        throw "The ISO does not match Microsoft's 26H2 en-US x64 Evaluation digest."
    }
}
if (Test-Path -LiteralPath $path) { Confirm-Media $path; return $path }
if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($dest)).AvailableFreeSpace -lt $bytes + 2GB) {
    throw 'Insufficient space for the installation ISO.'
}
$partial = Join-Path $dest ("download-" + [guid]::NewGuid().ToString('N') + '.partial')
try {
    try {
        Start-BitsTransfer -Source $uri -Destination $partial -Priority Low -DisplayName 'AdminCore QA evaluation media' -ErrorAction Stop
    } catch {
        # BITS may be unavailable in a noninteractive administrator session.
        $curl = Get-Command curl.exe -CommandType Application -ErrorAction Stop
        & $curl.Source --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --retry 3 --output $partial $uri
        if ($LASTEXITCODE -ne 0) { throw "ISO transfer failed with curl exit code $LASTEXITCODE." }
    }
    Confirm-Media $partial
    [IO.File]::Move($partial,$path)
    $path
} finally {
    if ([IO.File]::Exists($partial)) { [IO.File]::Delete($partial) }
}
