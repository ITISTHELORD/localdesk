
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
namespace LocalDesk;
public sealed partial class MainWindow
{
    internal static MainWindow CreateWritersSpaceCheck(string directory,IClassicDesktopStyleApplicationLifetime app)
    {
        Directory.CreateDirectory(directory);
        var root=Path.Combine(directory,"isolated-"+Guid.NewGuid().ToString("N"));
        var projectA=Path.Combine(directory,"project-a");
        var projectB=Path.Combine(directory,"project-b");
        Directory.CreateDirectory(projectA);Directory.CreateDirectory(projectB);
        string manuscript=Path.Combine(projectA,"Chapter 01.txt");
        File.WriteAllText(manuscript,"private material must not auto-attach");
        var oldBytes=File.ReadAllBytes(manuscript);
        var data=new ChatStore(root);
        new DeskSettings{WorkingFolder=root,StartInAgent=false,RunNotifications=false,DefaultEffortMode="Intelligent",AutoRouteNewChats=true,AutomaticModelHandoff=true}.Save(root);
        
        var api=new WriterFixtureApi();
        var w=new MainWindow(true,new OllamaClient(api),data){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        var report=Path.Combine(directory,"result.txt");
        w.Opened+=async(_,_)=>{
            try
            {
                const string style="gemma4-styletune:12b-q5km";
                await w.RefreshModels();api.Requests.Clear(); var settings=File.ReadAllBytes(Path.Combine(root,"settings.json"));
                var orig=w.current;
                w.input.Text="Existing chat draft stays here";
                var oldModel=orig.Model;
                var beforeCount=data.Chats.Count;
                await w.ShowWriterWorkspace();
                var page=w.writerPage ?? throw new Exception("Writer page missing");
                if(!w.writerHost.IsVisible||w.chatSurface.IsVisible||w.OwnedWindows.Any())throw new Exception("Writing did not open inside the main window");
                var rows=page.Guide.ItemsSource!.OfType<ListBoxItem>().ToArray();
                if(rows.Length!=6||rows.Count(r=>r.IsEnabled)!=5||rows.All(r=>((WriterWorkspace.Model)r.Tag!).Id!=style))
                    throw new Exception("Guide did not distinguish the installed and missing models");
                page.Exercise.SelectedIndex=3;
                if((page.Guide.SelectedItem as ListBoxItem)?.Tag is not WriterWorkspace.Model { Id:style })
                    throw new Exception("Revise prose did not suggest StyleTune");
                page.Folder.Text=projectA;
                page.Brief.Text="Preserve the lighthouse detail. TEST_EXCERPT";
                page.FocusMode.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                if(!Equals(page.FocusMode.Content,"Exit focus mode")||page.Brief.Text?.Length==0)throw new Exception("Focus mode lost the editor");
                page.FocusMode.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                w.ReturnToChat();
                await w.ShowWriterWorkspace();
                if(page.Brief.Text!="Preserve the lighthouse detail. TEST_EXCERPT" || w.input.Text!="Existing chat draft stays here" || !page.Stage.IsEnabled)
                    throw new Exception("Navigation lost the brief, original chat, or staging state");
                if(!api.Requests.SequenceEqual(new[]{"/api/tags"}))throw new Exception("Unexpected model calls opening/reopening the desk");
                api.Requests.Clear();
                w.UpdateLayout();
                foreach(int width in new[]{1440,1080}) {
                    w.Width=width; w.Height=width==1440?900:650;
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(()=>{},Avalonia.Threading.DispatcherPriority.Background);
                    w.UpdateLayout();
                    using var shot=new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize((int)w.ClientSize.Width,(int)w.ClientSize.Height));
                    shot.Render((Avalonia.Visual)w.Content!);shot.Save(Path.Combine(directory,"writer-"+width+".png"),new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                    if(page.Brief.Bounds.Width<450||page.GuideControlOpen)throw new Exception($"Editor layout {width}: {page.Brief.Bounds.Width}, guide={page.GuideControlOpen}");
                }
                page.Stage.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                if(w.writerHost.IsVisible||!w.chatSurface.IsVisible)throw new Exception("Staging failed to return to chat");
                var chat=w.current;
                if(api.Requests.Count!=0||data.Chats.Count!=beforeCount+1||chat.Mode!="chat"||chat.Model!=style||chat.WriterModel!=style||chat.WriterScope!=projectA||chat.AutoRoute||chat.PreferBasalt||chat.Messages.Count!=0||orig.Model!=oldModel||orig.Draft!="Existing chat draft stays here"||w.queueDraft!.IsEnabled)
                    throw new Exception("Opening/staging changed prior chat, triggered backend or omitted writer constraints.");
                if(new ChatStore(root).Chats.All(x=>x.Id!=chat.Id||!x.Draft.Contains("TEST_EXCERPT")||!WriterWorkspace.Matches(x,projectA)||WriterWorkspace.Matches(x,projectB)))
                    throw new Exception("Durable draft or scope separation not proven.");
                File.WriteAllText(report,"PASS main-window editor, scoped model guide, catalog-only access while opening, separate persisted draft and original chat retained.\n");
                chat.Model=LocalModel.Fast.Id;
                await w.Send();
                if(api.Requests.Count!=0||chat.Messages.Count!=0||!w.status.Text!.Contains("locked"))throw new Exception("Mismatched model was not blocked");
                chat.Model=style;
                await w.Send();
                var actual=api.Chat ?? throw new Exception("No ordinary chat streaming request. "+w.status.Text);
                if(actual["model"]?.ToString()!=OllamaClient.RuntimeModel(style)||actual["think"]?.GetValue<bool>()!=false
                    ||!actual.ToJsonString().Contains("TEST_EXCERPT")||actual.ToJsonString().Contains("private material")||actual["tools"]!=null
                    ||chat.Messages.LastOrDefault(x=>x.Role=="assistant")?.Text!="WRITER_OK")
                    throw new Exception("Selected model, isolated no-tool prompt or streaming token not verified.");
                if(!File.ReadAllBytes(manuscript).SequenceEqual(oldBytes)||!File.ReadAllBytes(Path.Combine(root,"settings.json")).SequenceEqual(settings))
                    throw new Exception("Manuscript or global settings changed.");
                File.AppendAllText(report,"PASS actual Send through simulated local Ollama transport: exact selected runtime alias, text only, thinking off, no tools or automatic source reads; simulated reply streamed and manuscript/global defaults unchanged.\n");
                string alias=OllamaClient.RuntimeModel(style);
                api.Resident=alias;api.Requests.Clear();api.Released.Clear();
                w.loadedModel=null;
                w.unloadButton!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                for(int i=0;i<100&&w.busy;i++)await Task.Delay(20);
                if(api.Resident!=null||!api.Released.SequenceEqual(new[]{alias})||!w.manualUnload||!w.status.Text!.Contains("2.0 GiB")||
                    !api.Requests.SequenceEqual(new[]{"/api/ps","/api/generate","/api/ps"}))throw new Exception("Unverified or misdirected unload: "+w.status.Text);
                if(w.current.Model!=style||w.current.Id!=chat.Id)throw new Exception("Unloading changed the writing chat");
                string idle=await w.UnloadModel();
                if(!idle.Contains("No matching LocalDesk")||api.Released.Count!=1)throw new Exception("Repeat unload touched another resident");
                w.SetBusy(true); await w.UnloadModel(); w.SetBusy(false);
                if(api.Released.Count!=1)throw new Exception("Busy unload was not blocked");
                api.BadStatus=true;
                if(!(await w.UnloadModel()).Contains("Could not confirm"))throw new Exception("Malformed status reported success");
                api.BadStatus=false; api.Resident=alias;api.RefuseRelease=true;
                if(!(await w.UnloadModel()).Contains("still lists"))throw new Exception("Unconfirmed unload reported success");
                File.AppendAllText(report,"PASS embedded navigation and draft retention, model guide and task matching, compact and full widths, catalog reuse, busy guard, stale-cache unload, verified residency, measured allocation, repeat unload, failure responses and unrelated-model isolation.\n");
                api.RefuseRelease=false;api.Resident=null;api.Studio=true;
                await w.ShowWriterWorkspace();
                await page.CheckStudio(api,directory);
                await w.CheckComposerApproval();
                File.AppendAllText(report,"PASS selected-span review, accept, undo, discard, critique, stale edit guard, sequential comparison, sampled memory, measured speed, task-specific vote, recovery opt-in/reopen/disable, composer progress, approval and cancellation.\n");
                app.Shutdown(0);
            }catch(Exception e){File.AppendAllText(report,"FAIL "+e);app.Shutdown(1);}
        };
        return w;
    }
    internal static MainWindow CreateUnloadLiveCheck(string directory,int port,IClassicDesktopStyleApplicationLifetime app)
    {
        if(port<1024 || port>65535 || port==11434)throw new ArgumentException("Use an isolated test server.");
        Directory.CreateDirectory(directory);
        const string model="qwen3-embedding:0.6b";
        var root=Path.Combine(directory,"isolated-"+Guid.NewGuid().ToString("N"));
        var data=new ChatStore(root);
        new DeskSettings {ServerOrigin=$"http://127.0.0.1:{port}",WorkingFolder=root,StartInAgent=false,RunNotifications=false}.Save(root);
        var w=new MainWindow(true,new OllamaClient(),data){ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        var report=Path.Combine(directory,"live-unload.txt");
        w.Opened+=async(_,_)=>{
            try{
                await w.RefreshModels();
                string alias=OllamaClient.RuntimeModel(model);
                using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(90));
                if(!w.installedModels.Any(m=>m.Id==model)||await ResourceReader.Residents(w.ollama.Http,ct.Token) is not {Count:0})
                    throw new Exception("Test needs an idle, isolated model catalog.");
                w.current.Model=model;
                using var warm=await w.ollama.Post("/api/embed",new{model=alias,input="Release test",keep_alive="2m",options=new{num_gpu=0,num_ctx=512}},ct.Token);
                await OllamaClient.Check(warm,ct.Token);
                var resident=(await ResourceReader.Residents(w.ollama.Http,ct.Token))?.Single();
                if(resident?.Name!=alias||resident.Bytes<=0)throw new Exception("Allocation not confirmed.");
                await w.ReadResidency();
                if(!w.residencyText.Text!.Contains("Ollama")||!w.residencyText.Text.Contains("GiB"))throw new Exception("Resident model allocation not visible beside Unload");
                w.unloadButton!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                while(w.busy)await Task.Delay(50,ct.Token);
                if(w.status.Text?.Contains("unloaded.")!=true || await ResourceReader.Residents(w.ollama.Http,ct.Token) is not {Count:0})
                    throw new Exception("Live button did not release the allocation: "+w.status.Text);
                await w.ReadResidency();
                if(!w.residencyText.Text!.Contains("Unloaded"))throw new Exception("Confirmed unload not visible in sidebar");
                File.WriteAllText(report,$"PASS sidebar residency and confirmed release; real Ollama CPU model, {resident.Name}, {resident.Bytes:N0} allocated bytes before button, zero resident models after. {w.status.Text}");
                app.Shutdown(0);
            }catch(Exception e){File.WriteAllText(report,"FAIL "+e);app.Shutdown(1);}
        };
        return w;
    }

    sealed class WriterFixtureApi:HttpMessageHandler
    {
        internal readonly List<string> Requests=[];
        internal JsonObject? Chat;
        internal string? Resident;
        internal bool RefuseRelease;
        internal bool BadStatus,Studio,FailNext,PostReleaseCheck;
        internal Queue<string> WarmFixtures=[];
        internal List<string> Passages=[];
        internal List<string> Sequence=[];
        internal List<string> Released=[];
        readonly string[] ids=[..WriterWorkspace.Models.SkipLast(1).Select(m=>m.Id),LocalModel.Fast.Id,"mistral-small32:24b-iq4xs","astrea-r8-9b:q5km"];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            var route=req.RequestUri!.AbsolutePath;Requests.Add(route);
            string body="{}";
            if(route=="/api/tags")body=System.Text.Json.JsonSerializer.Serialize(new{models=ids.Select((x,i)=>new{name=x,digest=i.ToString()})});
            else if(route=="/api/show")body="""{"capabilities":["completion"]}""";
            else if(route=="/api/ps"){
                var rows=new List<object>();if(!Studio)rows.Add(new{name="someone-elses-model",size=500L});
                if(Studio&&Resident==null&&!PostReleaseCheck&&WarmFixtures.TryDequeue(out var warmed))Resident=warmed;
                PostReleaseCheck=false;
                if(Resident!=null)rows.Add(new{name=Resident,size=2147483648L,size_vram=1073741824L,context_length=8192});
                body=BadStatus?"{}":System.Text.Json.JsonSerializer.Serialize(new{models=rows});
            }else if(route=="/api/generate"){
                var request=JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct));
                if(request?["keep_alive"]?.ToString()=="0"){
                    Released.Add(request["model"]!.ToString());
                    if(!RefuseRelease)Resident=null;
                    if(Studio){Sequence.Add("release");PostReleaseCheck=true;}
                }else if(Studio){Resident=request?["model"]?.ToString();Sequence.Add("load");}
            }
            else if(route=="/api/chat")
            {
                Chat=JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!.AsObject();
                if(Studio){
                    Passages.Add(Chat["messages"]![1]!["content"]!.ToString());
                    Sequence.Add("write");
                    body=System.Text.Json.JsonSerializer.Serialize(new{message=new{content="The lamp burned."},done=true,done_reason=FailNext?"length":"stop",eval_count=48,eval_duration=2000000000L});
                    FailNext=false;
                    return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/json")};
                }
                body="{\"message\":{\"content\":\"WRITER_OK\"},\"done\":false}\n{\"done\":true,\"done_reason\":\"stop\",\"eval_count\":3,\"eval_duration\":100000000,\"prompt_eval_count\":40,\"prompt_eval_duration\":100000000}\n";
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/json")};
        }
    }
}
