#requires -Version 5.1
<#
.SYNOPSIS
Records the prepared AdminCore QA guest identity and takes its first live standard checkpoint.
.DESCRIPTION
Run on the Hyper-V host after Windows Setup and the first local qa-runner sign-in are complete.
Leave qa-runner signed in to the unlocked Explorer desktop of the basic Hyper-V console.
The session persists with VMConnect closed. RDP and enhanced sessions use a different desktop.
The script detaches DVD media, creates QA Ready, then records its GUID in the private host
registration. Retrying recovers this operation's own checkpoint or verifies the completed one.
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
        $probeFile = Join-Path $root ($name + '.ps1')
        [IO.File]::WriteAllText($probeFile, $command, [Text.UTF8Encoding]::new($true))
        $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
            -Argument ('-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File "' + $probeFile + '"')
        $principal = New-ScheduledTaskPrincipal -UserId $runner.SID.Value -LogonType Interactive -RunLevel Limited
        $settings = New-ScheduledTaskSettingsSet -Hidden -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
            -ExecutionTimeLimit (New-TimeSpan -Seconds 120)
        try {
            Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings | Out-Null
            Start-ScheduledTask -TaskName $name
            $watch = [Diagnostics.Stopwatch]::StartNew()
            do {
                Start-Sleep -Milliseconds 250
                $info = Get-ScheduledTaskInfo -TaskName $name
                if ($info.LastTaskResult -eq 73) { return }
                if ($info.LastRunTime.Year -gt 2000 -and (Get-ScheduledTask -TaskName $name).State -eq 'Ready') {
                    throw "Console probe failed ($($info.LastTaskResult)). Expected qa-runner in the unlocked basic console with a responsive Explorer shell."
                }
            } while ($watch.Elapsed.TotalSeconds -lt 125)
            throw "Console probe timed out (scheduler result $($info.LastTaskResult), last start $($info.LastRunTime)). Check the qa-runner basic console and Task Scheduler."
        } finally {
            $task = Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
            if ($task) {
                if ($task.State -eq 'Running') { Stop-ScheduledTask -TaskName $name }
                Unregister-ScheduledTask -TaskName $name -Confirm:$false
            }
            [IO.File]::Delete($probeFile)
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
        if (!(Wait-Job -Job $job -Timeout 160)) { throw 'The PowerShell Direct connection or console probe timed out.' }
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

function Write-Registration {
    $temp = Join-Path $stateFile.DirectoryName ('state-' + [guid]::NewGuid().ToString('N') + '.tmp')
    try {
        [IO.File]::WriteAllText($temp,($state | ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
        [IO.File]::Replace($temp,$stateFile.FullName,[NullString]::Value)
    } finally { if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) } }
}

function Wait-RegisteredCheckpoint($Vm, [string]$Name, [guid]$CheckpointId = [guid]::Empty) {
    # Hyper-V can complete creation or rename before its query view shows the change.
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        try {
            $entries = @(Get-VMSnapshot -VM $Vm -ErrorAction Stop)
            $readError = ''
        } catch {
            $entries = @()
            $readError = ' ' + $_.Exception.Message
        }
        if ($entries.Count -gt 1) { throw 'Unexpected additional checkpoint on the registered QA VM.' }
        if ($entries.Count -eq 1) {
            $entry = $entries[0]
            if ($entry.VMId -eq $Vm.Id -and $entry.SnapshotType -eq 'Standard' -and $entry.Name -ceq $Name -and
                ($CheckpointId -eq [guid]::Empty -or $entry.Id -eq $CheckpointId)) { return $entry }
        }
        if ($watch.Elapsed.TotalSeconds -ge 15) { throw "Hyper-V did not publish the expected QA checkpoint '$Name' within 15 seconds.$readError" }
        Start-Sleep -Milliseconds 300
    } while ($true)
}

