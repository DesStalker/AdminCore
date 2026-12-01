#requires -Version 5.1
<#
.SYNOPSIS
    Run the AdminCore login-window smoke inside the designated Windows 11 Hyper-V guest.
.DESCRIPTION
    Launch with 64-bit Windows PowerShell -STA in the logged-on user's interactive session.
    Provision the guest identity separately. The host launcher supplies a fresh local output
    directory for this run. The test uses only its own app window and a private app profile.
    The login smoke uses an empty password and loopback addresses. When a dedicated API fixture
    is present the native scenario authenticates and exercises the administration editors.
    The protected marker is provisioned through PowerShell Direct addressed to the host's
    exact VM GUID. Every published KVP must match. Missing KVPs require a non-placeholder
    SMBIOS UUID matching firmwareUuid in that marker.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][guid] $RunId,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string] $DesktopPath,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string] $OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Confirm-GuestIdentity {
    if ($env:OS -ne 'Windows_NT' -or $env:COMPUTERNAME -ine 'AC-QA-W11' -or ![Environment]::Is64BitProcess) {
        throw 'This test requires 64-bit Windows in the designated AC-QA-W11 guest.'
    }
    $computer = Get-CimInstance Win32_ComputerSystem
    $os = Get-CimInstance Win32_OperatingSystem
    if ($computer.Name -ine 'AC-QA-W11' -or $computer.Manufacturer -ine 'Microsoft Corporation' -or
        $computer.Model -ine 'Virtual Machine' -or !$computer.HypervisorPresent -or
        $os.ProductType -ne 1 -or $os.Caption -notmatch 'Windows 11\b' -or [int]$os.BuildNumber -lt 22000) {
        throw 'The hardware or Windows workstation identity does not match the QA guest.'
    }
    $markerPath = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'AdminCore-QA\guest.json'
    $marker = Get-Content -LiteralPath $markerPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $id = [guid]$marker.vmId
    if ($id -eq [guid]::Empty -or $marker.purpose -cne 'AdminCoreDesktopQA' -or $marker.computerName -ine $computer.Name) {
        throw 'The provisioned QA marker does not identify the expected guest.'
    }
    $key = 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters'
    $kvpName = $null
    $kvpId = $null
    if (Test-Path -LiteralPath $key) {
        $paramsKey = Get-Item -LiteralPath $key
        $kvpName = [string]$paramsKey.GetValue('VirtualMachineName')
        $kvpId = [string]$paramsKey.GetValue('VirtualMachineId')
    }
    if (($kvpName -and $kvpName -cne 'AdminCore QA') -or ($kvpId -and [guid]$kvpId -ne $id)) {
        throw 'A host-reported KVP conflicts with the designated VM name or ID.'
    }
    $hasFingerprint = $null -ne $marker.PSObject.Properties['firmwareUuid']
    if (!$kvpName -or !$kvpId -or $hasFingerprint) {
        $uuid = [guid](Get-CimInstance Win32_ComputerSystemProduct).UUID
        if (!$hasFingerprint -or $uuid -eq [guid]::Empty -or $uuid -eq [guid]'ffffffff-ffff-ffff-ffff-ffffffffffff' -or
            [guid]$marker.firmwareUuid -ne $uuid) { throw 'The guest firmware UUID does not match the protected QA marker.' }
    }
    [pscustomobject]@{ computerName=$computer.Name; vmName='AdminCore QA'; vmId=$id.ToString('D'); osBuild=$os.BuildNumber;
        kvpNamePresent=[bool]$kvpName; kvpIdPresent=[bool]$kvpId; firmwareVerified=$hasFingerprint }
}

function Get-GuestPath([string] $Path) {
    if ($Path -notmatch '^[A-Za-z]:[\\/]') { throw 'An absolute path on a guest disk is required.' }
    $full = [IO.Path]::GetFullPath($Path)
    $drive = New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($full))
    if ($drive.DriveType -ne 'Fixed') { throw 'The path must be on a local fixed guest disk.' }
    for ($ancestor=$full; $ancestor; $ancestor=[IO.Path]::GetDirectoryName($ancestor)) {
        if (Test-Path -LiteralPath $ancestor) {
            if ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Guest QA paths must not traverse reparse points.'
            }
        }
    }
    return $full
}

