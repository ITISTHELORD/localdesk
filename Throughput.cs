using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
namespace LocalDesk;

public sealed class RateSummary {
    public double Seconds {get;set;}
    public int Tokens {get;set;}
    public double Highest {get;set;}
    public int Calls {get;set;}
    public int PeakInput {get;set;}
    public double InputSeconds {get;set;}
    public bool InputEstimated {get;set;}
    public bool Estimated {get;set;}
    public double Average=>Seconds>0?Tokens/Seconds:0;
    internal void Include(GenerationSpeed s){
        if(!s.Finished||s.Tokens<=0||s.TokensPerSecond<=0||!double.IsFinite(s.TokensPerSecond))return;
        PeakInput=Math.Max(PeakInput,s.InputTokens);
        if(double.IsFinite(s.InputSeconds)&&s.InputSeconds>0){InputSeconds+=s.InputSeconds;InputEstimated|=s.InputEstimated;}
        Calls++;Seconds+=s.Tokens/s.TokensPerSecond;Tokens+=s.Tokens;
        Highest=Math.Max(Highest,s.TokensPerSecond);Estimated|=s.Estimated||s.TokenCountEstimated;
    }
    internal string Format(GenerationSpeed? latest){
        static string Rate(double? rate,bool estimate)=>rate is >0&&double.IsFinite(rate.Value)?(estimate?"≈":"")+rate.Value.ToString("0.0"):"—";
        return $"{Rate(latest?.TokensPerSecond,latest?.Estimated==true)} tk/s   ·   Avg {Rate(Average,Estimated)}   ·   High {Rate(Highest,Estimated)}";
    }
}
internal static class StreamReading {
    internal static GenerationSpeed? Speed(JsonNode? response,double wall,int chunks=0){
        var t=response?["timings"];var u=response?["usage"];
        double N(JsonNode? n)=>n is JsonValue v&&v.TryGetValue<double>(out var x)&&x>0&&double.IsFinite(x)?x:0;
        var count=(int)N(t?["predicted_n"]);if(count<=0)count=(int)N(u?["completion_tokens"]);
        double sec=N(t?["predicted_ms"])/1000d;
        if(sec==0&&N(t?["predicted_per_second"])>0)sec=count/N(t?["predicted_per_second"]);
        bool approx=sec<=0;if(approx)sec=wall;
        int n=count>0?count:chunks;
        double read=N(t?["prompt_ms"])/1000d;
        bool inferred=read<=0&&sec>0&&!approx&&wall>sec;
        return n>0&&sec>0?new GenerationSpeed(n/sec,n,approx||count<=0,true,count<=0){
            InputTokens=SourceWindow.Input(response),InputSeconds=inferred?wall-sec:read,InputEstimated=inferred
        }:null;
    }
    internal static async Task<JsonNode> Read(Stream input,Action<GenerationSpeed>? report,CancellationToken ct){
        using var reader=new StreamReader(input,new UTF8Encoding(false,true),false,8192,true);
        var text=new StringBuilder();var calls=new JsonArray();var clock=new Stopwatch();long last=0;
        int chunks=0,size=0;string? reason=null;bool done=false;
        var meta=new JsonObject();
        while(await reader.ReadLineAsync(ct).ConfigureAwait(false) is {} line){
            if((size+=line.Length)>3*1024*1024)throw new IOException("Model stream exceeded the limit.");
            if(!line.StartsWith("data:",StringComparison.Ordinal))continue;
            string payload=line[5..].Trim();
            if(payload=="[DONE]"){done=true;break;}
            JsonNode? part;
            try{part=JsonNode.Parse(payload);}catch(System.Text.Json.JsonException){throw new BasaltNativeTools.IncompleteTurn("Invalid streaming response.");}
            foreach(var k in new[]{"timings","usage"})if(part?[k] is JsonObject obj)meta[k]=obj.DeepClone();
            if(part?["choices"] is not JsonArray {Count:>0} choices)continue;
            if(choices.Count!=1||choices[0] is not JsonObject c||reason!=null)throw new BasaltNativeTools.IncompleteTurn("Unexpected extra completion.");
            if(c["finish_reason"]!=null)reason=c["finish_reason"]!.ToString();
            if(c["delta"] is not JsonObject delta)continue;
            if(delta["content"]!=null)text.Append(delta["content"]!.GetValue<string>());
            if(delta["tool_calls"] is JsonArray ops){
                foreach(var op in ops){
                    int index=op?["index"]?.GetValue<int>()??0;
                    if(index<0||index>calls.Count||index>=8)throw new BasaltNativeTools.IncompleteTurn("Invalid tool stream position.");
                    if(index==calls.Count)calls.Add(new JsonObject{["function"]=new JsonObject{["arguments"]=""}});
                    var call=calls[index]!;
                    foreach(string k in new[]{"id","type"})if(op?[k]!=null){
                        if(call[k]!=null&&call[k]!.ToString()!=op[k]!.ToString())throw new BasaltNativeTools.IncompleteTurn("Tool identity changed.");
                        call[k]=op[k]!.DeepClone();
                    }
                    if(op?["function"] is JsonObject func){
                        var fn=call["function"]!;
                        foreach(var k in new[]{"name","arguments"})if(func[k]!=null){
                            string joined=(fn[k]?.ToString()??"")+func[k]!.GetValue<string>();
                            if(joined.Length>48000)throw new BasaltNativeTools.IncompleteTurn("Tool arguments too long.");
                            fn[k]=joined;
                        }
                    }
                }
            }
            if(delta["content"]?.ToString().Length>0||delta["reasoning_content"]!=null||delta["reasoning"]!=null||delta["tool_calls"]!=null){
                if(!clock.IsRunning)clock.Start();chunks++;
                if(chunks>=3&&clock.ElapsedMilliseconds-last>=350){
                    last=clock.ElapsedMilliseconds;report?.Invoke(new((chunks-1)/clock.Elapsed.TotalSeconds,chunks,true,false,true));
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        if(!done||reason==null)throw new BasaltNativeTools.IncompleteTurn("Interrupted model stream. No tool ran for this step.");
        if(Speed(meta,clock.Elapsed.TotalSeconds,chunks) is {} speed)report?.Invoke(speed);
        meta["choices"]=new JsonArray(new JsonObject{["finish_reason"]=reason,["message"]=new JsonObject{["content"]=text.ToString(),["tool_calls"]=calls}});
        return meta;
    }
}