#requires -Version 5.1
<#
.SYNOPSIS
Runs the interactive AdminCore Desktop smoke test inside the prepared local Hyper-V VM.
.PARAMETER DesktopDist
Application directory from dotnet publish -r win-x64 --self-contained true.
.PARAMETER GuestCredential
Credential for AC-QA-W11\qa-runner. Defaults to the host user's DPAPI-protected
qa-runner.credential.xml in the directory of the verified VM registration.
.PARAMETER StatePath
Protected, local host registration from VM setup containing its vmId.
.PARAMETER RestoreReady
Restore the named QA Ready checkpoint of the powered-off AdminCore QA VM before running.
This discards changes since that checkpoint in this disposable VM.
.PARAMETER TestServer
Optional disposable HTTP AdminCore installation bound to the host-side Default Switch address.
Runs authenticated editor acceptance against this installation using TestAdmin.
.PARAMETER TestAdmin
Dedicated application administrator for the isolated API; username must start with qa-.
.PARAMETER TestRestriction
Also exercise the installation-wide ordinary-access policy on the disposable server.
Use this when no other tests need active ordinary-user sessions.
.PARAMETER TestExtensions
Run the RC.4 native extensions and genuine Windows notification delivery scenario on the disposable server.
.PARAMETER TestUnreadPopover
Run the RC.4.1 unread popover and unassigned ticket Windows notification scenario.
.PARAMETER OutputDirectory
Host directory for run-specific folders containing the guest evidence and host-summary.json.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DesktopDist,
    [pscredential]$GuestCredential,
    [string]$StatePath = (Join-Path $env:ProgramData 'AdminCore-QA\qa-vm.json'),
    [string]$OutputDirectory,
    [switch]$RestoreReady,
    [uri]$TestServer,
    [pscredential]$TestAdmin,
    [switch]$TestRestriction,
    [switch]$TestExtensions,
    [switch]$TestUnreadPopover,
    [string]$SetupFile,
    [string]$PreviousSetupFile,
    [ValidateRange(15,1800)][int]$BootTimeoutSeconds = 240,
    [ValidateRange(15,3600)][int]$TestTimeoutSeconds = 180,
    [ValidateRange(15,900)][int]$TransferTimeoutSeconds = 240,
    [ValidateRange(15,600)][int]$ShutdownTimeoutSeconds = 120
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot '..\..\artifacts\qa\windows' }

