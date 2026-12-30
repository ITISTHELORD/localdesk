using System.Text.Json.Nodes;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;

namespace LocalDesk;

// One observation per finished call, before any history clipping. Do not retain source text.
internal sealed class ProjectRunMonitor
{
    readonly HashSet<string> ids = new(StringComparer.Ordinal);
    readonly HashSet<string> read = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> edits = new(StringComparer.OrdinalIgnoreCase);
    readonly object sync = new();
    readonly Queue<HashSet<string>> recent = new();
    int calls, searches, misses, unproductive, related;
    string? stopped;
    public string Files {
        get { lock(sync) {
            static string Names(HashSet<string> files)=>files.Count==0?"None":string.Join(", ",files.TakeLast(8).Select(p=>Path.GetFileName(p)))+(files.Count>8?" …":"");
            return "Files read   "+Names(read)+"\nEdits reported by tools   "+Names(edits)+"\nLocalDesk verifies changes on disk when the run finishes.";
        } }
    }
    public string? Reason { get { lock(sync) return stopped; } }
    internal int Calls { get { lock(sync) return calls; } }
    internal Dictionary<string,int> Positions {get;}=new(StringComparer.OrdinalIgnoreCase);
    internal string[] RecentReads { get { lock(sync) return read.Where(p=>p.Length<=180&&!Positions.ContainsKey(p)).Concat(Positions.Keys).TakeLast(4).ToArray(); } }
    public string Label {
        get { lock(sync) return $"{calls} tools  ·  {read.Count} files read  ·  {edits.Count} edited via tools  ·  {searches} searches" +
            (misses>0 ? $"  ·  {misses}/4 empty" : ""); }
    }

