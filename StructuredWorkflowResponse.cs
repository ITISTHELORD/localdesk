using System.Text.Json;
namespace LocalDesk;
internal static class StructuredWorkflowResponse
{
    // Retry only invalid completed structured data. Never replay a tool call,
    // interrupted transport, approval, or a checkpoint write.
    internal static async Task<T> Read<T>(string prompt,Func<string,CancellationToken,Task<string>> ask,Func<string,T> parse,CancellationToken ct,Action? retry=null){
        for(int attempt=0;;attempt++){
            ct.ThrowIfCancellationRequested();
            string raw=await ask(prompt+(attempt==0?"":"\nReturn exactly one complete JSON object in the requested format. Do not invent missing information."),ct);
            ct.ThrowIfCancellationRequested();
            try{return parse(raw);}
            catch(McpPlanAbstention){throw;}
            catch(Exception e) when(e is IOException or JsonException or InvalidOperationException){
                if(attempt!=0)throw new WorkflowInferenceFailure("Structured text stage returned invalid data twice.",e);
                retry?.Invoke();
            }
        }
    }
    internal static async Task Check(CancellationToken ct){
        int attempts=0,retries=0;
        var valid=await Read("fixture",(_,_)=>Task.FromResult(++attempts==1?"{":"{\"answer\":42}"),s=>JsonDocument.Parse(s).RootElement.GetProperty("answer").GetInt32(),ct,()=>retries++);
        if(valid!=42||attempts!=2||retries!=1)throw new IOException("Structured recovery fixture.");
        attempts=0;
        try{await Read("fixture",(_,_)=>{attempts++;throw new IOException("stream interrupted");},s=>s,ct);throw new Exception("Transport failure swallowed.");}catch(IOException e) when(e.Message=="stream interrupted"){}
        if(attempts!=1)throw new IOException("Ambiguous transport retry fixture.");
        using(var cancelled=new CancellationTokenSource()){
            attempts=0;bool parsed=false;
            try{await Read("fixture",(_,_)=>{attempts++;cancelled.Cancel();return Task.FromResult("{}");},s=>{parsed=true;return s;},cancelled.Token);throw new Exception("Cancellation swallowed.");}
            catch(OperationCanceledException){}
            if(attempts!=1||parsed)throw new IOException("Cancelled response must not be parsed or retried.");
        }
        attempts=0;
        try{await Read("fixture",(_,_)=>Task.FromResult((++attempts).ToString()),(Func<string,string>)(_=>throw new IOException("invalid format")),ct);throw new Exception("Invalid response accepted.");}
        catch(WorkflowInferenceFailure){}
        if(attempts!=2)throw new IOException("Structured response retry bound fixture.");
        attempts=0;
        try{await Read("fixture",(_,_)=>Task.FromResult((++attempts).ToString()),(Func<string,string>)(_=>throw new McpPlanAbstention("done")),ct);throw new Exception("Abstention swallowed.");}catch(McpPlanAbstention){}
        if(attempts!=1)throw new IOException("Abstention retry fixture.");
    }
}
