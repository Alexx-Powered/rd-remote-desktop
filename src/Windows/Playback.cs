using System.Runtime.InteropServices;
namespace RD;

// Only aggregate timings leave the client. A replaced frame never counts as drawn.
internal sealed class Playback{
    readonly object gate=new();
    long elapsed;
    int count,skipped;
    public volatile bool Hidden=false;
    public void Presented(long tick){
        if(tick==0)return;
        long us=Stopwatch.GetElapsedTime(tick).Ticks/10;
        lock(gate){elapsed+=us;count++;}
    }
    public void Replaced(){lock(gate)skipped++;}
    public (double Draw,double Drops) Sample(long decoded,long pulled){
        lock(gate){
            double draw=count>0?elapsed/(1000.0*count):-1;
            // Account separately for backlog in appsink and UI coalescing.
            double lost=Math.Max(0,decoded-pulled-1)+skipped;
            double drop=Math.Min(100,100.0*lost/Math.Max(1,Math.Max(pulled,decoded)));
            count=skipped=0;elapsed=0;
            return (draw,drop);
        }
    }
    [StructLayout(LayoutKind.Sequential)]struct Status{
        public uint Size,Load;
        public ulong Total,Free,PageTotal,PageFree,VirtualTotal,VirtualFree,Extended;
    }
    [DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx(ref Status status);
    public static int LowMemory(){
        Status s=new(){Size=(uint)Marshal.SizeOf<Status>()};
        return GlobalMemoryStatusEx(ref s)&&s.Free<384UL*1024*1024&&s.Load>=90?1:0;
    }
    public static string Label(string reason)=>reason switch {
        "bit_budget"=>"当前码率受限","network"=>"网络拥塞","server_cpu"=>"服务端 CPU 繁忙","server_encode"=>"服务端编码耗时高",
        "client_present"=>"本机绘制积压","client_decode"=>"本机解码耗时高",
        "server_memory"=>"服务端内存不足","client_memory"=>"本机内存不足",
        "idle"=>"静止画面","text"=>"恢复文字清晰度","probing"=>"评估恢复空间","recover"=>"逐档恢复",
        "manual"=>"手动设置","stable"=>"运行平稳","hidden"=>"窗口已最小化",
        "start"=>"正在评估","legacy"=>"兼容模式",_=>"统计中"
    };
}