# Identity comes before creating files, compiling helpers, loading UI Automation or launching an app.
try {
    if ($RunId -eq [guid]::Empty) { throw 'A nonempty run ID is required.' }
    $guest = Confirm-GuestIdentity
    $output = Get-GuestPath $OutputDirectory
    [void][IO.Directory]::CreateDirectory($output)
    if (@([IO.Directory]::EnumerateFileSystemEntries($output)).Length) { throw 'Use a fresh empty output directory for each run.' }
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}

$run = $RunId.ToString('D')
$sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId
$checks = New-Object 'Collections.Generic.List[object]'
$record = [ordered]@{runId=$run; status='failed'; startedUtc=[DateTime]::UtcNow.ToString('o'); guest=$guest;
    sessionId=$sessionId; checks=$checks; screenshots=@(); error=$null }
$tracePath = Join-Path $output 'smoke.log'
$app = $null
$scope = 'guest'

function Record-Check([string] $Name, [string] $Status, [string] $Detail) {
    $checks.Add([pscustomobject]@{scope=$scope; name=$Name; status=$Status; detail=$Detail})
    Add-Content -LiteralPath $tracePath -Encoding UTF8 -Value ("{0:o} [{1}] {2}/{3} - {4}" -f [DateTime]::UtcNow,$Status,$scope,$Name,$Detail)
}

