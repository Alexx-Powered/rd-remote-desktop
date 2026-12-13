global using System.IO;
global using System.Text;
global using System.Text.Json;
global using System.Security.Cryptography;
global using System.Net.Sockets;
global using System.Net.Security;
global using System.Security.Cryptography.X509Certificates;
global using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Security.Authentication;
using System.Buffers.Binary;

namespace RD;

public sealed class Device {
    public string User {get;set;}="";
    public string Title {get;set;}="";
    public string Machine {get;set;}="";
    public string Host {get;set;}="";
    public int Port {get;set;}=47830;
    public string Id {get;set;}="";
    public string Token {get;set;}="";
    public string Secret {get;set;}="";
    public long Expires {get;set;}
    public bool Star {get;set;}
    public long Last {get;set;}
    public bool Expired=>Expires<=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public string ValidUntil=>DateTimeOffset.FromUnixTimeSeconds(Expires).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
    public static string Friendly(string user)=>user switch {"rdusera"=>"云桌面 A","rduserb"=>"云桌面 B",_=>"云桌面 "+user.Replace("rdseat","")};
}
public sealed class Settings {
    public List<Device> Devices {get;set;}=[];
    public bool Ultra {get;set;}=true;
    public Resolution Manual {get;set;}=Resolution.Default;
    public int Fps {get;set;}=30;
    public bool Adaptive {get;set;}=true;
    public bool? AutoPixels {get;set;}
    public bool? AutoFps {get;set;}
    public bool Hevc {get;set;}
    public bool Tcp {get;set;}
    public bool Panel {get;set;}=true;
    public bool Detail {get;set;}
    public int Cap {get;set;}=8000;
    public string AdminHost {get;set;}="";
    public string AdminThumbprint {get;set;}="";
}
public static class Vault {
    public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"RD Remote");
    static readonly string Profile=Path.Combine(Root,"devices.v1");
    public static Settings Load() {
        if(!File.Exists(Profile))return new();
        byte[] data=ProtectedData.Unprotect(File.ReadAllBytes(Profile),null,DataProtectionScope.CurrentUser);
        try{return JsonSerializer.Deserialize<Settings>(data)??throw new InvalidDataException();}
        finally{CryptographicOperations.ZeroMemory(data);}
    }
    public static void Save(Settings s){
        Directory.CreateDirectory(Root);
        var file=Profile+"."+Guid.NewGuid().ToString("N");
        byte[] raw=JsonSerializer.SerializeToUtf8Bytes(s);
        try{
            using(var fs=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                fs.Write(ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser));fs.Flush(true);
            }
            File.Move(file,Profile,true);
        }finally{CryptographicOperations.ZeroMemory(raw);if(File.Exists(file))File.Delete(file);}
    }
}
public sealed class DeskError(string message,bool retry=false):Exception(message){
    public readonly bool Retry=retry;
}
public static class Access {
    internal static string VerifiedServerPem="";
    public const string ServerPin="0000000000000000000000000000000000000000000000000000000000000000";
    public const string AdminPin="1111111111111111111111111111111111111111111111111111111111111111";
    public static async Task<SslStream> Open(TcpClient tcp,string host,CancellationToken ct,X509Certificate2? admin=null,int port=47830){
        tcp.NoDelay=true;
        if(port is <1 or >65535)throw new DeskError("端口需在 1 到 65535 之间。");
        await tcp.ConnectAsync(host,port,ct);
        var ssl=new SslStream(tcp.GetStream(),false,(_,cert,_,errors)=>{
            if(cert is not X509Certificate2 peer || (errors&~SslPolicyErrors.RemoteCertificateChainErrors)!=0)return false;
            return peer.GetCertHashString(HashAlgorithmName.SHA256)==ServerPin && peer.NotBefore<=DateTime.Now && peer.NotAfter>DateTime.Now;
        });
        try{
            var opts=new SslClientAuthenticationOptions{TargetHost="rdv2.local",EnabledSslProtocols=SslProtocols.Tls13,AllowTlsResume=false};
            if(admin!=null){
                opts.ClientCertificates=new X509CertificateCollection{admin};
                opts.LocalCertificateSelectionCallback=(_,_,_,_,_)=>admin;
            }
            await ssl.AuthenticateAsClientAsync(opts,ct);
            VerifiedServerPem=PemEncoding.WriteString("CERTIFICATE",ssl.RemoteCertificate!.GetRawCertData());
            return ssl;
        }catch{ssl.Dispose();throw;}
    }
    public static async Task<byte[]> Read(SslStream ssl,CancellationToken ct){
        byte[] h=new byte[2];await ssl.ReadExactlyAsync(h,ct);
        int len=BinaryPrimitives.ReadUInt16BigEndian(h);
        if(len<1)throw new InvalidDataException();
        var data=new byte[len];await ssl.ReadExactlyAsync(data,ct);return data;
    }
    public static ValueTask Send(SslStream ssl,object q,CancellationToken ct)=>
        ssl.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(q)+"\n"),ct);
    public static async Task<JsonElement> Rpc(string host,object q,X509Certificate2? admin=null){
        using var until=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var socket=new TcpClient(AddressFamily.InterNetwork);
        using var ssl=await Open(socket,host,until.Token,admin);
        await Send(ssl,q,until.Token);
        var result=JsonSerializer.Deserialize<JsonElement>(await Read(ssl,until.Token));
        if(result.TryGetProperty("error",out var msg))
            throw new DeskError(msg.GetString()=="device_limit"?"此账号的有效设备已满，请先撤销一台。":"操作被拒绝，请检查授权状态或重新获取邀请。");
        return result;
    }
    public static JsonElement Envelope(string raw){
        try{
            raw=raw.Trim();
            if(!raw.StartsWith("RD1-",StringComparison.Ordinal)||raw.Length>8192)throw new FormatException();
            var env=JsonSerializer.Deserialize<JsonElement>(Convert.FromBase64String(raw[4..].Replace('-','+').Replace('_','/')));
            var host=env.GetProperty("host").GetString()!;
            using var cert=X509Certificate2.CreateFromPem(env.GetProperty("ca").GetString()!);
            if(cert.GetCertHashString(HashAlgorithmName.SHA256)!=ServerPin||!Regex.IsMatch(host,@"^[a-zA-Z0-9.-]{1,253}\z")||
               !Regex.IsMatch(env.GetProperty("user").GetString()!,@"^rd(user[ab]|seat[0-9]{2})\z")||
               !Regex.IsMatch(env.GetProperty("code").GetString()!,@"^[a-f0-9]{64}\z"))throw new FormatException();
            return env;
        }catch{throw new DeskError("邀请格式或服务器证书不匹配，请粘贴完整的 RD1- 邀请。");}
    }
    public static async Task<Device> Join(string raw,string machine){
        var e=Envelope(raw);
        if(string.IsNullOrWhiteSpace(machine)||machine.Length>32||machine.Any(char.IsControl))throw new DeskError("设备名称需为 1 至 32 个可显示字符。");
        var d=new Device{Host=e.GetProperty("host").GetString()!,User=e.GetProperty("user").GetString()!,Machine=machine,
            Token=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)),Secret=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))};
        string hash=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(d.Token+"\0"+d.Secret)));
        var r=await Rpc(d.Host,new{action="enroll",device=machine,code=e.GetProperty("code").GetString(),digest=hash});
        if(r.GetProperty("user").GetString()!=d.User)throw new DeskError("登记账号与邀请不符。");
        d.Id=r.GetProperty("id").GetString()!;
        d.Expires=r.GetProperty("expires").GetInt64();
        d.Title=Device.Friendly(d.User);return d;
    }
    public static string Error(Exception e)=>e switch{
        DeskError de=>de.Message,AuthenticationException=>"无法验证服务器证书，请检查日期、时间和证书有效期。",
        OperationCanceledException=>"等待响应超时，请检查网络或重试。",SocketException=>"服务器暂时不可达，请检查网络连接。",
        DllNotFoundException or BadImageFormatException=>"缺少媒体运行库。请完整解压 Windows 版压缩包。",
        _=>"操作未完成，请检查网络和安装目录后重试。"};
}
