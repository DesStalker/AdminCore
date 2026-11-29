#requires -Version 5.1
<#
.SYNOPSIS
Records the prepared AdminCore QA guest identity and takes its first live standard checkpoint.
.DESCRIPTION
Run on the Hyper-V host after Windows Setup and the first local qa-runner sign-in are complete.
Leave the guest at its unlocked Explorer desktop in the basic VMConnect console. RDP and
enhanced-session desktops are separate sessions. Keep this console open while the script runs.
The script detaches DVD media from this VM and stops if it already has a checkpoint.
A hidden, short-lived scheduled task checks the actual input desktop without activating a window.
.PARAMETER StatePath
Private qa-vm.json written by the host provisioner. Supply a local file in its protected directory.
.PARAMETER GuestCredential
Guest administrator credential for PowerShell Direct. The console probe runs as the signed-in
local qa-runner using its existing interactive token. The script saves no passwords.
.EXAMPLE
.\Initialize-QAGuest.ps1 -GuestCredential (Get-Credential 'AC-QA-W11\qa-runner')
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][pscredential]$GuestCredential,
    [string]$StatePath = (Join-Path $env:ProgramData 'AdminCore-QA\qa-vm.json')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

function Assert-PrivateHostItem([IO.FileSystemInfo]$Item) {
    $acl = Get-Acl -LiteralPath $Item.FullName
    $sidType = [Security.Principal.SecurityIdentifier]
    $trusted = @('S-1-5-18', 'S-1-5-32-544', [Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
    if ($acl.GetOwner($sidType).Value -notin $trusted) { throw "Untrusted owner of $($Item.FullName)." }
    $rules = $acl.GetAccessRules($true, $true, $sidType)
    if (!$rules.Count) { throw "Empty or missing private ACL on $($Item.FullName)." }
    foreach ($rule in $rules) {
        if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin $trusted) {
            throw "Private QA state is accessible to another principal: $($Item.FullName)."
        }
    }
}

# Runs only in a task using qa-runner's interactive token inside the verified guest.
# No mouse, keyboard, activation or visible application is used by the probe.
$desktopProbe = {
    $ErrorActionPreference = 'Stop'
    try {
        if ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne '__RUNNER_SID__') { exit 81 }
        $marker = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'AdminCore-QA\guest.json'
        $record = Get-Content -LiteralPath $marker -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($record.vmId -ne '__VM_GUID__' -or $record.purpose -cne 'AdminCoreDesktopQA') { exit 86 }
        Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
public static class QAConsoleDesktop {
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr handle);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern bool GetUserObjectInformationW(IntPtr obj, int index, StringBuilder value, int bytes, out int needed);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle, out int processId);
    [DllImport("user32.dll", ExactSpelling=true)]
    static extern IntPtr SendMessageTimeoutW(IntPtr handle, uint msg, UIntPtr wp, IntPtr lp, uint flags, uint ms, out UIntPtr result);
    public static int Check() {
        int session = Process.GetCurrentProcess().SessionId;
        if (session == 0 || (uint)session != WTSGetActiveConsoleSessionId()) return 82;
        IntPtr desk = OpenInputDesktop(0, false, 1); // DESKTOP_READOBJECTS
        if (desk == IntPtr.Zero) return 83;
        try {
            int needed;
            var name = new StringBuilder(256);
            if (!GetUserObjectInformationW(desk, 2, name, name.Capacity*2, out needed) ||
                !String.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase)) return 83;
            int owner;
            IntPtr shell = GetShellWindow();
            if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out owner) == 0) return 84;
            using (var explorer = Process.GetProcessById(owner)) {
                if (explorer.SessionId != session || !String.Equals(explorer.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase)) return 84;
            }
            UIntPtr result;
            // A synchronous WM_NULL checks the shell's window thread without changing UI state.
            return SendMessageTimeoutW(shell, 0, UIntPtr.Zero, IntPtr.Zero, 3, 1800, out result) == IntPtr.Zero ? 84 : 73;
        } finally { CloseDesktop(desk); }
    }
}
'@
        exit ([QAConsoleDesktop]::Check())
    } catch { exit 85 }
}

