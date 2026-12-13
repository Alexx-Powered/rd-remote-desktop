using System.Buffers.Binary;
using System.Net;
using System.Threading.Channels;
namespace RD;

public sealed record Report(string Route,string Codec,int Fps,double Mbps,double Loss,int Ping,
                            int Target,double Encode,double Decode,string Fallback,long Frames,StreamMode Applied,int Revision,
                            Resolution Video,string Reason,double Paint,double Drops,double RttVariation);
public sealed class Session(Device device,Settings options,StreamMode? initial=null):IDisposable{
    readonly CancellationTokenSource lifetime=new();
    volatile Link? current;
    public volatile StreamMode Wanted=initial??new StreamChoice(options).For(new Resolution(1280,720));
    readonly object configGate=new();
    public int Revision {get;private set;}
    internal readonly Playback Display=new();
    public Resolution ImageDesktop {get;private set;}
#if RD_TEST
    internal Action<double[],object[]>? TestFeedback;
#endif
    public volatile int ImageRevision=-1;
    public void Configure(StreamMode request){
        lock(configGate){
            Wanted=request;
            Revision++;
            current?.Post(new{display=request.Message(Revision),tune=request.Flags,idr=true});
        }
    }
    public readonly bool TcpOnly=options.Tcp;
    public event Action<string,bool>? State;
    public event Action<Report>? Stats;
    public event Action<byte[],int,int>? Image;
    public volatile bool Live;
    public volatile string SessionId="";
    public void Send(params object[] action)=>current?.Input(action);
    public void Codec(bool flag)=>Configure(Wanted with{Hevc=flag});
    public void Resume()=>current?.Post(new{idr=true});
    public void Reconnect()=>current?.Disconnect();
    public void Dispose(){lifetime.Cancel();current?.Disconnect();}
    public async Task Run(){
        int failures=0;
        while(!lifetime.IsCancellationRequested){
            SessionId="";
            State?.Invoke(failures==0?"正在连接":"正在重新连接 · "+failures,false);
            bool retry;
            string err;
            using(var link=new Link(this,device,lifetime.Token)){
                current=link;
                try{await link.Run();return;}
                catch(Exception e){
                    if(lifetime.IsCancellationRequested)return;
                    retry=e is DeskError x?x.Retry:e is IOException or SocketException or OperationCanceledException or ObjectDisposedException;
                    err=Access.Error(e);
                }finally{
                    Live=false;ImageRevision=-1;current=null;
                }
                if(link.Frames>0)failures=0;
            }
            if(!retry||++failures>9){State?.Invoke(err,true);return;}
            State?.Invoke("连接中断，正在重连",false);
            try{await Task.Delay(Math.Min(4500,350*(1<<Math.Min(failures-1,4))),lifetime.Token);}catch(OperationCanceledException){return;}
        }
    }
    sealed class Link:IDisposable{
        readonly Session owner;
        readonly Device device;
        readonly CancellationTokenSource cancel;
        readonly TcpClient socket=new(AddressFamily.InterNetwork);
        readonly UdpClient udp=new(AddressFamily.InterNetwork);
        readonly Stopwatch watch=Stopwatch.StartNew();
        readonly Channel<object> queue=Channel.CreateBounded<object>(new BoundedChannelOptions(512){SingleReader=true});
        readonly object gate=new();
        volatile bool tcp,swapping;
        bool needsFallback;
        string ticket="",key="",fallback="";
        byte[]? probe;
        int ping=-1,target;
        double enc=-1;
        long lastPong,lastProbe,lastEcho,lastVideo,started,lastPacket,silent=-1,sent=-1;
        Decoder? decoder;
        public long Frames;
        long now=>watch.ElapsedMilliseconds;
        public Link(Session session,Device d,CancellationToken ct){
            owner=session;device=d;cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
        }
        public void Disconnect(){try{cancel.Cancel();}catch(ObjectDisposedException){}}
        public void Dispose(){
            Disconnect();queue.Writer.TryComplete();socket.Dispose();udp.Dispose();
            lock(gate){decoder?.Dispose();decoder=null;}
            cancel.Dispose();
        }
        public void Post(object o){
            if(!queue.Writer.TryWrite(o))Disconnect();
        }
        public void Input(object[] item){if(owner.Live)Post(new{a=new[]{item}});}
        StreamMode? applied;
        int revision=-1;
        string constraint="legacy";
        double variation;
        void Ping(int value){
            if(ping>=0)variation=.72*variation+.28*Math.Abs(value-ping);
            ping=value;
        }
        void Fallback(string reason){
            if(needsFallback)return;
            needsFallback=true;fallback=reason;Post(new{codec="h264",fallback=reason});
        }
        static void Check(JsonElement o){
            if(!o.TryGetProperty("error",out var e))return;
            throw e.GetString() switch{
                "capacity"=>new DeskError("服务器可用内存不足，稍后再试。设备已登记。"),
                "busy"=>new DeskError("此桌面已被其他连接占用。请先断开原连接。",true),
                _=>new DeskError("设备授权失效或已被撤销，请联系管理员。")};
        }
        async Task<bool> Bind(SslStream tls,CancellationToken ct){
            if(!owner.TcpOnly){
                try{
                    udp.Client.ReceiveBufferSize=4*1024*1024;
                    udp.Connect(((IPEndPoint)socket.Client.RemoteEndPoint!).Address,device.Port);
                    for(int i=0;i<5;i++){
                        await udp.SendAsync(Encoding.ASCII.GetBytes("U"+ticket),ct);
                        using var wait=CancellationTokenSource.CreateLinkedTokenSource(ct);
                        wait.CancelAfter(190);
                        try{
                            var data=(await udp.ReceiveAsync(wait.Token)).Buffer;
                            if(data.Length!=33||data[0]!='V')continue;
                            await Access.Send(tls,new{bind=Encoding.ASCII.GetString(data,1,32)},ct);
                            return true;
                        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){}
                    }
                }catch(SocketException){}
            }
            await Access.Send(tls,new{tcp=true},ct);return false;
        }
        public async Task Run(){
            var ct=cancel.Token;
            using var auth=CancellationTokenSource.CreateLinkedTokenSource(ct);auth.CancelAfter(12000);
#if RD_OUTAGE_TEST
            if(Environment.TickCount64<NetTest.BlockedUntil)throw new IOException("test link offline");
#endif
            using var tls=await Access.Open(socket,device.Host,auth.Token,port:device.Port);
            StreamMode start;int ver;
            lock(owner.configGate){start=owner.Wanted;ver=owner.Revision;}
            await Access.Send(tls,new{user=device.User,token=device.Token,secret=device.Secret,video=1,codec=start.Hevc?"hevc":"h264",cap=start.Cap,display=start.Message(ver),tune=start.Flags},auth.Token);
            var reply=JsonSerializer.Deserialize<JsonElement>(await Access.Read(tls,auth.Token));
            if(reply.TryGetProperty("sid",out var sid)&&sid.GetString() is string id&&id.Length==12&&id.All(Uri.IsHexDigit))owner.SessionId=id;
            Check(reply);
            if(!reply.TryGetProperty("displayVersion",out var proto)||proto.GetInt32()!=1)throw new DeskError("服务端尚未更新显示协商功能。");
            ticket=reply.GetProperty("ticket").GetString()!;key=reply.GetProperty("key").GetString()!;
            if(ticket.Length!=32||key.Length!=60||!key.All(Uri.IsHexDigit))throw new InvalidDataException();
            tcp=!await Bind(tls,auth.Token);
            owner.State?.Invoke("已验证身份，正在打开桌面",false);
            lastPong=lastEcho=lastPacket=started=now;
            var tasks=new List<Task>{Write(tls,ct),Read(tls,ct),Monitor(ct)};
            if(!tcp)tasks.Add(Datagrams(ct));
            try{await await Task.WhenAny(tasks);}
            finally{
                cancel.Cancel();socket.Close();udp.Close();
                try{await Task.WhenAll(tasks);}catch{}
            }
        }
        async Task Write(SslStream tls,CancellationToken ct){
            await foreach(var item in queue.Reader.ReadAllAsync(ct))await Access.Send(tls,item,ct);
        }
        void Packet(byte[] data){
            if(data.Length<22||data.Length>1500||data[0]>>6!=2)return;
            lock(gate){
                if(decoder==null||BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8))!=decoder.Ssrc)return;
                decoder.Push(data);lastPacket=now;
            }
        }
        void UseTcp(){if(!tcp&&!swapping){swapping=true;Post(new{tcp=true});}}
        async Task Datagrams(CancellationToken ct){
            try{
                while(!ct.IsCancellationRequested){
                    var d=(await udp.ReceiveAsync(ct)).Buffer;
                    if(tcp||d.Length==0)continue;
                    if(d[0]>=128)Packet(d);
                    else if(probe!=null&&d.AsSpan().SequenceEqual(probe)){
                        Ping((int)(now-lastProbe));lastEcho=now;probe=null;
                    }
                }
            }catch(SocketException){UseTcp();await Task.Delay(Timeout.Infinite,ct);}
        }
        async Task Read(SslStream ssl,CancellationToken ct){
            while(true){
                var raw=await Access.Read(ssl,ct);
                if(raw[0]>=128){if(tcp)Packet(raw);continue;}
                var m=JsonSerializer.Deserialize<JsonElement>(raw);Check(m);
                if(m.TryGetProperty("route",out var route)){tcp=route.GetString()=="TCP";swapping=false;}
                if(m.TryGetProperty("pong",out var pong)){
                    lastPong=now;if(tcp)Ping((int)(now-pong.GetInt64()));
                    long n=m.GetProperty("sent").GetInt64();
                    if(n>sent && now-lastPacket>500){if(silent<0)silent=now;}
                    if(now-lastPacket<500)silent=-1;sent=n;
                }
                if(!m.TryGetProperty("ssrc",out var source))continue;
                var id=source.GetUInt32();bool hevc=m.GetProperty("codec").GetString()=="hevc";
                lock(gate){
                    applied=StreamMode.Read(m,hevc);
                    var video=applied.Screen;
                    constraint="legacy";
                    if(m.TryGetProperty("stream",out var stream)&&stream.ValueKind==JsonValueKind.Array){
                        video=new(stream[0].GetInt32(),stream[1].GetInt32());
                        if(!video.Supported||video.Width>applied.Screen.Width||video.Height>applied.Screen.Height)
                            throw new DeskError("串流尺寸无效。");
                        constraint=stream[3].GetString()??"";
                    }
                    revision=m.GetProperty("display")[0].GetInt32();
                    enc=m.GetProperty("encoderMs").GetDouble();target=m.GetProperty("target").GetInt32();
                    string why=m.GetProperty("fallback").GetString()??"";
                    if(why!=""||!needsFallback)fallback=why;
                    if(decoder?.Ssrc==id)continue;
                    decoder?.Dispose();decoder=null;
                    try{decoder=new Decoder(hevc,key,id,video.Width,video.Height);}
                    catch(DeskError)when(hevc){Fallback("client_error");continue;}
                    lastVideo=now;if(!hevc)needsFallback=false;
                    Post(new{ackVideo=id});
                }
            }
        }
        async Task Monitor(CancellationToken ct){
            byte[] frame=[];int fw=0,fh=0;
            long pingAt=-600,statAt=now,total=0,prevR=0,prevB=0,prevL=0,prevD=0,prevN=0,requestAt=0;
            uint ssrc=0;int slow=0;
            while(!ct.IsCancellationRequested){
                long t=now;
                if(t-lastPong>5200||Frames==0&&t-started>(device.User.StartsWith("rdseat")?26000:10000))throw new IOException();
                if(!tcp&&(t-lastEcho>1750||silent>=0&&t-silent>1500))UseTcp();
                if(t-pingAt>=500){
                    pingAt=t;Post(new{ping=t});
                    if(!tcp&&!swapping){
                        var bytes=new byte[49];bytes[0]=(byte)'P';Encoding.ASCII.GetBytes(ticket).CopyTo(bytes,1);
                        RandomNumberGenerator.Fill(bytes.AsSpan(33));lastProbe=t;probe=bytes;
                        try{await udp.SendAsync(bytes,ct);}catch(SocketException){UseTcp();}
                    }
                }
                bool got=false;
                lock(gate){
                    if(decoder is {} d){
                        if(frame.Length!=d.Size)frame=new byte[d.Size];
                        fw=d.Width;fh=d.Height;
                        if(ssrc!=d.Ssrc){prevR=prevB=prevL=prevD=prevN=0;ssrc=d.Ssrc;statAt=t;total=Frames;slow=0;owner.Display.Sample(0,0);}
                        try{got=d.Pull(frame);}catch(DeskError)when(d.Hevc){Fallback("client_error");}
                        if(got){lastVideo=t;Frames++;owner.ImageRevision=revision;owner.ImageDesktop=applied!.Screen;}
                        if(d.Hevc&&t-lastVideo>2600&&(d.Decoded==0||t-lastPacket<700))Fallback("client_timeout");
                        if(t-statAt>=1000){
                            double dt=Math.Max(1,t-statAt);
                            long r=d.Received,l=d.Missed,b=d.Wire,us=d.DecodeUs,n=d.Decoded;
                            double loss=(l-prevL)*100.0/Math.Max(1,r-prevR+l-prevL);
                            double rate=Math.Max(0,8.0*(b-prevB)/dt);
                            double cost=n==prevN?-1:(us-prevD)/1000.0/(n-prevN);
                            if(d.Hevc){slow=cost>1350.0/applied!.Fps&&(n-prevN>=3||cost>200)?slow+1:0;if(slow>=2)Fallback("client_slow");}
                            var playback=owner.Display.Sample(n-prevN,Frames-total);
                            double[] feedback=[Math.Clamp(loss,0,100),Math.Clamp(ping,-1,60000),owner.Wanted.Cap,Math.Min(rate,1000000)];
                            object[] client=[revision,d.Ssrc,Math.Min(5000,Math.Round(cost,2)),Math.Min(5000,Math.Round(playback.Draw,2)),
                                Math.Round(playback.Drops,2),Math.Min(240,Math.Round(1000*(Frames-total)/dt,2)),
                                Math.Min(60000,Math.Round(variation,2)),Playback.LowMemory(),owner.Display.Hidden?1:0];
#if RD_TEST
                            owner.TestFeedback?.Invoke(feedback,client);
#endif
                            Post(new{feedback,client});
                            if((l>prevL||t-lastVideo>1000&&t-lastPacket<500)&&t-requestAt>=900){Post(new{idr=true});requestAt=t;}
                            owner.Stats?.Invoke(new Report(tcp?"TCP":"UDP",d.Hevc?"HEVC":"H.264",(int)Math.Round(1000*(Frames-total)/dt),
                                rate/1000,loss,ping,target,enc,cost,fallback,Frames,applied!,revision,new(fw,fh),constraint,playback.Draw,playback.Drops,variation));
                            total=Frames;prevR=r;prevL=l;prevB=b;prevD=us;prevN=n;statAt=t;
                        }
                    }
                }
                if(got){
                    if(!owner.Live){owner.Live=true;owner.State?.Invoke("已连接",false);}
                    owner.Image?.Invoke(frame,fw,fh);
                }
                await Task.Delay(got?1:7,ct);
            }
        }
    }
}
