#requires -Version 5.1
#requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$IsoPath,
    # Microsoft Windows 11 Enterprise Evaluation 26H2, x64 en-US.
    # For separately licensed media supply the digest published by its issuer.
    [ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ExpectedSha256 =
        'BC3F24086EBADC94489066B5AD78089E2CF5C3491E90E790BB81A2B199C10E38'
)
$ErrorActionPreference = 'Stop'
$vmName = 'AdminCore QA'
$root = Join-Path $env:ProgramData 'AdminCore-QA'
$statePath = Join-Path $root 'qa-vm.json'
Import-Module Hyper-V -ErrorAction Stop
$switch = @(Get-VMSwitch | Where-Object {
    $_.Id -eq [guid]'c08cb7b8-9b3c-408e-8e30-5e16a3aeb444' -and $_.SwitchType -eq 'Internal'
})
if ($switch.Count -ne 1) { throw 'Windows-managed Default Switch NAT is unavailable.' }
if (@(Get-VM | Where-Object Name -eq $vmName).Count -or (Test-Path -LiteralPath $root)) {
    throw "Expected a fresh QA VM and storage directory. Inspect any existing '$vmName' or '$root' before proceeding."
}
$source = Get-Item -LiteralPath $IsoPath
if ($source.PSIsContainer -or $source.Extension -ne '.iso' -or $source.FullName.StartsWith('\\')) {
    throw 'Use a local Windows installation ISO.'
}
$free = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($root)).AvailableFreeSpace
if ($free -lt (80GB + $source.Length + 8GB)) { throw 'Insufficient host storage headroom.' }
if (((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory * 1KB) -lt 8GB) {
    throw 'Less than 8 GiB of RAM is currently available. Retry when the host is less busy.'
}
if ((Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash -ne $ExpectedSha256) { throw 'ISO SHA-256 mismatch.' }
if (-not $PSCmdlet.ShouldProcess($vmName, "Create a new Generation 2 QA VM in $root")) { return }

# This directory is new. Set its ACL before putting any media, state or VM files in it.
$security = New-Object System.Security.AccessControl.DirectorySecurity
$security.SetAccessRuleProtection($true,$false)
foreach ($sid in 'S-1-5-18','S-1-5-32-544') {
    $identity = [Security.Principal.SecurityIdentifier]::new($sid)
    $security.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $identity,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
}
$directory = [IO.Directory]::CreateDirectory($root)
Set-Acl -LiteralPath $directory.FullName -AclObject $security
$machinePath = Join-Path $root 'Machine'
$diskPath = Join-Path $machinePath 'AdminCore-QA.vhdx'
$privateIso = Join-Path $root 'Setup.iso'
$null = New-Item -ItemType Directory -Path $machinePath
Copy-Item -LiteralPath $source.FullName -Destination $privateIso -ErrorAction Stop
if ((Get-FileHash -LiteralPath $privateIso).Hash -ne $ExpectedSha256) { throw 'Private ISO copy failed verification.' }
# Keep a partial creation for inspection if a provisioning command fails.
$vm = New-VM -Name $vmName -Generation 2 -MemoryStartupBytes 4GB -Path $machinePath -NewVHDPath $diskPath -NewVHDSizeBytes 80GB -SwitchName $switch[0].Name
function Write-State([string]$phase) {
    $state = [ordered]@{ vmId=$vm.Id.ToString(); vmName=$vmName; computerName='AC-QA-W11'
        purpose='AdminCoreDesktopQA'; phase=$phase; isoSha256=$ExpectedSha256; diskPath=$diskPath }
    $state | ConvertTo-Json | Set-Content -LiteralPath $statePath -Encoding UTF8
}
Write-State 'configuring'
Set-VM -VM $vm -AutomaticStartAction Nothing -AutomaticStopAction ShutDown -CheckpointType Standard -AutomaticCheckpointsEnabled $false
Set-VMProcessor -VM $vm -Count 2 -RelativeWeight 50
Set-VMMemory -VM $vm -DynamicMemoryEnabled $true -MinimumBytes 4GB -StartupBytes 4GB -MaximumBytes 6GB
Set-VMKeyProtector -VM $vm -NewLocalKeyProtector
Enable-VMTPM -VM $vm
# Grant read permission to this VM only. Hyper-V manages the ACL on its VHDX.
$vmAccount = [Security.Principal.NTAccount]::new('NT VIRTUAL MACHINE',$vm.Id.ToString())
$mediaAcl = Get-Acl -LiteralPath $privateIso
$mediaAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($vmAccount,'Read','Allow'))
Set-Acl -LiteralPath $privateIso -AclObject $mediaAcl
$dvd = Add-VMDvdDrive -VM $vm -Path $privateIso -PassThru
Set-VMFirmware -VM $vm -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows -FirstBootDevice $dvd
$disk = Get-VHD -Path $diskPath
if ($disk.VhdType -ne 'Dynamic' -or $disk.Size -ne 80GB -or -not (Get-VMSecurity -VM $vm).TpmEnabled -or
    (Get-VMFirmware -VM $vm).SecureBoot -ne 'On') { throw 'QA machine failed hardware verification.' }
Write-State 'awaiting-windows-setup'
Get-VM -Id $vm.Id | Select-Object Name,Id,Generation,State,ProcessorCount,MemoryStartup
