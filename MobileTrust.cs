using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
namespace LocalDesk;

internal sealed partial class MobileServer
{
    const string Pocket="Pocket", Web="Home Screen";
    static readonly TimeSpan Duration=TimeSpan.FromDays(180);
    sealed record Ticket(string Client,byte[] Digest,DateTime Until);
    sealed record SavedTrust(List<Ticket> Clients,string PublicKey,string PrivateKey,JsonObject? Alerts,string[] Folders);
    readonly string trustFile;
    readonly byte[] context;
    List<Ticket> clients=new();
    string[] shared=[];
    static byte[] Hash(string value)=>SHA256.HashData(Encoding.UTF8.GetBytes(value));
    static bool Live(Ticket t)=>t.Until>DateTime.UtcNow;
    internal bool Paired {get{lock(sync)return clients.Any(Live);}}
    internal string Pairing {get{lock(sync){
        if(pin.Length==8&&deadline>DateTime.UtcNow&&attempts<5)return pin;
        if(!Paired)return "Code expired";
        return clients.Count(Live)==2?"2 apps trusted":"1 app trusted";
    }}}
    internal string ClientList {get{lock(sync)return string.Join(" + ",clients.Where(Live).Select(t=>t.Client));}}
    internal void Issue(){
        lock(sync){
            attempts=0;pin=RandomNumberGenerator.GetInt32(10000000,100000000).ToString();
            deadline=DateTime.UtcNow.AddMinutes(10);
        }
    }
    void StopAccess(){lock(sync){clients.Clear();pin="";sub=null;}}
    internal void ForgetAll(){
        lock(sync){
            File.Delete(trustFile);
            StopAccess();shared=[];PushStatus="Alerts off";
        }
    }
    internal string[] Folders {get{lock(sync)return shared.ToArray();}}
    internal void SaveFolders(IEnumerable<string> folders){
        lock(sync){
            var before=shared;shared=folders.ToArray();
            try{Save();}catch{shared=before;throw;}
        }
    }
    SavedTrust? ReadTrust(){
        if(!OperatingSystem.IsWindows()||!File.Exists(trustFile))return null;
        try{
            var json=ProtectedData.Unprotect(File.ReadAllBytes(trustFile),context,DataProtectionScope.CurrentUser);
            var data=JsonSerializer.Deserialize<SavedTrust>(json)!;
            var valid=data.Clients.Where(Live).Where(t=>t.Client is Web or Pocket&&t.Digest.Length==32).Take(2).ToList();
            var alerts=valid.Any(t=>t.Client==Web)&&data.Alerts!=null?Subscribe(data.Alerts):null;
            clients=valid;sub=alerts;shared=data.Folders??[];
            if(sub!=null)PushStatus="Alerts on";
            return data;
        }catch{StopAccess();shared=[];return null;}
    }
    void Save(){
        if(!OperatingSystem.IsWindows())throw new PhoneError("Persistent pairing requires Windows.");
        JsonObject? alerts=sub==null?null:new JsonObject{["endpoint"]=sub.Endpoint,["keys"]=JsonSerializer.SerializeToNode(sub.Keys)};
        var json=JsonSerializer.SerializeToUtf8Bytes(new SavedTrust(clients.Where(Live).ToList(),pub,priv,alerts,shared));
        var path=trustFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            var protectedBytes=ProtectedData.Protect(json,context,DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path,protectedBytes);File.Move(path,trustFile,true);
        }catch{throw new PhoneError("Could not save phone trust. Check the LocalDesk data folder on the PC.");}
        finally{try{File.Delete(path);}catch{}}
    }
    Ticket? Find(string? supplied){
        if(supplied?.Length!=43)return null;
        var digest=Hash(supplied);
        return clients.Find(t=>Live(t)&&CryptographicOperations.FixedTimeEquals(t.Digest,digest));
    }
    bool Valid(string? supplied){lock(sync)return Find(supplied)!=null;}
    static void SetCookie(HttpContext c,string value,TimeSpan age){
        c.Response.Cookies.Append(Cookie,value,new CookieOptions{Secure=true,HttpOnly=true,SameSite=SameSiteMode.Strict,Path="/",MaxAge=age,Expires=DateTimeOffset.UtcNow.Add(age)});
    }
    void Replace(string kind,Ticket? fresh,bool dropAlerts){
        var old=clients;var oldSub=sub;
        clients=clients.Where(t=>Live(t)&&t.Client!=kind).ToList();
        if(fresh!=null)clients.Add(fresh);
        if(dropAlerts&&kind==Web)sub=null;
        try{Save();}catch{clients=old;sub=oldSub;throw;}
        if(sub==null)PushStatus="Alerts off";
    }
    bool Pair(HttpContext c,string code){
        lock(sync){
            if(pin.Length!=8||deadline<=DateTime.UtcNow||++attempts>5||code!=pin)return false;
            var kind=c.Request.Headers.UserAgent.ToString().Contains("LocalDeskPocket/",StringComparison.Ordinal)?Pocket:Web;
            var token=B64(RandomNumberGenerator.GetBytes(32));
            Replace(kind,new(kind,Hash(token),DateTime.UtcNow.Add(Duration)),true);
            pin="";SetCookie(c,token,Duration);return true;
        }
    }
    bool Authorize(HttpContext c,string? token,bool disconnect){
        lock(sync){
            var t=Find(token);if(t==null)return false;
            if(disconnect){
                Replace(t.Client,null,true);SetCookie(c,"",TimeSpan.Zero);
            }else if(t.Until<DateTime.UtcNow.Add(Duration).AddDays(-1)){
                Replace(t.Client,t with{Until=DateTime.UtcNow.Add(Duration)},false);SetCookie(c,token!,Duration);
            }
            return true;
        }
    }
}
