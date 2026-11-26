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
function Wait-For($test,[string]$message) {
    $until=[datetime]::UtcNow.AddSeconds(22)
    do {
        $answer=& $test
        if($answer){return $answer}
        Start-Sleep -Milliseconds 150
    } while([datetime]::UtcNow -lt $until -and !$process.HasExited)
    throw $message
}
function Get-Control($property,$value){
    $window.FindFirst($desc,(New-Object Windows.Automation.PropertyCondition($property,$value)))
}
function Control($name){Wait-For {Get-Control $ae::AutomationIdProperty $name} "Control unavailable: $name"}
function Click($name){(Control $name).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}
function Fill($name,$text){(Control $name).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($text)}
function Named($text){Wait-For {Get-Control $ae::NameProperty $text} "Missing interface text: $text"}
function Capture($name){
    if(!$EvidenceDirectory){return}
    $folder=New-Item -Path $EvidenceDirectory -ItemType Directory -Force
    Start-Sleep -Milliseconds 500
    [AcNativeFrame]::Save($process.MainWindowHandle,(Join-Path $folder.FullName ($name+'.png')))
}
function Wait-Window {
    $filter=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
    Wait-For {$ae::RootElement.FindFirst([Windows.Automation.TreeScope]::Children,$filter)} 'Native window did not appear'
}
function Wait-WindowWithControl($id){
    $owned=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,[int]$process.Id)
    $wanted=New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)
    $current=Wait-For {
        foreach($candidate in $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$owned)){
            try{if($candidate.FindFirst($desc,$wanted)){return $candidate}}
            catch [System.Runtime.InteropServices.COMException]{}
            catch [Windows.Automation.ElementNotAvailableException]{}
        }
    } "No current window containing $id"
    $process.Refresh()
    return $current
}
$ae=[Windows.Automation.AutomationElement]
$desc=[Windows.Automation.TreeScope]::Descendants
