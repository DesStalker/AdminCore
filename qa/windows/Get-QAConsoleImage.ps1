#requires -Version 5.1
#requires -RunAsAdministrator
<#
.SYNOPSIS
Captures the running AdminCore QA guest console to a new, private PNG on the Hyper-V host.
.DESCRIPTION
Useful before Windows Setup opens PowerShell Direct. Reads the live VM framebuffer through
the local Hyper-V provider. Does not open a console, send input or change the VM. The output
can contain information visible in the guest, so it stays in the private QA directory.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 3

function Write-ConsolePng([byte[]]$Pixels, [int]$Width, [int]$Height, [string]$Path) {
    $rowBytes = $Width * 2
    $aligned = ($rowBytes + 3) -band (-4)
    # This provider prefixes RGB565 with a four-byte network-order length (including itself).
    if ($Pixels.Length -ge 4 -and
        ($Pixels.Length -eq 4 + $rowBytes * $Height -or $Pixels.Length -eq 4 + $aligned * $Height) -and
        [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($Pixels, 0)) -eq $Pixels.Length) {
        $raw = [byte[]]::new($Pixels.Length - 4)
        [Buffer]::BlockCopy($Pixels, 4, $raw, 0, $raw.Length)
        $Pixels = $raw
    }
    if ($Pixels.Length -eq $rowBytes * $Height) { $stride = $rowBytes }
    elseif ($Pixels.Length -eq $aligned * $Height) { $stride = $aligned }
    else { throw "Unexpected RGB565 framebuffer length $($Pixels.Length) for ${Width}x${Height}." }
    Add-Type -AssemblyName PresentationCore,WindowsBase
    $frame = [Windows.Media.Imaging.BitmapSource]::Create($Width, $Height, 96, 96,
        [Windows.Media.PixelFormats]::Bgr565, $null, $Pixels, $stride)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($frame))
    $memory = [IO.MemoryStream]::new()
    try {
        $png.Save($memory)
        $memory.Position = 0
        $file = [IO.File]::Open($Path, 'CreateNew', 'Write', 'None')
        try { $memory.CopyTo($file) } finally { $file.Dispose() }
    } finally { $memory.Dispose() }
}

$root = Join-Path $env:ProgramData 'AdminCore-QA'
$stateFile = Get-Item -LiteralPath (Join-Path $root 'qa-vm.json') -Force
$sidType = [Security.Principal.SecurityIdentifier]
$trusted = @('S-1-5-18','S-1-5-32-544',[Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
$images = Join-Path $root 'console'
$existing = @($stateFile.Directory, $stateFile)
if (Test-Path -LiteralPath $images) { $existing += Get-Item -LiteralPath $images -Force }
foreach ($item in $existing) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link in QA capture paths.' }
    $acl = Get-Acl -LiteralPath $item.FullName
    if ($acl.GetOwner($sidType).Value -notin $trusted) { throw 'Unexpected owner of a QA capture path.' }
    $rules = $acl.GetAccessRules($true, $true, $sidType)
    if (!$rules.Count) { throw 'Missing private QA access rules.' }
    foreach ($rule in $rules) {
        if ($rule.AccessControlType -eq 'Allow' -and $rule.IdentityReference.Value -notin $trusted) {
            throw 'Expected a private host QA registration and capture directory.'
        }
    }
}
$state = Get-Content -LiteralPath $stateFile.FullName -Raw | ConvertFrom-Json
$id = [guid]$state.vmId
if ($id -eq [guid]::Empty -or $state.purpose -cne 'AdminCoreDesktopQA' -or
    $state.vmName -cne 'AdminCore QA' -or $state.computerName -cne 'AC-QA-W11') {
    throw 'Host registration does not identify AdminCore QA.'
}
$vm = Get-VM -Id $id
if ($vm.Name -cne 'AdminCore QA' -or $vm.Generation -ne 2 -or $vm.State -ne 'Running') {
    throw 'Expected the registered generation-2 AdminCore QA VM in state Running.'
}
$ns = 'root/virtualization/v2'
$system = Get-CimInstance -Namespace $ns -ClassName Msvm_ComputerSystem -Filter "Name='$id'"
if (!$system -or $system.ElementName -cne $vm.Name) { throw 'Live WMI guest identity mismatch.' }
$live = @(Get-CimAssociatedInstance -InputObject $system -Association Msvm_SettingsDefineState -ResultClassName Msvm_VirtualSystemSettingData)
if ($live.Count -ne 1 -or [guid]$live[0].VirtualSystemIdentifier -ne $id) { throw 'Expected one current VM configuration.' }

$head = Get-CimInstance -Namespace $ns -ClassName Msvm_VideoHead -Filter "SystemName='$id'" |
    Where-Object { $_.CurrentHorizontalResolution -gt 0 -and $_.CurrentVerticalResolution -gt 0 } |
    Select-Object -First 1
# UEFI can display an image before a video mode is reported.
$width, $height = 1024, 768
if ($head) {
    $scale = [Math]::Min(1.0, 1280.0 / $head.CurrentHorizontalResolution)
    $width = [int][Math]::Round($head.CurrentHorizontalResolution * $scale)
    $height = [int][Math]::Round($head.CurrentVerticalResolution * $scale)
}
$service = Get-CimInstance -Namespace $ns -ClassName Msvm_VirtualSystemManagementService
$image = Invoke-CimMethod -InputObject $service -MethodName GetVirtualSystemThumbnailImage -Arguments @{
    TargetSystem=$live[0]; WidthPixels=[uint16]$width; HeightPixels=[uint16]$height
}
if ($image.ReturnValue -ne 0) { throw "Hyper-V could not read the guest framebuffer (code $($image.ReturnValue))." }
$null = [IO.Directory]::CreateDirectory($images)
$now = [DateTime]::UtcNow
$name = 'console-' + $now.ToString('yyyyMMdd-HHmmssfff') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8) + '.png'
$path = Join-Path $images $name
Write-ConsolePng $image.ImageData $width $height $path
[pscustomobject]@{ VmId=$id; CapturedUtc=$now.ToString('o'); Width=$width; Height=$height; Path=$path }
