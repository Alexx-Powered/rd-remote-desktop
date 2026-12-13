namespace RD;

// The launcher and the in-session flyout use the same options and validation.
internal sealed class StreamEditor:StackPanel{
    public readonly CheckBox Follow,Auto,ScaleAuto,FpsAuto;
    public readonly ComboBox SizeList,FrameList,RateList,CodecList;
    readonly TextBlock hint=Note(""),rateName=Txt("");
    readonly Resolution[] modes;
    readonly Resolution local;
    public event Action? Changed;
    public StreamChoice Value=>new(Follow.IsChecked==true,modes[Math.Max(0,SizeList.SelectedIndex)],
        StreamMode.Rates[Math.Max(0,FrameList.SelectedIndex)],StreamMode.Caps[Math.Max(0,RateList.SelectedIndex)],
        Auto.IsChecked==true,CodecList.SelectedIndex==1,ScaleAuto.IsChecked==true,FpsAuto.IsChecked==true);
    static CheckBox Toggle(string name,bool value){
        var t=new CheckBox{Style=(Style)Application.Current.FindResource("Switch"),IsChecked=value,ToolTip=name};
        AutomationProperties.SetName(t,name);return t;
    }
    static ComboBox Pick(string name,string[] entries,int index){
        var box=new ComboBox{Style=(Style)Application.Current.FindResource("Choice"),ItemsSource=entries,SelectedIndex=Math.Max(0,index),Width=163};
        AutomationProperties.SetName(box,name);return box;
    }
    void Line(TextBlock text,FrameworkElement editor){
        var row=new DockPanel{Height=42}.AddTo(this);
        editor.At(row,Dock.Right);text.AddTo(row);
    }
    public StreamEditor(StreamChoice value,Resolution monitor){
        local=monitor;
        var top=new Border{Background=ColorOf("#EFF5FF"),CornerRadius=new(10),Padding=new(12,8,9,9)}.Place(0,0,0,8).AddTo(this);
        var dock=new DockPanel();top.Child=dock;
        Follow=Toggle("Ultra Screen，同步当前显示器",value.Ultra).At(dock,Dock.Right);
        var intro=new StackPanel().AddTo(dock);
        var heading=Row().AddTo(intro);
        Design.Icon("monitor","Accent",17).Place(0,0,7).AddTo(heading);Txt("Ultra Screen",15,"Accent",true).AddTo(heading);
        hint.FontSize=12;hint.LineHeight=18;hint.Foreground=ColorOf("#426294");hint.Place(0,3).AddTo(intro);
        modes=new Resolution[]{new(1024,768),new(1280,720),new(1280,800),new(1366,768),new(1600,900),
            new(1920,1080),new(1920,1200),new(2560,1440),new(2560,1600),local.Fit(),value.Manual}
            .Distinct().OrderBy(x=>x.Width).ThenBy(x=>x.Height).ToArray();
        SizeList=Pick("分辨率",modes.Select(r=>r.ToString()).ToArray(),Array.IndexOf(modes,value.Manual));
        FrameList=Pick("帧率上限",StreamMode.Rates.Select(v=>v+" FPS").ToArray(),Array.IndexOf(StreamMode.Rates,value.Fps));
        RateList=Pick("视频码率",StreamMode.Caps.Select(v=>v/1000+" Mbps").ToArray(),Array.IndexOf(StreamMode.Caps,value.Cap));
        CodecList=Pick("编解码",["H.264","HEVC 优先"],value.Hevc?1:0);
        Auto=Toggle("自动码率",value.Adaptive);
        ScaleAuto=Toggle("自动分辨率",value.AutoPixels);
        FpsAuto=Toggle("自动帧率",value.AutoFps);
        ScaleAuto.ToolTip="按两端负载和网络调整视频清晰度，远端桌面布局保持不变";
        FpsAuto.ToolTip="在已选帧率内逐档调节，静止画面按需刷新";
        Auto.ToolTip="按网络与处理能力调节编码目标，关闭后按指定目标编码";
        Line(Txt("桌面分辨率"),SizeList);Line(Txt("帧率上限"),FrameList);
        Line(Txt("编解码"),CodecList);Line(rateName,RateList);
        Rule().Place(0,9,0,5).AddTo(this);
        void Mode(string title,CheckBox toggle){
            var row=new DockPanel{Height=35}.AddTo(this);
            toggle.At(row,Dock.Right);Txt(title).AddTo(row);
        }
        Mode("自动分辨率",ScaleAuto);Mode("自动帧率",FpsAuto);Mode("自动码率",Auto);
        void Refresh(){
            bool on=Follow.IsChecked==true;
            hint.Text=on?local.Supported?"跟随本机  ·  "+local:"本机 "+local+"，适配至 "+local.Fit():"已关闭  ·  使用自定义分辨率";
            SizeList.IsEnabled=!on;
            rateName.Text=Auto.IsChecked==true?"码率上限":"目标码率";
            AutomationProperties.SetName(RateList,rateName.Text);
        }
        int manual=SizeList.SelectedIndex;
        bool updating=false;
        void Sync(){
            updating=true;Refresh();SizeList.SelectedIndex=Follow.IsChecked==true?Array.IndexOf(modes,local.Fit()):manual;updating=false;
        }
        Sync();
        void ChangeScreen(object sender,RoutedEventArgs e){Sync();Changed?.Invoke();}
        void ChangeRate(object sender,RoutedEventArgs e){Refresh();Changed?.Invoke();}
        Follow.Checked+=ChangeScreen;Follow.Unchecked+=ChangeScreen;
        foreach(var t in new[]{Auto,ScaleAuto,FpsAuto}){t.Checked+=ChangeRate;t.Unchecked+=ChangeRate;}
        foreach(var box in new[]{SizeList,FrameList,RateList,CodecList})box.SelectionChanged+=(_,_)=>{
            if(updating)return;
            if(SizeList.IsEnabled)manual=SizeList.SelectedIndex;
            Changed?.Invoke();
        };
        readManual=()=>modes[manual];
    }
    readonly Func<Resolution> readManual;
    public StreamChoice Selection=>Value with{Manual=readManual()};
}
