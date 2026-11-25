#requires -Version 5.1
param(
    [Parameter(Mandatory)][pscredential]$Administrator,
    [Parameter(Mandatory)][string]$Executable,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$Server='http://127.0.0.1:5080',
    [switch]$WithBrowser
)
$ErrorActionPreference='Stop'
if (!([uri]$Server).IsLoopback) { throw 'This fixture test requires a local loopback server.' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class HeartbeatWindow {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr w,IntPtr dc,uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr w,out Rect r);
    public static int Luminance(IntPtr handle,string path) {
        Rect r;
        if(!GetWindowRect(handle,out r)) throw new InvalidOperationException("Window bounds unavailable");
        using(var bitmap=new Bitmap(r.Right-r.Left,r.Bottom-r.Top)) {
            using(var g=Graphics.FromImage(bitmap)) {
                var dc=g.GetHdc();
                try { if(!PrintWindow(handle,dc,2)) throw new InvalidOperationException("Cannot capture application window"); }
                finally { g.ReleaseHdc(dc); }
            }
            int total=0, samples=0;
            for(int x=32;x<bitmap.Width-20;x+=40)
                for(int y=60;y<bitmap.Height-20;y+=32) {
                    Color c=bitmap.GetPixel(x,y); total+=(c.R*3+c.G*6+c.B)/10; samples++;
                }
            if(!String.IsNullOrEmpty(path)) bitmap.Save(path,ImageFormat.Png);
            return total/samples;
        }
    }
}
'@
$evidence=New-Item -ItemType Directory -Force -Path $EvidenceDirectory
$signals=New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('ac-heartbeat-'+[guid]::NewGuid().ToString('N')))
$ae=[Windows.Automation.AutomationElement]
$desc=[Windows.Automation.TreeScope]::Descendants
function Wait-For($probe,[string]$failure,[int]$seconds=30) {
    $until=[DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $value=& $probe
        if ($value) {return $value}
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $until)
    throw $failure
}
function Id([string]$id) {
    $condition=New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)
    return $win.FindFirst($desc,$condition)
}
function Find-Id([string]$name) {Wait-For { Id $name } "Missing UI $name"}
function Click([string]$name) {(Find-Id $name).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Fill([string]$name,[string]$value) {(Find-Id $name).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($value)}
function Frame([string]$name) {
    $path=if($name){Join-Path $evidence.FullName $name}else{''}
    [HeartbeatWindow]::Luminance($native.MainWindowHandle,$path)
}
function Api($method,$path,$body,$headers) {
    $parameters=@{Uri="$Server$path";Method=$method;Headers=$headers}
    if($null -ne $body) {
        $parameters.ContentType='application/json; charset=utf-8'
        $parameters.Body=[Text.Encoding]::UTF8.GetBytes(($body|ConvertTo-Json -Depth 8))
    }
    Invoke-RestMethod @parameters
}

$v2=@{'X-AdminCore-Api'='2'}
$login=Api Post '/api/auth/login' @{username=$Administrator.UserName;password=$Administrator.GetNetworkCredential().Password} $v2
$headers=@{'X-AdminCore-Api'='2';Authorization=('Bearer '+$login.token)}
$name='hb-'+[guid]::NewGuid().ToString('N').Substring(0,12)
$secret=[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N')
$created=$false; $disabled=$false; $themeChanged=$false
try {
    $null=Api Post '/api/admin/users' @{username=$name;password=$secret;permissions=@('tasks.view');displayName='Heartbeat Initial'} $headers
    $created=$true
    if($WithBrowser){
        $py=New-Object Diagnostics.ProcessStartInfo
        $py.FileName=(Get-Command python.exe).Source
        $py.Arguments='"'+(Join-Path $PSScriptRoot 'heartbeat-web.py')+'" "'+$Server+'" "'+$signals.FullName+'"'
        $py.UseShellExecute=$false; $py.CreateNoWindow=$true
        $py.EnvironmentVariables['ADMINCORE_TEST_USERNAME']=$name
        $py.EnvironmentVariables['ADMINCORE_TEST_PASSWORD']=$secret
        $browser=[Diagnostics.Process]::Start($py)
    }
    $native=Start-Process -FilePath (Resolve-Path $Executable) -ArgumentList '--server',$Server -WindowStyle Hidden -PassThru
    $pidFilter=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$native.Id)
    $win=Wait-For {$ae::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$pidFilter)} 'Native window missing'
    Fill Username $name; Fill Password $secret; Click Login; Click Profile
    $null=Find-Id Theme
    $before=Frame ''
    Click Theme; $themeChanged=$true
    $changed=Wait-For {$avg=Frame ''; if([Math]::Abs($avg-$before) -gt 100){return $avg}} 'Native pixels failed to change theme'
    if ($changed -lt $before) { $null=Frame 'profile-dark.png' } else { $null=Frame 'profile-light.png' }
    Click Theme; $themeChanged=$false
    $restored=Wait-For {$avg=Frame ''; if([Math]::Abs($avg-$before) -lt 15){return $avg}} 'Native theme failed to restore'
    if($restored -gt $changed){ $null=Frame 'profile-light.png' }else{ $null=Frame 'profile-dark.png' }
    Write-Output "PASS native light/dark toggle rendered and restored (average luminance $before -> $changed -> $restored)"
    Click Module-tasks; $null=Find-Id TasksStatusFilter
    if($WithBrowser){$null=Wait-For {Test-Path (Join-Path $signals.FullName 'ready')} 'Browser failed to open Tasks' 25}
    $changed=Api Put "/api/admin/users/$name" @{revision=1;permissions=@();displayName='Heartbeat Updated'} $headers
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $null=Wait-For {!(Id 'Module-tasks') -and !(Id 'TasksStatusFilter')} 'Heartbeat failed to remove module without manual refresh' 30
    $timer.Stop()
    Click Profile; $null=Find-Id Theme
    $null=Frame 'profile-after-revocation.png'
    Write-Output ("PASS native heartbeat removed the open Tasks view and its navigation item after {0:N1} s" -f $timer.Elapsed.TotalSeconds)
    if($WithBrowser){
        $null=Wait-For {Test-Path (Join-Path $signals.FullName 'revoked')} 'Browser failed to refresh permissions and profile' 30
        Write-Output 'PASS Chromium heartbeat removed Tasks and changed displayed name'
    }
    $null=Api Put "/api/admin/users/$name" @{revision=$changed.revision;active=$false} $headers
    $disabled=$true
    $null=Find-Id Login
    Write-Output 'PASS account deactivation revoked the open native session'
    if($WithBrowser){
        if(!$browser.WaitForExit(30000) -or $browser.ExitCode -ne 0){throw 'Browser did not return to login after deactivation'}
        Write-Output 'PASS Chromium session returned to login after deactivation'
    }
}
finally {
    if ($themeChanged -and (Id 'Theme')) {Click Theme}
    if($native -and !$native.HasExited){$null=$native.CloseMainWindow();if(!$native.WaitForExit(2500)){$native.Kill()}}
    if($browser -and !$browser.HasExited){$browser.Kill()}
    if($created -and !$disabled){
        $account=(Api Get '/api/admin/users' $null $headers) | Where-Object username -eq $name
        $null=Api Put "/api/admin/users/$name" @{revision=$account.revision;active=$false} $headers
    }
    $null=Api Post '/api/auth/logout' $null $headers
    foreach($f in @('ready','revoked')) {
        $file=Join-Path $signals.FullName $f
        if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file}
    }
    Remove-Item -LiteralPath $signals.FullName
}
