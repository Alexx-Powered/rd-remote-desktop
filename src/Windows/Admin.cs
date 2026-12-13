namespace RD;
public partial class Home{
    int adminRev;
    static X509Certificate2 AdminIdentity(){
        using var store=new X509Store(StoreName.My,StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly|OpenFlags.OpenExistingOnly);
        foreach(var cert in store.Certificates)
            if(cert.HasPrivateKey&&cert.GetCertHashString(HashAlgorithmName.SHA256)==Access.AdminPin&&cert.NotAfter>DateTime.Now)return cert;
        throw new DeskError("Windows 个人证书库中未找到有效的 rdadmin 证书及其私钥。");
    }
    async Task<JsonElement> Manage(string op,string user="",object? fields=null){
        using var cert=AdminIdentity();
        var q=fields==null?new Dictionary<string,object>():JsonSerializer.Deserialize<Dictionary<string,object>>(JsonSerializer.Serialize(fields))!;
        q["action"]="admin";q["op"]=op;q["user"]=user;
        return await Access.Rpc(data.AdminHost,q,cert);
    }
    async void SetupAdmin(){
        try{
            using var cert=AdminIdentity();
            if(data.Devices.Count==0)throw new DeskError("请先登记一台同一服务的桌面以获取可信网关地址。");
            data.AdminHost=data.Devices[0].Host;
            await Manage("status");data.AdminThumbprint=Access.AdminPin;Store();nav[5].Visibility=Visibility.Visible;Change(5);
        }catch(Exception e){MessageBox.Show(this,Access.Error(e),"管理员接入");}
    }
    async void Admin(){
        int rev=++adminRev;var loading=Note("正在核验管理员身份…").AddTo(content);
        try{
            int block=0;var users=new List<JsonElement>();
            JsonElement status;
            do{
                status=await Manage("status","",new{page=block++});
                users.AddRange(status.GetProperty("users").EnumerateArray());
            }while(status.GetProperty("more").GetBoolean()&&block<12);
            if(page!=5||adminRev!=rev)return;
            content.Children.Clear();
            var bar=new DockPanel().Place(0,0,0,14).AddTo(content);
            Btn("刷新",Render,"line").At(bar,Dock.Right);
            Txt($"rdadmin   ·   可用 {status.GetProperty("available_mib")} MiB   ·   新桌面需 {status.GetProperty("cold_start_mib")} MiB",13,"Dim").AddTo(bar);
            foreach(var entry in users){
                string u=entry.GetProperty("user").GetString()!,alias=entry.GetProperty("label").GetString()!;
                bool on=entry.GetProperty("enabled").GetInt32()==1;
                var devs=entry.GetProperty("devices").EnumerateArray().ToArray();
                var group=Section(u+(alias.Length>0?"   ·   "+alias:"")+"      "+(on?"已授权":"未启用"),$"{devs.Length} 台已登记设备");
                var line=new WrapPanel().Place(0,12).AddTo(group);
                void Act(string t,Action a,string style="line")=>Btn(t,a,style).Place(0,0,8,8).AddTo(line);
                if(!on){Act("启用账号",()=>{
                    var ask=new Dialog(this,"启用 "+u);
                    Note("启用账号会保留桌面文件。请确认账号仍属于同一用户。").AddTo(ask.Form);
                    var name=ask.Line("使用人",alias.Length>0?alias:u.StartsWith("rduser")?u:"");
                    name.IsReadOnly=alias.Length>0;
                    ask.Confirm("确认启用",()=>{if(name.Text.Trim().Length>0)ask.DialogResult=true;else ask.Fail("请填写使用人。");});
                    if(ask.ShowDialog()==true)AdminChange("enable",u,new{label=name.Text.Trim()});
                },"main");continue;}
                Act("生成邀请",()=>{if(Dialog.Ask(this,"为 "+u+" 生成邀请","领取者可进入此人的私人桌面，未兑换的旧邀请会失效。","确认生成"))AdminChange("invite",u);},"main");
                if(entry.GetProperty("invite_until").GetInt64()>0)Act("撤销邀请",()=>AdminChange("cancel",u));
                Act("文件权限",()=>Permissions(u));
                Act("解除授权",()=>{if(Dialog.Ask(this,"停用 "+u,"将断开连接，作废所有设备、邀请、旧凭据和被授予的文件权限。桌面文件保留。","解除授权"))AdminChange("disable",u);},"danger");
                if(entry.GetProperty("legacy").GetInt32()>0&&devs.Length>0)Act("停用旧凭据",()=>{if(Dialog.Ask(this,"停用旧凭据","该用户将无法通过旧协议连接。请先验证新设备。","确认停用"))AdminChange("retire_legacy",u);});
                var flags=new WrapPanel{VerticalAlignment=VerticalAlignment.Center}.AddTo(group);
                CheckBox Flag(string label,string key)=>new CheckBox{Content=label,IsChecked=entry.GetProperty(key).GetInt32()==1,VerticalAlignment=VerticalAlignment.Center}.Place(0,0,18).AddTo(flags);
                var p=Flag("发布快照","publish");var d=Flag("管理自己的共享","delegate");
                Btn("保存权限",()=>AdminChange("capabilities",u,new{publish=p.IsChecked==true,@delegate=d.IsChecked==true}),"soft").AddTo(flags);
                foreach(var dev in devs){
                    string id=dev.GetProperty("id").GetString()!;
                    var row=new DockPanel().Place(0,8).AddTo(group);
                    Btn("撤销设备",()=>{if(Dialog.Ask(this,"撤销设备","将断开设备 "+id[^6..]+" 的连接。","撤销"))AdminChange("remove_device",u,new{id});},"danger").At(row,Dock.Right);
                    Txt(dev.GetProperty("name").GetString()+"   ·   "+id[^6..],13,"Dim").AddTo(row);
                }
            }
        }catch(Exception e){loading.Text=Access.Error(e);}
    }
    async void AdminChange(string op,string u,object? f=null){
        content.IsEnabled=false;
        try{
            var r=await Manage(op,u,f);
            if(op=="invite"){
                string code=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new{host=data.AdminHost,ca=Access.VerifiedServerPem,user=u,code=r.GetProperty("code").GetString()})).Replace('+','-').Replace('/','_');
                var box=new Dialog(this,"已为 "+u+" 生成邀请");
                Note("邀请 10 分钟内有效，仅可领取一次。请在核实身份后私发给本人。注意清除剪贴板历史。").AddTo(box.Form);
                box.Confirm("复制一次性邀请",async()=>{
                    try{
                        Clipboard.SetText("RD1-"+code);box.Close();
                        await Task.Delay(60000);
                        if(Clipboard.GetText()=="RD1-"+code)Clipboard.Clear();
                    }catch{if(box.IsVisible)box.Fail("剪贴板暂时无法使用。");}
                });
                box.ShowDialog();
            }
        }catch(Exception e){MessageBox.Show(this,Access.Error(e),"授权管理");}
        finally{content.IsEnabled=true;if(page==5)Render();}
    }
    async void Permissions(string user){
        try{
            var dlg=new Dialog(this,user+" 的文件权限",500);
            var all=new List<JsonElement>();
            for(int p=0;p<1001;p++){
                var obj=await Manage("objects","",new{page=p});
                all.AddRange(obj.GetProperty("objects").EnumerateArray().Where(x=>x.GetProperty("owner").GetString()!=user));
                if(!obj.GetProperty("more").GetBoolean())break;
            }
            if(all.Count==0){MessageBox.Show(this,"当前没有可授权的共享对象。");return;}
            dlg.Field("共享对象");
            var items=Dialog.Select("共享对象",all.Select(a=>a.GetProperty("owner")+"  /  "+a.GetProperty("name")+" · "+a.GetProperty("id").GetString()![^6..]).ToArray()).AddTo(dlg.Form);
            dlg.Field("权限");var roles=Dialog.Select("权限","不共享","只读","读写并提交新版").AddTo(dlg.Form);
            void Set(){roles.SelectedIndex=all[items.SelectedIndex].GetProperty("members").TryGetProperty(user,out var value)?value.GetString()=="edit"?2:1:0;}
            items.SelectionChanged+=(_,_)=>Set();Set();
            dlg.Confirm("保存",()=>dlg.DialogResult=true);
            if(dlg.ShowDialog()==true)AdminChange("acl",user,new{id=all[items.SelectedIndex].GetProperty("id").GetString(),role=new[]{"none","read","edit"}[roles.SelectedIndex]});
        }catch(Exception e){MessageBox.Show(this,Access.Error(e),"文件权限");}
    }
}
