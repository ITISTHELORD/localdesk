using Avalonia.Controls.ApplicationLifetimes;
using Microsoft.Playwright;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace LocalDesk;
public sealed partial class MainWindow
{
    internal static MainWindow MobileTest(string dir,IClassicDesktopStyleApplicationLifetime app){
        var root=Directory.CreateDirectory(Path.Combine(dir,PhoneId())).FullName;
        new DeskSettings{WorkingFolder=root,RunNotifications=false,DefaultEffortMode="Manual",AutoRouteNewChats=false,AutomaticModelHandoff=false,DefaultPeerReview=false,DefaultTestReview=false,DefaultCollaborationMode="Off"}.Save(root);
        var mock=new WorkspaceCheckModel{IncludeAlternatives=true,ProduceFinalAnswer=true};
        var desk=new MainWindow(true,new OllamaClient(mock),new ChatStore(root)){ShowInTaskbar=false,ShowActivated=false};
        desk.Opened+=async(_,_)=>{
            int result=1;
            var log=Path.Combine(root,"report.txt");
            void Report(string s)=>File.AppendAllText(log,s+"\n");
            try{await desk.TestPhone(root,Report);Report("PASS");result=0;}
            catch(Exception e){Report(e.GetType().Name+" "+e.Message.Split('\n')[0]+" "+e.StackTrace);}
            finally{await desk.DisablePhone();app.Shutdown(result);}
        };
        return desk;
    }
    sealed class PushFixture:HttpMessageHandler{
        internal bool Valid;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            var payload=await req.Content!.ReadAsByteArrayAsync(ct);
            Valid=payload.Length>32&&req.Headers.Authorization?.Scheme=="vapid"&&
                req.Content.Headers.ContentEncoding.Contains("aes128gcm")&&!System.Text.Encoding.UTF8.GetString(payload).Contains("Alert sample");
            return new(HttpStatusCode.Created);
        }
    }
    async Task TestPhone(string root,Action<string> report){
        await RefreshModels();
        var src=Directory.CreateDirectory(Path.Combine(root,"Workshop")).FullName;
        Directory.CreateDirectory(Path.Combine(src,"src"));
        File.WriteAllText(Path.Combine(src,"src","lib.rs"),"pub fn run() -> u32 { 42 }");
        File.WriteAllText(Path.Combine(src,"Cargo.toml"),"[workspace]\n\n[package]\nname=\"ldprobe\"\nversion=\"0.1.0\"\nedition=\"2021\"\n");
        File.WriteAllText(Path.Combine(src,"Cargo.lock"),"version = 4\n\n[[package]]\nname = \"ldprobe\"\nversion = \"0.1.0\"\n");
        ShareProject(src);
        foreach(var path in new[]{"../bad","/root",".git/config","target/temp.rs","a\\..\\x","private_key.json"}){
            try{PhoneFiles(src,path);throw new IOException("Unexpected file access");}catch(PhoneError){}
        }
        report("Bounded source viewer");
        mobile=await MobileServer.Start(PhoneRequest,PhoneInfo,store.Root);
        PhonePanel();
        await Task.Delay(1700);
        if(!mobile.Active)throw new IOException("No foreground Serve session. "+phoneNote);
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};
        var direct=await http.GetAsync(mobile.LocalAddress+"/");
        Require(direct.StatusCode==HttpStatusCode.Forbidden,"Direct request should be refused.");
        var noCsrf=await http.PostAsJsonAsync(mobile.Origin+"/api",new{op="state"});
        Require(noCsrf.StatusCode==HttpStatusCode.Forbidden,"Cross-origin request should be refused.");
        http.DefaultRequestHeaders.Add("Origin",mobile.Origin);
        http.DefaultRequestHeaders.Add("X-LocalDesk","1");
        var bad=await http.PostAsJsonAsync(mobile.Origin+"/api",new{op="pair",code="00000000"});
        Require(bad.StatusCode==HttpStatusCode.Unauthorized,"Wrong PIN accepted.");
        report("Private HTTPS + identity + CSRF + PIN controls");
        try{
            var fake=new PushFixture();
            using var transport=new HttpClient(fake);
            using var key=System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
            var point=key.ExportParameters(false).Q;
            string Encode(byte[] b)=>Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');
            await mobile.Deliver(transport,new Lib.Net.Http.WebPush.PushSubscription{Endpoint="https://web.push.apple.com/test",
                Keys=new Dictionary<string,string>{{"auth",Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))},{"p256dh",Encode([4,..point.X!,..point.Y!])}}},"Alert sample");
            Require(fake.Valid,"Missing encrypted web push headers");report("Push generated with encrypted payload and VAPID: "+fake.Valid);
        }catch(Exception e){report("Push failure: "+e.Message);throw;}
        using var play=await Playwright.CreateAsync();
        await using var browser=await play.Chromium.LaunchAsync(new(){Headless=true,Channel="msedge"});
        var page=await browser.NewPageAsync(new(){ViewportSize=new(){Width=390,Height=844},IsMobile=true,HasTouch=true});
        page.SetDefaultTimeout(10500);
        page.PageError+=(_,message)=>report("Page error "+Cut(message,200));
        page.Dialog+=async(_,d)=>await d.AcceptAsync();
        async Task Click(string sel)=>await page.Locator(sel).First.ClickAsync();
        async Task Wait(string sel){try{await page.Locator(sel).First.WaitForAsync();}catch{report("Waiting for "+sel);throw;}}
        async Task Screen(string name){
            await page.ScreenshotAsync(new(){Path=Path.Combine(root,name+".png")});
            Require(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth+1"),"Overflow on "+name);
        }
        try{
            await page.GotoAsync(mobile.Origin+"/");
            await Wait("#browser");await Click("#browser");
            await page.FillAsync("#code",mobile.Pairing);
            await Click("#pairForm button");
            await Wait("#home");await Screen("home");report("Paired at 390 x 844");
            await Click("#home [data-new]");
            await page.SelectOptionAsync("#newModel",LocalModel.Fast.Id);
            await Click("#create");
            await page.FillAsync("#prompt","Respond to this sample message.");
            await Click("#send");await Wait("#messages .message:not(.you):has-text('Done.')");
            report("Chat and response");
            await Click("#chat [data-new]");
            await page.SelectOptionAsync("#roots",phoneProjects.Keys.First());await Click("#create");
            await Wait("#thread:text('Workshop')");
            await Click("nav [data-tab=files]");await Click("#tree :text('src')");await Click("#tree :text('lib.rs')");await Wait("#source:text('42')");
            await Screen("files");report("Shared project and source viewer");
            await Click("nav [data-tab=runs]");await Click("#auto");await Click("#cargo");
            await Wait("#buildStatus:text('Cargo.toml')");await Click("#build");await Wait("#result:text('passed')");
            Require(current.AutoRepairBuild,"Missing auto-repair option");report("Offline Rust check");
            SetBusy(true);requestStreaming=true;
            var approval=ReviewToolAtComposer(UtilityWindow("Check",480,300),new ToolProposal("editor","{\"path\":\"src/lib.rs\",\"old_text\":\"42\",\"new_text\":\"43\"}"),CancellationToken.None);
            await Wait("#reviewBar");var nonce=phoneReview!.Id;await Click("#reviewBar");await Screen("approval");await Click("#allow");
            Require(await approval.WaitAsync(TimeSpan.FromSeconds(5))==ToolApproval.Once,"No decision");
            try{PhoneRequest(new JsonObject{["op"]="review",["id"]=nonce,["choice"]="yes"});throw new IOException("Approval replay");}catch(PhoneError){}
            var second=ReviewToolAtComposer(UtilityWindow("Check2",480,300),new ToolProposal("editor","{}"),CancellationToken.None);
            await Wait("#reviewBar");await Click("#reviewBar");await Click("#deny");
            Require(await second.WaitAsync(TimeSpan.FromSeconds(5))==ToolApproval.Decline,"Decline failed");
            requestStreaming=false;SetBusy(false);report("One-time approvals, stale decision blocked, decline");
            await Click("nav [data-tab=writer]");await Wait("#saved:text('off')");
            await page.FillAsync("#pad","This is a test manuscript.");await Click("#savePad");
            await Wait("#saved:text('Synced')");Require(new WriterStudioStore(root).ReadPad()?.Text=="This is a test manuscript.","Writer sync");
            await Screen("writer");report("Writer's Space recovery");
            await Click("nav [data-tab=chat]");await page.FillAsync("#prompt","Explain this folder.");await Click("#queue");
            await Click("#jobs button");await Wait("#queueInfo:text('0 waiting')");report("Queue and removal");
            using(var stopper=new CancellationTokenSource()){
                cancellation=stopper;SetBusy(true);requestStreaming=true;queueEnabled=true;
                await Wait("#stop");await Click("#stop");
                await Task.Delay(350);
                Require(stopper.IsCancellationRequested&&!queueEnabled,"Emergency stop failed");
                cancellation=null;requestStreaming=false;SetBusy(false);report("Emergency stop + queue paused");
            }
            await Click("nav [data-tab=system]");await Screen("system");
            await page.SetViewportSizeAsync(320,680);await Screen("small");report("System and small-screen layout");
            await Click("nav [data-tab=home]");await Click("#home [data-new]");await page.SelectOptionAsync("#roots","");await Click("#create");
            await page.FillAsync("#prompt","Test the queue.");await Click("#queue");await Click("#toggleQueue");
            await Wait("#queueInfo:has-text('0 waiting')");
            for(int i=0;i<50&&PhoneBusy;i++)await Task.Delay(200);
            Require(!PhoneBusy&&current.Messages.LastOrDefault()?.Text.Contains("42")==true,"Queue did not run");
            report("Queued local response");
            mobile.SaveFolders(phoneProjects.Values);
            async Task Restart(){
                await mobile!.DisposeAsync();await Task.Delay(1300);
                mobile=await MobileServer.Start(PhoneRequest,PhoneInfo,store.Root);await Task.Delay(1750);
            }
            await Restart();await page.ReloadAsync();await Wait("#home");
            Require(mobile.Paired&&mobile.Folders.Contains(src),"Saved trust or shared folders lost");
            report("Restored trusted web client and selected project after restart");
            mobile.Issue();
            var pocket=await browser.NewPageAsync(new(){UserAgent="Mozilla/5.0 LocalDeskPocket/2.2.1",ViewportSize=new(){Width=390,Height=760}});
            pocket.SetDefaultTimeout(9500);
            await pocket.GotoAsync(mobile.Origin+"/");await pocket.FillAsync("#code",mobile.Pairing);
            await pocket.ClickAsync("#pairForm button");await pocket.WaitForSelectorAsync("#home");
            await page.ReloadAsync();await Wait("#home");
            Require(mobile.ClientList.Contains("Pocket")&&mobile.ClientList.Contains("Home Screen"),"Missing paired client");
            report("Two independent apps connected");
            await Click("nav [data-tab=system]");await Click("#disconnect");await Wait("#pair");
            Require(mobile.ClientList=="Pocket","Individual revocation failed");
            await Restart();await pocket.ReloadAsync();await pocket.WaitForSelectorAsync("#home");await page.ReloadAsync();await Wait("#pair");
            report("Native user agent cookie survived restart and web session stayed revoked");
            mobile.ForgetAll();await Restart();await pocket.ReloadAsync();await pocket.WaitForSelectorAsync("#pair");
            Require(!mobile.Paired&&mobile.Folders.Length==0,"Revocation failed");report("Forget all survived restart");
        }catch{
            await page.ScreenshotAsync(new(){Path=Path.Combine(root,"failure.png")});throw;
        }
    }
}
