using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

// Windows integration probe for this application's HWND. Only DragEdges uses the shared pointer.
public static class NativeWindowProbe
{
    [StructLayout(LayoutKind.Sequential)] public struct R { public int Left, Top, Right, Bottom; public int Width {get {return Right-Left;}} public int Height {get {return Bottom-Top;}} }
    [StructLayout(LayoutKind.Sequential)] struct P { public int X,Y; public P(int x,int y){X=x;Y=y;} }
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h,out R r);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr h,out R r);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h,IntPtr z,int x,int y,int w,int t,uint flags);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern IntPtr WindowFromPoint(P point);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr w,int flags);
    [DllImport("user32")] static extern bool GetCursorPos(out P p);
    [DllImport("user32")] static extern bool ScreenToClient(IntPtr hwnd,ref P point);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    delegate bool WindowVisitor(IntPtr hwnd,IntPtr unused);
    [DllImport("user32")] static extern bool EnumThreadWindows(uint thread,WindowVisitor visitor,IntPtr unused);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32")] static extern void mouse_event(uint flags,int dx,int dy,uint data,UIntPtr extra);
    [DllImport("user32")] static extern IntPtr SendMessage(IntPtr h,uint msg,IntPtr w,IntPtr l);
    [DllImport("user32")] static extern bool ShowWindow(IntPtr h,int cmd);
    [DllImport("user32")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32")] static extern bool PrintWindow(IntPtr h,IntPtr dc,uint flags);
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    public static int Dpi(IntPtr h){return (int)GetDpiForWindow(h);}
    public static void PerMonitor(){SetThreadDpiAwarenessContext(new IntPtr(-4));}
    public static R Bounds(IntPtr h){R r;if(!GetWindowRect(h,out r))throw new Exception("No window bounds");return r;}
    public static void Place(IntPtr h,int x,int y,int w,int t){SetWindowPos(h,IntPtr.Zero,x,y,w,t,0x14);}
    public static void Show(IntPtr h,int state){ShowWindow(h,state);}
    public static bool Minimized(IntPtr h){return IsIconic(h);}
    public static bool Maximized(IntPtr h){return IsZoomed(h);}
    public static IntPtr PopupAt(IntPtr owner,int x,int y){
        uint pid;var thread=GetWindowThreadProcessId(owner,out pid);var result=IntPtr.Zero;
        EnumThreadWindows(thread,delegate(IntPtr h,IntPtr unused){
            R r;if(h!=owner && IsWindowVisible(h) && GetWindowRect(h,out r) && x>=r.Left && x<r.Right && y>=r.Top && y<r.Bottom){result=h;return false;}
            return true;
        },IntPtr.Zero);
        return result;
    }
    public sealed class HoverScope : IDisposable{
        readonly IntPtr hwnd; readonly P previous;
        public HoverScope(IntPtr target,int x,int y){
            hwnd=target;GetCursorPos(out previous);
            SetWindowPos(hwnd,new IntPtr(-1),0,0,0,0,0x13);
            try{var point=new P(x,y);OwnsPoint(hwnd,point);Move(point);}
            catch{Dispose();throw;}
        }
        public void Dispose(){
            SetWindowPos(hwnd,new IntPtr(-2),0,0,0,0,0x13);
            SetCursorPos(previous.X,previous.Y);
        }
    }
    public static void PointerMessage(IntPtr hwnd,uint message,int screenX,int screenY,bool down){
        var point=new P(screenX,screenY);
        if(!ScreenToClient(hwnd,ref point))throw new Exception("Failed to locate native client coordinates");
        SendMessage(hwnd,message,new IntPtr(down?1:0),new IntPtr((ushort)point.X | ((long)(ushort)point.Y<<16)));
    }
    public static void Capture(IntPtr h,string path){
        var r=Bounds(h);
        using(var b=new Bitmap(r.Width,r.Height)){
            using(var g=Graphics.FromImage(b)){
                var dc=g.GetHdc();try{if(!PrintWindow(h,dc,2))throw new Exception("PrintWindow failed");}finally{g.ReleaseHdc(dc);}
            }
            b.Save(path,ImageFormat.Png);
        }
    }
    static void Same(int actual,int expected,string field,int direction){if(Math.Abs(actual-expected)>2)throw new Exception("Edge "+direction+": "+field+" moved "+(actual-expected)+"px");}
    static void Move(P p){SetCursorPos(p.X,p.Y);Thread.Sleep(90);}
    static void OwnsPoint(IntPtr h,P p){
        if(GetAncestor(WindowFromPoint(p),2)!=h)throw new Exception("Test point is covered by another window; no pointer input sent");
    }
    public static void DragTitle(IntPtr h,int x,int y){
        P old;GetCursorPos(out old);
        var r=Bounds(h);var p=new P(x,y);SetWindowPos(h,new IntPtr(-1),0,0,0,0,0x13);SetForegroundWindow(h);Thread.Sleep(125);
        try { OwnsPoint(h,p);Move(p);mouse_event(2,0,0,0,UIntPtr.Zero);Thread.Sleep(180);Move(new P(x+31,y+27));Move(new P(x+62,y+54));}
        finally{mouse_event(4,0,0,0,UIntPtr.Zero);SetWindowPos(h,new IntPtr(-2),0,0,0,0,0x13);SetCursorPos(old.X,old.Y);}
        Thread.Sleep(150);var after=Bounds(h);Same(after.Left,r.Left+62,"login X",0);Same(after.Top,r.Top+54,"login Y",0);
    }
    public static string DragEdges(IntPtr h,int minLogicalWidth,int minLogicalHeight){
        P oldCursor;GetCursorPos(out oldCursor);
        var initial=Bounds(h);
        SetWindowPos(h,new IntPtr(-1),0,0,0,0,0x13);SetForegroundWindow(h);Thread.Sleep(120);
        int dpi=Dpi(h);int width=(int)Math.Round(980.0*dpi/96),height=(int)Math.Round(730.0*dpi/96);
        int x=(GetSystemMetrics(0)-width)/2,y=(GetSystemMetrics(1)-height)/2;
        string result="";
        try {
            for(int edge=1;edge<=8;edge++){
                Place(h,x,y,width,height);Thread.Sleep(160);var a=Bounds(h);R client;GetClientRect(h,out client);
                int minW=(int)Math.Ceiling(minLogicalWidth*dpi/96.0)+a.Width-client.Width;
                int minH=(int)Math.Ceiling(minLogicalHeight*dpi/96.0)+a.Height-client.Height;
                bool left=edge==1||edge==4||edge==7,right=edge==2||edge==5||edge==8;
                bool top=edge==3||edge==4||edge==5,bottom=edge==6||edge==7||edge==8;
                int hit=9+edge;
                P point=new P();bool found=false;
                for(int pad=1;pad<=14&&!found;pad++){
                    point=new P(left?a.Left+pad:right?a.Right-1-pad:(a.Left+a.Right)/2,top?a.Top+pad:bottom?a.Bottom-1-pad:(a.Top+a.Bottom)/2);
                    long coords=(ushort)point.X+((long)(ushort)point.Y<<16);
                    found=(int)SendMessage(h,0x84,IntPtr.Zero,new IntPtr(coords))==hit;
                }
                if(!found)throw new Exception("No native resize hit for edge "+edge);
                OwnsPoint(h,point);Move(point);
                int dx=(left?1:right?-1:0)*(a.Width-minW+50);
                int dy=(top?1:bottom?-1:0)*(a.Height-minH+50);
                mouse_event(2,0,0,0,UIntPtr.Zero);Thread.Sleep(150);
                try{
                    Move(new P(point.X+dx/2,point.Y+dy/2));
                    Move(new P(point.X+dx,point.Y+dy));
                    var atLimit=Bounds(h);
                    Move(new P(point.X+dx+Math.Sign(dx)*35,point.Y+dy+Math.Sign(dy)*35));
                    var after=Bounds(h);
                    if(left||right)Same(after.Width,minW,"minimum width",edge);
                    if(top||bottom)Same(after.Height,minH,"minimum height",edge);
                    if(!right)Same(after.Right,a.Right,"fixed right",edge);
                    if(!left)Same(after.Left,a.Left,"fixed left",edge);
                    if(!top)Same(after.Top,a.Top,"fixed top",edge);
                    if(!bottom)Same(after.Bottom,a.Bottom,"fixed bottom",edge);
                    Same(after.Top,atLimit.Top,"top after minimum",edge);Same(after.Left,atLimit.Left,"left after minimum",edge);
                    result+=edge+" ";
                }finally{mouse_event(4,0,0,0,UIntPtr.Zero);}
                Thread.Sleep(110);
            }
        } finally { SetWindowPos(h,new IntPtr(-2),initial.Left,initial.Top,initial.Width,initial.Height,0x10);SetCursorPos(oldCursor.X,oldCursor.Y); }
        return result.Trim();
    }
}
