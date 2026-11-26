[CmdletBinding(DefaultParameterSetName='Notes')]
param(
    [Parameter(Mandatory)][string] $Server,
    [string] $Executable,
    [Parameter(ParameterSetName='LoginWindow', Mandatory)][switch] $LoginWindowOnly,
    [Parameter(ParameterSetName='Notes', Mandatory)][pscredential] $Credential,
    [Parameter(ParameterSetName='Notes', Mandatory)][string] $ExpectedText,
    [Parameter(ParameterSetName='Notes')][string] $NewText,
    [Parameter(ParameterSetName='Notes')][string] $ComparePackage,
    [Parameter(ParameterSetName='Notes')][string] $Screenshot,
    [Parameter(ParameterSetName='Notes')][string] $ModuleId = 'notes'
)

# Run under Windows PowerShell, in an interactive Windows session.
# Uses Microsoft UI Automation against the same native EXE used for the demonstration.
$ErrorActionPreference = 'Stop'
if (!$Executable) { $Executable = Join-Path $PSScriptRoot '..\artifacts\desktop-win-x64\AdminCore.Desktop.exe' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$element = [Windows.Automation.AutomationElement]
$descendants = [Windows.Automation.TreeScope]::Descendants
$deadlineSeconds = 30

function Find-Control($root, $property, [string] $value) {
    $condition = New-Object Windows.Automation.PropertyCondition($property, $value)
    $deadline = [DateTime]::UtcNow.AddSeconds($deadlineSeconds)
    do {
        $found = $root.FindFirst($descendants, $condition)
        if ($found) { return $found }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline -and !$process.HasExited)
    throw "Native control did not appear: $value"
}
function Find-Id([string] $id) {
    $condition=New-Object Windows.Automation.PropertyCondition($element::AutomationIdProperty,$id)
    $deadline=[datetime]::UtcNow.AddSeconds($deadlineSeconds)
    do {
        $active=$element::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$processCondition)
        if ($active) {
            try {$control=$active.FindFirst($descendants,$condition);if($control){return $control}}
            catch [Windows.Automation.ElementNotAvailableException] { }
        }
        Start-Sleep -Milliseconds 150
    } while ([datetime]::UtcNow -lt $deadline -and !$process.HasExited)
    throw "Native control did not appear: $id"
}
function Set-Field($control, [string] $value) {
    $pattern = $control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $pattern.SetValue($value)
}
function Invoke-Button([string] $id) {
    $button = Find-Id $id
    $pattern = $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
    $pattern.Invoke()
}
function Assert-Record([string] $body) {
    $list = Find-Id 'NotesList'
    $null = Find-Control $list $element::NameProperty $body
}
function Assert-CachedPackage([string] $package) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $package))
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $reader = New-Object IO.StreamReader($archive.GetEntry('manifest.json').Open())
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        $stream = $archive.GetEntry($manifest.desktop).Open()
        try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
        finally { $stream.Dispose() }
        $uri = ([uri]$Server).AbsoluteUri
        $serverHash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($uri))).Replace('-','').ToLowerInvariant()
        $cached = Join-Path $env:LOCALAPPDATA "AdminCore\Desktop\components\$serverHash\$hash.dll"
        if ((Get-FileHash -LiteralPath $cached).Hash -ne $hash) { throw 'Cached DLL differs from the package.' }
        Write-Output "PASS Cached DLL matches the installed package SHA-256 $hash"
    }
    finally { $sha.Dispose(); $archive.Dispose() }
}
function Save-WindowImage([string] $destination) {
    Add-Type -AssemblyName System.Drawing
    if (!('AdminCoreWindowImage' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class AdminCoreWindowImage
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")]
    public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
}
'@
    }
    $rect = New-Object AdminCoreWindowImage+Rect
    if (![AdminCoreWindowImage]::GetWindowRect($process.MainWindowHandle, [ref]$rect)) {
        throw 'Windows could not read the AdminCore window bounds.'
    }
    $bitmap = New-Object Drawing.Bitmap(($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top))
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $dc = $graphics.GetHdc()
            try {
                if (![AdminCoreWindowImage]::PrintWindow($process.MainWindowHandle, $dc, 2)) {
                    throw 'Windows could not capture the AdminCore window.'
                }
            }
            finally { $graphics.ReleaseHdc($dc) }
        }
        finally { $graphics.Dispose() }
        $bitmap.Save([IO.Path]::GetFullPath($destination), [Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bitmap.Dispose() }
}

if ($Server -notmatch '^https?://[A-Za-z0-9._:\[\]-]+/?$') { throw 'Expected an HTTP(S) server origin.' }
$process = Start-Process -FilePath (Resolve-Path $Executable) -ArgumentList '--server',$Server -PassThru -WindowStyle Hidden
try {
    $processCondition = New-Object Windows.Automation.PropertyCondition($element::ProcessIdProperty, [int]$process.Id)
    $deadline = [DateTime]::UtcNow.AddSeconds($deadlineSeconds)
    do {
        $window = $element::RootElement.FindFirst([Windows.Automation.TreeScope]::Children, $processCondition)
        if ($window) { break }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline -and !$process.HasExited)
    if (!$window) { throw 'Native AdminCore window did not open.' }
    $null = Find-Id 'Server'
    $user = Find-Id 'Username'
    $password = Find-Id 'Password'
    $null = Find-Id 'Login'
    Write-Output 'PASS Native Avalonia login window'
    if ($LoginWindowOnly) { return }
    Set-Field $user $Credential.UserName
    Set-Field $password $Credential.GetNetworkCredential().Password
    Invoke-Button 'Login'
    Invoke-Button ('Module-' + $ModuleId)
    Assert-Record $ExpectedText
    Write-Output 'PASS Installed desktop component displayed the existing record'
    if ($ComparePackage) { Assert-CachedPackage $ComparePackage }
    if ($NewText) {
        Set-Field (Find-Id 'NotesText') $NewText
        Invoke-Button 'NotesSave'
        Assert-Record $NewText
        Invoke-Button 'RefreshModules'
        Assert-Record $NewText
        Write-Output 'PASS Native component submitted and displayed the new record'
    }
    if ($Screenshot) { Save-WindowImage $Screenshot }
    Invoke-Button 'Logout'
    $null = Find-Id 'Login'
    Write-Output 'PASS Native client returned to login'
}
finally {
    if (!$process.HasExited) {
        $null = $process.CloseMainWindow()
        if (!$process.WaitForExit(3000)) { $process.Kill() }
    }
    $process.Dispose()
}