function Read-RegisteredVmId([string]$Path) {
    $file = Get-Item -LiteralPath $Path
    if ($file.PSProvider.Name -ne 'FileSystem' -or $file.PSIsContainer -or
        $file.FullName.StartsWith('\\') -or $file.PSDrive.DisplayRoot -like '\\*') {
        throw 'Use the trusted local QA VM registration.'
    }
    for ($entry = $file; $null -ne $entry; ) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'The QA state path contains a reparse point.' }
        if ($entry -is [IO.FileInfo]) { $entry = $entry.Directory } else { $entry = $entry.Parent }
    }
    $sidType = [Security.Principal.SecurityIdentifier]
    $trusted = @('S-1-5-18','S-1-5-32-544',[Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
    $writes = [Security.AccessControl.FileSystemRights]'Write,Delete,DeleteSubdirectoriesAndFiles,ChangePermissions,TakeOwnership'
    foreach ($item in $file,$file.Directory) {
        $acl = Get-Acl -LiteralPath $item.FullName
        if ($acl.GetOwner($sidType).Value -notin $trusted) { throw 'Untrusted owner of QA VM registration or its directory.' }
        foreach ($rule in $acl.GetAccessRules($true,$true,$sidType)) {
            if ($rule.AccessControlType -eq 'Allow' -and ($rule.FileSystemRights -band $writes) -and
                $rule.IdentityReference.Value -notin $trusted) { throw 'QA VM registration or its directory is writable by another principal.' }
        }
    }
    $state = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
    $id = [guid]::Empty
    if (![guid]::TryParse([string]$state.vmId,[ref]$id) -or $id -eq [guid]::Empty -or
        $state.purpose -cne 'AdminCoreDesktopQA' -or $state.vmName -cne 'AdminCore QA' -or
        $state.computerName -cne 'AC-QA-W11') { throw 'Invalid VM identity in the host QA state.' }
    $id
}

function New-TestPayload([string]$Dist, [string]$GuestScript, [string]$ZipPath, [bool]$IncludeEditors, [string]$NotificationTest) {
    $dir = Get-Item -LiteralPath $Dist
    if (!$dir.PSIsContainer -or $dir.PSProvider.Name -ne 'FileSystem') { throw 'DesktopDist must be a published directory.' }
    $deps = Get-Content -LiteralPath (Join-Path $dir.FullName 'AdminCore.Desktop.deps.json') -Raw | ConvertFrom-Json
    $target = [string]$deps.runtimeTarget.name
    $packages = $deps.targets.PSObject.Properties[$target]
    if (!$target.EndsWith('/win-x64') -or !$packages) { throw 'A win-x64 publish is required.' }

    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in 'AdminCore.Desktop.exe','AdminCore.Desktop.deps.json','AdminCore.Desktop.runtimeconfig.json') {
        $null = $names.Add($name)
    }
    # Current win-x64 publish is flat. Use only managed/native runtime assets named in the build manifest.
    foreach ($library in $packages.Value.PSObject.Properties) {
        foreach ($kind in 'runtime','native') {
            foreach ($asset in $library.Value.$kind.PSObject.Properties) {
                $leaf = [IO.Path]::GetFileName($asset.Name)
                if ($leaf -notmatch '^[\w.-]+\.dll$' -and $leaf -ne 'createdump.exe') {
                    throw "Unexpected $kind asset in the publish manifest: $leaf"
                }
                $null = $names.Add($leaf)
            }
        }
    }
    foreach ($must in 'AdminCore.Desktop.dll','AdminCore.Desktop.Contracts.dll','Avalonia.Controls.dll','coreclr.dll','hostfxr.dll') {
        if (!$names.Contains($must)) { throw "Missing self-contained runtime asset: $must" }
    }

    Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open($ZipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $names) {
            $file = Get-Item -LiteralPath (Join-Path $dir.FullName $name)
            if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Expected a regular publish file: $name"
            }
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,"desktop/$name")
        }
        $test = Get-Item -LiteralPath $GuestScript
        if ($test.PSIsContainer -or ($test.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid guest test script.' }
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$test.FullName,'Test-Desktop.ps1')
        if ($SetupFile) {
            foreach ($pair in @(
                @{Source=$SetupFile; Name='setup.exe'},
                @{Source=$PreviousSetupFile; Name='previous.exe'},
                @{Source=(Join-Path $test.DirectoryName 'Test-Installer.ps1'); Name='Test-Installer.ps1'},
                @{Source=(Join-Path $test.DirectoryName 'QAApiRelay.cs'); Name='QAApiRelay.cs'}
            )){
                $file=Get-Item -LiteralPath $pair.Source
                if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid installer payload.'}
                $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$pair.Name)
            }
        } elseif ($IncludeEditors) {
            foreach ($helper in 'Test-AdminEditors.ps1','QAApiRelay.cs') {
                $file = Get-Item -LiteralPath (Join-Path $test.DirectoryName $helper)
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$helper)
            }
            if ($NotificationTest) {
                $probe = Get-Item -LiteralPath (Join-Path $test.DirectoryName 'NotificationProbe.ps1')
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$probe.FullName,$probe.Name)
                $file = Get-Item -LiteralPath (Join-Path $test.DirectoryName $NotificationTest)
                $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$file.Name)
            }
        }
    } finally { $zip.Dispose() }
    $archive = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        $entry = $archive.GetEntry('desktop/AdminCore.Desktop.exe').Open()
        try { (Get-FileHash -InputStream $entry -Algorithm SHA256).Hash }
        finally { $entry.Dispose() }
    } finally { $archive.Dispose() }
}

function Wait-Operation($Job,[int]$Seconds,[string]$Title) {
    try {
        if (!(Wait-Job -Job $Job -Timeout $Seconds)) { throw "$Title timed out after $Seconds seconds." }
        $value = @(Receive-Job -Job $Job -ErrorAction Stop)
        if ($Job.State -ne 'Completed') { throw "$Title ended in state $($Job.State)." }
        $value
    } finally {
        Remove-Job -Job $Job -Force -ErrorAction SilentlyContinue
    }
}

function Assert-Network($Adapters) {
    foreach ($nic in $Adapters) {
        if (!$nic.SwitchName) { continue }
        # Windows' built-in NAT Default Switch has a stable ID, including on localized installations.
        if ($nic.SwitchId -ne [guid]'c08cb7b8-9b3c-408e-8e30-5e16a3aeb444') {
            throw "Unexpected network switch on AdminCore QA: $($nic.SwitchName)"
        }
    }
}

