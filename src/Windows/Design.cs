global using System.Windows;
global using System.Windows.Media;
global using System.Windows.Media.Imaging;
global using System.Windows.Controls;
global using System.Windows.Input;
global using System.Windows.Threading;
global using System.Windows.Automation;
global using static RD.Design;
using System.Windows.Shell;
using System.Windows.Shapes;
using Shape=System.Windows.Shapes.Path;
namespace RD;
public static class Design {
    public static Brush ColorOf(string code)=>code.StartsWith("#")?(Brush)new BrushConverter().ConvertFromString(code)!:(Brush)Application.Current.FindResource(code);
    public static readonly Thickness Zero=new(0);
    public static T Place<T>(this T item,double l=0,double t=0,double r=0,double b=0)where T:FrameworkElement{item.Margin=new(l,t,r,b);return item;}
    public static T AddTo<T>(this T item,Panel p)where T:UIElement{p.Children.Add(item);return item;}
    public static T At<T>(this T item,Panel p,Dock side)where T:UIElement{DockPanel.SetDock(item,side);return item.AddTo(p);}
    public static TextBlock Txt(string text,double size=14,string fg="Ink",bool bold=false)=>new(){
        Text=text,FontSize=size,Foreground=ColorOf(fg),FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
        TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    public static TextBlock Note(string text){
        var n=Txt(text,13,"Dim");n.TextWrapping=TextWrapping.Wrap;n.LineHeight=22;return n;
    }
    public static StackPanel Row()=>new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
    public static Button Btn(string name,Action run,string style="",double w=double.NaN,double h=38){
        var b=new Button{Content=name,Height=h,MinHeight=0,Width=w,FontSize=14};
        if(style=="main"){b.Background=ColorOf("Accent");b.Foreground=Brushes.White;b.FontWeight=FontWeights.SemiBold;}
        if(style=="line"){b.Background=Brushes.White;b.BorderBrush=ColorOf("Stroke");}
        if(style=="soft"){b.Background=ColorOf("Selected");b.Foreground=ColorOf("Accent");}
        if(style=="danger"){b.Background=ColorOf("#FFF1F1");b.Foreground=ColorOf("#BC3040");}
        AutomationProperties.SetName(b,name);
        b.Click+=(_,_)=>run();return b;
    }
    static readonly Dictionary<string,string> shapes=new(){
        ["monitor"]="M4 4 H20 Q22 4 22 6 V16 Q22 18 20 18 H4 Q2 18 2 16 V6 Q2 4 4 4 M12 18 V21 M8 21 H16",
        ["grid"]="M4 3H9Q10 3 10 4V9Q10 10 9 10H4Q3 10 3 9V4Q3 3 4 3 M15 3H20Q21 3 21 4V9Q21 10 20 10H15Q14 10 14 9V4Q14 3 15 3 M4 14H9Q10 14 10 15V20Q10 21 9 21H4Q3 21 3 20V15Q3 14 4 14 M15 14H20Q21 14 21 15V20Q21 21 20 21H15Q14 21 14 20V15Q14 14 15 14",
        ["star"]="M12 2L15.1 8.5 22.3 9.45 17 14.5 18.4 21.5 12 18.1 5.6 21.5 7 14.5 1.7 9.45 8.9 8.5Z",
        ["history"]="M3 5V10H8 M3 10A9.2 9.2 0 1 1 4.4 17 M12 7 V12 L15 14",
        ["settings"]="M3 7 H7 M11 7 H21 M3 17 H13 M17 17 H21 M7 7 A2 2 0 1 0 11 7 A2 2 0 1 0 7 7 M13 17 A2 2 0 1 0 17 17 A2 2 0 1 0 13 17",
        ["help"]="M2.4 12A9.6 9.6 0 1 1 21.6 12A9.6 9.6 0 1 1 2.4 12 M9.3 9C9.3 5.9 14.8 5.8 14.8 9C14.8 11 12 11.2 12 13.4 M12 17 V17.2",
        ["shield"]="M12 2Q16 5 21 5 V11Q21 18 12 22 Q3 18 3 11 V5Q8 5 12 2 M8 12L11 15 16 9.5",
        ["find"]="M3 10.5A7.5 7.5 0 1 1 18 10.5A7.5 7.5 0 1 1 3 10.5 M16 16L21 21",
        ["add"]="M4 12H20 M12 4V20",["min"]="M4 12H20",["close"]="M5 5L19 19M5 19L19 5",
        ["max"]="M5 5H19V19H5Z",["restore"]="M8 8V4H20V16H16 M4 8H16V20H4Z",
        ["more"]="M4 12H4.4M11.8 12H12.2M19.6 12H20",
        ["go"]="M4 12H20 M14 6L20 12 14 18",
        ["expand"]="M9 3H3V9 M15 3H21V9 M21 15V21H15 M3 15V21H9",
        ["signal"]="M4 20V17 M9 20V13 M14 20V9 M19 20V4",
        ["edit"]="M3 21L4 15 16 3Q17 2 18 3L21 6Q22 7 21 8L9 20Z M14 5L19 10",
        ["copy"]="M9 8H19Q21 8 21 10V20Q21 22 19 22H10Q8 22 8 20V10Q8 8 9 8M5 16H3V3H15V5",
        ["refresh"]="M21 4V10H15M3 20V14H9M21 10A9.3 9.3 0 0 0 4 7M3 14A9.3 9.3 0 0 0 20 17",
        ["down"]="M5 9L12 16 19 9",["up"]="M5 15L12 8 19 15",["check"]="M4 12L10 18 20 6"
    };
    public static FrameworkElement Icon(string key,string col="Dim",double size=20,bool solid=false){
        var paint=ColorOf(col);var canvas=new Canvas{Width=24,Height=24};
        new Shape{Data=Geometry.Parse(shapes[key]),Stroke=paint,Fill=solid?paint:Brushes.Transparent,StrokeThickness=key=="more"?3.4:1.85,
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round}.AddTo(canvas);
        return new Viewbox{Child=canvas,Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
    }
    public static Button IconBtn(string icon,string name,Action run,string col="Dim",double side=36,double size=19,bool solid=false){
        var b=Btn(name,run,"",side,side);b.Padding=Zero;b.ToolTip=name;
        b.Content=Icon(icon,col,size,solid);return b;
    }
    public static Button WithIcon(string icon,string name,Action run,string style="",double width=double.NaN){
        var b=Btn(name,run,style,width,40);
        var row=Row();Icon(icon,style=="main"?"#FFFFFF":"Accent",18).Place(0,0,6).AddTo(row);
        new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center}.AddTo(row);b.Content=row;return b;
    }
    public static Border Rule()=>new(){Height=1,Background=ColorOf("Stroke")};
    public static Border Card(double padding=18)=>new(){CornerRadius=new(13),BorderBrush=ColorOf("Stroke"),BorderThickness=new(1),Background=Brushes.White,Padding=new(padding)};
    public static LinearGradientBrush Gradient(string a,string b,double angle=35)=>new((Color)ColorConverter.ConvertFromString(a),(Color)ColorConverter.ConvertFromString(b),angle);
    public static DrawingImage Mark(){
        var g=new DrawingGroup();using(var c=g.Open()){
            c.DrawRoundedRectangle(Gradient("#528AFF","#1948E3",55),null,new Rect(0,0,48,48),14,14);
            c.DrawGeometry(Brushes.White,null,Geometry.Parse("M11 13H27Q38 13 38 24Q38 35 27 35H24L29 29Q33 28 33 24Q33 18 27 18H15Z"));
            c.DrawGeometry(Brushes.White,null,Geometry.Parse("M10 22H23L13 34H6L13 26Z"));
        }
        g.Freeze();return new DrawingImage(g);
    }
    public static Image Monitor(int variant,double w=92){
        var g=new DrawingGroup();string[] blue=["#294BF0","#6B46E3","#00799D"],light=["#73E0FF","#E8A8FF","#8CF2D5"];
        int v=variant%3;
        using(var c=g.Open()){
            c.DrawEllipse(ColorOf("#0E172748"),null,new Point(53,71),32,3);
            c.DrawGeometry(Gradient("#A2AEBE","#D3DFEE",90),null,Geometry.Parse("M46 55L44 68H62L60 55Z"));
            c.DrawRoundedRectangle(ColorOf("#A1B1C6"),null,new Rect(35,68,36,2.6),1.2,1.2);
            c.DrawRoundedRectangle(Gradient("#344463","#17243D",65),null,new Rect(4,2,98,59),6,6);
            var rect=new Rect(7,5,92,53);
            c.PushClip(new RectangleGeometry(rect,3.7,3.7));
            c.DrawRectangle(Gradient(blue[v],light[v],65),null,rect);
            c.DrawGeometry(Gradient("#C6FFFFFF","#02FFFFFF",32),null,Geometry.Parse("M-8 64C34 61 52 6 86 -3L103 -5C56 16 80 39 25 62Z"));
            c.DrawGeometry(Gradient(light[v],blue[v],34),null,Geometry.Parse("M-1 58C52 63 62 13 103 10L103 62H0Z"));
            c.DrawGeometry(Gradient("#C8FFFFFF","#00FFFFFF",90),null,Geometry.Parse("M20 61C59 54 69 17 112 20C68 30 81 51 47 62Z"));c.Pop();
        }
        g.Freeze();return new Image{Source=new DrawingImage(g),Width=w,Height=w*.74,Stretch=Stretch.Uniform};
    }
    public static StackPanel Caption(Window w,bool resize=true){
        var strip=Row();strip.HorizontalAlignment=HorizontalAlignment.Right;
        WindowChrome.SetIsHitTestVisibleInChrome(strip,true);
        if(resize){
            IconBtn("min","最小化",()=>w.WindowState=WindowState.Minimized,"Dim",40,17).AddTo(strip);
            var max=IconBtn("max","最大化",()=>w.WindowState=w.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized,"Dim",40,17).AddTo(strip);
            w.StateChanged+=(_,_)=>max.Content=Icon(w.WindowState==WindowState.Maximized?"restore":"max","Dim",17);
        }
        IconBtn("close","关闭",w.Close,"Dim",40,17).AddTo(strip);
        return strip;
    }
    public static void Chrome(Window w,bool resize=true){
        w.Style=(Style)Application.Current.FindResource(typeof(Window));
        w.Icon=Mark();w.WindowStyle=WindowStyle.None;
        if(!resize)w.ResizeMode=ResizeMode.NoResize;
        WindowChrome.SetWindowChrome(w,new WindowChrome{CaptionHeight=40,GlassFrameThickness=new(0),ResizeBorderThickness=new(resize?6:0),UseAeroCaptionButtons=false,CornerRadius=new(10)});
        w.StateChanged+=(_,_)=>w.Padding=w.WindowState==WindowState.Maximized?new(7):Zero;
        w.WindowStartupLocation=WindowStartupLocation.CenterScreen;
    }
    public static MenuItem Item(string label,Action run,bool? tick=null){
        var i=new MenuItem{Header=label,IsCheckable=tick.HasValue,IsChecked=tick??false,Padding=new(9,7,12,7)};
        i.Click+=(_,_)=>run();return i;
    }
    public static void Popup(FrameworkElement control,params object[] entries){
        var m=new ContextMenu{PlacementTarget=control,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,FontFamily=new FontFamily("Microsoft YaHei UI"),FontSize=13};
        foreach(var i in entries)m.Items.Add(i);m.IsOpen=true;
    }
}
