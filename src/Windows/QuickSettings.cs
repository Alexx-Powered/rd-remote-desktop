using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Shell;
namespace RD;

public sealed partial class Viewer {
    StreamChoice choice;
    int signalled=-1;
    Report? observed;
    TextBlock? currentMode;
    bool shortcutHeld;
    const ModifierKeys FullKeys=ModifierKeys.Control|ModifierKeys.Alt|ModifierKeys.Shift;
    readonly DispatcherTimer syncTimer=new(){Interval=TimeSpan.FromMilliseconds(430)};
    readonly DispatcherTimer toastTimer=new(){Interval=TimeSpan.FromSeconds(3.6)};
    readonly TextBlock toastText=Txt("",13,"#FFFFFF"),fullInfo=Txt("",12,"#C4D4EC");
    readonly Border toast=new(){Background=ColorOf("#ED14223A"),CornerRadius=new(10),Padding=new(17,10,17,10),
        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new(0,0,0,52),Visibility=Visibility.Collapsed,IsHitTestVisible=false};
    readonly Border island=new(){HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Background=ColorOf("#F0152035"),
        Padding=new(9,5,9,5),CornerRadius=new(0,0,13,13),Visibility=Visibility.Collapsed};
    readonly Grid shade=new(){Background=ColorOf("#350C1934"),Visibility=Visibility.Collapsed};
    readonly Button lip=IconBtn("down","展开全屏工具栏",()=>{},"#F6F9FF",24,16);
    bool PanelOpen=>shade.Visibility==Visibility.Visible;
    [StructLayout(LayoutKind.Sequential)]struct Bounds {public int X,Y,R,B;}
    Bounds initialRect;
    [DllImport("user32.dll")]static extern bool GetWindowRect(nint h,out Bounds bounds);
    [DllImport("user32.dll")]static extern bool SetWindowPos(nint handle,nint after,int x,int y,int w,int h,uint flags);
    internal static bool IsFullKey(Key key,ModifierKeys modifiers)=>key==Key.Q&&modifiers==FullKeys;
    bool Shortcut(Key key,ModifierKeys mods,bool down,bool repeat){
        if(key==Key.Q&&shortcutHeld){
            if(!down)shortcutHeld=false;
            return true;
        }
        if(!down||repeat||!IsFullKey(key,mods))return false;
        shortcutHeld=true;
        Full();return true;
    }
    void InitializeDisplayUI(){
        var strip=Row();island.Child=strip;
        IconBtn("grid","返回设备列表",Home,"#DBE7FB",34,18).AddTo(strip);
        var name=Txt(device.Title,14,"#FFFFFF",true).Place(6,0,10).AddTo(strip);name.MaxWidth=128;
        fullInfo.Place(0,0,12).AddTo(strip);
        var quick=Btn("画面设置",Quality,"main",106,34).AddTo(strip);
        quick.FontSize=13;var line=Row();Design.Icon("settings","#FFFFFF",16).Place(0,0,6).AddTo(line);Txt("画面设置",13,"#FFFFFF").AddTo(line);quick.Content=line;
        IconBtn("signal","显示或隐藏网络浮窗",TogglePanel,"#E7EEFF",34).Place(4).AddTo(strip);
        IconBtn("expand","退出全屏  Ctrl + Alt + Shift + Q",Full,"#E7EEFF",34).AddTo(strip);
        island.AddTo(screen);
        lip.Background=ColorOf("#D018243A");lip.HorizontalAlignment=HorizontalAlignment.Center;lip.VerticalAlignment=VerticalAlignment.Top;
        lip.Width=78;lip.Height=21;lip.Visibility=Visibility.Collapsed;lip.AddTo(screen);
        lip.Click+=(_,_)=>ShowBar();lip.MouseEnter+=(_,_)=>ShowBar();
        PreviewMouseMove+=(_,e)=>{if(full&&e.GetPosition(this).Y<=3&&!PanelOpen)ShowBar();};
        hudTimer.Tick+=(_,_)=>{
            if(island.IsMouseOver||PanelOpen||island.IsKeyboardFocusWithin)return;
            hudTimer.Stop();if(full){island.Visibility=Visibility.Collapsed;lip.Visibility=Visibility.Visible;}
        };
        toast.Child=toastText;toast.AddTo(screen);
        toastTimer.Tick+=(_,_)=>{toastTimer.Stop();toast.Visibility=Visibility.Collapsed;};
        shade.AddTo(screen);KeyboardNavigation.SetTabNavigation(shade,KeyboardNavigationMode.Cycle);
        shade.MouseLeftButtonDown+=(_,e)=>{if(e.OriginalSource==shade){HideEditor();e.Handled=true;}};
        LocationChanged+=(_,_)=>ScheduleSync();
        StateChanged+=(_,_)=>ScheduleSync();
        syncTimer.Tick+=(_,_)=>{
            syncTimer.Stop();if(closing||WindowState==WindowState.Minimized||!IsLoaded)return;
            var now=Resolution.Current(this);
            if(full)CoverDisplay();
            if(!choice.Ultra||session==null||choice.For(now).Screen==session.Wanted.Screen)return;
            if(PanelOpen)HideEditor();
            Configure(choice);Toast("Ultra Screen  ·  正在同步 "+now.Fit());
        };
        Deactivated+=(_,_)=>shortcutHeld=false;
    }
    void ScheduleSync(){if(closing||!IsLoaded)return;syncTimer.Stop();syncTimer.Start();}
    void ShowBar(){
        if(!full)return;
        lip.Visibility=Visibility.Collapsed;island.Visibility=Visibility.Visible;
        hudTimer.Stop();hudTimer.Start();
    }
    void Toast(string text){
        toastText.Text=text;toast.Visibility=Visibility.Visible;
        toastTimer.Stop();toastTimer.Start();
    }
    void CoverDisplay(){
        var hwnd=new WindowInteropHelper(this).Handle;
        var info=Resolution.Display(this);
        GetWindowRect(hwnd,out var rect);
        if(rect.X!=info.Left||rect.Y!=info.Top||rect.R!=info.Right||rect.B!=info.Bottom)
            SetWindowPos(hwnd,0,info.Left,info.Top,info.Right-info.Left,info.Bottom-info.Top,0x0014);
    }
    void Full(){
        ReleaseAll();if(PanelOpen)HideEditor();
        var hwnd=new WindowInteropHelper(this).Handle;
        var chrome=WindowChrome.GetWindowChrome(this);
        if(!full){
            var monitor=Resolution.Display(this);previous=WindowState;
            WindowState=WindowState.Normal;GetWindowRect(hwnd,out initialRect);
            full=true;ResizeMode=ResizeMode.NoResize;Padding=Zero;
            chrome.CaptionHeight=0;chrome.ResizeBorderThickness=Zero;
            Grid.SetRowSpan(screen,2);Grid.SetRow(screen,0);bar.Visibility=Visibility.Collapsed;
            SetWindowPos(hwnd,0,monitor.Left,monitor.Top,monitor.Right-monitor.Left,monitor.Bottom-monitor.Top,0x0040);
            ShowBar();Toast("Ctrl + Alt + Shift + Q   退出全屏");
        }else{
            full=false;hudTimer.Stop();island.Visibility=lip.Visibility=Visibility.Collapsed;toast.Visibility=Visibility.Collapsed;
            ResizeMode=ResizeMode.CanResize;chrome.CaptionHeight=40;chrome.ResizeBorderThickness=new(6);
            Grid.SetRowSpan(screen,1);Grid.SetRow(screen,1);bar.Visibility=Visibility.Visible;
            SetWindowPos(hwnd,0,initialRect.X,initialRect.Y,initialRect.R-initialRect.X,initialRect.B-initialRect.Y,0x0040);
            WindowState=previous;
        }
        image.Focus();ScheduleSync();
    }
    void HideEditor(){
        currentMode=null;shade.Children.Clear();shade.Visibility=Visibility.Collapsed;image.Focus();ShowBar();
    }
    void Quality(){
        if(PanelOpen){HideEditor();return;}
        ReleaseAll();ShowBar();
        var local=Resolution.Current(this);
        var sheet=Card(18);sheet.Width=366;sheet.VerticalAlignment=VerticalAlignment.Top;sheet.HorizontalAlignment=HorizontalAlignment.Right;
        sheet.Margin=new(12,full?54:12,16,16);
        var view=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var body=new StackPanel();view.Content=body;sheet.Child=view;
        var header=new DockPanel().AddTo(body);IconBtn("close","关闭画面设置",HideEditor,"Dim",30,16).At(header,Dock.Right);
        Txt("画面设置",18,"Ink",true).AddTo(header);
        currentMode=Txt(observed is {} state?CurrentMode(state):"等待画面参数",12,"Dim").Place(0,2,0,13).AddTo(body);
        currentMode.LineHeight=19;
        var editor=new StreamEditor(choice,local).AddTo(body);
        var limited=observed is {} report&&session!=null&&report.Revision==session.Revision&&report.Applied.Screen!=session.Wanted.Screen;
        var foot=Note(limited?"服务器可用内存较低，已适配到 "+observed!.Applied.Screen+"。可点击应用设置重试。":"自动调节视频清晰度，远端桌面布局保持不变。").Place(0,6,0,13).AddTo(body);
        if(limited)foot.Foreground=ColorOf("#995408");
        foot.FontSize=12;
        var accept=Btn("应用设置",()=>{
            var wanted=editor.Selection;
            HideEditor();Configure(wanted);
        },"main",double.NaN,40).AddTo(body);
        accept.IsDefault=true;
        shade.Visibility=Visibility.Visible;sheet.AddTo(shade);editor.Follow.Focus();
    }
    void Configure(StreamChoice wanted){
        ReleaseAll();choice=wanted;choice.Store(options);save();
        var next=choice.For(Resolution.Current(this));
        if(session!=null){
            if(!Connected&&again.IsVisible){Start();return;}
            session.Configure(next);
            Toast("正在更新画面设置…");
        }
    }
    static string CurrentMode(Report r)=>$"串流  {r.Video}  ·  {r.Applied.Fps} FPS 上限  ·  {r.Codec}\n{Playback.Label(r.Reason)}  ·  目标 {r.Target/1000.0:F1} Mbps";
    void OnReport(Report r){
        observed=r;
        if(currentMode!=null)currentMode.Text=CurrentMode(r);
        fullInfo.Text=$"{r.Video}  ·  {r.Fps} FPS  ·  {r.Codec}";
        if(signalled==r.Revision)return;
        signalled=r.Revision;
        if(session==null||r.Revision!=session.Revision)return;
        if(r.Applied.Screen!=session.Wanted.Screen)Toast("服务器可用内存较低，已适配到 "+r.Applied.Screen);
        else if(choice.Ultra&&Resolution.Current(this)!=r.Applied.Screen)Toast("超出当前尺寸范围，已适配到 "+r.Applied.Screen);
        else if(r.Revision>0)Toast($"{r.Applied.Screen}   ·   {r.Applied.Fps} FPS 上限   ·   {(r.Applied.Adaptive?"自动":"固定")} {r.Applied.Cap/1000} Mbps");
    }
}
