using RD;
class NativeTest {
 [STAThread] static async Task Main(string[] args){
    try{
        if(args.Contains("still")){StillLoop.Run(args.Contains("prepare"),args.Contains("hevc"),args.Contains("burst"));return;}
        var s=Vault.Load();
        if(args.Contains("dry")){
            using var decoder=new RD.Decoder(false,new string('a',60),38384454);
            using var hevc=new RD.Decoder(true,new string('a',60),32145);
            Console.WriteLine("Initialized H264 and HEVC");return;
        }
        if(args.Contains("adaptive")){await AdaptiveProbe.Run(s);return;}
        if(args.Contains("ultra")){if(args.Contains("both"))await Task.WhenAll(UltraChecks.Run(s,args),UltraChecks.Run(s,args.Append("b").ToArray()));else await UltraChecks.Run(s,args);return;}
        var devices=s.Devices.Where(d=>args.Contains("dual")||d.User=="rdusera").ToList();
        if(devices.Count==0)throw new Exception("no devices");
        s.Tcp=args.Contains("tcp");s.Hevc=args.Contains("hevc");
        await Task.WhenAll(devices.Select(async d=>{
            using var session=new Session(d,s);
            var sw=Stopwatch.StartNew();int frames=0;int ready=0;bool blocked=false;int reports=0;
            session.State+=(state,final)=>{Console.WriteLine($"{d.User} {sw.ElapsedMilliseconds} {state}");if(final)blocked=true;};
            session.Stats+=r=>{reports++;if(reports<5||reports%3==0)Console.WriteLine($"{d.User} {r.Route} {r.Codec} fps={r.Fps} rate={r.Mbps:F3} loss={r.Loss:F1} rtt={r.Ping} encode={r.Encode:F1} decode={r.Decode:F1} frames={r.Frames} fallback={r.Fallback}");};
            session.Image+=(b,width,height)=>{if(frames++==0)Console.WriteLine($"first picture {sw.ElapsedMilliseconds} ms, {b.Length} bytes");};
            var task=Task.Run(session.Run);long first=0;
            while(sw.ElapsedMilliseconds<21000&&!blocked){
                await Task.Delay(100);
                if(session.Live){
                    if(first==0){first=sw.ElapsedMilliseconds;ready++;}
                    if(args.Contains("rejoin")&&ready==1&&sw.ElapsedMilliseconds-first>=2200){
                        session.Reconnect();first=0;await Task.Delay(240);continue;
                    }
                    if(sw.ElapsedMilliseconds-first>=(s.Hevc?10000:4100))break;
                }
            }
            session.Dispose();await task;
            Console.WriteLine($"{d.User} ready={ready} frames={frames}");if(ready==0||blocked||frames==0)Environment.ExitCode=2;
        }));
    }catch(Exception e){Console.Error.WriteLine(e.GetType().Name+" "+(e is DeskError?e.Message:"")+" "+e.StackTrace?.Split('\n')[0]);Environment.ExitCode=1;}
 }
}
