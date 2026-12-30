using System.Net;
using System.Text;
using System.Text.Json;
namespace LocalDesk;
internal static class PerformanceChecks
{
    sealed class WarmHandler : HttpMessageHandler
    {
        internal int Create,Load;
        readonly string runtime=OllamaClient.RuntimeModel(LocalModel.Fast.Id);
        internal string Digest="source-1";
        internal bool Resident=true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            var route=req.RequestUri!.AbsolutePath;
            object result=route switch{
                "/api/tags"=>new{models=new[]{new{name=LocalModel.Fast.Id,digest=Digest},new{name=runtime,digest="alias-1"}}},
                "/api/ps"=>new{models=Resident?new[]{new{name=runtime,size=1L<<30,size_vram=1L<<30,context_length=8192}}:[]},
                _=>new{status="success"}
            };
            if(route=="/api/create")Create++;
            if(route=="/api/generate")Load++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(result),Encoding.UTF8,"application/json")});
        }
    }
    sealed class PartialTool : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            =>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("data: "+"""{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"name":"editor","arguments":"{}"}}]}}]}"""+ "\n\n",Encoding.UTF8,"text/event-stream")});
    }
    internal static async Task Run(string root,CancellationToken ct)
    {
        var path=Path.Combine(root,"performance-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);
        var h=new WarmHandler();var first=new OllamaClient(h){RuntimeCacheRoot=path};await first.Load(LocalModel.Fast.Id,ct,8192);
        if(h.Create!=1)throw new Exception("Initial alias create failed.");
        int load=h.Load;
        var second=new OllamaClient(h){RuntimeCacheRoot=path};await second.Load(LocalModel.Fast.Id,ct,8192);
        if(h.Create!=1||h.Load!=load)throw new Exception("Persistent warm alias cache failed.");
        h.Resident=false;await second.Load(LocalModel.Fast.Id,ct,8192);
        if(h.Create!=1||h.Load!=load+1)throw new Exception("Cold alias preload failed.");
        h.Digest="changed-source";await second.Load(LocalModel.Fast.Id,ct,8192);
        if(h.Create!=2)throw new Exception("Stale alias reused after source change.");
        int reviewed=0;
        using var bridge=new LocalBridge(new OllamaClient(new PartialTool())){ActiveCancellation=ct,ReviewGate=new ToolReviewGate((_,_)=>{reviewed++;return Task.FromResult(true);})};
        using var http=new HttpClient();string text="";
        try{using var response=await http.PostAsync(bridge.BaseUrl+"/chat/completions",new StringContent("""{"messages":[{"role":"user","content":"Test"}],"stream":true}""",Encoding.UTF8,"application/json"),ct);text=await response.Content.ReadAsStringAsync(ct);}catch(HttpRequestException){}
        if(reviewed!=0||text.Contains("tool_calls")||text.Contains("[DONE]"))throw new Exception("Truncated tool call reached the approval/execution path.");
    }
}
