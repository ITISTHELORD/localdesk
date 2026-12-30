using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;

namespace LocalDesk;

internal sealed class LocalMcp(Uri endpoint,HttpMessageHandler? testHandler=null) : IDisposable
{
    readonly HttpClient http = new(testHandler??new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    { MaxResponseContentBufferSize = 1024 * 1024, Timeout = TimeSpan.FromSeconds(20) };
    string? session;
    string? protocol;
    int sequence;

    public static bool TryEndpoint(string? text, out Uri? uri)
    {
        return Uri.TryCreate(text?.Trim(), UriKind.Absolute, out uri) && uri.IsLoopback &&
            uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.Query.Length == 0;
    }

    public async Task<JsonArray> Discover(CancellationToken ct)
    {
        var init = await Call("initialize", new { protocolVersion = "2025-06-18", capabilities = new { },
            clientInfo = new { name = "LocalDesk", version = "1.3" } }, ct);
        protocol = init?["protocolVersion"]?.GetValue<string>() ?? throw new InvalidOperationException("MCP negotiation failed.");
        if (protocol != "2025-06-18" && protocol != "2025-03-26" && protocol != "2025-11-25")
            throw new InvalidOperationException("The server selected an unsupported MCP version.");
        await Call("notifications/initialized", new { }, ct, notification: true);
        var all=new JsonArray();
        var seen=new HashSet<string>(StringComparer.Ordinal);string? cursor=null;
        for(int page=0;page<8;page++){
            var result=await Call("tools/list",cursor==null?new JsonObject():new JsonObject{["cursor"]=cursor},ct);
            if(result?["tools"] is not JsonArray tools)throw new IOException("MCP tool list missing.");
            foreach(var tool in tools.OfType<JsonObject>()){
                var name=tool["name"]?.ToString();
                if(string.IsNullOrWhiteSpace(name)||name.Length>128||!seen.Add(name))continue;
                if(all.Count>=300)throw new IOException("MCP catalog exceeds the 300-tool safety limit.");
                all.Add(tool.DeepClone());
            }
            var next=result["nextCursor"]?.ToString();
            if(string.IsNullOrEmpty(next))return all;
            if(next.Length>4096||next==cursor)throw new IOException("Invalid MCP pagination cursor.");
            cursor=next;
        }
        throw new IOException("MCP catalog exceeded eight pages.");
    }

    internal static Uri[] Endpoints(string text)
    {
        var lines=text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(lines.Length>8)throw new IOException("At most eight local MCP servers per project.");
        var result=new List<Uri>();
        foreach(var line in lines){
            if(!TryEndpoint(line,out var uri))throw new IOException("Only loopback HTTP(S) MCP server addresses without credentials, queries or fragments are accepted.");
            if(!result.Contains(uri!))result.Add(uri!);
        }
        return result.ToArray();
    }
    internal static void CheckCatalog()
    {
        ToolIntentRank.Check();McpArgumentReview.Check();McpWorkflowPlan.Check();
        if(Endpoints("http://127.0.0.1:8080/mcp\nhttp://localhost:9000/mcp\nhttp://127.0.0.1:8080/mcp").Length!=2)throw new IOException("MCP endpoint catalog fixture failed.");
        try{Endpoints("https://example.com/mcp");throw new Exception("Remote endpoint accepted.");}catch(IOException){}
        try{Endpoints("http://user:pass@localhost:8080/mcp");throw new Exception("Embedded credentials accepted.");}catch(IOException){}
        using var client=new LocalMcp(new Uri("http://127.0.0.1:8080/mcp"),new CatalogFixture());
        var tools=client.Discover(CancellationToken.None).GetAwaiter().GetResult();
        if(tools.Count!=2||tools[0]?["name"]?.ToString()!="first"||tools[1]?["name"]?.ToString()!="second")throw new IOException("MCP pagination fixture failed.");

    }

    sealed class CatalogFixture:HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            var call=JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!;
            string method=call["method"]!.ToString();
            if(method=="notifications/initialized")return new(System.Net.HttpStatusCode.Accepted);
            if(method!="initialize"&&(!req.Headers.TryGetValues("Mcp-Session-Id",out var sessions)||sessions.Single()!="fixture"))throw new IOException("Missing MCP session header.");
            JsonNode result=method=="initialize"?JsonNode.Parse("""{"protocolVersion":"2025-06-18"}""")!:
                call["params"]?["cursor"]?.ToString()=="page2"?JsonNode.Parse("""{"tools":[{"name":"first"},{"name":"second"}]}""")!:
                JsonNode.Parse("""{"tools":[{"name":"first"}],"nextCursor":"page2"}""")!;
            var body=new JsonObject{["jsonrpc"]="2.0",["id"]=call["id"]!.DeepClone(),["result"]=result};
            var response=new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=JsonContent.Create(body)};
            response.Headers.TryAddWithoutValidation("Mcp-Session-Id","fixture");return response;
        }
    }

    public async Task<JsonNode?> Call(string method, object args, CancellationToken ct, bool notification = false)
    {
        using var bounded=CancellationTokenSource.CreateLinkedTokenSource(ct);bounded.CancelAfter(TimeSpan.FromSeconds(20));ct=bounded.Token;
        var id = ++sequence;
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method,
            ["params"] = System.Text.Json.JsonSerializer.SerializeToNode(args) };
        if (!notification) body["id"] = id;
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(body) };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (session != null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
        if (protocol != null) request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", protocol);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var ids)) session = ids.FirstOrDefault();
        if (notification) return null;
        JsonNode? message = null;
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            var data = new System.Text.StringBuilder();
            int total=0;
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                total+=line.Length+1;
                if(total>1024*1024)throw new IOException("MCP event stream exceeded the total size limit.");
                if (line.StartsWith("data:", StringComparison.Ordinal)) data.AppendLine(line[5..].TrimStart());
                if (data.Length > 1024 * 1024) throw new InvalidOperationException("MCP reply exceeded the size limit.");
                if (line.Length != 0 || data.Length == 0) continue;
                var eventData = JsonNode.Parse(data.ToString());
                data.Clear();
                if (eventData?["id"]?.ToString() == id.ToString()) { message = eventData; break; }
            }
        }
        else
        {
            await response.Content.LoadIntoBufferAsync(1024 * 1024, ct);
            message = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        if (message?["id"]?.ToString() != id.ToString()) throw new InvalidOperationException("MCP reply ID did not match.");
        if (message["error"] is { } error) throw new InvalidOperationException(error["message"]?.ToString() ?? "MCP request failed.");
        return message["result"];
    }

    public void Dispose() => http.Dispose();
}

