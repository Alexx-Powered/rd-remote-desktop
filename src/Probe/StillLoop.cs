using RD;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Offline loopback. The only media in these files is the generated text fixture.
internal static class StillLoop{
    const int W=1280,H=720;
    static readonly string Folder=Path.GetFullPath("work/windows/still");
    static string P(string name)=>Path.Combine(Folder,name);
    static byte[] Pixels(BitmapSource b){
        var v=new byte[W*H*4];b.CopyPixels(v,4*W,0);return v;
    }
    static void Save(BitmapSource b,string name){
        var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));
        using var f=File.Create(P(name+".png"));e.Save(f);
    }
    static BitmapSource Render(Action<DrawingContext> paint){
        var graph=new DrawingVisual();using(var g=graph.RenderOpen())paint(g);
        var output=new RenderTargetBitmap(W,H,96,96,PixelFormats.Pbgra32);
        output.Render(graph);return output;
    }
    static void Fixture(){
        var mono=new Typeface("Consolas");var title=new Typeface("Microsoft YaHei UI");
        var screen=Render(g=>{
            Brush BrushOf(string s)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));
            void Panel(string c,double x,double y,double w,double h)=>g.DrawRectangle(BrushOf(c),null,new Rect(x,y,w,h));
            void Text(string s,int x,int y,int size,string fg,Typeface font)=>g.DrawText(new FormattedText(s,
                CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,font,size,BrushOf(fg),1),new Point(x,y));
            Panel("#F9FAFD",0,0,W,H);Panel("#16243B",0,0,W,56);
            Text("RD   /   静态桌面清晰度测试",27,13,20,"#FFFFFF",title);
            Text("1280 x 720    |    Text rendering",936,19,15,"#9BCBFE",mono);
            Text("控制台输出",34,79,22,"#1D3353",title);
            Text("12 – 18 px   /   黑白字符与细线",964,88,15,"#4A6080",title);
            Panel("#DBE1EB",32,124,W-64,1);Panel("#DBE1EB",807,139,1,526);
            string[] lines={"public record Display(int Width, int Height);","","// Preserve desktop coordinates when the video size changes.",
                "var desktop = new Display(1280, 720);","var video   = new Display(960, 540);","var logical = MapPointer(cursor, desktop, video);","",
                "static Point MapPointer(Point p, Display d, Display v) {","    double sx = d.Width  / (double)v.Width;","    double sy = d.Height / (double)v.Height;",
                "    return new Point(p.X * sx, p.Y * sy);","}","","// Check the center and the bottom-right corner.",
                "Assert.Equal(640, logical.X);","Assert.Equal(360, logical.Y);","","Console.WriteLine(\"Hello, remote desktop.\");"};
            for(int i=0;i<lines.Length;i++){
                Text($"{i+1,2}",32,151+28*i,15,"#7587A0",mono);
                Text(lines[i],86,149+28*i,18,lines[i].StartsWith("//")?"#21755E":"#132744",mono);
            }
            for(int j=0;j<4;j++){
                int y=149+j*126,sz=12+2*j;
                Text("字号 "+sz+" px",840,y,14,"#2862BD",title);
                Text("网络波动时，优先保留文字细节。",840,y+29,sz,"#14213B",title);
                Text("0O  1lI  8B  /  0123456789  [ ]",840,y+59,sz,"#14213B",mono);
                for(int k=0;k<65;k++)Panel("#23354C",840+k*5,y+95,1,8);
            }
            Panel("#E5EDFC",0,H-38,W,38);Text("RD   •   Local test fixture    /    No user content",29,H-28,15,"#315693",mono);
        });
        Save(screen,"source");File.WriteAllBytes(P("source.bgrx"),Pixels(screen));
    }
    static double Psnr(byte[] src,byte[] frame){
        double s=0;
        for(int i=0;i<src.Length;i+=4){
            double d=(src[i+2]*.2126+src[i+1]*.7152+src[i]*.0722)-(frame[i+2]*.2126+frame[i+1]*.7152+frame[i]*.0722);
            s+=d*d;
        }
        return 10*Math.Log10(255.0*255*W*H/Math.Max(s,1));
    }
    public static void Run(bool prepare,bool hevc,bool burst){
        Directory.CreateDirectory(Folder);
        if(prepare){Fixture();Console.WriteLine("Created synthetic 1280x720 text fixture");return;}
        string prefix=hevc?"hevc":"h264";
        if(burst)prefix+="-burst";
        var original=File.ReadAllBytes(P("source.bgrx"));
        using var reader=new BinaryReader(File.OpenRead(P(prefix+".bin")));
        var key=Convert.ToHexString(reader.ReadBytes(30));
        RD.Decoder? video=null;int good=0;bool dropped=false;double before=0,after=0;
        try{
            while(reader.BaseStream.Position<reader.BaseStream.Length){
                int w=reader.ReadUInt16(),h=reader.ReadUInt16();uint id=reader.ReadUInt32();
                int count=reader.ReadUInt16(),step=reader.ReadByte();
                if(video?.Ssrc!=id){video?.Dispose();video=new RD.Decoder(hevc,key,id,w,h);}
                for(int i=0;i<count;i++){
                    int n=reader.ReadUInt16();var bytes=reader.ReadBytes(n);
                    if(n<22||bytes.Length!=n||n>1500)throw new InvalidDataException();
                    video.Push(bytes);
                }
                if(count==0){dropped=true;Console.WriteLine("Dropped entire restored IDR");continue;}
                var output=new byte[video.Size];long began=Environment.TickCount64;
                while(!video.Pull(output)){
                    Thread.Sleep(4);
                    if(Environment.TickCount64-began>1900)throw new Exception($"frame {step} unavailable");
                }
                good++;
                var img=BitmapSource.Create(w,h,96,96,PixelFormats.Bgr32,null,output,w*4);
                RenderOptions.SetBitmapScalingMode(img,BitmapScalingMode.Linear);
                var view=Render(g=>g.DrawImage(img,new Rect(0,0,W,H)));
                var score=Psnr(original,Pixels(view));
                Console.WriteLine($"{prefix} {step} {w}x{h} {count} packets luma_PSNR={score:F2} dB");
                if(step>=10)continue;
                if(w<W){before=score;Save(view,prefix+"-before");}
                else{after=score;Save(view,prefix+"-after");}
            }
            if(!dropped||before==0||after==0||good<4)throw new Exception("trace incomplete");
            Console.WriteLine($"PASS {prefix} decoded after IDR loss, PSNR change {after-before:+0.00;-0.00} dB");
        }finally{video?.Dispose();}
    }
}
