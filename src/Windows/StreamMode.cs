using System.Runtime.InteropServices;
using System.Windows.Interop;
namespace RD;
public readonly record struct Resolution(int Width,int Height){
    public static readonly Resolution Default=new(1920,1080);
    public bool Supported=>Width is >=320 and <=4096 && Height is >=320 and <=4096 && Width%2==0 && Height%2==0 && (long)Width*Height<=4096000;
    public override string ToString()=>$"{Width} × {Height}";
    public Resolution Fit(){
        if(Supported)return this;
        if(Width<=0||Height<=0)return Default;
        double factor=Math.Min(1,Math.Min(4096.0/Math.Max(Width,Height),Math.Sqrt(4096000.0/Width/Height)));
        if(Width==3840&&Height==2160)return new(2560,1440);
        if(Width==2160&&Height==3840)return new(1440,2560);
        return new(Math.Max(320,(int)(Width*factor)&~1),Math.Max(320,(int)(Height*factor)&~1));
    }
    [StructLayout(LayoutKind.Sequential)]public struct Info{
        public int Size,Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom,Flags;
    }
    [DllImport("user32.dll")]static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")]static extern bool GetMonitorInfo(nint h,ref Info info);
    public static Info Display(System.Windows.Window window){
        var hwnd=new WindowInteropHelper(window).Handle;
        Info info=new(){Size=Marshal.SizeOf<Info>()};
        if(!GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info))throw new InvalidOperationException("无法读取显示器尺寸");
        return info;
    }
    public static Resolution Current(System.Windows.Window w){
        var info=Display(w);return new(info.Right-info.Left,info.Bottom-info.Top);
    }
}
public sealed record StreamMode(Resolution Screen,int Fps,int Cap,bool Adaptive,bool Hevc,bool AutoPixels=false,bool AutoFps=false){
    public int Flags=>(AutoPixels?2:0)|(AutoFps?1:0);
    public static readonly int[] Caps=[1000,2000,4000,6000,8000,10000,12000,16000,20000,24000,32000];
    public static readonly int[] Rates=[15,24,30,45,60];
    public object[] Message(int revision)=>[revision,Screen.Width,Screen.Height,Fps,Cap,Adaptive,Hevc?"hevc":"h264"];
    public static StreamMode Read(JsonElement m,bool hevc){
        if(!m.TryGetProperty("display",out var a)||a.GetArrayLength()!=6)throw new DeskError("网关尚未启用显示协商。");
        Resolution res=new(a[1].GetInt32(),a[2].GetInt32());
        int fps=a[3].GetInt32(),cap=a[4].GetInt32();
        if(!res.Supported||!Rates.Contains(fps)||!Caps.Contains(cap))throw new DeskError("远端显示参数无效。");
        int flags=m.TryGetProperty("stream",out var meta)&&meta.ValueKind==JsonValueKind.Array?meta[2].GetInt32():0;
        if(flags is <0 or >3)throw new DeskError("服务端调节参数无效。");
        return new(res,fps,cap,a[5].GetBoolean(),hevc,(flags&2)!=0,(flags&1)!=0);
    }
}
public sealed record StreamChoice(bool Ultra,Resolution Manual,int Fps,int Cap,bool Adaptive,bool Hevc,bool AutoPixels=true,bool AutoFps=true){
    public StreamChoice(Settings s):this(s.Ultra,s.Manual.Supported?s.Manual:Resolution.Default,
        StreamMode.Rates.Contains(s.Fps)?s.Fps:30,StreamMode.Caps.Contains(s.Cap)?s.Cap:8000,s.Adaptive,s.Hevc,s.AutoPixels??s.Ultra,s.AutoFps??(s.Fps==30&&s.Adaptive)){}
    public StreamMode For(Resolution display)=>new(Ultra?display.Fit():Manual,Fps,Cap,Adaptive,Hevc,AutoPixels,AutoFps);
    public void Store(Settings s){
        s.Ultra=Ultra;s.Manual=Manual;s.Fps=Fps;s.Cap=Cap;s.Adaptive=Adaptive;s.Hevc=Hevc;s.AutoPixels=AutoPixels;s.AutoFps=AutoFps;
    }
}