$initial = Get-Content -LiteralPath $stateFile.FullName -Raw | ConvertFrom-Json
$id = [guid]$initial.vmId
$mutex = [Threading.Mutex]::new($false,"Global\AdminCore-QA-$id")
$locked = $false
$checkedNow = $false
try {
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'The registered QA VM is busy.' }
    $state = Get-Content -LiteralPath $stateFile.FullName -Raw | ConvertFrom-Json
    if ($id -eq [guid]::Empty -or [guid]$state.vmId -ne $id -or $state.purpose -cne 'AdminCoreDesktopQA' -or
        $state.vmName -cne 'AdminCore QA' -or $state.computerName -cne 'AC-QA-W11' -or
        $state.phase -cnotin 'awaiting-windows-setup','creating-ready-checkpoint','ready') {
        throw 'Host state does not describe AdminCore QA / AC-QA-W11.'
    }
    $vm = Get-VM -Id $id
    if ($vm.Id -ne $id -or $vm.Name -cne $state.vmName -or $vm.Generation -ne 2) {
        throw 'Expected the recorded generation-2 AdminCore QA VM.'
    }
    $checkpoints = @(Get-VMSnapshot -VM $vm)
    if ($checkpoints.Count -gt 1 -or ($state.phase -ceq 'awaiting-windows-setup' -and $checkpoints.Count)) {
        throw 'Unexpected pre-existing checkpoint. QA Ready must be the first checkpoint of this guest.'
    }
    if (!$checkpoints.Count) {
        if ($state.phase -ceq 'ready' -or $vm.State -ne 'Running') { throw 'A running guest is required to take the first live checkpoint.' }
        if ($state.PSObject.Properties['readyCheckpointId'] -and $state.readyCheckpointId) { throw 'The recorded checkpoint is missing.' }
        $null = Get-GuestProof $id $GuestCredential
        foreach ($drive in Get-VMDvdDrive -VM $vm) {
            if ($drive.Path) { Set-VMDvdDrive -VMDvdDrive $drive -Path $null }
        }
        if ($vm.CheckpointType -ne 'Standard') { Set-VM -VM $vm -CheckpointType Standard }
        $proof = Get-GuestProof $id $GuestCredential
        $checkedNow = $true
        $vm = Get-VM -Id $id
        if ($vm.Name -cne $state.vmName -or $vm.State -ne 'Running' -or $vm.CheckpointType -ne 'Standard' -or
            @(Get-VMSnapshot -VM $vm).Count) { throw 'VM state changed before the live checkpoint.' }
        $state.phase = 'creating-ready-checkpoint'
        $state | Add-Member NoteProperty pendingCheckpointName ('QA Ready-' + [guid]::NewGuid().ToString('N')) -Force
        $state | Add-Member NoteProperty readyKvpVerified ([bool]$proof.KvpVerified) -Force
        $state | Add-Member NoteProperty readyConsoleVerifiedUtc ([datetime]::UtcNow.ToString('o')) -Force
        Write-Registration
        Checkpoint-VM -VM $vm -SnapshotName $state.pendingCheckpointName
        $checkpoints = @(Wait-RegisteredCheckpoint $vm $state.pendingCheckpointName)
    }
    if ($checkpoints.Count -ne 1 -or $checkpoints[0].VMId -ne $id -or $checkpoints[0].SnapshotType -ne 'Standard') {
        throw 'Could not verify a single standard checkpoint of the registered VM.'
    }
    $checkpoint = $checkpoints[0]
    if ($state.phase -ceq 'creating-ready-checkpoint') {
        $bound = $state.PSObject.Properties['readyCheckpointId'] -and [guid]$state.readyCheckpointId -eq $checkpoint.Id
        if ($state.pendingCheckpointName -cnotmatch '^QA Ready-[a-f0-9]{32}$' -or
            ($state.PSObject.Properties['readyCheckpointId'] -and !$bound)) { throw 'Checkpoint creation record mismatch.' }
        if ($checkpoint.Name -ceq $state.pendingCheckpointName) {
            $state | Add-Member NoteProperty readyCheckpointId ($checkpoint.Id.ToString('D')) -Force
            Write-Registration
            Rename-VMSnapshot -VMSnapshot $checkpoint -NewName 'QA Ready'
            $checkpoint = Wait-RegisteredCheckpoint $vm 'QA Ready' $checkpoint.Id
        } elseif (!$bound -or $checkpoint.Name -cne 'QA Ready') {
            throw 'Checkpoint does not belong to this in-progress QA initialization.'
        }
        if ($checkpoint.VMId -ne $id -or $checkpoint.Name -cne 'QA Ready' -or $checkpoint.Id -ne [guid]$state.readyCheckpointId) {
            throw 'The renamed QA Ready checkpoint could not be confirmed.'
        }
        $state.phase = 'ready'
        $state.PSObject.Properties.Remove('pendingCheckpointName')
        Write-Registration
    }
    if ($checkpoint.Name -cne 'QA Ready' -or $checkpoint.Id -ne [guid]$state.readyCheckpointId) {
        throw 'QA Ready differs from its recorded checkpoint identity.'
    }
    # The console observation refers to the checkpoint even when verifying it later from Off.
    [pscustomobject]@{ VmName=$vm.Name; VmId=$id; ComputerName='AC-QA-W11'; ConsoleUser='qa-runner'
        LiveDesktop=$checkedNow; LiveDesktopAtCheckpoint=$true; ConsoleVerifiedUtc=$state.readyConsoleVerifiedUtc; Phase=$state.phase
        KvpVerified=$state.readyKvpVerified; CheckpointName=$checkpoint.Name; CheckpointId=$checkpoint.Id }
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