    static JsonNode? Parse(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw) || raw.Length>1024*1024)return null;
        try {return JsonNode.Parse(raw);}catch(JsonException){return null;}
    }
    static string Tag(JsonNode? n,string key) => n is JsonObject o ? o[key]?.ToString()??"" : "";
    static string Clean(string s)=>s.Replace('\\','/').Trim().TrimStart('.','/').ToLowerInvariant();
    static HashSet<string> Queries(JsonObject? input,JsonNode? output)
    {
        var q = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string s) {
            var v=string.Concat(s.Where(c=>!char.IsWhiteSpace(c)&&c!='\\')).Trim('^','$');
            if(v.Length is >0 and <1024)q.Add(Clean(Tag(input,"path"))+"|"+v);
        }
        if(input?["queries"] is JsonArray a)
            foreach(var x in a.Take(128)) Add(x is JsonValue ? x.ToString() : Tag(x,"query"));
        Add(Tag(input,"query"));
        if(q.Count==0 && output is JsonArray rows)
            foreach(var x in rows.Take(128))Add(Tag(x,"query"));
        return q;
    }
    static bool Empty(string t)
    {
        t=t.TrimStart();
        return t.StartsWith("No results found",StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("No matches found",StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("0 matches",StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("No matches in ",StringComparison.OrdinalIgnoreCase);
    }
    internal void NoteSource(string path,int first){
        lock(sync){
            if(path.Length is <1 or >180)return;
            read.Add(path);
            Positions.Remove(path);
            Positions[path]=Math.Max(1,first);
        }
    }
    internal void Record(string name,JsonObject? args,string body)
    {
        lock(sync) {
            if(stopped!=null)return;
            calls++;
            var output=Parse(body);
            if(output is JsonValue nested && nested.TryGetValue<string>(out var inner))output=Parse(inner);
            var path=Clean(Tag(args,"path"));
            bool success=Tag(output,"success")!="false" && Tag(output,"success")!="False"
                && !body.StartsWith("Read-only tool refused",StringComparison.OrdinalIgnoreCase)
                && !body.StartsWith("Error:",StringComparison.OrdinalIgnoreCase);
            if(name is "read_files" or "read_file" or "read_file_range" or "find_in_file")
            {
                if(success && path.Length>0){
                    read.Add(path);
                    if(path.Length<=180){
                        int line=1;
                        if(name=="read_file_range")int.TryParse(Tag(args,"start_line"),out line);
                        if(name=="find_in_file"&&body.Split('\n').Skip(1).FirstOrDefault() is {} first)int.TryParse(first.Split(':')[0],out line);
                        NoteSource(path,line);
                    }
                }
                if(args?["files"] is JsonArray paths)foreach(var entry in paths.OfType<JsonObject>()){
                    string f=Clean(Tag(entry,"path"));
                    if(f.Length>0 && success && (output is not JsonArray list || list.Any(x=>Tag(x,"success").Equals("true",StringComparison.OrdinalIgnoreCase)&&Clean(Tag(x,"query")).Contains(f)))) read.Add(f);
                }
            }
            if(name is "editor" or "write_to_file" or "replace_in_file" or "apply_patch"){
                if(success){
                    if(path.Length>0)edits.Add(path);
                    recent.Clear(); unproductive=related=0;
                }
            }
            if(name is not ("search_codebase" or "inspect_implementation" or "find_in_file" or "search_files")){
                misses=0;
                return;
            }
            searches++;
            var q=Queries(args,output);
            bool empty = output is JsonArray {Count:>0} items ? items.All(x=>Empty(Tag(x,"result")) || Empty(Tag(x,"text"))) :
                Empty(body)||Empty(Tag(output,"result"))|| (name=="find_in_file"&&body.StartsWith("Source: ")&&!body.TrimEnd().Contains('\n'));
            bool similar=q.Count>0 && recent.Any(prev=> {
                int shared=q.Count(prev.Contains);
                return shared>0 && (shared==Math.Max(prev.Count,q.Count) ||
                    (shared>=2 && 4*shared>=3*Math.Max(q.Count,prev.Count)));
            });
            recent.Enqueue(q);if(recent.Count>6)recent.Dequeue();
            misses=empty?misses+1:0;
            unproductive=empty&&similar ? unproductive+1 : 0;
            related=similar?related+1:0;
            if(misses>=4) stopped="Four consecutive searches returned no matches. Check the source folder or give a file or symbol before continuing.";
            else if(unproductive>=3)stopped="Repeated variations of an empty search returned no matches. Check the project and source name.";
            else if(related>=5)stopped="The same search terms kept recurring without a file edit. Choose a narrower file or a different approach.";
        }
    }

    // Prime the ledger on the first request of a turn so a resumed session does not replay old results.
    internal void Observe(JsonArray messages,bool prime=false)
    {
        lock(sync){
            var callsById=new Dictionary<string,JsonObject>();
            foreach(var msg in messages.OfType<JsonObject>()){
                if(Tag(msg,"role")=="assistant" && msg["tool_calls"] is JsonArray list)
                    foreach(var call in list.OfType<JsonObject>())
                        if(call["function"] is JsonObject fn)callsById[Tag(call,"id")]=fn;
                if(Tag(msg,"role")!="tool")continue;
                string id=Tag(msg,"tool_call_id");
                if(id.Length==0 || !ids.Add(id)||prime)continue;
                var fnCall=callsById.GetValueOrDefault(id);
                var name=Tag(fnCall,"name"); if(name.Length==0)name=Tag(msg,"name");
                var text=Tag(msg,"content");
                if(msg["content"] is JsonArray {Count:1} content && Tag(content[0],"type")=="text")text=Tag(content[0],"text");
                var args=fnCall?["arguments"] as JsonObject ?? Parse(Tag(fnCall,"arguments")) as JsonObject;
                if(name.Length==0 && text.Contains("No results found for pattern:",StringComparison.OrdinalIgnoreCase))name="search_codebase";
                Record(name,args,text);
                if(stopped!=null)return;
            }
        }
    }
}

public sealed partial class MainWindow
{
    ProjectRunMonitor? projectMeter;
    readonly TextBlock projectStats=new(){FontSize=12,TextWrapping=Avalonia.Media.TextWrapping.Wrap,Foreground=Brush("#76C8AD")};
    void RefreshProjectStats(){
        projectStats.IsVisible=projectMeter!=null&&requestStreaming;
        if(!projectStats.IsVisible){ToolTip.SetTip(projectStats,null);return;}
        var state=activeCheckpoint;
        string checklist=current.Plan.Count>0?$"  ·  {current.Plan.Count(x=>!x.Done)} checklist items open":"";
        string check=state?.BuildTarget==null?"":state.Build==null?"  ·  build pending":state.Build.ExitCode==0?"  ·  build passed":"  ·  build failed";
        ToolTip.SetTip(projectStats,projectMeter!.Files);
        projectStats.Text=projectMeter.Label+checklist+check+(state?.RepairAttempts>0?$"  ·  repair {state.RepairAttempts}/{Verification.MaxRepairs}":"");
    }
}