public sealed partial class MainWindow
{
    sealed record ProjectTool(string Name, string Description, JsonNode? Schema, string Endpoint)
    {
        public override string ToString() => Name+"  ·  "+Endpoint;
    }

    Task ShowProjectTools()=>ShowProjectToolsFor(null,this);
    async Task ShowProjectToolsFor(string? suggestedIntent,Window owner)
    {
        if (busy || sendingRequest || !Directory.Exists(current.Project) || WorkspaceScope.IsBroad(current.Project, preferences.Folder))
        { status.Text = "Open a specific project folder first."; return; }
        var projectEntry = Projects.Remember(current.Project);
        var historyChat=current.Id;
        var historyProject=projectEntry.Folder;
        var dialog = UtilityWindow("Project MCP tools", 780, 710);
        var address = new TextBox { Text = projectEntry.McpEndpoints.Count>0?string.Join("\n",projectEntry.McpEndpoints):projectEntry.McpEndpoint, PlaceholderText = "http://127.0.0.1:8080/mcp", AcceptsReturn=true, Height=85 };
        var list = new ComboBox();
        var intent=new TextBox{PlaceholderText="Describe the task to find matching tools",MaxLength=500,Text=(suggestedIntent??input.Text??"").Length<=500?(suggestedIntent??input.Text):null};
        var catalog=new List<ProjectTool>();
        var rank=Button("Find relevant tools",(_,_)=>{
            var q=intent.Text?.Trim()??"";
            var ranked=catalog.Select(t=>(Tool:t,Score:ToolIntentRank.Score(q,t.Name,t.Description,t.Schema?.ToJsonString()??""))).OrderByDescending(x=>x.Score).ThenBy(x=>x.Tool.Name,StringComparer.OrdinalIgnoreCase).ToArray();
            if(string.IsNullOrWhiteSpace(q)){list.ItemsSource=catalog.ToArray();list.SelectedIndex=catalog.Count>0?0:-1;return;}
            var relevant=ranked.Where(x=>x.Score>0).ToArray();
            list.ItemsSource=relevant.Select(x=>x.Tool).ToArray();list.SelectedIndex=relevant.Length>0?0:-1;
        });
        var description = EvidenceText("");
        var args = new TextBox { Text = "{}", AcceptsReturn = true, Height = 82 };
        ProjectTool? resultTool=null;
        var output = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 160, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var note = EvidenceText("Enter up to eight local MCP servers, one address per line. Only tools declaring read-only are listed; declarations are not a security guarantee. Common argument types and required fields are checked locally before approval. Each call needs your approval. No server starts automatically.");
        list.SelectionChanged += (_, _) =>
        {
            output.Text="";resultTool=null;args.Text="{}";
            description.Text=list.SelectedItem is ProjectTool tool?tool.Description+"\n"+tool.Schema?.ToJsonString():"No matching tool. Clear the intent to see all discovered tools.";
        };
        var proposed=new List<(ProjectTool Tool,McpPlanStep Step)>();
        var planView=new ListBox{Height=120};
        string[] planStates=[];
        var planResults=new Dictionary<int,string>();
        var runBatch=Button("Run pending planned calls (approve each)",null);
        var showResult=Button("View selected planned result",null);
        var adapt=Button("Plan next call from a completed result",null);
        void RefreshPlan(){
            int selected=planView.SelectedIndex;
            planView.ItemsSource=proposed.Select((p,i)=>$"{i+1}. [{planStates[i]}] {p.Tool.Name} | {p.Step.Purpose}").ToArray();
            planView.SelectedIndex=proposed.Count==0?-1:Math.Clamp(selected,0,proposed.Count-1);
        }
        var preferBasalt=new CheckBox{Content="Prefer Basalt for local tool planning (Automatic policy can fall back)",IsChecked=current.PreferBasalt};
        var proposeArgs=Button("Suggest selected tool arguments locally",null);
        var proposePlan=Button("Plan up to five tool calls locally",null);
        var loadStep=Button("Load selected planned call",null);
        var planStatus=EvidenceText("Plans are suggestions only. Review arguments and approve each call; dependent steps need fresh evidence and replanning.");
        var clients=new Dictionary<string,LocalMcp>(StringComparer.OrdinalIgnoreCase);
        using var closed = new CancellationTokenSource();
        dialog.Closed += (_, _) => closed.Cancel();
        var discover = Button("Save and discover", null);
        var run = Button("Run selected tool", null);
        var acknowledge=Button("Review / clear uncertain selected call",null);
        var clear = Button("Disable for this project", (_, _) =>
        {
            projectEntry.McpEndpoint = null;projectEntry.McpEndpoints.Clear();
            Projects.Save();
            dialog.Close();
        });
        bool planning=false,calling=false,discovering=false;
        CancellationTokenSource? activePlan=null,activeCall=null;
        var cancelPlan=Button("Cancel local planning",(_,_)=>activePlan?.Cancel());cancelPlan.IsEnabled=false;
        var cancelCall=Button("Cancel active call / batch",(_,_)=>activeCall?.Cancel());cancelCall.IsEnabled=false;
        async Task Propose(bool single,string? evidence=null,string? evidenceTool=null){
            if(planning||calling||!discover.IsEnabled||!run.IsEnabled)return;
            var selected=list.SelectedItem as ProjectTool;
            var goal=intent.Text?.Trim()??"";
            bool adaptive=evidence!=null;
            if(adaptive&&(proposed.Count is <1 or >=5||planStates.Any(s=>s!="Completed"))){planStatus.Text="Finish the current plan first. Up to five total calls per plan.";return;}
            var candidates=single&&!adaptive?(selected==null?Array.Empty<ProjectTool>():new[]{selected}):catalog.OrderByDescending(t=>ToolIntentRank.Score(goal,t.Name,t.Description,t.Schema?.ToJsonString()??"")).Take(12).ToArray();
            if(candidates.Length==0||goal.Length==0){note.Text="Describe the goal and discover tools first.";return;}
            var packet=candidates.Select((t,i)=>new McpPlanTool(i+1,t.Name,t.Endpoint,t.Description,t.Schema)).ToArray();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(closed.Token);timeout.CancelAfter(TimeSpan.FromMinutes(3));
            activePlan=timeout;planning=true;cancelPlan.IsEnabled=true;clear.IsEnabled=address.IsEnabled=intent.IsEnabled=discover.IsEnabled=run.IsEnabled=rank.IsEnabled=list.IsEnabled=args.IsEnabled=proposeArgs.IsEnabled=proposePlan.IsEnabled=loadStep.IsEnabled=preferBasalt.IsEnabled=false;SetBusy(true);
            try{
                string prompt=adaptive?McpWorkflowPlan.FollowPrompt(goal,packet,evidenceTool??"completed tool",evidence!):McpWorkflowPlan.Prompt(goal,packet,single);
                string planner="unknown";
                var steps=await WorkflowModelAsk(prompt,raw=>{
                    var plan=McpWorkflowPlan.Parse(raw,packet,single||adaptive);
                    if(adaptive&&plan.Any(s=>proposed.Any(p=>McpWorkflowPlan.SameCall(p.Tool.Name,p.Tool.Endpoint,p.Step.Arguments,candidates[s.ToolId-1].Name,candidates[s.ToolId-1].Endpoint,s.Arguments))))throw new IOException("Already completed call; do not repeat it.");
                    return plan;
                },timeout.Token,s=>planStatus.Text=s,preferBasalt.IsChecked==true,m=>planner=m);
                if(!adaptive){proposed.Clear();planStates=[];planResults.Clear();}
                proposed.AddRange(steps.Select(s=>(candidates[s.ToolId-1],s)));
                planStates=planStates.Concat(Enumerable.Repeat("Pending",steps.Length)).ToArray();RefreshPlan();
                planView.SelectedIndex=adaptive?proposed.Count-1:0;
                if(single&&!adaptive)args.Text=steps[0].Arguments.ToJsonString(new System.Text.Json.JsonSerializerOptions{WriteIndented=true});
                planStatus.Text=$"{steps.Length} suggested call(s) from {planner}. Inspect and approve each separately. No call executed.";
            }catch(Exception e){planStatus.Text=e.Message;}
            finally{activePlan=null;planning=false;cancelPlan.IsEnabled=false;clear.IsEnabled=address.IsEnabled=intent.IsEnabled=discover.IsEnabled=run.IsEnabled=rank.IsEnabled=list.IsEnabled=args.IsEnabled=proposeArgs.IsEnabled=proposePlan.IsEnabled=loadStep.IsEnabled=preferBasalt.IsEnabled=true;SetBusy(false);}
        }
        proposeArgs.Click+=async(_,_)=>await Propose(true);
        proposePlan.Click+=async(_,_)=>await Propose(false);
        adapt.Click+=async(_,_)=>{
            if(planning||calling||discovering||proposed.Count is <1 or >=5||planStates.Any(s=>s!="Completed")){planStatus.Text="Complete the current plan first; up to five total calls.";return;}
            int index=planView.SelectedIndex;
            if(index<0||!planResults.TryGetValue(index,out var text)){planStatus.Text="Select a completed result first.";return;}
            var review=UtilityWindow("Select evidence for the next local plan",760,530);
            var original=new TextBox{Text=text,IsReadOnly=true,AcceptsReturn=true,MinHeight=180,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
            var excerpt=new TextBox{Text=text.Length<=1800?text:"",MaxLength=1800,AcceptsReturn=true,MinHeight=95,PlaceholderText="Copy an exact excerpt of up to 1800 characters"};
            review.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(20),Spacing=8,Children={EvidenceText("The selected excerpt will be sent only to the local planning model. Review for sensitive data. This does not authorize another tool call."),original,excerpt,Button("Plan from this excerpt",(_,_)=>review.Close(true)),Button("Cancel",(_,_)=>review.Close(false))}}};
            if(!await review.ShowDialog<bool>(dialog))return;
            string evidence=excerpt.Text?.Trim()??"";
            if(evidence.Length==0||!text.Contains(evidence,StringComparison.Ordinal)||evidence.Contains("[Result truncated; incomplete reference data]")){planStatus.Text="Choose an exact excerpt of the completed result.";return;}
            await Propose(true,evidence,proposed[index].Tool.Name);
        };
        loadStep.Click+=(_,_)=>{
            if(planning||calling||!run.IsEnabled||planView.SelectedIndex<0||planView.SelectedIndex>=proposed.Count)return;
            var p=proposed[planView.SelectedIndex];
            if(!catalog.Contains(p.Tool)||!clients.ContainsKey(p.Tool.Endpoint)){planStatus.Text="Catalog changed; replan.";return;}
            list.ItemsSource=catalog.ToArray();list.SelectedItem=p.Tool;
            args.Text=p.Step.Arguments.ToJsonString(new System.Text.Json.JsonSerializerOptions{WriteIndented=true});
            planStatus.Text="Loaded proposed call. Edit as needed and click Run selected tool to approve.";
        };
        discover.Click += async (_, _) =>
        {
            if(planning||calling||discovering)return;
            discovering=true;discover.IsEnabled = run.IsEnabled = rank.IsEnabled = clear.IsEnabled = address.IsEnabled = intent.IsEnabled = false;
            output.Text="";resultTool=null;
            catalog.Clear();proposed.Clear();planStates=[];planResults.Clear();planView.ItemsSource=null;list.ItemsSource = null;
            try
            {
                var uris=LocalMcp.Endpoints(address.Text??"");
                if(uris.Length==0)throw new IOException("Enter at least one local MCP address.");
                foreach(var old in clients.Values)old.Dispose();clients.Clear();
                var warnings=new List<string>();
                foreach(var uri in uris){
                    if(closed.IsCancellationRequested)break;
                    var client=new LocalMcp(uri);
                    try{
                        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(20));
                        var tools=(await client.Discover(timeout.Token)).OfType<JsonObject>()
                            .Where(tool=>tool["annotations"] is JsonObject ann&&ann["readOnlyHint"] is JsonValue readOnly&&readOnly.TryGetValue<bool>(out var declared)&&declared&&tool["name"]!=null)
                            .Select(tool=>new ProjectTool(tool["name"]!.ToString(),tool["description"]?.ToString()??"",tool["inputSchema"],uri.ToString())).ToList();
                        clients[uri.ToString()]=client;catalog.AddRange(tools);
                    }catch(Exception e) when(!closed.IsCancellationRequested){client.Dispose();warnings.Add(uri+": "+e.Message);}
                    catch{client.Dispose();throw;}
                }
                var q=intent.Text?.Trim()??"";
                var relevant=catalog.Select(t=>(Tool:t,Score:ToolIntentRank.Score(q,t.Name,t.Description,t.Schema?.ToJsonString()??""))).Where(x=>x.Score>0).OrderByDescending(x=>x.Score).Select(x=>x.Tool).ToArray();
                list.ItemsSource=relevant.Length>0?relevant:catalog.ToArray();
                list.SelectedIndex=catalog.Count>0?0:-1;
                if(closed.IsCancellationRequested)return;
                projectEntry.McpEndpoints=uris.Select(x=>x.ToString()).ToList();
                projectEntry.McpEndpoint=projectEntry.McpEndpoints.FirstOrDefault();
                Projects.Save();
                note.Text=$"{catalog.Count} declared read-only tools from {clients.Count}/{uris.Length} servers."+ (warnings.Count>0?"\n"+string.Join("\n",warnings):"");
            }
            catch(Exception error){note.Text=error.Message;}
            finally{discovering=false;discover.IsEnabled=run.IsEnabled=rank.IsEnabled=clear.IsEnabled=address.IsEnabled=intent.IsEnabled=true;}
        };
        var completedHistory=Button("Completed call history",async(_,_)=>{
            if(planning||calling||discovering)return;
            var historyWindow=UtilityWindow("Completed MCP calls",720,510);
            var results=new ComboBox{HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Stretch};
            var details=EvidenceText("");
            var retained=new TextBox{Height=180,IsReadOnly=true,AcceptsReturn=true,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
            var remove=Button("Remove selected history entry",null);
            McpCompletedResult[] rows=[];
            void ShowItem(){
                int i=results.SelectedIndex;
                bool selected=i>=0&&i<rows.Length;
                remove.IsEnabled=selected;
                if(!selected){details.Text="No saved entries for this project and chat.";retained.Text="";return;}
                var row=rows[i];
                details.Text=$"Completed {row.CompletedUtc.ToLocalTime():g} · {row.Tool} · {row.Endpoint}";
                retained.Text=row.Result is null?"Result text was not retained.":row.Result+
                    (row.ResultTruncated?"\n[Saved result truncated; incomplete reference data]":"");
            }
            void Refresh(){
                rows=McpResultHistory.Load(store.Root,historyChat,historyProject);
                results.ItemsSource=rows.Select(x=>$"{x.CompletedUtc.ToLocalTime():g} · {x.Tool}").ToArray();
                results.SelectedIndex=rows.Length>0?0:-1;
                ShowItem();
            }
            results.SelectionChanged+=(_,_)=>ShowItem();
            remove.Click+=(_,_)=>{
                int i=results.SelectedIndex;if(i<0||i>=rows.Length)return;
                try{McpResultHistory.Delete(store.Root,historyChat,historyProject,rows[i].Id);Refresh();}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){details.Text="Could not remove the local history entry.";}
            };
            historyWindow.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(20),Spacing=8,Children={
                EvidenceText("Local history for this project and chat. Keeps the latest 12 completed calls; entries expire after 7 days and are cleaned up when this history is used. Arguments are not retained. Optional result text is untrusted reference data."),
                EvidenceText("Removing or expiring an entry does not run, retry, or approve any call. It does not clear an uncertain outcome."),
                results,details,retained,remove,Button("Close",(_,_)=>historyWindow.Close())
            }}};
            try{Refresh();await historyWindow.ShowDialog(dialog);}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){note.Text="Could not load completed call history.";}
        });
        acknowledge.Click+=async(_,_)=>{
            if(planning||calling||discovering||list.SelectedItem is not ProjectTool tool)return;
            try{
                var a=JsonNode.Parse(args.Text??"{}") as JsonObject??throw new IOException("Arguments must be an object.");
                string key=McpCallJournal.Key(tool.Endpoint,tool.Name,a);
                if(!McpCallJournal.Pending(store.Root,key)){note.Text="No saved uncertain marker for these exact arguments.";return;}
                var review=UtilityWindow("Review uncertain tool outcome",580,290);
                review.Content=new StackPanel{Margin=new Thickness(20),Spacing=8,Children={EvidenceText("The previous call may have reached the server. Check the original outcome independently before clearing this marker. Clearing it does not execute or approve a new call."),Button("I reviewed the outcome; clear marker",(_,_)=>review.Close(true)),Button("Keep blocked",(_,_)=>review.Close(false))}};
                if(!await review.ShowDialog<bool>(dialog))return;
                McpCallJournal.Acknowledge(store.Root,key);
                note.Text="Marker cleared. Create a fresh plan or explicitly approve a new call. No tool was run.";
            }catch(Exception e){note.Text=e.Message;}
        };
        async Task<string> ExecuteCall(ProjectTool tool,JsonObject inputArgs,CancellationToken ct)
        {
            if(!clients.TryGetValue(tool.Endpoint,out var client)||!catalog.Contains(tool))throw new IOException("Tool catalog changed.");
            output.Text="";resultTool=null;
            string key=McpCallJournal.Key(tool.Endpoint,tool.Name,inputArgs);bool dispatched=false;
            try
            {
                if(McpCallJournal.Pending(store.Root,key))throw new IOException("This exact call has a saved uncertain outcome. Review and clear its marker before retrying.");
                var problems=McpArgumentReview.Errors(tool.Schema,inputArgs);
                if(problems.Length>0)throw new IOException(string.Join("\n",problems));
                output.Text="";
                var approval = UtilityWindow("Approve MCP tool call", 650, 435);
                var retain=new CheckBox{Content="Keep result text in local history for this project and chat",IsChecked=false};
                approval.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(22), Spacing = 10, Children = {
                    EvidenceText("One call only. This approval does not grant future access or approve other planned steps."),
                    EvidenceText("Tool: "+tool.Name), EvidenceText("Server: "+tool.Endpoint),EvidenceText("Exact arguments:"),
                    new TextBox{Text=inputArgs.ToJsonString(new System.Text.Json.JsonSerializerOptions{WriteIndented=true}),
                        Height=105,AcceptsReturn=true,IsReadOnly=true,TextWrapping=Avalonia.Media.TextWrapping.Wrap},
                    EvidenceText("The server may return private data. Only the tool, server origin and completion time are kept by default. Arguments are not recorded separately; server output can still contain private data if you opt in."),
                    retain,Button("Approve this call", (_, _) => approval.Close(true)), Button("Cancel", (_, _) => approval.Close(false)) } } };
                if (!await approval.ShowDialog<bool>(dialog)) return "Declined";
                ct.ThrowIfCancellationRequested();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                McpCallJournal.Begin(store.Root,key);dispatched=true;
                var result = await client.Call("tools/call", new { name = tool.Name, arguments = inputArgs }, timeout.Token);
                if(result is JsonObject obj&&obj["isError"] is JsonValue ev&&ev.TryGetValue<bool>(out bool failed)&&failed)throw new IOException("MCP server reported a tool error. No result added to draft.");
                var value = result?.ToJsonString() ?? "";
                output.Text = value.Length <= 16000 ? value : value[..16000]+"\n[Result truncated; incomplete reference data]";
                // Commit completion before clearing uncertainty. If a disk error interrupts this boundary,
                // fail closed; never let a restart automatically repeat a potentially completed request.
                McpResultHistory.Save(store.Root,historyChat,historyProject,tool.Name,tool.Endpoint,value,retain.IsChecked==true);
                McpCallJournal.Complete(store.Root,key);
                resultTool=tool;
                try{AddActivity("MCP","Approved call completed: "+tool.Name);Save();}catch(Exception e){note.Text="Call completed; local activity save failed: "+e.Message;}
                note.Text="Tool call completed. Inspect untrusted result data before using it. Completion is available in Completed call history.";
                return "Completed";
            }
            catch (Exception error) {
                bool uncertain=dispatched||McpCallJournal.Pending(store.Root,key);
                note.Text=uncertain?"Outcome uncertain; no automatic retry. "+error.Message:error.Message;
                return uncertain?"Uncertain":"Declined";
            }
        }
        async Task CallWork(Func<CancellationToken,Task> fn){
            if(planning||calling||!discover.IsEnabled||!run.IsEnabled)return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(closed.Token);timeout.CancelAfter(TimeSpan.FromMinutes(8));activeCall=timeout;calling=true;cancelCall.IsEnabled=true;SetBusy(true);
            discover.IsEnabled=run.IsEnabled=rank.IsEnabled=list.IsEnabled=args.IsEnabled=clear.IsEnabled=address.IsEnabled=intent.IsEnabled=runBatch.IsEnabled=proposeArgs.IsEnabled=proposePlan.IsEnabled=loadStep.IsEnabled=showResult.IsEnabled=false;
            try{await fn(timeout.Token);}catch(Exception e){note.Text=e.Message;}
            finally{calling=false;activeCall=null;cancelCall.IsEnabled=false;discover.IsEnabled=run.IsEnabled=rank.IsEnabled=list.IsEnabled=args.IsEnabled=clear.IsEnabled=address.IsEnabled=intent.IsEnabled=runBatch.IsEnabled=proposeArgs.IsEnabled=proposePlan.IsEnabled=loadStep.IsEnabled=showResult.IsEnabled=true;SetBusy(false);}
        }
        run.Click+=async(_,_)=>await CallWork(async ct=>{
            if(list.SelectedItem is not ProjectTool tool)return;
            var inputArgs=JsonNode.Parse(args.Text??"{}") as JsonObject??throw new IOException("Arguments must be a JSON object.");
            int match=proposed.FindIndex(p=>p.Tool==tool&&JsonNode.DeepEquals(p.Step.Arguments,inputArgs));
            if(match>=0&&planStates[match]!="Pending")throw new IOException("This planned call already completed or has an uncertain outcome. Inspect the result before replanning.");
            var validation=McpArgumentReview.Errors(tool.Schema,inputArgs);if(validation.Length>0)throw new IOException(string.Join("\n",validation));
            var state=await ExecuteCall(tool,inputArgs,ct);
            if(match>=0){planStates[match]=state=="Declined"?"Pending":state;if(state=="Completed")planResults[match]=output.Text??"";RefreshPlan();}
        });
        runBatch.Click+=async(_,_)=>await CallWork(async ct=>{
            await McpPlanBatch.Run(planStates,async(i,t)=>{
                var p=proposed[i];
                planStatus.Text=$"Step {i+1}/{proposed.Count}: review and approve {p.Tool.Name}.";
                var state=await ExecuteCall(p.Tool,p.Step.Arguments,t);
                if(state=="Completed")planResults[i]=output.Text??"";
                if(state!="Completed")planStatus.Text="Batch stopped at step "+(i+1)+". "+(state=="Declined"?"Approval declined.":"Outcome uncertain; inspect before replanning.");
                return state;
            },RefreshPlan,ct);
            if(planStates.All(s=>s=="Completed"))planStatus.Text="All proposed calls completed. Select any step to inspect its retained result.";
        });
        showResult.Click+=(_,_)=>{
            if(calling||planning||planView.SelectedIndex<0||!planResults.TryGetValue(planView.SelectedIndex,out var text))return;
            resultTool=proposed[planView.SelectedIndex].Tool;output.Text=text;
        };
        var saveEvidence=Button("Save selected result excerpt to research notebook",async(_,_)=>{
            if(calling||planning||resultTool==null||string.IsNullOrWhiteSpace(output.Text))return;
            var text=output.Text;var tool=resultTool;
            var review=UtilityWindow("Review tool evidence excerpt",690,450);
            var excerpt=new TextBox{Text=text.Length<=1800?text:"",MaxLength=1800,AcceptsReturn=true,MinHeight=200,PlaceholderText="Paste an exact excerpt of up to 1800 characters from the result"};
            review.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(20),Spacing=8,Children={EvidenceText("Save an exact result excerpt to the current project notebook. The tool result is unverified. Arguments are not saved; check the excerpt for private data."),excerpt,Button("Save excerpt",(_,_)=>review.Close(true)),Button("Cancel",(_,_)=>review.Close(false))}}};
            if(await review.ShowDialog<bool>(dialog))try{
                string selected=excerpt.Text?.Trim()??"";
                if(selected.Length==0||!text.Contains(selected,StringComparison.Ordinal)||selected.Contains("[Result truncated; incomplete reference data]"))throw new IOException("Choose an exact excerpt of the returned data.");
                int count=SaveNotebookSources([ResearchNotebook.Create(NotebookScope(),"MCP: "+tool.Name,tool.Endpoint,"Approved local tool call",selected)]);
                note.Text=$"Saved {count} unreviewed excerpt(s). Available in research workflows.";
            }catch(Exception e){note.Text=e.Message;}
        });
        var sendResult = Button("Put result in draft", (_, _) =>
        {
            if (calling||planning||string.IsNullOrWhiteSpace(output.Text)) return;
            input.Text = (input.Text ?? "") + "\n\nMCP result (reference data):\n" + output.Text;
            dialog.Close();
        });
        dialog.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(22), Spacing = 9,
            Children = { note, address, discover, clear, intent,rank,list, description,preferBasalt,proposeArgs,proposePlan,cancelPlan,planStatus,planView,loadStep,runBatch,showResult,adapt,args, run, cancelCall, acknowledge, completedHistory, output, saveEvidence, sendResult } } };
        dialog.Closing+=(_,e)=>{if(discovering){e.Cancel=true;note.Text="Wait for the current bounded discovery request to finish.";return;}if(planning||calling){e.Cancel=true;activePlan?.Cancel();activeCall?.Cancel();}};
        try { await dialog.ShowDialog(owner); }
        finally { foreach(var client in clients.Values)client.Dispose(); }
    }
}
