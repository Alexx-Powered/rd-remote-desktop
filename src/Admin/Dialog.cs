namespace RD;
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
