Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class InlineInput {
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint id,uint other,bool attach);
    [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] keys);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h,ref NativePoint p);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out WindowRect r);
    [StructLayout(LayoutKind.Sequential)] struct WindowRect { public int X,Y,R,B; }
    [StructLayout(LayoutKind.Sequential)] struct NativePoint {public int X,Y;}
    public static int[] WindowOrigin(IntPtr h){
        WindowRect r;if(!GetWindowRect(h,out r))throw new Exception("Window bounds unavailable");
        return new[]{r.X,r.Y};
    }
    public static void ClickPoint(IntPtr h,int screenX,int screenY){
        var p=new NativePoint{X=screenX,Y=screenY};if(!ScreenToClient(h,ref p))throw new Exception("Invalid window");
        var l=(IntPtr)((p.Y<<16)|(p.X & 0xffff));
        SendMessage(h,0x201,(IntPtr)1,l);SendMessage(h,0x202,IntPtr.Zero,l);
    }
    public static void Type(IntPtr h,string s){foreach(char c in s)SendMessage(h,0x102,(IntPtr)c,(IntPtr)1);}
    public static void Key(IntPtr h,int key,int modifier){
        uint pid,own=GetCurrentThreadId(),target=GetWindowThreadProcessId(h,out pid);
        var original=new byte[256];bool attached=false;
        try{
            if(modifier!=0){
                attached=AttachThreadInput(own,target,true);
                if(!attached||!GetKeyboardState(original))throw new Exception("Native keyboard state unavailable");
                var state=(byte[])original.Clone();state[modifier]=0x80;state[modifier==16?160:162]=0x80;
                if(!SetKeyboardState(state))throw new Exception("Could not apply modifier");
            }
            SendMessage(h,0x100,(IntPtr)key,(IntPtr)1);SendMessage(h,0x101,(IntPtr)key,(IntPtr)0xc0000001L);
        }finally{if(attached){SetKeyboardState(original);AttachThreadInput(own,target,false);}}
    }
}
'@
function Key($key,$mod=0){[InlineInput]::Key($hwnd,$key,$mod)}
function TypeText($text){[InlineInput]::Type($hwnd,$text)}
