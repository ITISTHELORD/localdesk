using System.Text.Json;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class LocalEffort
{
    static readonly Lazy<Dictionary<string,double>> classifier = new(()=>{
        using var s=typeof(LocalEffort).Assembly.GetManifestResourceStream("LocalDesk.EffortWeights.json")
            ??throw new InvalidDataException("Local effort data missing.");
        return JsonSerializer.Deserialize<Dictionary<string,double>>(s)??throw new InvalidDataException("Invalid effort data.");
    });
    static readonly Regex words=new("[a-z]+",RegexOptions.CultureInvariant);
    internal static double Score(string request) {
        var seen=new HashSet<string>(StringComparer.Ordinal);
        string previous="";
        double sum=0; int count=0;
        void Observe(string key){ if(seen.Add(key))sum+=classifier.Value.GetValueOrDefault(key); }
        foreach(Match m in words.Matches(request.ToLowerInvariant())){
            Observe(m.Value);
            if(previous.Length>0) Observe(previous+" "+m.Value);
            previous=m.Value;
            if(++count==160)break;
        }
        return sum;
    }
    internal static bool IsLocalTextTag(string tag) =>
        !tag.EndsWith(":cloud",StringComparison.OrdinalIgnoreCase)&&
        !tag.EndsWith("-cloud",StringComparison.OrdinalIgnoreCase)&&
        !tag.Contains("embedding",StringComparison.OrdinalIgnoreCase)&&
        !tag.StartsWith("nomic-embed",StringComparison.OrdinalIgnoreCase)&&
        !tag.StartsWith("mxbai-embed",StringComparison.OrdinalIgnoreCase);
    internal static bool LocalCandidate(System.Text.Json.Nodes.JsonNode? model){
        if(model?["name"]?.ToString() is not {Length:>0} tag || !IsLocalTextTag(tag))return false;
        foreach(var name in new[]{"remote_model","remote_host","cloud","remote"}){
            string? v=model[name]?.ToString();
            if(!string.IsNullOrEmpty(v)&&!string.Equals(v,"false",StringComparison.OrdinalIgnoreCase))return false;
        }
        return true;
    }
    internal static bool MoreThought(string input) =>
        input.Length<=650&&(Score(input)>0||Regex.IsMatch(input,@"\d+\s*(?:\+|[-*/×÷%]|times|plus|minus)\s*\d+",RegexOptions.IgnoreCase));
    internal static int Budget(Conversation chat,string input,bool excerpt,int output) {
        if(output<512||chat.EffortMode=="Fast"||chat.EffortMode=="Manual"&&!chat.Thinking)return 0;
        int target;
        if(chat.EffortMode=="Thorough")target=1792;
        else if(chat.EffortMode=="Manual"||excerpt||input.Length>650||
            SmartInference.Complex(input,false,false)||input.Any(char.IsDigit)||
            input.Contains("=>")||input.Contains(new string((char)96,3)))target=960;
        else{
            double score=Score(input);
            target=score<0?160:score==0?512:960;
        }
        return Math.Min(target,output/2);
    }
    internal static List<(string Role,string Content)> History(Conversation chat,int bytes) {
        // Only whole, completed text exchanges from this chat.
        var pairs=new List<(string Role,string Content)>();
        for(int i=chat.Messages.Count-1;i>=1&&pairs.Count<40;i-=2){
            var reply=chat.Messages[i]; var prompt=chat.Messages[i-1];
            if(reply.Role!="assistant"||prompt.Role!="user"||reply.Files.Count+reply.Images.Count+prompt.Files.Count+prompt.Images.Count>0||
               !string.IsNullOrEmpty(reply.EvidenceNote)||!string.IsNullOrEmpty(reply.ProjectUsed))break;
            if(!reply.Successful||!string.IsNullOrEmpty(reply.PauseReason)||string.IsNullOrWhiteSpace(reply.Text)||string.IsNullOrWhiteSpace(prompt.Text))continue;
            bytes-=System.Text.Encoding.UTF8.GetByteCount(reply.Text)+System.Text.Encoding.UTF8.GetByteCount(prompt.Text);
            if(bytes<0)break;
            pairs.Add(("assistant",reply.Text));pairs.Add(("user",prompt.Text));
        }
        pairs.Reverse();return pairs;
    }
}
