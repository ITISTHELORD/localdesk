using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace LocalDesk;
internal static class AdaptiveChecks
{
    sealed class ColdWorker : HttpMessageHandler {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>
            Task.FromResult(new HttpResponseMessage(++Calls==1?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK));
    }
    sealed class Samples : HttpMessageHandler
    {
        internal readonly List<JsonNode> Requests=[];
        internal int Count=20;
        internal Queue<string> Streams=new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            var node=JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!;
            Requests.Add(node);
            var text=req.RequestUri!.AbsolutePath switch {
                "/v1/messages/count_tokens"=>new JsonObject{["input_tokens"]=Count}.ToJsonString(),
                "/v1/chat/completions"=>Streams.Dequeue(),
                _=>throw new IOException("Unexpected endpoint")};
            return new(HttpStatusCode.OK){Content=new StringContent(text,Encoding.UTF8,"application/json")};
        }
    }
    static string Response(string text,string finish="stop",bool done=true){
        var json=System.Text.Json.JsonSerializer.Serialize(new {choices=new[]{new {delta=new {content=text},finish_reason=finish}}});
        return "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"hidden\"}}]}\n\ndata: "+json+"\n\n"+(done?"data: [DONE]\n\n":"");
    }
    internal static async Task Run(string root){
        Directory.CreateDirectory(root);
        var report=Path.Combine(root,"adaptive-checks.txt");
        Check(Qwen4Preset.MediaIdle("0","0",false)&&Qwen4Preset.MediaIdle("0","2",true)&&
              !Qwen4Preset.MediaIdle("0","1",false)&&!Qwen4Preset.MediaIdle("0","3",true)&&
              !Qwen4Preset.MediaIdle("1","0",true)&&!Qwen4Preset.MediaIdle("0","N/A",true),
              "allow light browser decoding in projects only, block encoding and unknown telemetry");
        void Check(bool ok,string message){
            if(!ok)throw new IOException("Adaptive check failed "+message);
            File.AppendAllText(report,"PASS "+message+"\n");
        }
        var cold=new ColdWorker();
        using(var testClient=new HttpClient(cold){BaseAddress=new Uri("http://127.0.0.1/")}){
            testClient.DefaultRequestHeaders.Authorization=new("Bearer","synthetic");
            using var coldReply=await ProjectRuntime24.Complete(testClient,new(),CancellationToken.None);
            Check(cold.Calls==2&&coldReply.IsSuccessStatusCode,"recover a cold local worker before dispatch");
        }
        var c=new Conversation{OutputTokens=8192,EffortMode="Intelligent",EscalateChat=true};
        var s=new Samples();
        var client=new OllamaClient(s);
        client.SetCompatibilityForChecks(true,true);
        client.Http.DefaultRequestHeaders.Authorization=new("Bearer","synthetic");
        var origin=client.Http.BaseAddress!;
        var ct=CancellationToken.None;
        Task<BasaltDraft> Draft(string input,bool files=false,int size=16384)=>client.PrepareQwen4Basalt(origin,c,input,files,size,ct);
        Check(LocalEffort.Score("Translate the letter into Welsh")<0&&LocalEffort.Score("Why did my import hang")>=0,"embedded classifier");
        var quick=await Draft("Translate the letter into Welsh");
        var hard=await Draft("Calculate 142 times 4");
        Check(quick.Output==4096&&quick.Reasoning==160&&hard.Reasoning==960,"adaptive output and reasoning caps");
        Check(s.Requests.Last()["output_config"]?["effort"]?.ToString()=="high","tokenizer and model effort match");
        Check((await Draft("basic",false,4096)) is {Output:800,Reasoning:0},"4K direct preset unchanged");
        c.EffortMode="Fast";Check((await Draft("calculate")).Reasoning==0,"fast override");
        c.EffortMode="Manual";Check((await Draft("calculate")).Reasoning==0,"manual override");
        c.EffortMode="Thorough";Check((await Draft("hello")).Reasoning==1792,"thorough override");
        c.EffortMode="Intelligent";
        for(int i=0;i<24;i++){
            c.Messages.Add(new(){Text="request "+i});
            c.Messages.Add(new(){Role="assistant",Text="answer "+i,Successful=i!=21});
        }
        var follow=await Draft("Continue");
        Check(follow.Messages.Length==41&&follow.Messages[0].Content=="request 3"&&follow.Messages[^2].Content=="answer 23"&&!follow.Messages.Any(m=>m.Content.EndsWith(" 21")),"keep twenty valid turns, skip failed exchange");
        var selections=Enumerable.Range(1,8).Select(i=>new QwenExcerpt($"f{i}.txt",1,1,$"entry {i}")).ToArray();
        var data=QwenExcerptReader.Request("Read the names",selections,true,Qwen4BasaltPreset.PreviewBytes(16384));
        var attached=await Draft(data,true);
        Check(attached.Messages.Length==2&&attached.Messages[0].Role=="system"&&attached.Messages[^1].Content.Contains("entry 8"),"eight files without replaying unrelated messages");
        c.Messages[^1].EvidenceNote="Attached files · sample";
        Check((await Draft("Follow-up")).Messages.Length==1,"prior private file boundary");
        c.Messages.Clear();
        s.Count=14000;
        Check((await Draft("Large paste")) is {Fits:true,Output:2352},"recover room from output reserve");
        s.Count=16120;
        Check(!(await Draft("Oversize")).Fits,"oversize inputs blocked without clipping");
        s.Count=100;
        var answer=new StringBuilder();s.Requests.Clear();
        s.Streams.Enqueue(Response("","length"));s.Streams.Enqueue(Response("568"));
        await client.Qwen4BasaltChat(origin,hard,t=>answer.Append(t),ct);
        Check(answer.ToString()=="568"&&s.Requests.Count==3&&s.Requests[0]["reasoning_effort"]!.ToString()=="high"&&s.Requests[2]["reasoning_effort"]!.ToString()=="off","one recounted direct retry after empty stream");
        s.Requests.Clear();s.Streams.Enqueue(Response("partial","length"));answer.Clear();
        bool failed=false;
        try{await client.Qwen4BasaltChat(origin,hard,t=>answer.Append(t),ct);}catch(IOException){failed=true;}
        Check(failed&&s.Requests.Count==1&&answer.ToString()=="partial","visible truncation flagged without replay");
        s.Requests.Clear();s.Streams.Enqueue(Response("","stop",false));failed=false;
        try{await client.Qwen4BasaltChat(origin,hard,t=>answer.Append(t),ct);}catch(Exception){failed=true;}
        Check(failed&&s.Requests.Count==1,"disconnect never replays automatically");
        s.Requests.Clear();s.Streams.Enqueue(Response("","length"));failed=false;
        try{await client.Qwen4BasaltChat(origin,hard with{AllowRetry=false},t=>answer.Append(t),ct);}catch(IOException){failed=true;}
        Check(failed&&s.Requests.Count==1,"respect disabled retry preference");
        s.Requests.Clear();failed=false;
        try{await client.Qwen4BasaltChat(new Uri("http://127.0.0.1:1234"),hard,t=>{},ct);}catch(IOException){failed=true;}
        Check(failed&&s.Requests.Count==0,"no forwarding to a different endpoint");
        await AdaptiveIntelligence.Check(ct);
        AutoRouting.Check();SmartInference.Check();FocusChecks.Run();
        Check(true,"existing routing, project history and inference fixtures");
        Check(!LocalEffort.IsLocalTextTag("qwen3-embedding:0.6b")&&!LocalEffort.IsLocalTextTag("example:cloud")&&LocalEffort.IsLocalTextTag("qwen3.5:9b-q5km"),"exclude embedding and cloud tags from automatic selection");
        Check(AdaptiveRunLimits.Choose(32768,8192,"How many boxes remain?",false)==(16384,4096),"ordinary reasoning receives adequate first-turn budget");
    }
}