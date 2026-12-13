using RD;
internal static class UltraChecks {
    static async Task Await(Func<bool> done,Task running,int ms=9000){
        long start=Environment.TickCount64;
        while(!done()){
            if(running.IsCompleted||Environment.TickCount64-start>ms)throw new TimeoutException("display test");
            await Task.Delay(40);
        }
    }
    public static async Task Run(Settings s,string[] args){
        var d=s.Devices.Single(d=>d.User==(args.Contains("b")?"rduserb":"rdusera"));
        var start=new StreamMode(new(2560,1440),30,8000,true,false);
        using var sn=new Session(d,s,start);
        int width=0,height=0,frames=0,joins=0;
        Report? latest=null;
        var watch=Stopwatch.StartNew();
        sn.Stats+=r=>{
            bool suppress=latest?.Revision==r.Revision&&args.Contains("hold");
            latest=r;if(suppress)return;
            Console.WriteLine($"report {r.Revision} {r.Applied.Screen} limit={r.Applied.Fps} codec={r.Codec} adaptive={r.Applied.Adaptive} target={r.Target} actual={r.Fps} rtt={r.Ping} reason={r.Fallback}");
        };
        sn.State+=(m,last)=>{Console.WriteLine(watch.ElapsedMilliseconds+" "+m);if(m=="已连接")joins++;};
        sn.Image+=(buf,w,h)=>{
            if(buf.Length!=w*h*4)throw new InvalidOperationException("buffer");
            if(width!=w||height!=h)Console.WriteLine($"RGBX {w}x{h} {buf.Length} at {watch.ElapsedMilliseconds} ms");
            width=w;height=h;Interlocked.Increment(ref frames);
        };
        var task=Task.Run(sn.Run);
        var screens=new List<StreamMode>{start};
        if(!args.Contains("short")){
            screens.Add(start with{Adaptive=false,Cap=12000});
            screens.Add(new(new(1920,1080),60,6000,false,false));
            screens.Add(new(new(1366,768),24,2000,true,false));
            screens.Add(new(new(1280,720),15,4000,false,true));
            screens.Add(new(new(1600,900),45,8000,false,false));
            screens.Add(start);
        }
        try{
            int rev=0;
            foreach(var mode in screens){
                int first=frames;
                if(rev>0)sn.Configure(mode);
                await Await(()=>frames>first&&latest?.Revision==rev&&width==latest.Applied.Screen.Width&&height==latest.Applied.Screen.Height,task);
                var expected=mode;
                if(latest!.Applied.Screen!=mode.Screen&&(args.Contains("both")||args.Contains("guard"))){
                    var result=latest.Applied.Screen;
                    if(result.Width>=mode.Screen.Width||result.Height>=mode.Screen.Height||
                        result!=new Resolution(1280,720)&&result!=new Resolution(1920,1080))throw new Exception("invalid tier");
                    Console.WriteLine($"resource limit requested {mode.Screen} actual {result}");
                    expected=mode with{Screen=result};
                }
                if(latest!.Applied!=expected||(!mode.Adaptive&&latest.Target!=mode.Cap))throw new InvalidOperationException("not applied");
                if(args.Contains("hold"))await Task.Delay(23000);
                await Task.Delay(350);
                rev++;
            }
            Console.WriteLine($"PASS {d.User} joins={joins} frames={frames} stages={screens.Count}");
            if(joins!=1)throw new InvalidOperationException("session replaced");
        }finally{sn.Dispose();await task;}
    }
}
