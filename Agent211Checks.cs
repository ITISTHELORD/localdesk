using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalDesk;

// Isolated integration suite. No live model or existing project is used.
internal static class Agent211Checks
{
    static void Require(bool ok,string detail){if(!ok)throw new IOException(detail);}
    static object Call(string id,string name,object input)=>new{id,type="function",function=new{name,arguments=JsonSerializer.Serialize(input)}};
    static string Results(string[] queries,bool found=false)=>JsonSerializer.Serialize(queries.Select(query=>new{query,result=found?"src/lib.rs 1 value":"No results found for pattern: "+query+"\nSearched 43 files.",success=true}));
    static void Guard(string root,Action<string> log){
        string path=Path.Combine(root,"replay.json");
        var samples=File.Exists(path)?JsonSerializer.Deserialize<string[][]>(File.ReadAllText(path))!:Enumerable.Range(0,47).Select(i=>new[]{"a_"+i,"b_"+i}).ToArray();
        var meter=new ProjectRunMonitor();
        var history=new JsonArray();
        void Add(string id,string[] queries){
            history.Add(JsonSerializer.SerializeToNode(new{role="assistant",tool_calls=new[]{Call(id,"search_codebase",new{queries})}}));
            history.Add(JsonSerializer.SerializeToNode(new{role="tool",tool_call_id=id,content=Results(queries)}));
        }
        Add("old",["past"]);meter.Observe(history,true);
        for(int i=0;i<samples.Length;i++){
            Add("s"+i,samples[i]);meter.Observe(history);meter.Observe(history);
            if(i<3)Require(meter.Reason==null,"Premature stop");
        }
        Require(meter.Calls==4 && meter.Reason!=null,"Missing four-search pause: "+meter.Label);
        log($"Replay stopped on search {meter.Calls} of {samples.Length}. Old history and duplicate snapshots ignored.");
        meter=new();
        for(int i=0;i<3;i++)meter.Record("search_codebase",null,Results(["a"+i]));
        meter.Record("search_codebase",null,Results(["found"],true));
        meter.Record("search_codebase",null,Results(["last"]));
        Require(meter.Reason==null,"Successful search did not reset the streak");
        meter=new();
        for(int i=0;i<6;i++)meter.Record("search_codebase",null,Results(["a","b","c","d"+i],true));
        Require(meter.Reason?.Contains("recurring")==true,"Near duplicate queries not detected");
        log("Success reset and overlapping query checks passed.");
    }
    sealed class NativeStub(string root):HttpMessageHandler {
        int n;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            var obj=JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!;
            Require(req.RequestUri!.IsLoopback && req.Headers.Authorization?.Scheme=="Bearer" && obj["tools"]!.AsArray().Count>=6,"Native tool request incomplete");
            var list=obj["messages"]!.AsArray();
            Require(list[1]!["content"]!.ToString().Contains("E0308"),"Compiler diagnostic missing");
            n++;
            if(n==3)File.WriteAllText(Path.Combine(root,"qwen-example.json"),obj.ToJsonString());
            object msg=n switch{
                1=>new{role="assistant",tool_calls=new[]{Call("read","read_file",new{path="src/lib.rs"})}},
                2=>new{role="assistant",tool_calls=new[]{Call("edit","editor",new{path="src/lib.rs",old_text="\"bad\"",new_text="42"})}},
                _=>new{role="assistant",content="Ready to check."}
            };
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{choices=new[]{new{message=msg,finish_reason=n<3?"tool_calls":"stop"}}}))};
        }
    }
    static async Task Rust(string root,string dir,Action<string> log,CancellationToken ct){
        var manifest=Path.Combine(dir,"Cargo.toml");
        File.WriteAllText(manifest,"[workspace]\n\n[package]\nname=\"ldprobe\"\nversion=\"0.1.0\"\nedition=\"2021\"\n");
        File.WriteAllText(Path.Combine(dir,"Cargo.lock"),"version = 4\n\n[[package]]\nname = \"ldprobe\"\nversion = \"0.1.0\"\n");
        Directory.CreateDirectory(Path.Combine(dir,"src"));
        Directory.CreateDirectory(Path.Combine(dir,"target","generated"));
        string file=Path.Combine(dir,"src","lib.rs");
        File.WriteAllText(file,"pub fn value() -> u32 { \"bad\" }\n");
        var baseline=new ProjectEvidence(dir,root,[]);
        File.WriteAllText(Path.Combine(dir,"target","generated","fake.rs"),"test");
        var bad=await ProjectEvidence.Build(manifest,dir,Path.Combine(root,"bad.log"),ct);
        var errors=await Verification.Errors(bad.LogPath,ct);
        Require(bad.ExitCode!=0&&errors.Contains("E0308")&&errors.Contains("lib.rs:1"),"Wrong initial diagnostics: "+errors);
        log("Offline Cargo found E0308 with filename and line.");
        using var client=new HttpClient(new NativeStub(root)){BaseAddress=new Uri("http://127.0.0.1:1234")};
        client.DefaultRequestHeaders.Authorization=new("Bearer","fixture");
        var meter=new ProjectRunMonitor();
        int approvals=0;
        var gate=new ToolReviewGate((p,t)=>{approvals++;return Task.FromResult(p.Name=="editor");});
        var result=await BasaltNativeTools.Run(dir,"Repair the type mismatch.\n"+errors,true,QwenProjectSession.Context,
            (m,t,c)=>QwenProjectSession.Query(client,m,t,true,c),(p,c)=>gate.Allow([p],c),_=>{},ct,meter);
        Require(result=="Ready to check."&&approvals==1&&meter.Calls==2&&File.ReadAllText(file).Contains("42"),"Unverified editor: "+meter.Label);
        var ok=await ProjectEvidence.Build(manifest,dir,Path.Combine(root,"ok.log"),ct);
        var changes=baseline.Finish();
        Require(ok.ExitCode==0&&changes.Count==1&&changes[0].Path.EndsWith("lib.rs"),"Cargo or tracked files failed: "+ok.ExitCode+" "+string.Join(",",changes.Select(x=>x.Path)));
        log("Scripted Qwen4 reply, single editor approval, Cargo recheck passed. Only lib.rs changed outside target. "+meter.Label);
    }
    sealed class ClineStub(string root):HttpMessageHandler {
        int n;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            if(req.RequestUri!.AbsolutePath!="/v1/chat/completions")return new(HttpStatusCode.OK){Content=new StringContent("{}")};
            int k=Interlocked.Increment(ref n);
            var body=JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!;
            File.WriteAllText(Path.Combine(root,"request-"+k+".json"),body.ToJsonString());
            string Chunk(object delta,string? finish=null)=>"data: "+JsonSerializer.Serialize(new{
                id="fixture-"+k,@object="chat.completion.chunk",model=LocalModel.Fast.Id,created=1,
                choices=new[]{new{index=0,delta,finish_reason=finish}}})+"\n\n";
            var call=JsonSerializer.SerializeToNode(Call("search-"+k,"search_codebase",new{queries=new[]{"impossible_abc_"+k,"impossible_xyz_"+k}}))!.AsObject();
            call["index"]=0;
            string stream=Chunk(new{role="assistant"})+(k<7?Chunk(new{tool_calls=new[]{call}}):Chunk(new{content="End fixture."}))+Chunk(new{},k<7?"tool_calls":"stop")+"data: [DONE]\n\n";
            return new(HttpStatusCode.OK){Content=new StringContent(stream,Encoding.UTF8,"text/event-stream")};
        }
    }
    static async Task Cline(string root,Action<string> log,CancellationToken ct){
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        var dir=Directory.CreateDirectory(Path.Combine(root,"small")).FullName;
        File.WriteAllText(Path.Combine(dir,"sample.cs"),"class Small {}");
        var chat=new Conversation{Model=LocalModel.Fast.Id,Mode="agent",Project=dir,ContextTokens=16384,OutputTokens=4096};
        var client=new OllamaClient(new ClineStub(root));
        using var bridge=new LocalBridge(client){ActiveCancellation=limit.Token,ReviewGate=new ToolReviewGate((p,t)=>Task.FromResult(p.Name=="search_codebase"))};
        using var agent=new AgentClient();
        var meter=new ProjectRunMonitor();
        bool first=true;
        bridge.ObserveProjectHistory=history=>{
            meter.Observe(history,first);first=false;
            log("Cline observed "+meter.Label);
            if(meter.Reason!=null)limit.Cancel();
        };
        await agent.Start(chat,bridge,Path.Combine(root,"state"),limit.Token);
        try{await agent.Send("Search this scratch project for markers. Never change files.",limit.Token);}
        catch(OperationCanceledException)when(meter.Reason!=null){}
        Require(meter.Calls==4&&meter.Reason!=null,"Cline failed: "+meter.Label);
        log("Bundled Cline + scripted model stopped at four empty calls.");
    }
    public static async Task Run(string sandbox){
        string root=Directory.CreateDirectory(Path.Combine(sandbox,Guid.NewGuid().ToString("N"))).FullName;
        void Log(string s)=>File.AppendAllText(Path.Combine(root,"test.log"),s+Environment.NewLine);
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        Guard(sandbox,Log);
        await AgentStallChecks.Run();
        ProjectEvidenceChecks.Run(root);
        await BasaltNativeTools.Check(root,limit.Token);
        Log("Baseline agent, evidence and tool checks passed.");
        var rust=Directory.CreateDirectory(Path.Combine(root,"rust")).FullName;
        await Rust(root,rust,Log,limit.Token);
        await Cline(root,Log,limit.Token);
        Log("PASS");
    }
}