$prepareGuest = {
    param([guid]$ExpectedId, [string]$ProbeCode)
    $ErrorActionPreference = 'Stop'
    $system = Get-CimInstance Win32_ComputerSystem
    if ($env:COMPUTERNAME -ne 'AC-QA-W11' -or $system.Name -ne 'AC-QA-W11' -or
        $system.Manufacturer -ne 'Microsoft Corporation' -or $system.Model -ne 'Virtual Machine') {
        throw 'Expected the Microsoft Hyper-V guest AC-QA-W11.'
    }
    $os = Get-CimInstance Win32_OperatingSystem
    if ($os.ProductType -ne 1 -or [int]$os.BuildNumber -lt 22000 -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
        throw 'Expected a Windows 11 x64 guest workstation.'
    }
    $firmware = [guid](Get-CimInstance Win32_ComputerSystemProduct).UUID
    if ($firmware -eq [guid]::Empty -or $firmware -eq [guid]'ffffffff-ffff-ffff-ffff-ffffffffffff') {
        throw 'The guest firmware did not report a usable machine UUID.'
    }
    $parameters = 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters'
    $kvpVerified = $false
    if (Test-Path -LiteralPath $parameters) {
        $key = Get-Item -LiteralPath $parameters
        $reported = $key.GetValue('VirtualMachineId')
        if ($null -ne $reported) {
            if ([guid]$reported -ne $ExpectedId) { throw 'Guest Hyper-V KVP VM ID differs from the host state.' }
        }
        $name = $key.GetValue('VirtualMachineName')
        if ($null -ne $name -and $name -cne 'AdminCore QA') { throw 'Guest Hyper-V KVP VM name differs from the host state.' }
        $kvpVerified = $null -ne $reported -and $null -ne $name
    }
    $runner = Get-LocalUser -Name 'qa-runner'
    if (!$runner.Enabled -or $system.UserName -ne 'AC-QA-W11\qa-runner') {
        throw 'Sign in to the basic guest console as the local AC-QA-W11\qa-runner and leave it unlocked.'
    }

    function Assert-LiveConsole {
        $name = 'AdminCore-QA-ReadyProbe-' + [guid]::NewGuid().ToString('N')
        $command = $ProbeCode.Replace('__RUNNER_SID__', $runner.SID.Value).Replace('__VM_GUID__', $ExpectedId.ToString('D'))
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
        $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
            -Argument "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand $encoded"
        $principal = New-ScheduledTaskPrincipal -UserId $runner.SID.Value -LogonType Interactive -RunLevel Limited
        $settings = New-ScheduledTaskSettingsSet -Hidden -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
            -ExecutionTimeLimit (New-TimeSpan -Seconds 40)
        Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings | Out-Null
        try {
            Start-ScheduledTask -TaskName $name
            $watch = [Diagnostics.Stopwatch]::StartNew()
            do {
                Start-Sleep -Milliseconds 250
                $info = Get-ScheduledTaskInfo -TaskName $name
                if ($info.LastTaskResult -eq 73) { return }
                if ($info.LastRunTime.Year -gt 2000 -and $info.LastTaskResult -in (81..86)) {
                    throw "Console probe failed ($($info.LastTaskResult)). Expected qa-runner in the unlocked basic console with a responsive Explorer shell."
                }
            } while ($watch.Elapsed.TotalSeconds -lt 45)
            throw 'Console probe timed out. Check the qa-runner basic console and Task Scheduler.'
        } finally {
            if ((Get-ScheduledTask -TaskName $name).State -eq 'Running') { Stop-ScheduledTask -TaskName $name }
            Unregister-ScheduledTask -TaskName $name -Confirm:$false
        }
    }

    function Assert-MarkerPermissions([string]$Path) {
        $item = Get-Item -LiteralPath $Path -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link at $Path." }
        $acl = Get-Acl -LiteralPath $Path
        $sidType = [Security.Principal.SecurityIdentifier]
        $writers = @('S-1-5-18', 'S-1-5-32-544')
        if ($acl.GetOwner($sidType).Value -notin $writers) { throw "Unexpected QA marker owner: $Path." }
        $rules = $acl.GetAccessRules($true, $true, $sidType)
        $mutable = [Security.AccessControl.FileSystemRights]'Write, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
        if (!$rules.Count) { throw "Missing QA marker ACL: $Path." }
        foreach ($rule in $rules) {
            if ($rule.AccessControlType -eq 'Allow' -and ($rule.FileSystemRights -band $mutable) -and
                $rule.IdentityReference.Value -notin $writers) { throw "QA marker permits ordinary-user modification: $Path." }
        }
    }

    $root = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'AdminCore-QA'
    $marker = Join-Path $root 'guest.json'
    if (!(Test-Path -LiteralPath $root)) {
        $acl = [Security.AccessControl.DirectorySecurity]::new()
        $acl.SetAccessRuleProtection($true, $false)
        $admins = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
        $acl.SetOwner($admins)
        foreach ($sid in 'S-1-5-18', 'S-1-5-32-544', 'S-1-5-32-545') {
            $rights = if ($sid -eq 'S-1-5-32-545') { 'ReadAndExecute' } else { 'FullControl' }
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                [Security.Principal.SecurityIdentifier]::new($sid), $rights, 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
        }
        if ($PSVersionTable.PSEdition -eq 'Desktop') { [IO.Directory]::CreateDirectory($root, $acl) | Out-Null }
        else { [IO.FileSystemAclExtensions]::CreateDirectory($acl, $root) | Out-Null }
    }
    Assert-MarkerPermissions $root
    if (!(Test-Path -LiteralPath $marker)) {
        $data = [ordered]@{ purpose='AdminCoreDesktopQA'; computerName=$env:COMPUTERNAME
            vmId=$ExpectedId.ToString('D'); firmwareUuid=$firmware.ToString('D') } | ConvertTo-Json
        $temp = Join-Path $root ('.marker-' + [guid]::NewGuid().ToString('N'))
        try {
            [IO.File]::WriteAllText($temp, $data, [Text.UTF8Encoding]::new($false))
            $acl = Get-Acl -LiteralPath $temp
            $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
            Set-Acl -LiteralPath $temp -AclObject $acl
            Assert-MarkerPermissions $temp
            [IO.File]::Move($temp, $marker)
        } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
    }
    Assert-MarkerPermissions $marker
    $stored = Get-Content -LiteralPath $marker -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($stored.purpose -cne 'AdminCoreDesktopQA' -or $stored.computerName -cne 'AC-QA-W11' -or
        [guid]$stored.vmId -ne $ExpectedId -or [guid]$stored.firmwareUuid -ne $firmware) {
        throw 'Existing QA guest marker differs from the verified VM identity.'
    }
    Assert-LiveConsole
    [pscustomobject]@{ VmId=$ExpectedId.ToString('D'); KvpVerified=$kvpVerified }
}

