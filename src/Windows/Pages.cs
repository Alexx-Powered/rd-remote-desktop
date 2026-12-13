namespace RD;
public partial class Home {
    internal void Enroll(){
        var dlg=new Dialog(this,"添加设备",468);
        Note("粘贴管理员发给你的邀请，在这台电脑上登记远程桌面。").AddTo(dlg.Form);
        dlg.Field("一次性邀请");
        var code=new PasswordBox{MaxLength=8192,PasswordChar='●'}.AddTo(dlg.Form);
        AutomationProperties.SetName(code,"一次性邀请");
        var foot=new DockPanel().Place(0,4).AddTo(dlg.Form);
        var paste=Btn("从剪贴板粘贴",()=>{
            try{code.Password=Clipboard.GetText().Trim();code.Focus();}catch{dlg.Fail("暂时无法读取剪贴板，请稍后再试。");}
        },"",110,30);paste.FontSize=12;paste.Foreground=ColorOf("Accent");paste.At(foot,Dock.Right);
        Txt("10 分钟内有效，仅可使用一次",12,"Dim").AddTo(foot);
        var name=dlg.Line("本机名称",Environment.MachineName);
        var auto=new CheckBox{IsChecked=true,Content="添加成功后立即连接",FontSize=13}.Place(0,20).AddTo(dlg.Form);
        Device? result=null;
        dlg.Confirm("添加设备",async()=>{
            dlg.Form.IsEnabled=false;dlg.Fail("正在安全登记…");dlg.Error.Foreground=ColorOf("Dim");
            try{
                var env=Access.Envelope(code.Password);
                string u=env.GetProperty("user").GetString()!;
                if(data.Devices.Any(d=>d.User==u&&!d.Expired))throw new DeskError("本机已登记此桌面，请从设备列表直接连接。更换凭据前请先移除旧记录。");
                Vault.Save(data);
                var d=await Access.Join(code.Password,name.Text.Trim());code.Clear();
                data.Devices.RemoveAll(old=>old.User==u&&old.Expired&&!viewers.ContainsKey(old.Id));
                data.Devices.Add(d);Store();result=d;dlg.Form.IsEnabled=true;dlg.DialogResult=true;
            }catch(Exception e){dlg.Error.Foreground=ColorOf("#BD3140");dlg.Fail(Access.Error(e));}
            finally{dlg.Form.IsEnabled=true;}
        });
        dlg.Loaded+=(_,_)=>code.Focus();
        if(dlg.ShowDialog()==true&&result!=null){Change(0);if(auto.IsChecked==true)Connect(result);}
    }
    void Rename(Device d){
        var dlg=new Dialog(this,"重命名");
        var box=dlg.Line("仅修改这台电脑上的显示名称",d.Title,28);
        dlg.Confirm("保存",()=>{
            string v=box.Text.Trim();
            if(v.Length==0){dlg.Fail("请输入设备名称。");return;}
            d.Title=v;if(viewers.TryGetValue(d.Id,out var x))x.UpdateName();Store();dlg.DialogResult=true;
        });
        dlg.Loaded+=(_,_)=>{box.Focus();box.SelectAll();};if(dlg.ShowDialog()==true)Render();
    }
    void Details(Device d){
        var dlg=new Dialog(this,"设备详情");
        foreach(var entry in new[]{("远程桌面",d.Title),("账号",d.User),("登记设备",d.Machine),("设备编号",d.Id),("授权到期 · 本地时间",d.ValidUntil)}){
            dlg.Field(entry.Item1);Note(entry.Item2).AddTo(dlg.Form);
        }
        var host=dlg.Line("服务器地址",d.Host,253);
        var port=dlg.Line("服务端口 · 同时用于 TCP 与 UDP",d.Port.ToString(),5);
        Note("地址或端口变更后，下次连接生效。服务器证书仍需匹配。").Place(0,12).AddTo(dlg.Form);
        dlg.Confirm("保存",()=>{
            string h=host.Text.Trim();
            if(!System.Text.RegularExpressions.Regex.IsMatch(h,@"^[A-Za-z0-9.-]{1,253}\z")||
               !int.TryParse(port.Text.Trim(),out var p)||p<1||p>65535){dlg.Fail("请填写主机名或 IPv4 地址和有效端口。");return;}
            d.Host=h;d.Port=p;Store();dlg.Close();
        });dlg.ShowDialog();
    }
    void Remove(Device d){
        if(viewers.ContainsKey(d.Id)){MessageBox.Show(this,"请先关闭此桌面窗口。","移除设备");return;}
        if(Dialog.Ask(this,"移除 "+d.Title,"删除本机存储的登录凭据和收藏，远程文件保留。服务器登记仍然有效。若需注销，请让管理员撤销编号末尾为 "+d.Id[^6..]+" 的设备。","移除记录")){
            data.Devices.Remove(d);Store();Render();
        }
    }
    StackPanel Section(string title,string subtitle=""){
        var b=Card(22).Place(0,0,0,14).AddTo(content);
        var stack=new StackPanel();b.Child=stack;Txt(title,16,"Ink",true).AddTo(stack);
        if(subtitle!="")Note(subtitle).Place(0,6).AddTo(stack);return stack;
    }
    static void Option(StackPanel panel,string title,string note,FrameworkElement child){
        var block=new DockPanel().Place(0,21).AddTo(panel);child.Width=172;child.Place(20).At(block,Dock.Right);
        var text=new StackPanel().AddTo(block);Txt(title).AddTo(text);Note(note).Place(0,3).AddTo(text);
    }
    void Options(){
        var panel=Section("默认连接偏好","更改会自动保存，在下次打开桌面时使用。");
        var editor=new StreamEditor(new StreamChoice(data),Resolution.Current(this)).Place(0,14).AddTo(panel);
        editor.Changed+=()=>{editor.Selection.Store(data);Store();};
        Note("自动分辨率只调整视频清晰度，保留桌面布局。帧率和码率分别受所选上限约束。关闭相应开关可固定档位。").Place(0,8).AddTo(panel);
        var route=Dialog.Select("传输方式","自动 · UDP 优先","仅使用 TCP");
        route.Style=(Style)FindResource("Choice");
        route.SelectedIndex=data.Tcp?1:0;route.SelectionChanged+=(_,_)=>{data.Tcp=route.SelectedIndex==1;Store();};
        Option(panel,"传输方式","自动模式下，UDP 不可用时切至 TCP。",route);
        var metrics=Dialog.Select("网络浮窗","关闭","精简","详细");metrics.Style=(Style)FindResource("Choice");metrics.SelectedIndex=!data.Panel?0:data.Detail?2:1;
        metrics.SelectionChanged+=(_,_)=>{data.Panel=metrics.SelectedIndex!=0;data.Detail=metrics.SelectedIndex==2;Store();};
        Option(panel,"网络浮窗","在远程画面中显示帧率、码率和延迟。",metrics);
        var local=Section("本机安全","设备凭据使用当前 Windows 用户的 DPAPI 加密。请在自己的系统账户下运行。");
        if(string.IsNullOrEmpty(data.AdminThumbprint)){
            Btn("连接管理员证书",SetupAdmin,"line").Place(0,12).AddTo(local).HorizontalAlignment=HorizontalAlignment.Left;
        }
    }
    void Help(){
        Section("第一次连接","使用「添加设备」粘贴一次性邀请，填写本机名称。下次直接在设备列表选择「远程连接」。设备凭据从登记起有效 30 天，若到期或被撤销，请联系管理员。");
        Section("操作桌面","点击远程画面后使用键盘和鼠标。按 Ctrl + Alt + Shift + Q 切换全屏。将鼠标移到顶部中间打开浮窗，点击「画面设置」。F11 直接发送到远端。需要发送系统组合键时，使用工具栏的「键盘」。返回首页不会中断已打开的桌面。");
        Section("双端自适应","Ultra Screen 决定桌面尺寸。自动分辨率只调整传输画面，自动帧率在上限内逐档变化，自动码率控制编码目标。网络拥塞、服务端编码或本机绘制变慢时会动态调档。关闭对应开关即可锁定单项。服务器内存不足时初始桌面仍会适配。");
        Section("网络浮窗","点击窗口上方的信号图标可以开关浮窗。拖动浮窗可调整位置。帧率表示客户端每秒解码的画面数，静止桌面不会持续刷新。码率随画面复杂度动态变化。");
        Section("共享文件","在远程桌面打开 RD Shared Files，刷新查看管理员授权的快照。只读文件可以获取副本，可编辑文件可以提交新版。");
        Section("常用快捷键","Ctrl + N    添加设备                     Ctrl + F    搜索设备\nCtrl + Alt + Shift + Q    切换全屏\nCtrl + Alt + Home    返回设备列表");
        Txt("RD 远程    1.2.1   ·   Windows x64    /    GStreamer + FFmpeg (LGPL)",12,"Dim").Place(2,5).AddTo(content);
    }
}
