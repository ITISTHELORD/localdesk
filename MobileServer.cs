using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Lib.Net.Http.WebPush;
using Lib.Net.Http.WebPush.Authentication;
using Avalonia.Threading;

namespace LocalDesk;

internal sealed class PhoneError(string message) : Exception(message);
internal sealed partial class MobileServer : IAsyncDisposable
{
    internal static readonly string Tailscale=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Tailscale","tailscale.exe");
    internal const int HttpsPort=8443;
    const string Cookie="__Host-LocalDesk";
    readonly object sync=new();
    readonly Func<JsonObject,object> dispatch;
    readonly Action<string> note;
    readonly CancellationTokenSource lifetime=new();
    readonly SemaphoreSlim capacity=new(8);
    readonly Dictionary<string,(byte[] Data,string Mime)> assets=new();
    readonly WebApplication web;
    readonly string login;
    internal readonly string Origin;
    internal string LocalAddress=>web.Urls.Single();
    Process? proxy;
    internal bool Active=>!lifetime.IsCancellationRequested && proxy is {HasExited:false};
    string pin="";
    DateTime deadline;
    int attempts;
    internal string? EnableUrl {get;private set;}
    static string B64(byte[] b)=>Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');
    readonly string pub,priv;
    PushSubscription? sub;
    internal string PushStatus {get;private set;}="Alerts off";
    static readonly HttpClient pushHttp=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(15)};
    internal MobileServer(string dns,string identity,Func<JsonObject,object> run,Action<string> info,string root){
        if(!Regex.IsMatch(dns,@"^[a-zA-Z0-9.-]+\.ts\.net$")||string.IsNullOrWhiteSpace(identity))throw new PhoneError("Sign in to Tailscale on Windows first.");
        Origin="https://"+dns.ToLowerInvariant()+":"+HttpsPort;login=identity;dispatch=run;note=info;
        trustFile=Path.Combine(root,"mobile-trust.bin");
        context=Encoding.UTF8.GetBytes("LocalDesk pairing\n"+Origin.ToLowerInvariant()+"\n"+login.ToLowerInvariant());
        if(ReadTrust() is {} saved){pub=saved.PublicKey;priv=saved.PrivateKey;}
        else{
            using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var v=key.ExportParameters(true);
            pub=B64([4,..v.Q.X!,..v.Q.Y!]);priv=B64(v.D!);
        }
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>{
            k.AddServerHeader=false;k.Limits.MaxRequestBodySize=512*1024;k.Limits.MaxConcurrentConnections=24;
            k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(12);
            k.Listen(IPAddress.Loopback,0);
        });
        web=builder.Build();web.Run(Handle);
        foreach(var (name,mime) in new[]{("index.html","text/html; charset=utf-8"),("ui.css","text/css"),("app.js","text/javascript"),("sw.js","text/javascript"),("manifest.webmanifest","application/manifest+json"),("icon.png","image/png"),("LocalDesk.ipa","application/octet-stream")}){
            using var stream=typeof(MobileServer).Assembly.GetManifestResourceStream("Phone."+name);
            if (stream == null && name == "LocalDesk.ipa") continue;
            if (stream == null) throw new PhoneError("Missing mobile asset "+name);
            using var buf=new MemoryStream();stream.CopyTo(buf);assets[name=="index.html"?"/":"/"+name]=(buf.ToArray(),mime);
        }
        if(!Paired)Issue();
    }
    static ProcessStartInfo Command(params string[] args){
        var info=new ProcessStartInfo(Tailscale){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true};
        foreach(var a in args)info.ArgumentList.Add(a);
        return info;
    }
    static async Task<JsonObject> Status(params string[] args){
        using var p=Process.Start(Command(args))!;
        var output=p.StandardOutput.ReadToEndAsync();var err=p.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(9000);
        try{await p.WaitForExitAsync(timeout.Token);}catch{if(!p.HasExited)p.Kill();throw;}
        if(p.ExitCode!=0)throw new PhoneError("Tailscale is unavailable. Check the tray icon and connect.");
        return JsonNode.Parse(await output)!.AsObject();
    }
    internal static async Task<MobileServer> Start(Func<JsonObject,object> run,Action<string> info,string root){
        if(!File.Exists(Tailscale))throw new PhoneError("Install Tailscale for Windows, then sign in.");
        var state=await Status("status","--json");
        if(state["BackendState"]?.ToString()!="Running")throw new PhoneError("Connect Tailscale on Windows first.");
        string dns=state["Self"]?["DNSName"]?.ToString().TrimEnd('.')??"",uid=state["Self"]?["UserID"]?.ToString()??"";
        var login=state["User"]?[uid]?["LoginName"]?.ToString()??"";
        var rules=await Status("serve","status","--json");
        if(rules.ToJsonString().Contains(":8443\"")||rules["TCP"]?["8443"]!=null)
            throw new PhoneError("Tailscale port 8443 is already assigned. Close other LocalDesk sharing sessions first.");
        var server=new MobileServer(dns,login,run,info,root);
        try{
            await server.Listen();
            var process=new Process{StartInfo=Command("serve","--https=8443",server.LocalAddress),EnableRaisingEvents=true};
            void Line(object sender,DataReceivedEventArgs e){
                if(e.Data==null||server.lifetime.IsCancellationRequested)return;
                var m=Regex.Match(e.Data,@"https://login\.tailscale\.com/[a-zA-Z0-9?./=_&%-]+");
                if(m.Success){server.EnableUrl=m.Value;info("Tailscale needs HTTPS permission. Use Enable HTTPS below, then return here.");}
                if(e.Data.Contains(server.Origin,StringComparison.OrdinalIgnoreCase)){server.EnableUrl=null;info("Private link ready. Scan with the iPhone camera.");}
                if(e.Data.Contains("denied",StringComparison.OrdinalIgnoreCase))info("Tailscale refused the private link. Check your account permissions.");
            }
            process.OutputDataReceived+=Line;process.ErrorDataReceived+=Line;
            process.Exited+=(_,_)=>{if(!server.lifetime.IsCancellationRequested){server.StopAccess(); info("Private link stopped. Turn sharing off and retry.");}};
            process.Start();server.proxy=process;process.BeginOutputReadLine();process.BeginErrorReadLine();
            return server;
        }catch{await server.DisposeAsync();throw;}
    }
    internal Task Listen()=>web.StartAsync(lifetime.Token);
    static Task Fail(HttpContext c,int code,string message){
        c.Response.StatusCode=code;return c.Response.WriteAsJsonAsync(new{error=message});
    }
    async Task Handle(HttpContext c){
        var r=c.Request;var h=c.Response.Headers;
        h["Cache-Control"]="no-store";h["X-Content-Type-Options"]="nosniff";h["Referrer-Policy"]="no-referrer";
        h["Content-Security-Policy"]="default-src 'self'; connect-src 'self'; img-src 'self'; style-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        if(lifetime.IsCancellationRequested||!IPAddress.IsLoopback(c.Connection.RemoteIpAddress!)||
           !string.Equals("https://"+r.Host.Value,Origin,StringComparison.OrdinalIgnoreCase)||
           !string.Equals(r.Headers["Tailscale-User-Login"].ToString(),login,StringComparison.OrdinalIgnoreCase)){
            await Fail(c,403,"Connect using the PC owner's Tailscale account.");return;
        }
        if(r.Method=="GET"&&assets.TryGetValue(r.Path.Value??"",out var asset)){
            if(r.Path=="/LocalDesk.ipa")h["Content-Disposition"]="attachment; filename=LocalDesk-2.2.1.ipa";
            c.Response.ContentType=asset.Mime;await c.Response.Body.WriteAsync(asset.Data);return;
        }
        if(r.Path!="/api"||r.Method!="POST"||r.Headers["Origin"].ToString()!=Origin||r.Headers["X-LocalDesk"].ToString()!="1"||!r.HasJsonContentType()){
            await Fail(c,403,"Open the private LocalDesk link.");return;
        }
        if(!capacity.Wait(0)){await Fail(c,429,"Busy. Retry shortly.");return;}
        try{
            var input=await r.ReadFromJsonAsync<JsonObject>(c.RequestAborted)??throw new PhoneError("Missing action.");
            string op=input["op"]?.ToString()??"";
            if(op=="pair"){
                var code=input["code"]?.ToString()??"";
                if(!Pair(c,code)){await Fail(c,401,"Invalid or expired code. Generate a new code on the PC if needed.");return;}
                note("Phone paired. Closing this panel keeps sharing active.");
                await c.Response.WriteAsJsonAsync(new{ok=true});return;
            }
            string? token=r.Cookies[Cookie];
            if(!Authorize(c,token,op=="disconnect")){await Fail(c,401,"Pair this app from LocalDesk on the PC.");return;}
            if(op=="disconnect"){await c.Response.WriteAsJsonAsync(new{ok=true});return;}
            if(op=="push-key"){await c.Response.WriteAsJsonAsync(new{key=pub});return;}
            if(op is "alerts" or "unalert"){
                lock(sync){
                    if(Find(token)?.Client!=Web)throw new PhoneError("Enable alerts in the Home Screen app.");
                    var prior=sub;sub=op=="alerts"?Subscribe(input):null;
                    try{Save();}catch{sub=prior;throw;}
                    PushStatus=sub==null?"Alerts off":"Testing alerts…";
                }
                if(op=="alerts")await Push("Notifications connected");
                await c.Response.WriteAsJsonAsync(new{message=PushStatus});return;
            }
            var result=await Dispatcher.UIThread.InvokeAsync(()=>{
                if(!Valid(token)||lifetime.IsCancellationRequested||c.RequestAborted.IsCancellationRequested)throw new PhoneError("Connection closed.");
                return dispatch(input);
            });
            await c.Response.WriteAsJsonAsync(result,c.RequestAborted);
        }catch(PhoneError e){await Fail(c,409,e.Message);}
        catch(Exception)when(!c.Response.HasStarted&&!c.RequestAborted.IsCancellationRequested){await Fail(c,400,"LocalDesk could not process that action. Check the PC and refresh.");}
        finally{capacity.Release();}
    }
    static PushSubscription Subscribe(JsonObject j){
        string endpoint=j["endpoint"]?.ToString()??"";
        if(!Uri.TryCreate(endpoint,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Port!=443||uri.UserInfo!=""||
           !(uri.IdnHost=="web.push.apple.com"||uri.IdnHost.EndsWith(".push.apple.com",StringComparison.OrdinalIgnoreCase))||endpoint.Length>2048)
            throw new PhoneError("Use iPhone Home Screen notifications.");
        string Key(string name){string k=j["keys"]?[name]?.ToString()??"";if(!Regex.IsMatch(k,@"^[a-zA-Z0-9_-]{20,128}={0,2}$"))throw new PhoneError("Invalid push subscription.");return k;}
        var s=new PushSubscription{Endpoint=endpoint,Keys=new Dictionary<string,string>{{"auth",Key("auth")},{"p256dh",Key("p256dh")}}};return s;
    }
    internal async Task Push(string title){
        PushSubscription? receiver;
        lock(sync){if(!clients.Any(t=>t.Client==Web&&Live(t))||sub==null||lifetime.IsCancellationRequested)return;receiver=sub;}
        try{
            await Deliver(pushHttp,receiver,title);
            if(sub==receiver)PushStatus="Alerts on";
        }catch{if(sub==receiver)PushStatus="Alert delivery failed. Reconnect alerts.";}
    }
    internal async Task Deliver(HttpClient transport,PushSubscription receiver,string title){
        using var vapid=new VapidAuthentication(pub,priv){Subject=Origin};
        var client=new PushServiceClient(transport);
        await client.RequestPushMessageDeliveryAsync(receiver,new PushMessage(title),vapid,VapidAuthenticationScheme.Vapid,lifetime.Token);
    }
    public async ValueTask DisposeAsync(){
        lifetime.Cancel();StopAccess();
        try{if(proxy is {HasExited:false})proxy.Kill();}catch{}proxy?.Dispose();proxy=null;
        using var time=new CancellationTokenSource(3000);
        try{await web.StopAsync(time.Token);}catch{}await web.DisposeAsync();
    }
}