function Get-GuestProof([guid]$Id, [pscredential]$Credential) {
    # PowerShell Direct's VMId parameter set has no open timeout. The host worker bounds
    # the initial handshake as well as the probe and closes its PS Direct session before returning.
    $job = Start-Job -ArgumentList $Id,$Credential,$prepareGuest.ToString(),$desktopProbe.ToString() -ScriptBlock {
        param([guid]$Id, [pscredential]$Credential, [string]$Prepare, [string]$Probe)
        $ErrorActionPreference = 'Stop'
        $remote = New-PSSession -VMId $Id -Credential $Credential
        try { Invoke-Command -Session $remote -ScriptBlock ([scriptblock]::Create($Prepare)) -ArgumentList $Id,$Probe }
        finally { Remove-PSSession -Session $remote }
    }
    try {
        if (!(Wait-Job -Job $job -Timeout 100)) { throw 'The PowerShell Direct connection or console probe timed out.' }
        $proof = Receive-Job -Job $job -ErrorAction Stop
        if ($job.State -ne 'Completed' -or [guid]$proof.VmId -ne $Id) { throw 'Guest identity confirmation failed.' }
        return $proof
    } finally { Remove-Job -Job $job -Force }
}

$stateFile = Get-Item -LiteralPath $StatePath -Force
if ($stateFile -isnot [IO.FileInfo] -or $stateFile.FullName -notmatch '^[A-Za-z]:\\' -or
    $stateFile.Name -ne 'qa-vm.json') { throw 'Expected a local qa-vm.json from the host provisioner.' }
