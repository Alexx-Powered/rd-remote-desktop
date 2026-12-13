using System.Runtime.InteropServices;
namespace RD;
public static class Program{
    [STAThread] public static void Main(string[] args){
        if(args.Length==1&&args[0]=="--self-test"){
            try{
                var check=new Application();
                check.Resources=new ResourceDictionary{Source=new Uri("/RD;component/Theme.xaml",UriKind.Relative)};
                var window=new Home(new Settings());
                using var h=new Decoder(false,new string('a',60),34342342);
                using var v=new Decoder(true,new string('b',60),34342343);
                check.Shutdown();
            }catch{Environment.ExitCode=2;}
            return;
        }
        using var mutex=new Mutex(true,@"Local\RD-Desktop-A705F626-BF21-4547-BC3A-E79731D409A3",out bool first);
        if(!first){var h=FindWindow(null,"RD 远程");if(h!=0){if(IsIconic(h))ShowWindow(h,9);SetForegroundWindow(h);}return;}
        Application app=new(){ShutdownMode=ShutdownMode.OnMainWindowClose};
        try{
            app.Resources=new ResourceDictionary{Source=new Uri("/RD;component/Theme.xaml",UriKind.Relative)};
            var home=new Home(Vault.Load());app.MainWindow=home;
            app.Run(home);
        }catch(Exception e){
            MessageBox.Show("无法启动 RD 远程。请确认已完整解压，且当前 Windows 账户可以访问本机配置。\n"+e.GetType().Name,"RD 远程",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern nint FindWindow(string? name,string title);
    [DllImport("user32.dll")]static extern bool ShowWindow(nint h,int state);
    [DllImport("user32.dll")]static extern bool IsIconic(nint h);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(nint h);
}
public class Dialog:Window{
    public readonly StackPanel Form=new();
    public readonly TextBlock Error=Note("");
    public Dialog(Window owner,string title,double width=444){
        Owner=owner;Title=title;Chrome(this,false);WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=width;MaxHeight=SystemParameters.WorkArea.Height-30;ShowInTaskbar=false;SizeToContent=SizeToContent.Height;
        var layout=new DockPanel{Background=Brushes.White};Content=layout;
        var bar=new DockPanel{Height=46};bar.At(layout,Dock.Top);
        Caption(this,false).At(bar,Dock.Right);
        Txt(title,18,"Ink",true).Place(26,8).AddTo(bar);
        var scroll=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=Form.Place(26,12,26,24)};
        scroll.AddTo(layout);
        Error.Foreground=ColorOf("#BA3448");Error.Visibility=Visibility.Collapsed;Error.Place(0,12);
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&Form.IsEnabled)Close();};
        Closing+=(_,e)=>{if(!Form.IsEnabled)e.Cancel=true;};
    }
    public void Fail(string msg){Error.Text=msg;Error.Visibility=Visibility.Visible;}
    public Button Confirm(string title,Action run){
        Error.AddTo(Form);var b=Btn(title,run,"main",double.NaN,44).Place(0,20).AddTo(Form);b.IsDefault=true;return b;
    }
    public TextBlock Field(string title)=>Txt(title,13,"Ink",true).Place(0,16,0,8).AddTo(Form);
    public TextBox Line(string title,string text,int max=32){
        Field(title);var input=new TextBox{Text=text,MaxLength=max}.AddTo(Form);AutomationProperties.SetName(input,title);return input;
    }
    public static bool Ask(Window parent,string title,string msg,string action){
        var dialog=new Dialog(parent,title,406);Note(msg).AddTo(dialog.Form);
        var foot=Row().Place(0,24).AddTo(dialog.Form);foot.HorizontalAlignment=HorizontalAlignment.Right;
        Btn("取消",dialog.Close,"line",90).Place(0,0,10).AddTo(foot);
        Btn(action,()=>dialog.DialogResult=true,"danger").AddTo(foot);
        return dialog.ShowDialog()==true;
    }
    public static ComboBox Select(string label,params string[] values){
        var b=new ComboBox{ItemsSource=values,SelectedIndex=0,Height=36,VerticalContentAlignment=VerticalAlignment.Center,Padding=new(10,5,5,5)};
        AutomationProperties.SetName(b,label);return b;
    }
}
public partial class Home:Window{
    readonly Settings data;
    readonly StackPanel content=new(),side=new();
    readonly ScrollViewer scroll=new(){VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
    readonly Dictionary<string,Viewer> viewers=[];
    readonly List<Button> nav=[];
    readonly TextBox search=new(){BorderThickness=Zero,MinHeight=32,Height=36,Background=Brushes.White,Width=184,FontSize=13};
    readonly TextBlock header=Txt("全部设备",24,"Ink",true),count=Txt("",14,"Dim");
    readonly StackPanel tools=Row();
    readonly Border searchFrame=new(){Background=Brushes.White,BorderBrush=ColorOf("Stroke"),BorderThickness=new(1),CornerRadius=new(8),Height=40};
    int page;
    readonly string[] labels=["全部设备","我的收藏","最近连接","连接设置","使用帮助","授权管理"];
    readonly string[] icons=["grid","star","history","settings","help","shield"];
    public Home(Settings s){
        data=s;Title="RD 远程";Width=Math.Min(924,SystemParameters.WorkArea.Width-30);Height=Math.Min(566,SystemParameters.WorkArea.Height-34);
        MinWidth=720;MinHeight=440;Chrome(this);
        var layout=new DockPanel{Background=Brushes.White};Content=layout;
        var rail=new DockPanel{Width=190,Background=ColorOf("Soft")};rail.At(layout,Dock.Left);
        var brand=Row().Place(23,24,0,39).At(rail,Dock.Top);
        new Image{Source=Mark(),Width=34,Height=34}.AddTo(brand);Txt("RD 远程",21,"Ink",true).Place(10).AddTo(brand);
        var bottom=new StackPanel().Place(14,10,14,19).At(rail,Dock.Bottom);
        var tag=Row().Place(10,18,0).AddTo(bottom);
        Design.Icon("shield","#19805D",17).AddTo(tag);Txt("本机凭据已加密",12,"Dim").Place(7).AddTo(tag);
        side.AddTo(rail);side.Margin=new(14,0,14,0);
        Txt("我的设备",12,"Dim").Place(13,0,0,10).AddTo(side);
        for(int i=0;i<labels.Length;i++){
            int index=i;var b=Btn(labels[i],()=>Change(index),"",double.NaN,44);
            b.HorizontalContentAlignment=HorizontalAlignment.Left;nav.Add(b);b.Margin=new(0,0,0,5);
            if(i<3)b.AddTo(side);
            else {bottom.Children.Insert(i==5?0:i-3,b);if(i==5&&string.IsNullOrEmpty(s.AdminThumbprint))b.Visibility=Visibility.Collapsed;}
        }
        Rule().Place(10,8,10,0).AddTo(bottom);bottom.Children.Remove(tag);bottom.Children.Add(tag);
        var area=new DockPanel();area.AddTo(layout);
        var bar=new Grid{Height=43};bar.At(area,Dock.Top);Caption(this).Place(0,0,4).AddTo(bar);
        var top=new DockPanel{Height=53}.Place(30,3,30,21).At(area,Dock.Top);
        tools.At(top,Dock.Right);
        var title=Row().AddTo(top);header.AddTo(title);count.Place(10,4).AddTo(title);
        var filter=Row();searchFrame.Child=filter;searchFrame.Place(0,0,12).AddTo(tools);
        Design.Icon("find","Dim",18).Place(11).AddTo(filter);
        var surface=new Grid().AddTo(filter);search.BorderBrush=Brushes.Transparent;search.AddTo(surface);
        var hint=Txt("搜索设备或账号",13,"Dim").Place(11).AddTo(surface);hint.IsHitTestVisible=false;
        AutomationProperties.SetName(search,"搜索设备或账号");
        search.GotKeyboardFocus+=(_,_)=>searchFrame.BorderBrush=ColorOf("Accent");search.LostKeyboardFocus+=(_,_)=>searchFrame.BorderBrush=ColorOf("Stroke");
        search.TextChanged+=(_,_)=>{hint.Visibility=search.Text.Length>0?Visibility.Collapsed:Visibility.Visible;Render();};
        WithIcon("add","添加设备",Enroll,"main",118).AddTo(tools);
        SizeChanged+=(_,_)=>{search.Width=ActualWidth<826?128:184;rail.Width=ActualWidth<826?161:190;};
        scroll.Content=content;content.Margin=new(30,0,30,24);scroll.AddTo(area);
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){if(page>2)Change(0);search.Focus();search.SelectAll();e.Handled=true;}
            else if(e.Key==Key.N&&Keyboard.Modifiers==ModifierKeys.Control){Enroll();e.Handled=true;}
            else if(e.Key==Key.Escape&&search.IsKeyboardFocused){search.Clear();Keyboard.ClearFocus();}
        };
        Closing+=(_,e)=>{
            if(viewers.Count>0&&!Dialog.Ask(this,"退出 RD 远程","当前仍有桌面连接。退出将断开所有窗口，远程应用会继续运行。","退出")){e.Cancel=true;return;}
            foreach(var viewer in viewers.Values.ToList())viewer.Close();
        };
        Change(0);
    }
    void Change(int next){
        page=next;header.Text=labels[page];tools.Visibility=page<=2?Visibility.Visible:Visibility.Collapsed;
        for(int i=0;i<nav.Count;i++){
            bool chosen=page==i;var b=nav[i];var r=Row();
            b.Background=chosen?ColorOf("Selected"):Brushes.Transparent;
            Design.Icon(icons[i],chosen?"Accent":"Dim",20).AddTo(r);
            Txt(labels[i],14,chosen?"Accent":"Ink",chosen).Place(12).AddTo(r);b.Content=r;
        }
        if(search.Text.Length>0)search.Clear();else Render();scroll.ScrollToTop();
    }
    void Render(){
        content.Children.Clear();count.Text="";
        if(page==3){Options();return;}
        if(page==4){Help();return;}
        if(page==5){Admin();return;}
        var list=data.Devices.Where(d=>(page==0||page==1&&d.Star||page==2&&d.Last>0)&&
            (d.Title+" "+d.User+" "+d.Machine).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToList();
        if(page==2)list=list.OrderByDescending(d=>d.Last).ToList();
        if(list.Count==0){
            bool empty=data.Devices.Count==0,filter=search.Text.Length>0;
            var center=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center}.Place(0,58).AddTo(content);
            Design.Monitor(0,118).AddTo(center);
            Txt(filter?"没有匹配的设备":empty?"添加你的第一台云桌面":page==1?"还没有收藏":"还没有连接记录",19,"Ink",true).Place(0,19,0,8).AddTo(center).HorizontalAlignment=HorizontalAlignment.Center;
            Note(filter?"试试设备名称或账号":empty?"向管理员获取一次性邀请，即可在本机使用远程桌面。":page==1?"在设备列表点击星标，即可收藏。":"连接成功后，最近使用的桌面会出现在这里。").AddTo(center).TextAlignment=TextAlignment.Center;
            var add=Btn(filter?"清除搜索":empty?"使用邀请添加":"查看全部设备",()=>{if(filter)search.Clear();else if(empty)Enroll();else Change(0);},"main",152,42);
            add.Place(0,22).AddTo(center);return;
        }
        count.Text=list.Count.ToString();
        foreach(var d in list)DeviceRow(d);
    }
    void DeviceRow(Device d){
        bool active=viewers.ContainsKey(d.Id);
        var border=Card(0).Place(0,0,0,14).AddTo(content);
        var body=new DockPanel{MinHeight=116,Margin=new(18,6,14,6)};border.Child=body;
        border.MouseEnter+=(_,_)=>border.BorderBrush=ColorOf("#9DB9FF");border.MouseLeave+=(_,_)=>border.BorderBrush=ColorOf("Stroke");
        var pic=Design.Monitor(data.Devices.IndexOf(d),84);pic.Place(1,0,19).At(body,Dock.Left);
        var actions=Row().At(body,Dock.Right);
        var fav=IconBtn("star",d.Star?"取消收藏":"收藏设备",()=>{d.Star=!d.Star;Store();Render();},d.Star?"#DB8709":"#78879F",36,19,d.Star);
        fav.Place(0,0,10).AddTo(actions);
        var connect=Btn(active?"返回桌面":d.Expired?"重新登记":"远程连接",()=>Connect(d),active?"soft":"main",102,38);
        AutomationProperties.SetName(connect,(string)connect.Content+" "+d.Title);connect.AddTo(actions);
        Button? more=null;
        more=IconBtn("more","更多操作",()=>Popup(more!,Item("重命名",()=>Rename(d)),Item("设备详情",()=>Details(d)),
            new Separator(),Item("移除本机记录",()=>Remove(d))),"Dim",36,21);more.Place(6).AddTo(actions);
        var info=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)}.AddTo(body);
        Txt(d.Title,17,"Ink",true).AddTo(info).ToolTip=d.Title;
        var sub=Row().Place(0,9).AddTo(info);
        string status=active?"连接中":d.Expired?"已过期":page==2?DateTimeOffset.FromUnixTimeSeconds(d.Last).LocalDateTime.ToString("MM-dd HH:mm"):"已登记";
        if(active&&viewers[d.Id].Connected)status="已连接";
        var tone=d.Expired?"#C23B3B":active?"#11835D":"#516784";
        new Border{Width=7,Height=7,CornerRadius=new(4),Background=ColorOf(d.Expired?"#E35B59":active?"#14AF7E":"#8295AF")}.Place(0,0,6).AddTo(sub);
        Txt(status,12,tone).AddTo(sub);Txt("  ·  "+d.User,13,"Dim").AddTo(sub);
        border.MouseLeftButtonDown+=(_,e)=>{if(e.ClickCount==2)Connect(d);};
    }
    void Store(){
        try{Vault.Save(data);}catch{MessageBox.Show(this,"无法写入 Windows 当前用户配置，请检查可用磁盘空间和文件权限。","保存失败");}
    }
    internal void Connect(Device d){
        if(viewers.TryGetValue(d.Id,out var old)){if(old.WindowState==WindowState.Minimized)old.WindowState=WindowState.Normal;old.Activate();return;}
        if(d.Expired){Enroll();return;}
        var v=new Viewer(d,data,()=>{Store();if(page==3)Render();});viewers[d.Id]=v;
        v.OnLive+=()=>{d.Last=DateTimeOffset.UtcNow.ToUnixTimeSeconds();Store();if(page<=2)Render();};
        v.Closed+=(_,_)=>{viewers.Remove(d.Id);if(page<=2)Render();};v.Show();if(page<=2)Render();
    }
}
