using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace LocalDesk;
internal static class WorkflowLiveCheck
{
    internal static async Task Run(string root,string settingsRoot,string model,CancellationToken ct){
        // Synthetic fixture, no real MCP endpoints contacted and no user content sent.
        var prefs=DeskSettings.Load(settingsRoot);
        if(prefs.CompatibleServer||!string.IsNullOrEmpty(prefs.ServerOrigin)&&!new Uri(prefs.ServerOrigin).IsLoopback)throw new IOException("Local settings required.");
        var client=new OllamaClient();client.MemoryBudget=new(prefs.ModelRamGiB,prefs.ModelVramGiB);
        if(await ResourceReader.Residents(client.Http,ct) is not {Count:0})throw new IOException("Ollama not idle; no model loaded.");
        WorkflowRam.Require(prefs.WorkflowStartupRamMiB,4,"Workflow live fixture");
        var gpu=(await ResourceReader.Gpus(ct)).FirstOrDefault()??throw new IOException("GPU telemetry unavailable.");
        var memory=ResourceReader.Ram()??throw new IOException("RAM telemetry unavailable.");
        var measured=(prefs.Benchmarks.GetValueOrDefault(model)??[]).Where(s=>s.Context>=8192&&s.Context<=16384&&s.ModelBytes is >0&&s.ModelVramBytes is >=0&&s.ModelVramBytes<=s.ModelBytes)
            .Where(s=>s.ModelVramBytes!.Value<=(gpu.TotalMiB-gpu.UsedMiB-512)*1048576L&&s.ModelBytes!.Value-s.ModelVramBytes.Value<=Math.Max(0,(long)(memory.Total-memory.Used)-4L*1073741824L)&&client.MemoryBudget.Rejection(new ResidentMemory(model,s.ModelBytes.Value,s.ModelVramBytes,s.Context))==null)
            .OrderByDescending(s=>s.Context).FirstOrDefault()??throw new IOException("No safe measured model fit for live fixture.");
        int context=measured.Context;
        string digest=await QualitySuite.Digest(client,model,ct)??throw new IOException("Model identity unavailable.");
        try{
            await client.Load(model,ct,context);
            async Task<string> Ask(string prompt,CancellationToken t){
                if(ResourceReader.Ram() is not {} ram||ram.Total-ram.Used<4UL*1073741824UL)throw new IOException("Live fixture stopped at running reserve.");
                var resident=await ResourceReader.Residents(client.Http,t);
                if(resident==null||resident.Count!=1||resident[0].Name!=OllamaClient.RuntimeModel(model)||resident[0].Context!=context)throw new IOException("Unexpected model residency.");
                await client.EnforceMemoryBudget(model,t);
                var b=new StringBuilder();await client.Chat(new Conversation{Model=model,ContextTokens=context,OutputTokens=1024,Thinking=false,Sampling=SamplingProfile.Preset("Precise / coding"),Messages=[new(){Text=prompt}]},s=>b.Append(s),t,false);
                if(await QualitySuite.Digest(client,model,t)!=digest)throw new IOException("Model identity changed.");
                if(ResourceReader.Ram() is not {} after||after.Total-after.Used<4UL*1073741824UL)throw new IOException("Live fixture stopped at running reserve.");
                if(client.LastChatFinishReason=="length")return "";
                if(client.LastChatFinishReason!="stop")throw new IOException("Incomplete live response.");
                return b.ToString();
            }
            var tools=new[]{
                new McpPlanTool(1,"list_reports","http://localhost:9000/mcp","List available report IDs",JsonNode.Parse("""{"type":"object","properties":{},"additionalProperties":false}""")),
                new McpPlanTool(2,"read_report","http://localhost:9000/mcp","Read a report by its exact ID",JsonNode.Parse("""{"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}"""))
            };
            var plan=await StructuredWorkflowResponse.Read(McpWorkflowPlan.Prompt("List available report IDs using list_reports; do not read a report yet.",[tools[0]],true),Ask,raw=>McpWorkflowPlan.Parse(raw,[tools[0]],true),ct);
            if(plan.Length!=1||plan[0].ToolId!=1||plan[0].Arguments.Count!=0)throw new IOException("Live initial proposal did not match fixture.");
            var next=await StructuredWorkflowResponse.Read(McpWorkflowPlan.FollowPrompt("Read the release report after listing its available ID.",tools,"list_reports","Release report ID: release-42. Other report ID: unrelated-7."),Ask,raw=>McpWorkflowPlan.Parse(raw,tools,true),ct);
            if(next.Length!=1||next[0].ToolId!=2||next[0].Arguments["id"]?.ToString()!="release-42")throw new IOException("Live adaptive proposal did not use the exact fixture ID.");
            var source=ResearchNotebook.Create("fixture","Release","https://example.test/release","release","The release was postponed until Friday.");
            var research=await GroundedResearchTeam.Run("When was the release postponed until?",[source],Ask,ct,_=>{});
            if(research.Claims.Length==0||research.Rejected!=0||!research.Claims.Any(c=>c.Quote.Contains("Friday",StringComparison.OrdinalIgnoreCase)))throw new IOException("Live research evidence fixture did not retain the expected quotation.");
            string endToEnd=await McpLoopbackFixture.Run(Ask,ct);
            File.WriteAllText(Path.Combine(root,"mcp-workflow-live.txt"),$"Model {model} | {context} tokens | digest {digest}\n"+endToEnd);
            File.WriteAllText(Path.Combine(root,"workflow-model-live.txt"),$"Model {model} | {context} tokens | digest {digest}\nInitial tool proposal: PASS\nAdaptive tool proposal using release-42: PASS\nGrounded research: {research.Claims.Length} exact quote(s); {research.Rejected} rejected\nTwo exact synthetic loopback MCP calls executed; no external endpoints or searches.");
        }finally{
            try{using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(15));var resident=await ResourceReader.Residents(client.Http,cleanup.Token);if(resident!=null&&resident.All(r=>r.Name==OllamaClient.RuntimeModel(model)))await WritingReliability.ReleaseManaged(client,"",8192,true,_=>{},cleanup.Token);}catch{}
        }
    }
}
