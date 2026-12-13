using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Shell;

namespace RD;
public sealed partial class Viewer:Window{
    readonly Settings options;
    readonly Device device;
    readonly Action save;
    readonly Image image=new(){Stretch=Stretch.Uniform,Focusable=true,SnapsToDevicePixels=true};
    WriteableBitmap? bitmap;
    int frameWidth,frameHeight;
    Resolution nextDesktop,desktop;
    long queued;
    byte[] pixels=[];
    int nextWidth,nextHeight,nextRevision,drawnRevision=-1;
    readonly object buffer=new();
    readonly DockPanel bar=new(){Height=44,Background=Brushes.White};
    readonly Grid screen=new(){Background=ColorOf("#0E1420")};
    readonly Border overlay=new(){CornerRadius=new(9),Background=ColorOf("#EB101929"),Padding=new(12,7,5,7),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,16,16)};
    readonly TextBlock title=Txt("",14,"Ink",true),notice=Txt("正在连接",14,"#FFFFFF"),brief=Txt("等待网络数据",12,"#F2F7FF"),extra=Txt("",12,"#CEDEED");
    readonly StackPanel screenStatus=new(){HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,MaxWidth=550};
    readonly HashSet<int> keys=[];
    readonly HashSet<MouseButton> buttons=[];
    readonly Button again,quality,keysButton;
    readonly DispatcherTimer hudTimer=new(){Interval=TimeSpan.FromSeconds(2.5)};
    readonly Grid layout=new(){Background=Brushes.White};
    Session? session;
    bool full,closing,paintPending,first,drag;
    Point dragPoint;
    WindowState previous;
    long moved;
    public bool Connected=>session?.Live==true;
    public event Action? OnLive;
    public Viewer(Device d,Settings settings,Action persist){
        device=d;options=settings;save=persist;choice=new(settings);
        Chrome(this);MinWidth=706;MinHeight=430;
        var work=SystemParameters.WorkArea;
        Width=Math.Min(Math.Min(work.Width*.89,1280),(work.Height-95)*16/9);Height=Math.Round(Width*9/16)+44;
        UpdateName();Content=layout;
        layout.RowDefinitions.Add(new(){Height=GridLength.Auto});layout.RowDefinitions.Add(new());
        Grid.SetRow(screen,1);screen.AddTo(layout);bar.AddTo(layout);
        Caption(this).At(bar,Dock.Right);
        var controls=Row().Place(0,0,7).At(bar,Dock.Right);WindowChrome.SetIsHitTestVisibleInChrome(controls,true);
        var home=IconBtn("grid","返回设备列表  Ctrl + Alt + Home",Home,"Accent",38,18).Place(7).At(bar,Dock.Left);
        WindowChrome.SetIsHitTestVisibleInChrome(home,true);
        title.Place(8,0,6).AddTo(bar);
        quality=Btn("画面设置",Quality,"soft",122,32).AddTo(controls);
        quality.FontSize=13;quality.ToolTip="画面设置";
        keysButton=Btn("键盘",KeyboardMenu,"",64,32).Place(4).AddTo(controls);keysButton.FontSize=13;
        IconBtn("signal","显示或隐藏网络浮窗",TogglePanel,"Dim",36).AddTo(controls);
        IconBtn("expand","切换全屏  Ctrl + Alt + Shift + Q",Full,"Dim",36).AddTo(controls);
        image.AddTo(screen);
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.Linear);
        InputMethod.SetIsInputMethodEnabled(image,false);
        screenStatus.AddTo(screen);
        new Image{Source=Mark(),Height=42,Width=42}.Place(0,0,0,17).AddTo(screenStatus);
        notice.TextAlignment=TextAlignment.Center;notice.TextWrapping=TextWrapping.Wrap;notice.AddTo(screenStatus);
        again=Btn("重新连接",Start,"main",116,38).Place(0,18).AddTo(screenStatus);again.Visibility=Visibility.Collapsed;
        var metrics=new StackPanel();overlay.Child=metrics;overlay.AddTo(screen);
        var summary=Row().AddTo(metrics);
        Design.Icon("signal","#52E8AB",16).Place(0,0,7).AddTo(summary);
        brief.AddTo(summary);
        IconBtn("settings","画面设置",Quality,"#EEF4FF",30,17).Place(4).AddTo(summary);
        IconBtn("add","切换详细信息",()=>{options.Detail=!options.Detail;UpdatePanel();save();},"#E4EBFF",26,15).Place(6).AddTo(summary);
        IconBtn("close","关闭浮窗",TogglePanel,"#E4EBFF",26,14).AddTo(summary);
        extra.LineHeight=22;extra.Place(2,4,5,5).AddTo(metrics);UpdatePanel();
        brief.Cursor=Cursors.SizeAll;
        brief.MouseLeftButtonDown+=(_,e)=>{dragPoint=e.GetPosition(overlay);drag=true;brief.CaptureMouse();e.Handled=true;};
        brief.MouseLeftButtonUp+=(_,_)=>{drag=false;brief.ReleaseMouseCapture();};
        brief.LostMouseCapture+=(_,_)=>drag=false;
        brief.MouseMove+=(_,e)=>{
            if(!drag)return;
            var p=e.GetPosition(screen);overlay.HorizontalAlignment=HorizontalAlignment.Left;overlay.VerticalAlignment=VerticalAlignment.Top;
            overlay.Margin=new(Math.Clamp(p.X-dragPoint.X,0,Math.Max(0,screen.ActualWidth-overlay.ActualWidth)),Math.Clamp(p.Y-dragPoint.Y,0,Math.Max(0,screen.ActualHeight-overlay.ActualHeight)),0,0);
        };
        screen.SizeChanged+=(_,_)=>ClampPanel();overlay.SizeChanged+=(_,_)=>ClampPanel();
        KeyAndMouse();
        InitializeDisplayUI();
        StateChanged+=(_,_)=>{if(session!=null)session.Display.Hidden=WindowState==WindowState.Minimized;};
        Loaded+=(_,_)=>Start();
        Closed+=(_,_)=>{closing=true;hudTimer.Stop();syncTimer.Stop();toastTimer.Stop();ReleaseAll();session?.Dispose();session=null;};
    }
    public void UpdateName(){Title="RD 远程  ·  "+device.Title;title.Text=device.Title;}
    void Home(){ReleaseAll();var w=Application.Current.MainWindow;if(w.WindowState==WindowState.Minimized)w.WindowState=WindowState.Normal;w.Activate();}
    void ClampPanel(){
        if(overlay.HorizontalAlignment!=HorizontalAlignment.Left)return;
        overlay.Margin=new(Math.Min(overlay.Margin.Left,Math.Max(0,screen.ActualWidth-overlay.ActualWidth)),Math.Min(overlay.Margin.Top,Math.Max(0,screen.ActualHeight-overlay.ActualHeight)),0,0);
    }
    void UpdatePanel(){
        overlay.Visibility=options.Panel&&Connected?Visibility.Visible:Visibility.Collapsed;
        extra.Visibility=options.Detail?Visibility.Visible:Visibility.Collapsed;
    }
    void TogglePanel(){options.Panel=!options.Panel;UpdatePanel();save();image.Focus();}
    void KeyboardMenu(){
        void Combo(params int[] seq){
            ReleaseAll();foreach(int k in seq)KeyAction(k,true);foreach(int k in seq.Reverse())KeyAction(k,false);image.Focus();
        }
        Popup(keysButton,Item("显示应用概览   Super",()=>Combo(0x15b)),Item("切换窗口   Alt + Tab",()=>Combo(56,15)),
            Item("退出   Esc",()=>Combo(1)),Item("发送 F11",()=>Combo(87)),Item("释放所有按键",()=>{ReleaseAll();image.Focus();}));
    }
    void Start(){
        if(closing)return;
        session?.Dispose();first=true;
        var link=new Session(device,options,choice.For(Resolution.Current(this)));session=link;link.Display.Hidden=WindowState==WindowState.Minimized;
        quality.Content="画面设置";quality.ToolTip="分辨率、帧率、码率与编解码";
        signalled=-1;observed=null;drawnRevision=-1;
        void UI(Action a){if(!closing)Dispatcher.InvokeAsync(()=>{if(!closing&&session==link)a();});}
        link.State+=(msg,failed)=>UI(()=>{
            title.Text=device.Title+(link.SessionId.Length==0?"":"    ·    "+link.SessionId);
            if(msg=="已连接"){
                screenStatus.Visibility=Visibility.Collapsed;
                image.Visibility=Visibility.Visible;if(!PanelOpen)image.Focus();UpdatePanel();
                if(first){first=false;OnLive?.Invoke();}
            }else{
                ReleaseAll();drawnRevision=-1;signalled=-1;image.Visibility=Visibility.Hidden;screenStatus.Visibility=Visibility.Visible;
                again.Visibility=failed?Visibility.Visible:Visibility.Collapsed;
                notice.Text=msg+(failed&&link.SessionId.Length>0?"\n会话 "+link.SessionId:"");overlay.Visibility=Visibility.Collapsed;brief.Text="等待网络数据";extra.Text="";
            }
        });
        link.Stats+=r=>UI(()=>{
            OnReport(r);
            string ping=r.Ping>=0?$"{r.Ping} ms":"— ms";
            brief.Text=$"{ping}    {r.Fps} FPS    {r.Mbps:F2} Mbps";
            string cost(double v)=>v>=0?v.ToString("F1")+" ms":"—";
            extra.Text=$"{r.Route}   ·   {r.Codec}   ·   {Playback.Label(r.Reason)}\n桌面  {r.Applied.Screen}     串流  {r.Video} / {r.Applied.Fps} FPS\n丢包  {r.Loss:F1}%     {(r.Applied.Adaptive?"自动":"固定")}  {r.Target/1000.0:F1} Mbps\n编码  {cost(r.Encode)}     解码  {cost(r.Decode)}     绘制  {cost(r.Paint)}";
            string why=r.Fallback.StartsWith("server")?"服务端":"客户端";
            if(!string.IsNullOrEmpty(r.Fallback)&&r.Codec=="H.264"){
                extra.Text+="\n"+why+"自动回退 H.264";quality.Content="设置 · 回退";quality.ToolTip=why+"已触发回退，点此重试 HEVC";
            }else{quality.Content="设置 · "+r.Codec;quality.ToolTip="分辨率、帧率、码率与编解码";}
        });
        link.Image+=(frame,w,h)=>{
            var tick=Stopwatch.GetTimestamp();
            lock(buffer){
                if(closing||link!=session)return;
                if(pixels.Length!=frame.Length)pixels=new byte[frame.Length];
                nextWidth=w;nextHeight=h;nextRevision=link.ImageRevision;
                nextDesktop=link.ImageDesktop;
                Buffer.BlockCopy(frame,0,pixels,0,pixels.Length);
                if(paintPending){link.Display.Replaced();return;}
                queued=tick;paintPending=true;
            }
            Dispatcher.InvokeAsync(()=>{
                lock(buffer){
                    paintPending=false;
                    if(closing||link!=session)return;
                    if(nextWidth!=frameWidth||nextHeight!=frameHeight){
                        frameWidth=nextWidth;frameHeight=nextHeight;
                        bitmap=new WriteableBitmap(frameWidth,frameHeight,96,96,PixelFormats.Bgra32,null);
                        image.Source=bitmap;ClampPanel();
                    }
                    desktop=nextDesktop;drawnRevision=nextRevision;
                    bitmap!.WritePixels(new Int32Rect(0,0,frameWidth,frameHeight),pixels,frameWidth*4,0);
                    link.Display.Presented(queued);
                }
            },DispatcherPriority.Render);
        };
        _=Task.Run(link.Run);
    }
    [DllImport("user32.dll")]static extern uint MapVirtualKey(uint code,uint mode);
    void KeyAction(int k,bool down)=>session?.Send("k",(down?0x4000:0x8000)|(k&0x100),k&255,0);
    void PointerButton(MouseButton button,bool down){
        int flag=button switch{MouseButton.Left=>4096,MouseButton.Right=>8192,MouseButton.Middle=>16384,MouseButton.XButton1=>1,_=>2};
        session?.Send(flag<3?"x":"m",flag|(down?0x8000:0),0,0);
    }
    void ReleaseAll(){
        foreach(var k in keys)KeyAction(k,false);keys.Clear();
        foreach(var m in buttons)PointerButton(m,false);buttons.Clear();
        if(image.IsMouseCaptured)image.ReleaseMouseCapture();
    }
    internal static (int x,int y)? Map(Point point,double width,double height,int cols,int rows,bool clamp=false,double scaleX=0,double scaleY=0){
        if(cols<=0||rows<=0)return null;
        var scale=Math.Min(width/cols,height/rows);
        if(scale<=0)return null;
        if(scaleX<=0||scaleY<=0)scaleX=scaleY=scale;
        var x=(point.X-(width-cols*scaleX)*.5)/scaleX;var y=(point.Y-(height-rows*scaleY)*.5)/scaleY;
        if(!clamp&&(x<0||y<0||x>=cols||y>=rows))return null;
        return (Math.Clamp((int)x,0,cols-1),Math.Clamp((int)y,0,rows-1));
    }
    internal static (int x,int y)? MapVideo(Point point,double width,double height,int cols,int rows,Resolution source,bool clamp){
        if(!source.Supported||cols<1||rows<1)return null;
        double scale=Math.Min(width/cols,height/rows);
        return Map(point,width,height,source.Width,source.Height,clamp,
                   cols*scale/source.Width,rows*scale/source.Height);
    }
    bool Move(Point point,bool force){
        if(!Connected||drawnRevision!=session!.Revision)return false;
        var mapped=MapVideo(point,image.ActualWidth,image.ActualHeight,frameWidth,frameHeight,desktop,buttons.Count!=0);
        if(mapped is not {} p)return false;
        long now=Environment.TickCount64;
        if(force||now-moved>=5){session?.Send("m",0x800,p.x,p.y);moved=now;}
        return true;
    }
    void Wheel(int delta,bool horizontal){
        while(delta!=0){var amount=Math.Clamp(delta,-255,255);delta-=amount;session?.Send("m",(horizontal?0x400:0x200)|(amount&0x1ff),0,0);}
    }
    void KeyAndMouse(){
        image.MouseMove+=(_,e)=>Move(e.GetPosition(image),false);
        image.MouseDown+=(_,e)=>{
            if(!Move(e.GetPosition(image),true))return;
            image.Focus();image.CaptureMouse();if(buttons.Add(e.ChangedButton))PointerButton(e.ChangedButton,true);e.Handled=true;
        };
        image.MouseUp+=(_,e)=>{
            Move(e.GetPosition(image),true);if(buttons.Remove(e.ChangedButton))PointerButton(e.ChangedButton,false);
            if(buttons.Count==0)image.ReleaseMouseCapture();e.Handled=true;
        };
        image.LostMouseCapture+=(_,_)=>{if(buttons.Count!=0)ReleaseAll();};
        image.MouseWheel+=(_,e)=>{if(Move(e.GetPosition(image),true))Wheel(e.Delta,false);e.Handled=true;};
        SourceInitialized+=(_,_)=>{
            var src=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            src?.AddHook((nint hwnd,int msg,nint wp,nint lp,ref bool handled)=>{
                if(msg==0x007e||msg==0x02e0)ScheduleSync();
                if(msg==0x020e&&image.IsMouseOver&&drawnRevision==session?.Revision){Wheel((short)((long)wp>>16),true);handled=true;}
                return 0;
            });
        };
        void Handle(KeyEventArgs e,bool down){
            var key=e.Key==Key.System?e.SystemKey:e.Key;
            if(Shortcut(key,Keyboard.Modifiers,down,e.IsRepeat)){e.Handled=true;return;}
            if(PanelOpen){if(down&&key==Key.Escape){HideEditor();e.Handled=true;}return;}
            if(key==Key.Home&&Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Alt)){if(down)Home();e.Handled=true;return;}
            if(!image.IsKeyboardFocused||!Connected)return;
            if(drawnRevision!=session!.Revision){e.Handled=true;return;}
            uint raw=MapVirtualKey((uint)KeyInterop.VirtualKeyFromKey(key),4);
            int k=(int)(raw&255)|((raw&0xff00)==0xe000?256:0);
            if(k==0)return;
            if(down){if(keys.Add(k))KeyAction(k,true);}
            else if(keys.Remove(k))KeyAction(k,false);
            e.Handled=true;
        }
        PreviewKeyDown+=(_,e)=>Handle(e,true);PreviewKeyUp+=(_,e)=>Handle(e,false);
        image.LostKeyboardFocus+=(_,_)=>ReleaseAll();Deactivated+=(_,_)=>ReleaseAll();
    }
}
