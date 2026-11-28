#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$Server,
    [Parameter(Mandatory)][pscredential]$Credential,
    [Parameter(Mandatory)][string]$EvidenceDirectory
)
# Run a real, read-only client session and capture only the test application's own window.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing
if(!('AcNativeFrame' -as [type])){
    Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class AcNativeFrame {
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr w,out Rect r);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr w,IntPtr dc,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    public static void Save(IntPtr w,string path){
        var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
        Rect r;if(!GetWindowRect(w,out r))throw new InvalidOperationException("Native bounds unavailable");
        using(var b=new Bitmap(r.Right-r.Left,r.Bottom-r.Top)){
            using(var g=Graphics.FromImage(b)){var dc=g.GetHdc();try{
                if(!PrintWindow(w,dc,2))throw new InvalidOperationException("Native window capture failed");
            }finally{g.ReleaseHdc(dc);}}
            b.Save(path,ImageFormat.Png);
        }
        } finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }
}
'@
}
if($Server -notmatch '^https?://[A-Za-z0-9._:\[\]-]+/?$'){throw 'Expected a server origin.'}
$ae=[Windows.Automation.AutomationElement]
$desc=[Windows.Automation.TreeScope]::Descendants
$evidence=New-Item -Path $EvidenceDirectory -ItemType Directory -Force
$preference=if($env:ADMINCORE_DESKTOP_DATA){Join-Path $env:ADMINCORE_DESKTOP_DATA 'appearance.txt'}else{Join-Path $env:LOCALAPPDATA 'AdminCore/Desktop/appearance.txt'}
function Get-Theme {
    if((Test-Path $preference) -and ([IO.File]::ReadAllText($preference).Trim() -eq 'dark')){'dark'}else{'light'}
}
function Wait-For($probe,$failure) {
    $end=[datetime]::UtcNow.AddSeconds(22)
    do{$x=& $probe;if($x){return $x};Start-Sleep -Milliseconds 120}while([datetime]::UtcNow -lt $end -and !$process.HasExited)
    throw $failure
}
function Id($id){$window.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)))}
function Find-Id($id){Wait-For {Id $id} "Missing native control $id"}
function Invoke-Id($id){(Find-Id $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Select-Tab($id){(Find-Id $id).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()}
function Fill($id,$value){(Find-Id $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function Read-Value($id){(Find-Id $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value}
function Ensure-Theme($target) {
    if((Get-Theme) -eq $target){return}
    if(Id Theme){Invoke-Id Theme}else{
        Invoke-Id Profile
        $key=if($target -eq 'dark'){'ThemeDark'}else{'ThemeLight'}
        (Find-Id $key).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    }
    $null=Wait-For {(Get-Theme) -eq $target} 'Theme did not change'
}
function Capture($name) {
    Start-Sleep -Milliseconds 300
    $process.Refresh()
    [AcNativeFrame]::Save($process.MainWindowHandle,(Join-Path $evidence.FullName ($name+'.png')))
}
function Resize-Window($width,$height) {
    $window.GetCurrentPattern([Windows.Automation.TransformPattern]::Pattern).Resize($width,$height)
    Start-Sleep -Milliseconds 280
}
function Scroll-Grants($percent) {
    $walk=[Windows.Automation.TreeWalker]::ControlViewWalker
    $element=Find-Id 'AdminGrant-tasks.create'
    while($element){
        $pattern=$null
        if($element.TryGetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern,[ref]$pattern) -and $pattern.Current.VerticallyScrollable){
            $pattern.SetScrollPercent(-1,$percent)
            return
        }
        $element=$walk.GetParent($element)
    }
    throw 'The native grant editor was not scrollable'
}
$initialTheme=Get-Theme
$process=Start-Process -FilePath (Resolve-Path $Executable) -ArgumentList '--server',$Server -PassThru -WindowStyle Hidden
try {
    $filter=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
    $window=Wait-For {$ae::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$filter)} 'Published native window did not start'
    Ensure-Theme light
    Capture native-login-light
    Ensure-Theme dark
    Capture native-login-dark
    Ensure-Theme light
    Fill Username $Credential.UserName
    Fill Password $Credential.GetNetworkCredential().Password
    Invoke-Id Login
    $window=Wait-For {foreach($w in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$filter)){
        try{if($w.FindFirst($desc,[Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty,'Home'))){return $w}}
        catch [Windows.Automation.ElementNotAvailableException]{}
    }} 'New workspace window not found'
    Resize-Window 1220 840
    foreach($theme in 'light','dark'){
        Ensure-Theme $theme;Invoke-Id Home;Capture "native-home-$theme"
        Invoke-Id Module-notes
        $record=Find-Id NoteBody
        if([string]::IsNullOrWhiteSpace($record.Current.Name)){throw 'Expected a fixture note'}
        Capture "native-notes-$theme"
        Invoke-Id Profile;$null=Find-Id ThemeLight;Capture "native-profile-$theme"
        Invoke-Id Admin;Fill AdminUserSearch 'demo'
        $directory=Find-Id AdminUserChoice
        $entry=Wait-For {$directory.FindFirst($desc,[Windows.Automation.PropertyCondition]::new($ae::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))} 'Fixture user not found'
        $entry.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Capture "native-admin-users-$theme"
        Invoke-Id AdminUserPermissionsTab;Scroll-Grants 100;Capture "native-admin-rights-$theme"
        Invoke-Id AdminUserProfileTab;Fill AdminUserDisplayName 'Unsaved acceptance draft'
        Invoke-Id RefreshModules;Start-Sleep -Milliseconds 400
        if((Read-Value AdminUserDisplayName) -cne 'Unsaved acceptance draft'){throw 'Refresh discarded a draft'}
        Invoke-Id AdminUserDiscard
        Select-Tab AdminModulesTab;$null=Find-Id AdminModuleImport;Capture "native-admin-modules-$theme"
        Select-Tab AdminSettingsTab;$null=Find-Id AdminPlatformName;Capture "native-admin-settings-$theme"
    }
    Resize-Window 680 640;Invoke-Id Home;Capture native-home-compact
    Invoke-Id Admin;$null=Find-Id AdminUserSave;Capture native-admin-compact
    Ensure-Theme $initialTheme;Invoke-Id Logout
    Write-Output 'PASS real native login, workspace, saved notes, profile, user/permission editor, modules and settings in both themes, draft preservation, compact layout and logout'
} finally {
    if($window -and !$process.HasExited -and (Get-Theme) -ne $initialTheme){try{Ensure-Theme $initialTheme}catch{}}
    if(!$process.HasExited){$null=$process.CloseMainWindow();if(!$process.WaitForExit(2500)){$process.Kill()}}
    $process.Dispose()
}