# A separate host worker gives PS Direct an outer deadline as New-PSSession -VMId has no OpenTimeout parameter.
# Collection opens a fresh Direct session, even if the runner lost its connection or timed out.
$directWorker = {
    param($Mode,$VmId,$Credential,$RunId,$ZipPath,$Digest,$HostOut,$BootSeconds,$TestSeconds,$Server,$ApiCredential,$ProbeRestriction)
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $deadline = [DateTime]::UtcNow.AddSeconds($BootSeconds)
    $remote = $null
    while (!$remote) {
        try { $remote = New-PSSession -VMId $VmId -Credential $Credential -ErrorAction Stop }
        catch {
            if ($_.CategoryInfo.Category -in 'AuthenticationError','PermissionDenied' -or [DateTime]::UtcNow -ge $deadline) { throw }
            Start-Sleep -Seconds 2
        }
    }
    try {
        $run = Invoke-Command -Session $remote -ArgumentList $VmId,$RunId -ScriptBlock {
            param([guid]$VmId,[guid]$RunId)
            $ErrorActionPreference = 'Stop'
            $root = Join-Path $env:ProgramData 'AdminCore-QA'
            $marker = Get-Content -LiteralPath (Join-Path $root 'guest.json') -Raw | ConvertFrom-Json
            $kvp = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters' -ErrorAction SilentlyContinue
            $account = [Security.Principal.WindowsIdentity]::GetCurrent().Name
            if ($env:COMPUTERNAME -ne 'AC-QA-W11' -or $account -ne 'AC-QA-W11\qa-runner' -or
                $marker.computerName -ne $env:COMPUTERNAME -or $marker.purpose -cne 'AdminCoreDesktopQA' -or
                [guid]$marker.vmId -ne $VmId) {
                throw 'Guest machine, marker or QA identity mismatch.'
            }
            if (($kvp.VirtualMachineName -and $kvp.VirtualMachineName -cne 'AdminCore QA') -or
                ($kvp.VirtualMachineId -and [guid]$kvp.VirtualMachineId -ne $VmId)) { throw 'Guest KVP identity mismatch.' }
            if (!$kvp.VirtualMachineName -or !$kvp.VirtualMachineId -or $marker.PSObject.Properties['firmwareUuid']) {
                $firmware = [guid]::Empty
                $actual = [string](Get-CimInstance Win32_ComputerSystemProduct).UUID
                if (![guid]::TryParse($actual,[ref]$firmware) -or $firmware -eq [guid]::Empty -or
                    $firmware -eq [guid]'ffffffff-ffff-ffff-ffff-ffffffffffff' -or $firmware -ne [guid]$marker.firmwareUuid) {
                    throw 'Invalid or mismatched provisioned firmware UUID.'
                }
            }
            Join-Path (Join-Path $root 'runs') $RunId.ToString('D')
        }
        $guestOut = Join-Path $run 'out'
        $taskName = "AdminCoreQA-$RunId"

        if ($Mode -eq 'collect') {
            $exportErrors = [Collections.Generic.List[string]]::new()
            try { Invoke-Command -Session $remote -ArgumentList $taskName -ScriptBlock {
                param($TaskName)
                $ErrorActionPreference = 'Stop'
                $task = Get-ScheduledTask -TaskPath '\' -TaskName $TaskName -ErrorAction SilentlyContinue
                if ($task) {
                    if ($task.State -in 'Running','Queued') {
                        Stop-ScheduledTask -InputObject $task
                        $deadline = [DateTime]::UtcNow.AddSeconds(10)
                        while ((Get-ScheduledTask -TaskName $TaskName -TaskPath '\').State -in 'Running','Queued') {
                            if ([DateTime]::UtcNow -ge $deadline) { throw 'Timed out stopping this run task.' }
                            Start-Sleep -Milliseconds 250
                        }
                    }
                    Unregister-ScheduledTask -InputObject $task -Confirm:$false
                }
            } } catch { $exportErrors.Add($_.Exception.Message) }
            $files = @(Invoke-Command -Session $remote -ArgumentList $guestOut -ScriptBlock {
                param($OutDir)
                $ErrorActionPreference = 'Stop'
                if (Test-Path -LiteralPath $OutDir -PathType Container) {
                    Get-ChildItem -LiteralPath $OutDir -File | Where-Object {
                        ($_.Name -in 'result.json','result.json.tmp','smoke.log','login-light.png','login-dark.png' -or $_.Name -cmatch '^(editor|extensions|unread|setup)-[a-z0-9-]+\.png$') -and
                        !($_.Attributes -band [IO.FileAttributes]::ReparsePoint)
                    } | Select-Object -ExpandProperty Name
                }
            })
            foreach ($file in $files) {
                try { Copy-Item -LiteralPath (Join-Path $guestOut $file) -FromSession $remote -Destination (Join-Path $HostOut $file) }
                catch { $exportErrors.Add("Copy $file failed: " + $_.Exception.Message) }
            }
            if ($exportErrors.Count) { throw ("Guest recovery incomplete; retained $run. " + ($exportErrors -join ' ')) }
            # Remove only this invocation's GUID directory, after export has succeeded.
            Invoke-Command -Session $remote -ArgumentList $RunId -ScriptBlock {
                param([guid]$RunId)
                $ErrorActionPreference = 'Stop'
                $parent = [IO.Path]::GetFullPath((Join-Path $env:ProgramData 'AdminCore-QA\runs'))
                $expected = Join-Path $parent $RunId.ToString('D')
                if (Test-Path -LiteralPath $expected -PathType Container) {
                    $actual = (Resolve-Path -LiteralPath $expected).ProviderPath
                    if ($actual -ne $expected -or [IO.Path]::GetDirectoryName($actual) -ne $parent) { throw 'Run cleanup path mismatch.' }
                    if ((Get-Item -LiteralPath $actual).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected linked run directory.' }
                    Remove-Item -LiteralPath $actual -Recurse -Force
                }
            }
            return
        }

        if ($Mode -eq 'ready') {
            do {
                $console = Invoke-Command -Session $remote -ScriptBlock { (Get-CimInstance Win32_ComputerSystem).UserName }
                if ($console -eq 'AC-QA-W11\qa-runner') { break }
                if ([DateTime]::UtcNow -ge $deadline) { throw 'The guest QA account has no interactive console session.' }
                Start-Sleep -Seconds 2
            } while ($true)
            return
        }
        if ($Mode -eq 'publish') {
            Invoke-Command -Session $remote -ArgumentList $run,$guestOut -ScriptBlock {
                param($Run,$OutDir)
                $ErrorActionPreference = 'Stop'
                if (Test-Path -LiteralPath $Run) { throw 'The guest run directory already exists.' }
                $null = New-Item -ItemType Directory -Path $OutDir -Force
                # The non-elevated interactive QA token needs to create the screenshots and report.
                $acl = Get-Acl -LiteralPath $OutDir
                $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
                $rule = [Security.AccessControl.FileSystemAccessRule]::new($sid,'Modify','ContainerInherit,ObjectInherit','None','Allow')
                $acl.AddAccessRule($rule)
                Set-Acl -LiteralPath $OutDir -AclObject $acl
            }
            $guestZip = Join-Path $run 'publish.zip'
            Copy-Item -LiteralPath $ZipPath -ToSession $remote -Destination $guestZip
            Invoke-Command -Session $remote -ArgumentList $run,$guestZip,$Digest -ScriptBlock {
                param($Run,$Zip,$Digest)
                $ErrorActionPreference = 'Stop'
                if ((Get-FileHash -LiteralPath $Zip).Hash -ne $Digest) { throw 'Uploaded QA payload digest mismatch.' }
                Add-Type -AssemblyName System.IO.Compression.FileSystem
                [IO.Compression.ZipFile]::ExtractToDirectory($Zip,$Run)
            }
            if ($Server) {
                Invoke-Command -Session $remote -ArgumentList $run,$Server,$ApiCredential,$ProbeRestriction -ScriptBlock {
                    param($Run,$Server,[pscredential]$ApiCredential,$ProbeRestriction)
                    $ErrorActionPreference = 'Stop'
                    # DPAPI encryption uses the same guest user who runs the interactive test.
                    $ApiCredential | Export-Clixml -LiteralPath (Join-Path $Run 'test-admin.xml')
                    [IO.File]::WriteAllText((Join-Path $Run 'test-server.txt'),$Server)
                    if ($ProbeRestriction) { [IO.File]::WriteAllText((Join-Path $Run 'test-restriction.flag'),'') }
                }
            }
            return
        }
        Invoke-Command -Session $remote -ArgumentList $run,$taskName,$RunId,$TestSeconds -ScriptBlock {
            param($Run,$TaskName,$RunId,$TestSeconds)
            $ErrorActionPreference = 'Stop'
            $shell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
            $arguments = '-NoLogo -NoProfile -NonInteractive -STA -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File "{0}\Test-Desktop.ps1" -RunId {1} -DesktopPath "{0}\desktop\AdminCore.Desktop.exe" -OutputDirectory "{0}\out"' -f $Run,$RunId
            $action = New-ScheduledTaskAction -Execute $shell -Argument $arguments -WorkingDirectory $Run
            $principal = New-ScheduledTaskPrincipal -UserId 'AC-QA-W11\qa-runner' -LogonType Interactive -RunLevel Limited
            $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Seconds $TestSeconds) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
            $task = Register-ScheduledTask -TaskName $TaskName -TaskPath '\' -Principal $principal -Action $action -Settings $settings
            $null = Start-ScheduledTask -InputObject $task
        }
        $deadline = [DateTime]::UtcNow.AddSeconds($TestSeconds)
        do {
            $code = Invoke-Command -Session $remote -ArgumentList $taskName -ScriptBlock {
                param($Name)
                $ErrorActionPreference = 'Stop'
                $task = Get-ScheduledTask -TaskPath '\' -TaskName $Name
                $info = Get-ScheduledTaskInfo -InputObject $task
                if ($task.State -eq 'Ready' -and $info.LastRunTime.Year -gt 2000) { [long]$info.LastTaskResult }
            }
            if ($null -ne $code) { return $code }
            if ([DateTime]::UtcNow -ge $deadline) { throw "Guest test timed out after $TestSeconds seconds." }
            Start-Sleep -Seconds 1
        } while ($true)
    } finally {
        Remove-PSSession -Session $remote -ErrorAction SilentlyContinue
    }
}

function Invoke-DirectStep([string]$Mode,[int]$Timeout) {
    $arguments = @($Mode,$vm.Id,$GuestCredential,$runId,$zip,$digest,$out,$BootTimeoutSeconds,$TestTimeoutSeconds,$TestServer,$TestAdmin,$TestRestriction.IsPresent)
    $job = Start-Job -ScriptBlock $directWorker -ArgumentList $arguments
    Wait-Operation $job $Timeout "Guest $Mode"
}

$vmName = 'AdminCore QA'
$runId = [guid]::NewGuid().ToString('D')
$zip = Join-Path ([IO.Path]::GetTempPath()) ("AdminCoreQA-" + $runId + '.zip')
$outRoot = (New-Item -Path $OutputDirectory -ItemType Directory -Force).FullName
$out = (New-Item -Path (Join-Path $outRoot $runId) -ItemType Directory).FullName
$summary = [ordered]@{
    runId=$runId; vmName=$vmName; vmId=$null; startedUtc=[DateTime]::UtcNow.ToString('o')
    restoreReady=$RestoreReady.IsPresent; desktopExeSha256=$null; desktopAssemblySha256=$null; payloadSha256=$null
    taskExitCode=$null; guestStatus=$null; finalVmState=$null; status='failed'; errors=@(); finishedUtc=$null
}
$mutex = $null
$locked = $false
$owned = $false
$ready = $false
try {
    if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Run this command in Windows PowerShell 5.1 on the local Hyper-V host.' }
    $expectedId = Read-RegisteredVmId $StatePath
    if (!$GuestCredential) {
        $credentialFile = Join-Path (Split-Path -Parent (Resolve-Path -LiteralPath $StatePath).ProviderPath) 'qa-runner.credential.xml'
        $GuestCredential = Import-Clixml -LiteralPath $credentialFile
    }
    if ($GuestCredential.UserName -ne 'AC-QA-W11\qa-runner') { throw 'Supply the dedicated AC-QA-W11\qa-runner guest credential.' }
    $summary.vmId = $expectedId.ToString('D')
    $mutex = [Threading.Mutex]::new($false,"Global\AdminCore-QA-$expectedId")
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (!$locked) { throw 'Another host runner owns this QA VM.' }
    Import-Module Hyper-V -ErrorAction Stop
    $vm = Get-VM -Id $expectedId
    if ($vm.Name -cne $vmName -or $vm.Generation -ne 2 -or $vm.State -ne 'Off') {
        throw "Expected the registered generation-2 '$vmName' VM in state Off."
    }
    Assert-Network @(Get-VMNetworkAdapter -VM $vm)
    if ($TestServer -or $TestAdmin -or $TestRestriction -or $TestExtensions -or $TestUnreadPopover) {
        if (!$TestServer -or !$TestAdmin -or $TestAdmin.UserName -notmatch '^qa-[a-z0-9._-]+$') { throw 'Supply both a disposable TestServer and a dedicated qa- test administrator.' }
        $ifName = 'vEthernet (' + (Get-VMSwitch -Id 'c08cb7b8-9b3c-408e-8e30-5e16a3aeb444').Name + ')'
        $gateway = @(Get-NetIPAddress -InterfaceAlias $ifName -AddressFamily IPv4 | Select-Object -ExpandProperty IPAddress)
        if (!$TestServer.IsAbsoluteUri -or $TestServer.Scheme -ne 'http' -or $TestServer.Host -notin $gateway -or
            $TestServer.Port -lt 1024 -or $TestServer.UserInfo -or $TestServer.PathAndQuery -ne '/' -or $TestServer.Fragment) {
            throw 'The disposable HTTP installation must be on the registered internal Default Switch host address and an unprivileged port.'
        }
        if (!$PSBoundParameters.ContainsKey('TestTimeoutSeconds')) { $TestTimeoutSeconds = 540 }
    }
    if ([bool]$SetupFile -ne [bool]$PreviousSetupFile -or ($SetupFile -and ($TestExtensions -or $TestRestriction -or $TestUnreadPopover))){
        throw 'Pass both SetupFile and PreviousSetupFile for an isolated installer scenario.'
    }
    $checkpoint = $null
    if ($RestoreReady) {
        $found = @(Get-VMSnapshot -VM $vm -Name 'QA Ready')
        if ($found.Count -ne 1 -or $found[0].VMId -ne $expectedId -or $found[0].SnapshotType -ne 'Standard') {
            throw 'Expected exactly one standard QA Ready checkpoint of the registered QA VM.'
        }
        $checkpoint = $found[0]
        $registeredCheckpoint = (Get-Content -LiteralPath $StatePath -Raw | ConvertFrom-Json).readyCheckpointId
        if ($registeredCheckpoint -and $checkpoint.Id -ne [guid]$registeredCheckpoint) {
            throw 'QA Ready differs from the checkpoint recorded during guest initialization.'
        }
        $summary.checkpointId = $checkpoint.Id.ToString('D')
        Assert-Network @(Get-VMNetworkAdapter -VMSnapshot $checkpoint)
    }
    $notificationTest = if ($TestUnreadPopover) { 'Test-UnreadPopover.ps1' } elseif ($TestExtensions) { 'Test-Extensions.ps1' } else { '' }
    $summary.desktopExeSha256 = New-TestPayload $DesktopDist (Join-Path $PSScriptRoot 'guest\Test-Desktop.ps1') $zip ([bool]$TestServer) $notificationTest
    $summary.desktopAssemblySha256 = (Get-FileHash -LiteralPath (Join-Path $DesktopDist 'AdminCore.Desktop.dll') -Algorithm SHA256).Hash
    $digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    $summary.payloadSha256 = $digest
    $vm = Get-VM -Id $expectedId
    if ($vm.State -ne 'Off' -or $vm.Name -cne $vmName) { throw 'VM changed during preflight. Retry from Off.' }
    $owned = $true
    if ($checkpoint) {
        $null = Wait-Operation (Restore-VMSnapshot -VMSnapshot $checkpoint -Confirm:$false -AsJob) $BootTimeoutSeconds 'Restore QA Ready'
    }
    $vm = Get-VM -Id $expectedId
    Assert-Network @(Get-VMNetworkAdapter -VM $vm)
    if ($vm.State -in 'Off','Saved') {
        $null = Wait-Operation (Start-VM -VM $vm -AsJob) $BootTimeoutSeconds 'Start QA VM'
    } elseif ($vm.State -ne 'Running') {
        throw "Unexpected QA VM state after restore: $($vm.State)"
    }
    $null = Invoke-DirectStep 'ready' $BootTimeoutSeconds
    $ready = $true
    $summary.guestConsoleReadyUtc = [DateTime]::UtcNow.ToString('o')
    $null = Invoke-DirectStep 'publish' $TransferTimeoutSeconds
    $summary.transferVerifiedUtc = [DateTime]::UtcNow.ToString('o')
    $taskResult = Invoke-DirectStep 'run' ($TestTimeoutSeconds + 15)
    if ($taskResult -isnot [long]) { throw 'Task Scheduler returned no numeric exit code.' }
    $summary.taskExitCode = [long]::Parse($taskResult.ToString())
} catch {
    $summary.errors += $_.Exception.Message
} finally {
    if ($ready) {
        try {
            $null = Invoke-DirectStep 'collect' $TransferTimeoutSeconds
            $summary.evidenceCollectedUtc = [DateTime]::UtcNow.ToString('o')
            $report = Get-Content -LiteralPath (Join-Path $out 'result.json') -Raw | ConvertFrom-Json
            if ($report.runId -cne $runId -or $report.status -cnotin 'passed','failed') { throw 'Missing or inconsistent guest report identity/status.' }
            $summary.guestStatus = $report.status
            if ($report.executableSha256 -ne $summary.desktopExeSha256 -or $report.desktopAssemblySha256 -ne $summary.desktopAssemblySha256) {
                throw 'The guest executable or managed application assembly differs from the requested build.'
            }
            if ($summary.taskExitCode -isnot [long] -or $summary.taskExitCode -ne 0 -or $report.status -cne 'passed') {
                throw "Guest test failed: reported status=$($report.status), scheduler exit=$($summary.taskExitCode)."
            }
            $images = if ($SetupFile) { if ($TestServer) { 'setup-login.png','setup-workspace.png' } else { 'setup-login.png' } }
                  elseif ($TestUnreadPopover) { 'unread-light.png','unread-dark.png','unread-empty.png','unread-history.png','unread-toast.png' }
                  elseif ($TestExtensions) { 'extensions-activity.png','extensions-toast.png','extensions-history.png','extensions-fixture.png' }
                elseif ($TestServer) { 'editor-grants.png','editor-grants-dark.png','editor-keyboard-hint.png','editor-collapsed.png','editor-expanded.png','editor-group-dark.png','editor-profile-dark.png' }
                else { 'login-light.png','login-dark.png' }
            foreach ($imageName in $images) {
                if ((Get-Item -LiteralPath (Join-Path $out $imageName)).Length -eq 0) { throw "Empty guest screenshot: $imageName" }
            }
            if ($TestServer -and !$notificationTest -and !$SetupFile) {
                $summary.profileFrames = @(foreach ($name in 'editor-profile-990x690.png','editor-profile-750x610.png','editor-profile-dark.png') {
                    & (Join-Path $PSScriptRoot 'Test-QAProfileFrame.ps1') -Path (Join-Path $out $name)
                })
            }
        } catch { $summary.errors += $_.Exception.Message }
    }
    if ($owned) {
        try {
            $vm = Get-VM -Id $expectedId
            if ($vm.State -eq 'Running') {
                # Default Stop-VM requests a clean guest shutdown. Never turn off forcibly on timeout.
                $null = Wait-Operation (Stop-VM -VM $vm -AsJob -Confirm:$false) $ShutdownTimeoutSeconds 'Shut down QA VM'
            }
            $summary.finalVmState = [string](Get-VM -Id $expectedId).State
            if ($summary.finalVmState -ne 'Off') { throw "QA VM remained $($summary.finalVmState); graceful shutdown was not confirmed." }
        } catch {
            $summary.errors += $_.Exception.Message
            try { $summary.finalVmState = [string](Get-VM -Id $expectedId).State } catch { $summary.finalVmState = 'Unknown' }
        }
    }
    if ($locked) { $mutex.ReleaseMutex() }
    if ($mutex) { $mutex.Dispose() }
    if (Test-Path -LiteralPath $zip -PathType Leaf) { Remove-Item -LiteralPath $zip }
    if ($summary.errors.Count -eq 0 -and $summary.guestStatus -ceq 'passed' -and $summary.finalVmState -eq 'Off') { $summary.status = 'passed' }
    $summary.finishedUtc = [DateTime]::UtcNow.ToString('o')
    $summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $out 'host-summary.json') -Encoding UTF8
}
if ($summary.status -ne 'passed') { throw ("Desktop QA failed; see $out. " + ($summary.errors -join ' ')) }
[pscustomobject]@{ RunId=$runId; Status='passed'; ExitCode=0; FinalVmState='Off'; OutputDirectory=$out }
