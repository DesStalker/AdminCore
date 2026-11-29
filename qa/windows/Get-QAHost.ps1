#requires -Version 5.1
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$os = Get-CimInstance Win32_OperatingSystem
$system = Get-CimInstance Win32_ComputerSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$version = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
$elevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$features = @()
if ($elevated) {
    $features = @(Get-WindowsOptionalFeature -Online | Where-Object {
        $_.FeatureName -like 'Microsoft-Hyper-V*' -or $_.FeatureName -in @(
            'VirtualMachinePlatform','HypervisorPlatform','Microsoft-Windows-Subsystem-Linux')
    } | Select-Object FeatureName,@{n='State';e={$_.State.ToString()}})
}
$inventory = 'Hyper-V manager unavailable'
$vms = $null
if (Get-Command Get-VM -ErrorAction SilentlyContinue) {
    try {
        $vms = @(Get-VM | Select-Object Name,Id,@{n='State';e={$_.State.ToString()}})
        $inventory = 'Enumerated'
    } catch { $inventory = $_.Exception.Message }
}
$installed = @(Get-ChildItem 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
    'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
    Get-ItemProperty | Where-Object DisplayName -Match 'VirtualBox|VMware|Docker Desktop|Windows Subsystem for Linux' |
    Select-Object DisplayName,DisplayVersion)
$distros = if (Get-Command wsl.exe -ErrorAction SilentlyContinue) {
    (wsl.exe --list --verbose | Out-String).Replace([string][char]0,'').Trim()
}
[pscustomobject][ordered]@{
    capturedUtc = [datetime]::UtcNow.ToString('o')
    windows = "$($os.Caption) $($version.DisplayVersion) ($($version.CurrentBuild).$($version.UBR))"
    edition = $version.EditionID; architecture = $system.SystemType; elevated = $elevated
    processor = $cpu.Name; cores = $cpu.NumberOfCores; logicalProcessors = $system.NumberOfLogicalProcessors
    hypervisorPresent = $system.HypervisorPresent
    # CPUID virtualization flags can be masked when the Windows hypervisor already owns VT-x.
    firmwareVirtualizationReported = $cpu.VirtualizationFirmwareEnabled
    slatReported = $cpu.SecondLevelAddressTranslationExtensions
    installedMemoryGiB = [math]::Round((Get-CimInstance Win32_PhysicalMemory |
        Measure-Object -Property Capacity -Sum).Sum / 1GB, 2)
    availableMemoryGiB = [math]::Round($os.FreePhysicalMemory * 1KB / 1GB, 2)
    disks = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' |
        Select-Object DeviceID,@{n='freeGiB';e={[math]::Round($_.FreeSpace/1GB,2)}})
    features = $features; vmmsStatus = [string](Get-Service vmms -ErrorAction SilentlyContinue).Status
    inventoryStatus = $inventory; registeredVMs = $vms; wsl = $distros; virtualizationApps = $installed
    restartPendingCBS = Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending'
    restartPendingWU = Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'
}
