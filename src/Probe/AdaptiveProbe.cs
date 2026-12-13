using RD;
internal static class AdaptiveProbe{
    // Only compiled in the Probe test project. Simulate receiver feedback on
    // one real authenticated connection. No key or mouse events are sent.
    public static async Task Run(Settings settings){
        var device=settings.Devices.Single(x=>x.User=="rdusera");
        var start=new StreamMode(new Resolution(1024,576),30,6000,true,false,true,true);
        using var sn=new Session(device,settings,start);
        var timer=Stopwatch.StartNew();
        int joins=0,scenario=0,frames=0,actual=0,sends=0;
        Report? latest=null;
        void State(int phase){
            Console.WriteLine($"test feedback phase={phase} after {timer.ElapsedMilliseconds} ms");
            Volatile.Write(ref scenario,phase);
        }
        sn.State+=(txt,failed)=>{if(txt=="已连接")Interlocked.Increment(ref joins);Console.WriteLine(txt);};
        sn.Image+=(bytes,w,h)=>{
            if(bytes.Length!=w*h*4)throw new Exception("size");
            int dim=w*10000+h;
            if(dim!=actual)Console.WriteLine($"real BGRA {w}x{h} at {timer.ElapsedMilliseconds} ms");
            Volatile.Write(ref actual,dim);
            Interlocked.Increment(ref frames);
        };
        sn.TestFeedback=(wire,sample)=>{
            int phase=Volatile.Read(ref scenario);
            if(phase==0)return;
            wire[0]=phase==3||phase==5?3.5:0;
            wire[1]=32;wire[3]=2200;
            sample[2]=phase==1||phase==5?62.0:3.0;
            sample[3]=3.0;sample[4]=0.0;sample[5]=24.0;sample[6]=1.0;
            sample[7]=0;sample[8]=0;
            Interlocked.Increment(ref sends);
        };
        string previous="";
        sn.Stats+=r=>{
            var line=$"rev={r.Revision} desktop={r.Applied.Screen} video={r.Video} fpsCap={r.Applied.Fps} target={r.Target} reason={r.Reason} route={r.Route}";
            if(line!=previous)Console.WriteLine($"{timer.ElapsedMilliseconds} {line}");
            previous=line;Volatile.Write(ref latest,r);
        };
        var running=Task.Run(sn.Run);
        async Task Wait(string name,Func<Report,bool> test,int seconds=12){
            long time=timer.ElapsedMilliseconds;
            while(true){
                var r=Volatile.Read(ref latest);
                if(r!=null&&r.Applied.Screen!=start.Screen)throw new InvalidOperationException("desktop changed");
                if(r!=null&&test(r)&&Volatile.Read(ref actual)==r.Video.Width*10000+r.Video.Height)return;
                if(running.IsCompleted||timer.ElapsedMilliseconds-time>seconds*1000)throw new TimeoutException(name);
                await Task.Delay(70);
            }
        }
        try{
            await Wait("initial",r=>r.Revision==0&&r.Video==start.Screen&&r.Applied.Fps==30&&r.Applied.Flags==3);
            State(1);
            await Wait("decode slow",r=>r.Video.Width<start.Screen.Width&&r.Reason=="client_decode");
            State(2);
            await Wait("resolution recovery",r=>r.Video==start.Screen&&r.Applied.Fps==30,25);
            State(3);
            await Wait("congestion",r=>r.Applied.Fps<30&&r.Target<2500&&r.Reason=="network");
            State(4);
            await Wait("fps recovery",r=>r.Applied.Fps==30&&r.Video==start.Screen,55);
            var locked=start with{Adaptive=false,AutoPixels=false,AutoFps=false,Cap=4000};
            sn.Configure(locked);
            await Wait("manual",r=>r.Revision==1&&r.Applied==locked&&r.Target==4000);
            State(5);
            await Task.Delay(5300);
            await Wait("locked",r=>r.Applied==locked&&r.Video==start.Screen&&r.Target==4000);
            State(0);
            if(joins!=1||sends<20||frames<4)throw new Exception("session or samples");
            Console.WriteLine($"PASS one session, {frames} actual decoded frames, {sends} simulated reports, desktop fixed");
        }finally{sn.Dispose();await running;}
    }
}
