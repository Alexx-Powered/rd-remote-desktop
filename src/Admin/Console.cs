namespace RD;
public static class AdminProgram {
    [STAThread] public static void Main(string[] args){
        var app=new Application();
        app.Resources=new ResourceDictionary{Source=new Uri("/RD.Admin;component/Theme.xaml",UriKind.Relative)};
        var h=new Home();
        if(args.Length==1&&args[0]=="--self-test"){
            if(!typeof(Home).Assembly.GetManifestResourceNames().Contains("bridge.py"))Environment.ExitCode=2;
            app.Shutdown();return;
        }
#if RD_ADMIN_PROOF
        h.ShowInTaskbar=false;h.ShowActivated=false;h.WindowStartupLocation=WindowStartupLocation.Manual;h.Left=-9100;h.Top=10;
        h.Loaded+=async(_,_)=>await h.Proof();
#endif
        app.Run(h);
    }
}
public partial class Home:Window{
    readonly Settings data=new();
    readonly StackPanel content=new();
    readonly TextBlock state=Txt("尚未连接",13,"Dim");
    readonly ScrollViewer scroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    int page=0;
    bool bridge;
    public Home(){
        Title="RD 管理员控制台";Chrome(this);
        Width=Math.Min(970,SystemParameters.WorkArea.Width-40);MinWidth=725;
        Height=Math.Min(800,SystemParameters.WorkArea.Height-42);MinHeight=510;
        var main=new DockPanel{Background=ColorOf("#F3F6FB")};Content=main;
        var top=new DockPanel{Height=52,Background=Brushes.White};top.At(main,Dock.Top);
        Caption(this).At(top,Dock.Right);
        new Image{Source=Mark(),Width=26,Height=26}.Place(24,0,11).At(top,Dock.Left);
        Txt(Title,16,"Ink",true).At(top,Dock.Left);
        state.Place(20,0,12).At(top,Dock.Right);state.HorizontalAlignment=HorizontalAlignment.Right;
        var rule=new Border{Height=1,Background=ColorOf("Stroke")};rule.At(main,Dock.Top);
        scroll.Content=content;scroll.AddTo(main);content.Margin=new(30,25,30,20);
        Intro();
    }
    public void Intro(){
        page=0;adminRev++;state.Text="尚未连接";
        content.Children.Clear();
        Txt("连接管理端",25,"Ink",true).Place(0,6,0,8).AddTo(content);
        Note("核验管理员身份后，可以发放桌面邀请、撤销设备和调整文件权限。").Place(0,0,0,24).AddTo(content);
        var a=Section("WSL 证书","使用 Ubuntu-24.04 中的 rdadmin 证书。私钥保存在 WSL 内。");
        var connect=Btn("使用 WSL 证书",()=>Open(true),"main",172,42).Place(0,17).AddTo(a);connect.HorizontalAlignment=HorizontalAlignment.Left;
        var b=Section("Windows 个人证书","使用 Windows 个人证书库中的 rdadmin 证书连接网关。");
        Txt("服务器地址    /    TCP 47830",13,"Ink",true).Place(0,17,0,7).AddTo(b);
        var row=new DockPanel().AddTo(b);
        var address=new TextBox{MaxLength=253,Height=40,VerticalContentAlignment=VerticalAlignment.Center};
        Btn("验证并连接",()=>Open(false,address.Text.Trim()),"line",146,40).Place(12).At(row,Dock.Right);
        address.AddTo(row);
        Note("如需加入远程桌面，请使用 RD.exe。账号邀请无法用来登录管理员控制台。").Place(2,8).AddTo(content);
    }
    void Open(bool useBridge,string host=""){
        if(!useBridge&&!System.Text.RegularExpressions.Regex.IsMatch(host,@"^[A-Za-z0-9.-]{1,253}\z")){
            state.Text="请填写主机名或 IPv4 地址";return;
        }
        bridge=useBridge;data.AdminHost=host;page=5;Render();
    }
    readonly StackPanel list=new();
    void Render(){
        if(page!=5)return;
        content.Children.Clear();state.Text="正在核验";
        var row=new DockPanel().Place(0,0,0,16).AddTo(content);
        Btn("返回登录",Intro,"line",108,36).At(row,Dock.Right);
        Txt("账号与授权",24,"Ink",true).At(row,Dock.Left);
        Txt(bridge?"WSL 证书":"Windows 个人证书",13,"Dim").Place(14).AddTo(row);
        list.Children.Clear();list.AddTo(content);Admin();
    }
    StackPanel Section(string title,string sub){
        var frame=Card(22).Place(0,0,0,14).AddTo(page==5?list:content);
        var box=new StackPanel();frame.Child=box;
        Txt(title,16,"Ink",true).AddTo(box);Note(sub).Place(0,6).AddTo(box);
        return box;
    }
#if RD_ADMIN_PROOF
    static void SaveProof(Window w,string name){
        w.UpdateLayout();var v=(FrameworkElement)w.Content;
        var img=new RenderTargetBitmap((int)v.ActualWidth,(int)v.ActualHeight,96,96,PixelFormats.Pbgra32);
        img.Render(v);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(img));
        using var f=File.Create("ship/evidence/"+name+".png");png.Save(f);
    }
    public async Task Proof(){
        await Task.Delay(450);SaveProof(this,"admin-home");Open(true);
        for(int i=0;i<170&&state.Text=="正在核验";i++)await Task.Delay(150);
        await Task.Delay(650);SaveProof(this,"admin-users");
        if(state.Text.StartsWith("已同步")){
            Permissions("rduserb");
            await Task.Delay(5200);
            scroll.ScrollToBottom();await Task.Delay(400);SaveProof(this,"admin-seats");
        }
        Close();
    }
#endif
}