try {
    if ([Security.Principal.WindowsIdentity]::GetCurrent().Name -ine 'AC-QA-W11\qa-runner') {
        throw 'Run this test under the designated local QA account.'
    }
    if (![Environment]::UserInteractive -or $sessionId -le 0 -or [Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') {
        throw 'An interactive logged-on Windows session and STA are required.'
    }
    $exe = Get-GuestPath $DesktopPath
    if ([IO.Path]::GetFileName($exe) -ine 'AdminCore.Desktop.exe' -or ![IO.File]::Exists($exe)) {
        throw 'Provide the published AdminCore.Desktop.exe from this guest.'
    }
    $record.executableSha256 = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
    $record.desktopAssemblySha256 = (Get-FileHash -LiteralPath (Join-Path ([IO.Path]::GetDirectoryName($exe)) 'AdminCore.Desktop.dll') -Algorithm SHA256).Hash
    Add-Type -AssemblyName System.Drawing,System.Windows.Forms,UIAutomationClient,UIAutomationTypes
    Add-Type -ReferencedAssemblies System.Drawing,System.Windows.Forms -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

public static class GuestDesktopProbe {
    // Prefix of WTSINFOEXW. Its level-one data is aligned to 8 bytes on x64
    // because the native union contains LARGE_INTEGER members.
    [StructLayout(LayoutKind.Explicit)] struct SessionPrefix {
        [FieldOffset(0)] public long Alignment;
        [FieldOffset(0)] public int Id;
        [FieldOffset(4)] public int Connection;
        [FieldOffset(8)] public int Flags;
    }
    [StructLayout(LayoutKind.Sequential)] struct Info { public int Level; public SessionPrefix Data; }
    [DllImport("wtsapi32.dll", CharSet=CharSet.Unicode)]
    static extern bool WTSQuerySessionInformation(IntPtr server,int session,int infoClass,out IntPtr buffer,out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr buffer);
    [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr desktop,int index,StringBuilder value,int size,out int needed);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out int processId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint options);
    public static void Place(IntPtr window,int pid,int width,int height) {
        RequireWindow(window,pid);
        ShowWindow(window,9); // SW_RESTORE
        if (!SetWindowPos(window,IntPtr.Zero,8,8,width,height,0x14)) throw new InvalidOperationException("Couldn't place the guest test window.");
    }
    [StructLayout(LayoutKind.Sequential)] struct RectangleNative { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out RectangleNative rect);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window,IntPtr dc,uint flags);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,int dx,int dy,uint data,UIntPtr extra);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window,uint flags);
    public static void ActivateTitleBar(IntPtr window,int pid,int session) {
        RequireInteractive(session);
        RequireWindow(window,pid);
        var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            RectangleNative r;
            if (!GetWindowRect(window,out r)) throw new InvalidOperationException("Cannot locate guest title bar.");
            var point=new Point((r.Left+r.Right)/2,r.Top+14);
            int visiblePid;
            GetWindowThreadProcessId(WindowFromPoint(point),out visiblePid);
            if (visiblePid!=pid || !SetCursorPos(point.X,point.Y))
                throw new InvalidOperationException("The guest title bar is not visible.");
            mouse_event(2,0,0,0,UIntPtr.Zero);
            mouse_event(4,0,0,0,UIntPtr.Zero);
            for (int i=0;i<30;i++) {
                GetWindowThreadProcessId(GetForegroundWindow(),out visiblePid);
                if (visiblePid==pid) return;
                System.Threading.Thread.Sleep(50);
            }
            throw new InvalidOperationException("The guest app did not regain the foreground after the Windows center.");
        } finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }
    public static Point Origin(IntPtr window,int pid) {
        RequireWindow(window,pid);
        var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            RectangleNative r;
            if (!GetWindowRect(window,out r)) throw new InvalidOperationException("Cannot read guest window position.");
            return new Point(r.Left,r.Top);
        } finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
    }
    // Avalonia tooltips may use a separate HWND. Capture the visible composition in the
    // verified guest console so the proof includes the focused control and its popup.
    public static void CaptureVisible(IntPtr window,int pid,int session,string path) {
        RequireInteractive(session);
        RequireWindow(window,pid);
        var previous=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            RectangleNative r;
            if (!GetWindowRect(window,out r)) throw new InvalidOperationException("Cannot read the visible guest window.");
            var region=Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
            if (!Screen.FromHandle(window).Bounds.Contains(region))
                throw new InvalidOperationException("Guest window extends beyond its display.");
            int visiblePid;
            GetWindowThreadProcessId(WindowFromPoint(new Point(region.Left+region.Width/2,region.Top+16)),out visiblePid);
            if (visiblePid!=pid) throw new InvalidOperationException("Guest application is covered by another window.");
            using (var bmp=new Bitmap(region.Width,region.Height))
            using (var g=Graphics.FromImage(bmp)) {
                g.CopyFromScreen(region.Location,Point.Empty,region.Size);
                bmp.Save(path,ImageFormat.Png);
            }
        } finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
    }
    public static IntPtr DialogAt(int x,int y,int pid,IntPtr owner) {
        var dialog=GetAncestor(WindowFromPoint(new Point(x,y)),2); // GA_ROOT, not the root owner
        RequireWindow(dialog,pid);
        if(dialog==owner) throw new InvalidOperationException("The modal action is covered or belongs to the owner.");
        return dialog;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr window,uint msg,IntPtr w,IntPtr l);
    static bool IsDefaultDesktop(IntPtr handle) {
        var name = new StringBuilder(256); int required;
        return handle!=IntPtr.Zero && GetUserObjectInformation(handle,2,name,name.Capacity*2,out required)
            && String.Equals(name.ToString(),"Default",StringComparison.OrdinalIgnoreCase);
    }
    public static void RequireInteractive(int session) {
        IntPtr buffer; int bytes;
        if (session <= 0 || (uint)session != WTSGetActiveConsoleSessionId())
            throw new InvalidOperationException("The QA process must run in the active basic guest console session.");
        if (!WTSQuerySessionInformation(IntPtr.Zero,session,25,out buffer,out bytes))
            throw new InvalidOperationException("Cannot verify the Windows terminal session.");
        try {
            if (bytes<Marshal.SizeOf(typeof(Info))) throw new InvalidOperationException("Incomplete WTS session information.");
            var info=(Info)Marshal.PtrToStructure(buffer,typeof(Info));
            if (info.Level!=1 || info.Data.Id!=session || info.Data.Connection!=0 || info.Data.Flags!=1)
                throw new InvalidOperationException("The QA session is locked, disconnected or not active.");
        } finally { WTSFreeMemory(buffer); }
        var input=OpenInputDesktop(0,false,1); // DESKTOP_READOBJECTS
        try {
            if (!IsDefaultDesktop(input) || !IsDefaultDesktop(GetThreadDesktop(GetCurrentThreadId())))
                throw new InvalidOperationException("The ordinary interactive input desktop is unavailable.");
        } finally { if (input!=IntPtr.Zero) CloseDesktop(input); }
    }
    public static void RequireWindow(IntPtr window,int pid) {
        int owner;
        if (window==IntPtr.Zero || GetWindowThreadProcessId(window,out owner)==0 || owner!=pid || !IsWindowVisible(window))
            throw new InvalidOperationException("The visible window does not belong to the process started by this test.");
    }
    public static double Capture(IntPtr window,int pid,string path) {
        RequireWindow(window,pid);
        var old=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            RectangleNative r;
            if (!GetWindowRect(window,out r)) throw new InvalidOperationException("Cannot read window bounds.");
            int w=r.Right-r.Left,h=r.Bottom-r.Top;
            if(w<150 || h<120 || w>12000 || h>12000) throw new InvalidOperationException("Unexpected window dimensions.");
            using (var image=new Bitmap(w,h)) {
                using(var g=Graphics.FromImage(image)) {
                    IntPtr dc=g.GetHdc();
                    try { if(!PrintWindow(window,dc,2)) throw new InvalidOperationException("Window capture failed."); }
                    finally {g.ReleaseHdc(dc);}
                }
                // Compare the login form, excluding the intentionally fixed-color artwork.
                double sum=0;int count=0,minimum=255,maximum=0;
                for(int y=h/8;y<7*h/8;y+=4) for(int x=11*w/20;x<19*w/20;x+=4){
                    var c=image.GetPixel(x,y);int l=(c.R*3+c.G*6+c.B)/10;
                    minimum=Math.Min(minimum,l);maximum=Math.Max(maximum,l);sum+=l;count++;
                }
                if(maximum-minimum<24) throw new InvalidOperationException("The login form capture is blank or lacks visible content.");
                image.Save(path,ImageFormat.Png); return sum/count;
            }
        } finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }
    public sealed class WindowResults {
        public string SizeBefore, SizeAfter;
        public int FirstItemBefore, FirstItemAfter;
        public string CursorBefore, CursorTarget, CursorAfterRestore;
    }
    public static bool ObserveShellBalloon(int session, string runId, int timeoutMs) {
        RequireInteractive(session);
        using (var icon = new NotifyIcon()) {
            bool shown = false;
            icon.BalloonTipShown += delegate { shown = true; };
            icon.Icon = SystemIcons.Information;
            icon.Text = "AdminCore QA";
            icon.Visible = true;
            icon.ShowBalloonTip(timeoutMs, "AdminCore QA", "Guest shell check " + runId, ToolTipIcon.Info);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!shown && timer.ElapsedMilliseconds < timeoutMs) {
                Application.DoEvents();
                if (!shown) System.Threading.Thread.Sleep(50);
            }
            return shown;
        }
    }
    static string PixelSize(IntPtr window) {
        RectangleNative r;
        if(!GetWindowRect(window,out r)) throw new InvalidOperationException("No bounds for the QA window.");
        return (r.Right-r.Left)+"x"+(r.Bottom-r.Top);
    }
    public static WindowResults ExerciseWindow(int session) {
        RequireInteractive(session);
        var dpi=SetThreadDpiAwarenessContext(new IntPtr(-4));
        try {
            using(var form=new Form())
            using(var list=new ListBox()) {
                form.Text="AdminCore QA - Windows control probe";
                form.StartPosition=FormStartPosition.CenterScreen;
                form.FormBorderStyle=FormBorderStyle.Sizable;
                form.ShowInTaskbar=false;
                form.TopMost=true;
                form.ClientSize=new Size(360,160);
                list.Dock=DockStyle.Fill;
                list.IntegralHeight=false;
                for(int i=1;i<=160;i++) list.Items.Add("Test row "+i);
                form.Controls.Add(list);
                RequireInteractive(session);
                form.Show();
                form.Activate();
                Application.DoEvents();
                var data=new WindowResults();
                data.SizeBefore=PixelSize(form.Handle);
                RequireInteractive(session);
                form.ClientSize=new Size(420,210);
                Application.DoEvents();
                data.SizeAfter=PixelSize(form.Handle);
                if(data.SizeBefore==data.SizeAfter || form.ClientSize.Width!=420 || form.ClientSize.Height!=210)
                    throw new InvalidOperationException("The guest QA window did not resize.");
                RequireInteractive(session);
                data.FirstItemBefore=list.TopIndex;
                SendMessage(list.Handle,0x115,new IntPtr(3),IntPtr.Zero); // WM_VSCROLL / SB_PAGEDOWN
                Application.DoEvents();
                data.FirstItemAfter=list.TopIndex;
                if(data.FirstItemAfter<=data.FirstItemBefore) throw new InvalidOperationException("The list did not scroll.");
                RequireInteractive(session);
                Point original=Cursor.Position;
                Point target=list.PointToScreen(new Point(list.Width/2,list.Height/2));
                if(original==target) target.X+=8;
                // Moving a cursor does not need keyboard focus. Check the topmost window at the actual pixel.
                var wait=System.Diagnostics.Stopwatch.StartNew();
                while(GetAncestor(WindowFromPoint(target),2)!=form.Handle) {
                    RequireInteractive(session);
                    if(wait.ElapsedMilliseconds>5000) throw new InvalidOperationException("The cursor destination is covered by another guest window.");
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(50);
                }
                data.CursorBefore=original.X+","+original.Y;
                try {
                    RequireInteractive(session);
                    Cursor.Position=target;
                    if(Cursor.Position!=target) throw new InvalidOperationException("Guest cursor movement failed.");
                    data.CursorTarget=target.X+","+target.Y;
                } finally {
                    // If the session locks midway, fail immediately without sending input to another desktop.
                    RequireInteractive(session);
                    Cursor.Position=original;
                    if(Cursor.Position!=original) throw new InvalidOperationException("Could not restore the guest cursor.");
                    data.CursorAfterRestore=original.X+","+original.Y;
                }
                return data;
            }
        } finally { if(dpi!=IntPtr.Zero) SetThreadDpiAwarenessContext(dpi); }
    }
}
'@

    function Assert-Session { [GuestDesktopProbe]::RequireInteractive($sessionId) }
    function Assert-Window {
        Assert-Session
        if ($app.HasExited -or $app.SessionId -ne $sessionId) { throw 'The QA app exited or is outside the expected session.' }
        [GuestDesktopProbe]::RequireWindow($windowHandle,$app.Id)
    }
    function Wait-Until([string] $Label,[scriptblock] $Condition,[int] $TimeoutSeconds=20) {
        $timer=[Diagnostics.Stopwatch]::StartNew()
        do {
            Assert-Session
            if ($app.HasExited) { throw "The app exited during $Label." }
            $value=& $Condition
            if ($value) { return $value }
            Start-Sleep -Milliseconds 150
        } while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds)
        throw "Timed out during $Label."
    }
    function Find-Control([string] $Id) {
        Assert-Window
        $filter=New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
        Wait-Until "finding $Id" { $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$filter) }
    }
    function Set-Field([string] $Id,[string] $Value) {
        $control=Find-Control $Id
        $pattern=$control.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        Assert-Window
        $pattern.SetValue($Value)
        [void](Wait-Until "verifying $Id input" { $pattern.Current.Value -ceq $Value })
    }
    function Invoke-Control([string] $Id) {
        $control=Find-Control $Id
        Assert-Window
        $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
    function Take-Frame([string] $Name) {
        Assert-Window
        $level=[GuestDesktopProbe]::Capture($windowHandle,$app.Id,(Join-Path $output $Name))
        Assert-Window
        $record.screenshots+=@($Name)
        return $level
    }

    Assert-Session
    Record-Check 'guest-session' 'passed' 'Guest identity, Windows 11 and unlocked interactive Default desktop verified.'
    if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'Test-Installer.ps1')) {
        $scope = 'installer'
        & (Join-Path $PSScriptRoot 'Test-Installer.ps1')
    } elseif (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'test-server.txt')) {
        $scope = 'adminEditors'
        & (Join-Path $PSScriptRoot 'Test-AdminEditors.ps1') -RunId $RunId -Executable $exe -OutputDirectory $output
    } else {
        $scope='adminCoreLogin'
        $private=Get-GuestPath (Join-Path ([IO.Path]::GetTempPath()) "AdminCore-QA-$run")
        if (Test-Path -LiteralPath $private) { throw 'The run-specific app profile already exists.' }
        $start=New-Object Diagnostics.ProcessStartInfo
        $start.FileName=$exe
        $start.WorkingDirectory=[IO.Path]::GetDirectoryName($exe)
        $start.UseShellExecute=$false
        $initial='http://127.0.0.1:51321'
        $start.Arguments="--server $initial"
        $start.EnvironmentVariables['ADMINCORE_DESKTOP_DATA']=$private
        Assert-Session
        $app=[Diagnostics.Process]::Start($start)
        $windowHandle=Wait-Until 'opening the login window' {
            $app.Refresh()
            if ($app.MainWindowHandle -ne [IntPtr]::Zero) { $app.MainWindowHandle }
        } 90
        Assert-Window
        $window=[Windows.Automation.AutomationElement]::FromHandle($windowHandle)
        $address=(Find-Control 'Server').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        if ($address.Current.Value -cne $initial) { throw 'The login screen did not use the supplied loopback address.' }
        [void](Find-Control 'Password')
        Set-Field 'Server' 'http://127.0.0.1:51322'
        Set-Field 'Username' 'qa-smoke'
        Record-Check 'form-input' 'passed' 'The native Server and Username fields accepted and returned the synthetic inputs through UI Automation.'
        Invoke-Control 'Login'
        $status=Find-Control 'LoginStatus'
        [void](Wait-Until 'empty-password feedback' { $status.Current.Name -ceq 'Введіть логін і пароль.' })
        Record-Check 'local-validation' 'passed' 'The real submit button reported the required credentials with an empty password.'

        $transform=$null
        if ($window.TryGetCurrentPattern([Windows.Automation.TransformPattern]::Pattern,[ref]$transform) -and $transform.Current.CanResize) {
            $original=$window.Current.BoundingRectangle
            Assert-Window
            $transform.Resize($original.Width-50,$original.Height-30)
            [void](Wait-Until 'resizing the window' { $window.Current.BoundingRectangle.Width -lt $original.Width-10 })
            Assert-Window
            $transform.Resize($original.Width,$original.Height)
            [void](Wait-Until 'restoring window size' { [Math]::Abs($window.Current.BoundingRectangle.Width-$original.Width) -le 3 })
            Record-Check 'resize' 'passed' 'The window changed width and returned to its original size.'
        } else { Record-Check 'resize' 'skipped' 'The login window has fixed dimensions.' }

        Assert-Window
        $scrollFilter=New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::IsScrollPatternAvailableProperty,$true)
        $scroll=$null
        foreach ($candidate in $window.FindAll([Windows.Automation.TreeScope]::Descendants,$scrollFilter)) {
            $p=$candidate.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern)
            if ($p.Current.VerticallyScrollable) { $scroll=$p; break }
        }
        if ($scroll) {
            $original=$scroll.Current.VerticalScrollPercent
            $destination=if($original -lt 50){100.0}else{0.0}
            Assert-Window
            $scroll.SetScrollPercent(-1,$destination)
            [void](Wait-Until 'scrolling login content' { [Math]::Abs($scroll.Current.VerticalScrollPercent-$original) -gt 1 })
            Assert-Window
            $scroll.SetScrollPercent(-1,$original)
            [void](Wait-Until 'restoring the scroll position' { [Math]::Abs($scroll.Current.VerticalScrollPercent-$original) -le 1 })
            Record-Check 'scroll' 'passed' 'The scrollable login content moved and returned to the original position.'
        } else { Record-Check 'scroll' 'skipped' 'The current guest display has no vertically scrollable login content.' }

        $light=Take-Frame 'login-light.png'
        Invoke-Control 'Theme'
        $preference=Join-Path $private 'appearance.txt'
        [void](Wait-Until 'applying dark theme' { [IO.File]::Exists($preference) -and [IO.File]::ReadAllText($preference).Trim() -ceq 'dark' })
        # PrintWindow captures the compositor. Allow it to present the changed native surfaces.
        Start-Sleep -Milliseconds 300
        $dark=Take-Frame 'login-dark.png'
        if ($light-$dark -lt 30) { throw "Dark theme did not visibly change the login panel (light=$light, dark=$dark)." }
        Invoke-Control 'Theme'
        [void](Wait-Until 'restoring light theme' { [IO.File]::ReadAllText($preference).Trim() -ceq 'light' })
        Record-Check 'theme' 'passed' ("Login panel luminance changed from {0:F1} to {1:F1}. Light preference restored." -f $light,$dark)
        Assert-Window
        Invoke-Control 'LoginClose'
        if (!$app.WaitForExit(5000)) { throw 'LoginClose did not terminate the QA process.' }
        Assert-Session
        $scope='windowsCapabilities'
        $capabilities=[GuestDesktopProbe]::ExerciseWindow($sessionId)
        $record.windowsCapabilities=[ordered]@{
            probe='Dedicated WinForms window'; sizeBefore=$capabilities.SizeBefore; sizeAfter=$capabilities.SizeAfter
            firstItemBefore=$capabilities.FirstItemBefore; firstItemAfter=$capabilities.FirstItemAfter
            cursorBefore=$capabilities.CursorBefore; cursorTarget=$capabilities.CursorTarget; cursorRestored=$capabilities.CursorAfterRestore
        }
        Record-Check 'window-resize' 'passed' ("Window pixel size changed from {0} to {1}." -f $capabilities.SizeBefore,$capabilities.SizeAfter)
        Record-Check 'list-scroll' 'passed' ("First visible native list item changed from {0} to {1}." -f $capabilities.FirstItemBefore,$capabilities.FirstItemAfter)
        Record-Check 'guest-cursor' 'passed' 'The guest cursor reached the QA control and returned to its original screen position.'
        $apiAvailable=$false
        try { $apiAvailable=$null -ne [Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime] }
        catch [System.Management.Automation.RuntimeException] { $apiAvailable=$false }
        $services=@(Get-Service -Name 'WpnService','WpnUserService*' -ErrorAction SilentlyContinue)
        $record.windowsCapabilities.notifications=[ordered]@{
            toastManagerTypeAvailable=$apiAvailable
            systemService=@($services | Where-Object Name -eq 'WpnService' | ForEach-Object { $_.Status.ToString() })
            runningUserServices=@($services | Where-Object { $_.Name -like 'WpnUserService_*' -and $_.Status -eq 'Running' }).Count
            deliveryTested=$false # WinRT toast delivery
            shellBalloonStatus='not-observed'
        }
        Record-Check 'notification-platform' 'observed' 'Queried the WinRT type and Windows notification services.'
        Assert-Session
        $balloonDetail='Windows did not report BalloonTipShown within six seconds.'
        try {
            if ([GuestDesktopProbe]::ObserveShellBalloon($sessionId,$run,6000)) {
                $record.windowsCapabilities.notifications.shellBalloonStatus='observed'
                $balloonDetail='Windows reported BalloonTipShown for the temporary QA notification icon.'
            }
        } catch { $balloonDetail="Guest shell notification could not be observed: $($_.Exception.Message)" }
        Record-Check 'shell-balloon' $record.windowsCapabilities.notifications.shellBalloonStatus $balloonDetail
        Assert-Session
    }
    $record.status='passed'
} catch {
    $record.error=$_.Exception.Message
    Record-Check 'smoke' 'failed' $record.error
} finally {
    # If the guest locks, terminate only our own process; do not send input to the lock screen.
    if ($app) {
        try {
            if (!$app.HasExited) { $app.Kill(); if (!$app.WaitForExit(5000)) { throw 'The QA process did not exit.' } }
        } catch { $record.status='failed'; $record.error="QA process cleanup failed: $($_.Exception.Message)" }
        finally { $app.Dispose() }
    }
    $record.finishedUtc=[DateTime]::UtcNow.ToString('o')
    $pending=Join-Path $output 'result.json.tmp'
    [IO.File]::WriteAllText($pending,($record | ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false))
    [IO.File]::Move($pending,(Join-Path $output 'result.json'))
}
if ($record.status -ne 'passed') { [Console]::Error.WriteLine($record.error); exit 1 }
exit 0
