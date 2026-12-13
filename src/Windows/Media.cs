using System.Runtime.InteropServices;
using static RD.Gst;
namespace RD;
internal static class Gst {
    const string G="gstreamer-1.0-0.dll",A="gstapp-1.0-0.dll";
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern nint AddDllDirectory(string p);
    [DllImport("kernel32.dll")]static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport(G)]static extern void gst_init(nint argc,nint argv);
    [DllImport(G)]static extern void gst_registry_fork_set_enabled(int value);
    [DllImport(G)]internal static extern nint gst_parse_launch(string desc,out nint err);
    [DllImport(G)]internal static extern int gst_element_set_state(nint pipeline,int state);
    [DllImport(G)]internal static extern nint gst_bin_get_by_name(nint pipe,string name);
    [DllImport(G)]internal static extern void gst_object_unref(nint o);
    [DllImport(G)]internal static extern nint gst_caps_from_string(string caps);
    [DllImport(G)]internal static extern void gst_caps_unref(nint o);
    [DllImport(G)]internal static extern nint gst_buffer_new_allocate(nint alloc,nuint size,nint opts);
    [DllImport(G)]internal static extern nuint gst_buffer_fill(nint b,nuint offset,byte[] bytes,nuint size);
    [DllImport(G)]internal static extern nuint gst_buffer_extract(nint b,nuint offset,[Out]byte[] bytes,nuint size);
    [DllImport(G)]internal static extern nuint gst_buffer_get_size(nint b);
    [DllImport(G)]internal static extern nint gst_sample_get_buffer(nint sample);
    [DllImport(G)]internal static extern void gst_sample_unref(nint s);
    [DllImport(G)]internal static extern nint gst_element_get_static_pad(nint obj,string name);
    [DllImport(G)]internal static extern nint gst_pad_probe_info_get_buffer(nint info);
    internal delegate int Probe(nint pad,nint info,nint data);
    [DllImport(G)]internal static extern uint gst_pad_add_probe(nint pad,int mask,Probe p,nint data,nint notify);
    [DllImport(A)]internal static extern void gst_app_src_set_caps(nint src,nint caps);
    [DllImport(A)]internal static extern int gst_app_src_push_buffer(nint src,nint b);
    [DllImport(A)]internal static extern nint gst_app_sink_try_pull_sample(nint sink,ulong timeout);
    [DllImport("glib-2.0-0.dll")]internal static extern void g_error_free(nint error);
    [DllImport(G)]internal static extern nint gst_element_get_bus(nint e);
    [DllImport(G)]internal static extern nint gst_bus_pop_filtered(nint bus,int flags);
    [DllImport(G)]internal static extern void gst_message_unref(nint m);
    static bool started;
    public static void Init(){
        lock(typeof(Gst)){
            if(started)return;
            var root=Path.Combine(AppContext.BaseDirectory,"media");
            string dll=Path.Combine(root,"bin"),plugins=Path.Combine(root,"plugins");
            if(!File.Exists(Path.Combine(dll,G))||!SetDefaultDllDirectories(0x1000)||AddDllDirectory(dll)==0)throw new DllNotFoundException();
            Directory.CreateDirectory(Vault.Root);
            Environment.SetEnvironmentVariable("GST_PLUGIN_SYSTEM_PATH_1_0",plugins);
            Environment.SetEnvironmentVariable("GST_PLUGIN_PATH_1_0",null);
            Environment.SetEnvironmentVariable("GST_PLUGIN_PATH",null);
            Environment.SetEnvironmentVariable("GST_DEBUG","0");
            var cacheId=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..12];
            Environment.SetEnvironmentVariable("GST_REGISTRY_1_0",Path.Combine(Vault.Root,"gst-1289-"+cacheId+".bin"));
            Environment.SetEnvironmentVariable("GST_REGISTRY_FORK","no");
            gst_registry_fork_set_enabled(0);
            gst_init(0,0);started=true;
        }
    }
}
internal sealed class Decoder:IDisposable {
    public int Size=>checked(Width*Height*4);
    public readonly int Width,Height;
    public readonly bool Hevc;
    public readonly uint Ssrc;
    nint pipeline,source,sink,bus;
    readonly Probe monitor;
    readonly byte[] header=new byte[12];
    int last=-1;
    public long Received,Missed,Wire,DecodeUs,Decoded;
    long timing;
    int Inspect(nint pad,nint info,nint tag){
        if(tag==1){
            var b=gst_pad_probe_info_get_buffer(info);
            if(b!=0&&gst_buffer_extract(b,0,header,12)==12){
                int seq=(header[2]<<8)|header[3];
                int gap=(seq-last-1)&65535;
                if(last>=0&&gap>0&&gap<32768)Interlocked.Add(ref Missed,gap);
                last=seq;Interlocked.Increment(ref Received);
                Interlocked.Add(ref Wire,(long)gst_buffer_get_size(b)+10);
            }
        }else if(tag==2) Interlocked.Exchange(ref timing,Stopwatch.GetTimestamp());
        else {
            long tick=Interlocked.Exchange(ref timing,0);
            if(tick>0){Interlocked.Add(ref DecodeUs,Stopwatch.GetElapsedTime(tick).Ticks/10);Interlocked.Increment(ref Decoded);}
        }
        return 1;
    }
    void Watch(string element,string padName,int tag){
        var obj=gst_bin_get_by_name(pipeline,element);
        if(obj==0)throw Failure();
        var pad=gst_element_get_static_pad(obj,padName);gst_object_unref(obj);
        if(pad==0)throw Failure();
        var ok=gst_pad_add_probe(pad,16,monitor,tag,0);gst_object_unref(pad);
        if(ok==0)throw Failure();
    }
    static DeskError Failure()=>new("无法启动解码器，请检查 media 文件夹是否完整。");
    public Decoder(bool hevc,string key,uint ssrc,int width=1280,int height=720){
        if(!new Resolution(width,height).Supported)throw Failure();
        Width=width;Height=height;
        Gst.Init();monitor=Inspect;Hevc=hevc;Ssrc=ssrc;
        var h=hevc?"265":"264";int pt=hevc?98:96;
        string payload=$"media=(string)video,encoding-name=(string)H{h},clock-rate=(int)90000,payload=(int){pt},ssrc=(uint){ssrc}";
        try{
            pipeline=gst_parse_launch(
                "appsrc name=src format=time do-timestamp=true is-live=true max-bytes=2097152 leaky-type=downstream ! "+
                "decrypt.rtp_sink srtpdec name=decrypt decrypt.rtp_src ! rtpjitterbuffer name=jb latency=38 do-lost=true ! "+
                $"rtph{h}depay wait-for-keyframe=true ! video/x-h{h},alignment=au,stream-format=byte-stream ! h{h}parse ! "+
                $"avdec_h{h} name=codec max-threads=2 thread-type=slice ! videoconvert ! video/x-raw,format=BGRA,width={width},height={height} ! "+
                "appsink name=out sync=false max-buffers=2 drop=true",out var error);
            if(error!=0){g_error_free(error);throw Failure();}
            if(pipeline==0)throw Failure();
            source=gst_bin_get_by_name(pipeline,"src");sink=gst_bin_get_by_name(pipeline,"out");bus=gst_element_get_bus(pipeline);
            if(source==0||sink==0||bus==0)throw Failure();
            var caps=gst_caps_from_string($"application/x-srtp,{payload},srtp-key=(buffer){key},srtp-cipher=(string)aes-128-icm,srtp-auth=(string)hmac-sha1-80,srtcp-cipher=(string)aes-128-icm,srtcp-auth=(string)hmac-sha1-80");
            if(caps==0)throw Failure();
            gst_app_src_set_caps(source,caps);gst_caps_unref(caps);
            Watch("jb","src",1);Watch("codec","sink",2);Watch("codec","src",3);
            if(gst_element_set_state(pipeline,4)==0)throw Failure();
        }catch{Dispose();throw;}
    }
    public void Push(byte[] bytes){
        var b=gst_buffer_new_allocate(0,(nuint)bytes.Length,0);
        if(b==0)throw Failure();
        gst_buffer_fill(b,0,bytes,(nuint)bytes.Length);
        gst_app_src_push_buffer(source,b);
    }
    public bool Pull(byte[] target){
        var e=gst_bus_pop_filtered(bus,2);
        if(e!=0){gst_message_unref(e);throw new DeskError("解码流失败，请重新连接。",true);}
        var sample=gst_app_sink_try_pull_sample(sink,0);
        if(sample==0)return false;
        try{
            var buf=gst_sample_get_buffer(sample);
            return buf!=0&&target.Length==Size&&gst_buffer_get_size(buf)==(nuint)Size&&gst_buffer_extract(buf,0,target,(nuint)Size)==(nuint)Size;
        }finally{gst_sample_unref(sample);}
    }
    public void Dispose(){
        if(pipeline!=0)gst_element_set_state(pipeline,1);
        foreach(var value in new[]{source,sink,bus,pipeline})if(value!=0)gst_object_unref(value);
        source=sink=pipeline=bus=0;
        GC.KeepAlive(monitor);
    }
}