for ($item = $stateFile; $null -ne $item; $item = if ($item -is [IO.FileInfo]) { $item.Directory } else { $item.Parent }) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "QA state path traverses a link: $($item.FullName)." }
}
Assert-PrivateHostItem $stateFile.Directory
Assert-PrivateHostItem $stateFile

$stream = [IO.File]::Open($stateFile.FullName, 'Open', 'Read', 'None')
$reader = $null
try {
    $reader = [IO.StreamReader]::new($stream)
    $state = $reader.ReadToEnd() | ConvertFrom-Json
    $id = [guid]$state.vmId
    if ($id -eq [guid]::Empty -or $state.purpose -cne 'AdminCoreDesktopQA' -or
        $state.vmName -cne 'AdminCore QA' -or $state.computerName -cne 'AC-QA-W11') {
        throw 'Host state does not describe AdminCore QA / AC-QA-W11.'
    }
    $vm = Get-VM -Id $id
    if ($vm.Id -ne $id -or $vm.Name -cne 'AdminCore QA' -or $vm.Generation -ne 2 -or $vm.State -ne 'Running') {
        throw 'Expected the recorded, running generation-2 AdminCore QA VM.'
    }
    if (@(Get-VMSnapshot -VM $vm).Count) { throw 'This VM already has a checkpoint. QA Ready must be its first checkpoint.' }
    $null = Get-GuestProof $id $GuestCredential
    foreach ($drive in Get-VMDvdDrive -VM $vm) {
        if ($drive.Path) { Set-VMDvdDrive -VMDvdDrive $drive -Path $null }
    }
    if ($vm.CheckpointType -ne 'Standard') { Set-VM -VM $vm -CheckpointType Standard }
    $vm = Get-VM -Id $id
    if ($vm.State -ne 'Running' -or $vm.CheckpointType -ne 'Standard' -or @(Get-VMSnapshot -VM $vm).Count) {
        throw 'VM state or checkpoints changed during guest initialization.'
    }
    # Re-test after guest/host preparation so the actual checkpoint follows a live console observation.
    $proof = Get-GuestProof $id $GuestCredential
    $vm = Get-VM -Id $id
    if ($vm.Name -cne 'AdminCore QA' -or $vm.State -ne 'Running' -or $vm.CheckpointType -ne 'Standard' -or
        @(Get-VMSnapshot -VM $vm).Count) {
        throw 'VM state changed before QA Ready could be created.'
    }
    Checkpoint-VM -VM $vm -SnapshotName 'QA Ready'
    $checkpoints = @(Get-VMSnapshot -VM $vm)
    if ($checkpoints.Count -ne 1 -or $checkpoints[0].Name -cne 'QA Ready') {
        throw 'The single QA Ready checkpoint could not be confirmed.'
    }
    [pscustomobject]@{ VmName=$vm.Name; VmId=$id; ComputerName='AC-QA-W11'; ConsoleUser='qa-runner'
        LiveDesktop=$true; KvpVerified=$proof.KvpVerified; CheckpointName='QA Ready'; CheckpointId=$checkpoints[0].Id }
} finally {
    if ($null -ne $reader) { $reader.Dispose() }
    $stream.Dispose()
}
