using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace LocalDesk;
internal static class SystemMessageChecks
{
    // Reject the same shape that strict Jinja chat templates reject.
    sealed class StrictHandler(bool compatible,bool native) : HttpMessageHandler
    {
        internal JsonObject? Received;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var json=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            Received=json;
            var messages=json["messages"]!.AsArray();
            if(messages.Count==0||messages[0]?["role"]?.ToString()!="system"||messages.Skip(1).Any(m=>m?["role"]?.ToString() is "system" or "developer"))
                return new(HttpStatusCode.InternalServerError){Content=new StringContent("""{"error":{"code":500,"message":"System message must be at the beginning."}}""")};
            string body=compatible?(native?"data: {\"choices\":[{\"delta\":{\"content\":\"ORDER_OK\"}}]}\n\ndata: [DONE]\n\n":"""{"choices":[{"message":{"content":"ORDER_OK"}}]}"""):"{\"message\":{\"content\":\"ORDER_OK\"},\"done\":true}\n";
            return new(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,native?"text/event-stream":compatible?"application/json":"application/x-ndjson")};
        }
    }
    static string MakeZip(string root)
    {
        var path=Path.Combine(root,"template-"+Guid.NewGuid().ToString("N")+".zip");
        using var zip=ZipFile.Open(path,ZipArchiveMode.Create);
        using var writer=new StreamWriter(zip.CreateEntry("fixture.txt").Open());
        writer.Write("ZIP_CONTEXT_4729");
        return path;
    }
    static Conversation Fixture(string zip)=>new(){
        ContextTokens=16384,OutputTokens=512,ContextSummary="CARRY_FORWARD_MARKER",
        DocumentContext="[1] DOCUMENT_MARKER",LocalMemoryContext="MEMORY_MARKER",
        Messages=[new(){Text="Previous question"},new(){Role="assistant",Text="Previous reply"},new(){Text="What is in the attached ZIP?",Files=[new(){Name=Path.GetFileName(zip),SourcePath=zip}]}]
    };
    internal static async Task Run(string root,CancellationToken ct)
    {
        var zip=MakeZip(root);
        try{
            foreach(var (compatible,native) in new[]{(false,false),(true,false),(true,true)})
            {
                var handler=new StrictHandler(compatible,native);
                var client=new OllamaClient(handler);
                client.SetCompatibilityForChecks(compatible,native);
                var answer=new StringBuilder();await client.Chat(Fixture(zip),s=>answer.Append(s),ct);
                if(answer.ToString()!="ORDER_OK")throw new Exception("Strict template response failed.");
                var messages=handler.Received!["messages"]!.AsArray();
                var system=messages[0]!["content"]!.ToString();
                foreach(var marker in new[]{"DOCUMENT_MARKER","ZIP_CONTEXT_4729"})
                    if(!system.Contains(marker))throw new Exception("System context lost: "+marker);
                if(!compatible&&!system.Contains("MEMORY_MARKER"))throw new Exception("Memory lost.");
                if(!messages.Any(m=>m?["content"]?.ToString().Contains("CARRY_FORWARD_MARKER")==true)||!messages.Any(m=>m?["content"]?.ToString()=="Previous reply")||!messages.Last()!["content"]!.ToString().Contains("attached ZIP"))throw new Exception("Conversation order or context lost.");
            }
        }finally{File.Delete(zip);}
    }
}
