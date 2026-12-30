using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
namespace LocalDesk;
// A temporary synthetic service. Never binds beyond loopback or touches user files.
internal sealed class McpLoopbackFixture: IAsyncDisposable
{
    readonly HttpListener listener=new();
    readonly CancellationTokenSource stop=new();
    readonly Task server;
    readonly string session=Guid.NewGuid().ToString("N");
    internal Uri Endpoint {get;}
    internal int Calls {get;private set;}
    internal McpLoopbackFixture(){
        using var socket=new TcpListener(IPAddress.Loopback,0);
        socket.Start();int port=((IPEndPoint)socket.LocalEndpoint).Port;socket.Stop();
        Endpoint=new Uri($"http://127.0.0.1:{port}/mcp/");
        listener.Prefixes.Add(Endpoint.AbsoluteUri);listener.Start();
        server=Serve();
    }
    async Task Serve(){
        while(!stop.IsCancellationRequested){
            HttpListenerContext ctx;
            try{ctx=await listener.GetContextAsync().WaitAsync(stop.Token);}
            catch(Exception e) when(stop.IsCancellationRequested&&(e is HttpListenerException or ObjectDisposedException or OperationCanceledException)){break;}
            try{
                if(ctx.Request.HttpMethod!="POST"||ctx.Request.ContentLength64 >32000){ctx.Response.StatusCode=400;continue;}
                using var reader=new StreamReader(ctx.Request.InputStream);
                var requestText=new StringBuilder();var chunk=new char[1024];int count;
                while((count=await reader.ReadAsync(chunk.AsMemory(),stop.Token))>0){requestText.Append(chunk,0,count);if(requestText.Length>32000)throw new IOException("Fixture request too large.");}
                var input=JsonNode.Parse(requestText.ToString())!;
                string method=input["method"]?.ToString()??"";
                if(method!="initialize"&&(ctx.Request.Headers["Mcp-Session-Id"]!=session||ctx.Request.Headers["MCP-Protocol-Version"]!="2025-06-18")){ctx.Response.StatusCode=400;continue;}
                ctx.Response.Headers.Add("Mcp-Session-Id",session);
                if(method=="notifications/initialized"){ctx.Response.StatusCode=202;continue;}
                JsonNode? result=null;bool sse=false;
                switch(method){
                    case "initialize":result=JsonNode.Parse("""{"protocolVersion":"2025-06-18","capabilities":{"tools":{}},"serverInfo":{"name":"LocalDesk synthetic fixture","version":"1"}}""");break;
                    case "tools/list":result=JsonNode.Parse("""{"tools":[{"name":"list_reports","description":"List available report IDs","annotations":{"readOnlyHint":true},"inputSchema":{"type":"object","properties":{},"additionalProperties":false}},{"name":"read_report","description":"Read a report by its exact ID","annotations":{"readOnlyHint":true},"inputSchema":{"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}}]}""");break;
                    case "tools/call":
                        Calls++;
                        var name=input["params"]?["name"]?.ToString();
                        var args=input["params"]?["arguments"] as JsonObject;
                        if(name=="list_reports"&&args?.Count==0){
                            result=JsonNode.Parse("""{"content":[{"type":"text","text":"Release report ID: release-42. Other report ID: unrelated-7."}],"isError":false}""");sse=true;
                        }else if(name=="read_report"&&args?.Count==1&&args["id"]?.ToString()=="release-42"){
                            result=JsonNode.Parse("""{"content":[{"type":"text","text":"The release was postponed until Friday."}],"isError":false}""");
                        }else result=JsonNode.Parse("""{"isError":true,"content":[{"type":"text","text":"Unexpected fixture arguments"}]}""");
                        break;
                }
                if(result==null){ctx.Response.StatusCode=400;continue;}
                var body=new JsonObject{["jsonrpc"]="2.0",["id"]=input["id"]?.DeepClone(),["result"]=result}.ToJsonString();
                if(sse){ctx.Response.ContentType="text/event-stream";body="event: message\ndata: "+body+"\n\n";}
                else ctx.Response.ContentType="application/json";
                var bytes=Encoding.UTF8.GetBytes(body);ctx.Response.ContentLength64=bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes,stop.Token);
            }catch(Exception e) when(e is IOException or System.Text.Json.JsonException or InvalidOperationException or OperationCanceledException){try{ctx.Response.StatusCode=400;}catch{}}
            finally{try{ctx.Response.Close();}catch{}}
        }
    }
    public async ValueTask DisposeAsync(){
        stop.Cancel();listener.Close();
        try{await server;}catch(OperationCanceledException){}finally{stop.Dispose();}
    }
    internal static async Task<string> Run(Func<string,CancellationToken,Task<string>> ask,CancellationToken ct){
        await using var fixture=new McpLoopbackFixture();
        using var client=new LocalMcp(fixture.Endpoint);
        var discovered=await client.Discover(ct);
        var tools=discovered.OfType<JsonObject>().Where(o=>o["annotations"]?["readOnlyHint"]?.GetValue<bool>()==true).Select((o,i)=>new McpPlanTool(i+1,o["name"]!.ToString(),fixture.Endpoint.AbsoluteUri,o["description"]!.ToString(),o["inputSchema"])).ToArray();
        if(tools.Length!=2||fixture.Calls!=0)throw new IOException("Unexpected fixture discovery.");
        async Task<string> Execute(McpPlanStep step){
            var tool=tools.Single(t=>t.Id==step.ToolId);
            if(McpArgumentReview.Errors(tool.Schema,step.Arguments).Length!=0)throw new IOException("Invalid fixture arguments.");
            // Only the two exact synthetic calls are authorized by this test.
            if(!(tool.Name=="list_reports"&&step.Arguments.Count==0)&&!(tool.Name=="read_report"&&step.Arguments.Count==1&&step.Arguments["id"]?.ToString()=="release-42"))throw new IOException("Unexpected call; fixture approval denied.");
            var response=await client.Call("tools/call",new{name=tool.Name,arguments=step.Arguments},ct);
            if(response?["isError"]?.GetValue<bool>()!=false||response["content"]?[0]?["text"] is not JsonValue text)throw new IOException("Fixture tool failed.");
            return text.GetValue<string>();
        }
        var initial=await StructuredWorkflowResponse.Read(McpWorkflowPlan.Prompt("List available report IDs using list_reports; do not read a report yet.",[tools[0]],true),ask,raw=>McpWorkflowPlan.Parse(raw,[tools[0]],true),ct);
        if(initial.Length!=1||initial[0].ToolId!=1||fixture.Calls!=0)throw new IOException("Initial plan fixture failed.");
        string excerpt=await Execute(initial[0]);
        var next=await StructuredWorkflowResponse.Read(McpWorkflowPlan.FollowPrompt("Read the release report using the listed release report ID.",tools,tools[0].Name,excerpt),ask,raw=>McpWorkflowPlan.Parse(raw,tools,true),ct);
        if(next.Length!=1||next[0].ToolId!=2||next[0].Arguments["id"]?.ToString()!="release-42"||fixture.Calls!=1)throw new IOException("Adaptive plan fixture failed.");
        string evidence=await Execute(next[0]);
        if(fixture.Calls!=2||evidence!="The release was postponed until Friday.")throw new IOException("End-to-end fixture failed.");
        var source=ResearchNotebook.Create("fixture","Release",fixture.Endpoint.AbsoluteUri,"release",evidence);
        var research=await GroundedResearchTeam.Run("When was the release postponed until?",[source],ask,ct,_=>{});
        if(research.Claims.Length==0||research.Rejected!=0||!research.Claims.Any(c=>c.Quote.Contains("Friday",StringComparison.OrdinalIgnoreCase)))throw new IOException("Tool evidence research fixture failed.");
        return $"PASS: real loopback MCP discovery, JSON and SSE replies, exact synthetic approvals, adaptive release-42 call, {fixture.Calls} total calls, grounded research with {research.Claims.Length} matched quote(s). No external endpoints or user data.";
    }
    internal static async Task Check(CancellationToken ct){
        int n=0;
        var result=await Run((_,_)=>Task.FromResult(++n switch{
            1=>"""{"steps":[{"tool":1,"arguments":{},"purpose":"list"}]}""",
            2=>"""{"steps":[{"tool":2,"arguments":{"id":"release-42"},"purpose":"read"}]}""",
            3=>"""{"claims":[{"claim":"Postponed until Friday","source":1,"quote":"The release was postponed until Friday."}]}""",
            _=>"""{"reviews":[{"claim":1,"verdict":"supported","reason":"Exact quote."}]}"""
        }),ct);
        if(n!=4||!result.StartsWith("PASS:"))throw new IOException("Loopback integration fixture.");
    }
}
