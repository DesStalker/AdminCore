#requires -Version 5.1
#requires -RunAsAdministrator
<#
.SYNOPSIS
Sends a navigation key or a predefined QA label to the basic console of the registered VM during Windows Setup.
.DESCRIPTION
Use Get-QAConsoleImage.ps1 to inspect the active guest screen before choosing an action.
The target is the emulated Hyper-V keyboard of the new QA machine. Setup labels are the
non-secret names used by this lab. Use the guest console for personal sign-in and credentials.
.EXAMPLE
.\Send-QASetupKey.ps1 -Key Tab
.EXAMPLE
.\Send-QASetupKey.ps1 -SetupLabel AC-QA-W11
.LINK
https://learn.microsoft.com/en-us/windows/win32/hyperv_v2/msvm-keyboard
#>
[CmdletBinding(SupportsShouldProcess, DefaultParameterSetName='Key')]
param(
    [Parameter(Mandatory,ParameterSetName='Key')]
    [ValidateSet('Enter','Tab','Shift-Tab','Space','Up','Down','Left','Right','Esc','Backspace','Home','End')]
    [string]$Key,
    [Parameter(Mandatory,ParameterSetName='Label')]
    [ValidateSet('AC-QA-W11','qa-runner')]
    [string]$SetupLabel
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3
$root = Join-Path $env:ProgramData 'AdminCore-QA'
$registration = Get-Item -LiteralPath (Join-Path $root 'qa-vm.json') -Force
$sidType = [Security.Principal.SecurityIdentifier]
$trusted = @('S-1-5-18','S-1-5-32-544',[Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
foreach ($item in $registration.Directory,$registration) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link in QA registration.' }
    $acl = Get-Acl -LiteralPath $item.FullName
    $rules = $acl.GetAccessRules($true,$true,$sidType)
    if ($acl.GetOwner($sidType).Value -notin $trusted -or !$rules.Count) { throw 'Expected a private QA registration.' }
    foreach ($rule in $rules) {
        if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin $trusted) {
            throw 'Unexpected access to QA registration.'
        }
    }
}
$state = Get-Content -LiteralPath $registration.FullName -Raw | ConvertFrom-Json
$id = [guid]$state.vmId
$diskPath = Join-Path $root 'Machine\AdminCore-QA.vhdx'
if ($id -eq [guid]::Empty -or $state.purpose -cne 'AdminCoreDesktopQA' -or $state.vmName -cne 'AdminCore QA' -or
    $state.computerName -cne 'AC-QA-W11' -or $state.phase -cne 'awaiting-windows-setup' -or
    $state.diskPath -ine $diskPath -or $state.isoSha256 -notmatch '^[0-9a-fA-F]{64}$') {
    throw 'Keyboard input requires the registered QA machine in its Windows setup phase.'
}
$vm = Get-VM -Id $id
if ($vm.Id -ne $id -or $vm.Name -cne $state.vmName -or $vm.Generation -ne 2 -or $vm.State -ne 'Running') {
    throw 'Expected the registered, running Generation 2 QA virtual machine.'
}
$drives = @(Get-VMHardDiskDrive -VM $vm)
$dvds = @(Get-VMDvdDrive -VM $vm)
if ($drives.Count -ne 1 -or $drives[0].Path -ine $diskPath -or $dvds.Count -ne 1 -or
    $dvds[0].Path -ine (Join-Path $root 'Setup.iso') -or @(Get-VMSnapshot -VM $vm).Count) {
    throw 'Expected the initial QA disk and its installation DVD before the first checkpoint.'
}
foreach ($adapter in (Get-VMNetworkAdapter -VM $vm)) {
    if ($adapter.SwitchName -and $adapter.SwitchId -ne [guid]'c08cb7b8-9b3c-408e-8e30-5e16a3aeb444') {
        throw 'Unexpected network connection on the setup VM.'
    }
}
$system = Get-CimInstance -Namespace root/virtualization/v2 -ClassName Msvm_ComputerSystem -Filter "Name='$id'"
if (!$system -or $system.ElementName -cne $vm.Name -or $system.EnabledState -ne 2) {
    throw 'The Hyper-V console is unavailable for this VM.'
}
$keyboards = @(Get-CimAssociatedInstance -InputObject $system -Association Msvm_SystemDevice -ResultClassName Msvm_Keyboard)
if ($keyboards.Count -ne 1 -or [guid]$keyboards[0].SystemName -ne $id) { throw 'Expected one VM-scoped keyboard.' }
$keyboard = $keyboards[0]
function Invoke-KeyboardMethod([string]$Method,[hashtable]$Arguments) {
    $result = Invoke-CimMethod -InputObject $keyboard -MethodName $Method -Arguments $Arguments
    if ($result.ReturnValue -ne 0) { throw "Hyper-V keyboard method $Method failed with code $($result.ReturnValue)." }
}
if (!$PSCmdlet.ShouldProcess($vm.Name,'Send input to the guest setup console')) { return }
if ($PSCmdlet.ParameterSetName -eq 'Label') {
    Invoke-KeyboardMethod 'TypeText' @{AsciiText=$SetupLabel}
} elseif ($Key -eq 'Shift-Tab') {
    Invoke-KeyboardMethod 'PressKey' @{KeyCode=[uint32]0x10}
    try { Invoke-KeyboardMethod 'TypeKey' @{KeyCode=[uint32]0x09} }
    finally { Invoke-KeyboardMethod 'ReleaseKey' @{KeyCode=[uint32]0x10} }
} else {
    $codes = @{Enter=0x0D; Tab=0x09; Space=0x20; Up=0x26; Down=0x28; Left=0x25; Right=0x27
        Esc=0x1B; Backspace=0x08; Home=0x24; End=0x23}
    Invoke-KeyboardMethod 'TypeKey' @{KeyCode=[uint32]$codes[$Key]}
}
