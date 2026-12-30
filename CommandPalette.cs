using System.Text.Json;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal sealed record PaletteEntry(string Id,string Label,string Category,string Description,string Aliases,Func<Task> Run,string? Disabled=null);
internal sealed class PaletteState
{
    public List<string> Favorites{get;set;}=[];
    public List<string> Recent{get;set;}=[];
    static string FileName(string root)=>Path.Combine(root,"command-palette.json");
    internal static PaletteState Read(string root){
        try{var p=FileName(root);if(File.Exists(p)&&new FileInfo(p).Length<64000){
            var x=JsonSerializer.Deserialize<PaletteState>(File.ReadAllText(p));if(x!=null){x.Favorites=Clean(x.Favorites);x.Recent=Clean(x.Recent);return x;}
        }}catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){}
        return new();
    }
    static List<string> Clean(List<string>? xs)=>(xs??[]).Where(x=>!string.IsNullOrWhiteSpace(x)&&x.Length<=200).Distinct().Take(40).ToList();
    internal void Save(string root){Favorites=Clean(Favorites);Recent=Clean(Recent);var p=FileName(root);File.WriteAllText(p+".tmp",JsonSerializer.Serialize(this));File.Move(p+".tmp",p,true);}
    internal void Use(string id){Recent.Remove(id);Recent.Insert(0,id);Recent=Recent.Take(15).ToList();}
}
internal static class CommandPalette
{
    internal static readonly string[] Categories=["All","Favourites","Recent","Chats","Projects & agents","Knowledge & research","Recovery & learning","Learning & interactive","Tools & media","Models & inference","Performance & benchmarks","Settings & maintenance"];
    internal static PaletteEntry Describe(string label,Func<Task> run,bool project,bool local){
        string l=label.ToLowerInvariant();
        string category,description,aliases;
        bool Has(params string[] terms)=>terms.Any(l.Contains);
        if(Has("live memory","model storage","memory budget")){category="Performance & benchmarks";description="Inspect local resource usage, model files and memory pressure.";aliases="ram vram disk gpu hardware storage memory usage";}
        else if(Has("learning evidence","workflow recovery overview")){category="Recovery & learning";description=Has("learning evidence")?"Inspect separate saved writing, coding, research and document metrics; no combined intelligence score.":"Inspect saved checkpoints and uncertain MCP call markers; review before retrying.";aliases=Has("learning evidence")?"cross session persistent adaptive model learning writing coding document research reviewer metrics evidence":"mcp uncertain timeout cancel crash retry restart resume recovery checkpoint";}
        else if(Has("resource readiness")){category="Recovery & learning";description="Inspect current RAM and GPU headroom against Basalt and benchmark startup requirements without loading a model.";aliases="basalt inkling ram vram gpu memory preflight fit startup resources readiness";}
        else if(Has("workspace hub")){category="Projects & agents";description="Open the dedicated dashboard for research, learning, recovery, models and tools.";aliases="feature hub dashboard workspace home overview";}
        else if(Has("unified activity monitor")){category="Projects & agents";description="Inspect current chat activity, queue and saved research/coding checkpoints.";aliases="task agent dashboard running progress monitor history status queue recovery learning";}
        else if(Has("research workflow")){category="Knowledge & research";description="Plan, approve searches, collect evidence, resume local analyst and reviewer checkpoints.";aliases="agent dashboard activity planner resume recovery research tools delegation";}
        else if(Has("show sources","evidence library")){category="Knowledge & research";description="Find and recheck cited passages from folders you explicitly index. No model or internet required.";aliases="offline index local document search citation file passage keyword";} else if(Has("research team")){category="Knowledge & research";description="Run local analyst and reviewer stages against selected notebook excerpts; validate exact quotations.";aliases="agent team grounded evidence citations claims review sources analyst";}
        else if(Has("research notebook","research workbench")){category="Knowledge & research";description="Save, review and reuse scoped source excerpts and research notes.";aliases="research sources bibliography citations evidence notebook saved references deep research";}
        else if(Has("scenario workshop")){category="Projects & agents";description="Prepare a structured comparison of hypothetical scenarios, competing viewpoints and assumptions.";aliases="mirofish debate simulation scenario risk planning perspectives decision";}
        else if(l.StartsWith("chat ")||Has("new chat","chat history","export this chat","branch current","branch changes","pin or unpin","compact context","context breakdown")){category="Chats";description="Manage conversations, history or context.";aliases="conversation session transcript";}
        else if(l.StartsWith("project ")&&!Has("mcp")||Has("projects","project folder","project checklist","project developer","agent conversation","acceptance checks","run queue","specialist workflow")){category="Projects & agents";description="Work with project tasks, plans and collaborating agents.";aliases="developer coding workspace automation";}
        else if(Has("study","learning","interactive response","flashcard")){category="Learning & interactive";description="Study, visualise structured answers and track review progress.";aliases="quiz tutor lesson dashboard table chart checklist spaced repetition";}
        else if(Has("memory","knowledge","research","document","project files","web search","search the web","ocr","skill library","evidence graph")){category="Knowledge & research";description="Retrieve local or online evidence and manage knowledge.";aliases="rag sources citations files documents facts search";}
        else if(Has("mcp","voice","whisper","spoken","reading aloud","comfy","video","screenshot","desktop","browser","calculator")){category="Tools & media";description="Use approved tools, voice, media or reviewed desktop workflows.";aliases="connector plugin tool audio image video";}
        else if(Has("benchmark","performance","compare models","compare ollama","gpu context","proficiency")){category="Performance & benchmarks";description="Measure local model speed, quality and memory fit.";aliases="ram reserve resume regression test speed gpu vram evaluation";}
        else if(Has("model","inference","llama","basalt","routing","sampling","adaptive intelligence","intelligent inference")){category="Models & inference";description="Manage engines, models, routing and inference settings.";aliases="llm ollama gpu context token engine";}
        else {category="Settings & maintenance";description="Open application tools, appearance or maintenance.";aliases="preferences recovery backup update";}
        if(Has("basalt")&&!Has("resource readiness")){description="Inspect Basalt engine and model settings, resource profiles, and memory preflight.";aliases+=" inkling low memory vram ram gpu preflight";}
        if(Has("new chat")){description="Start a new conversation without altering saved chats.";aliases+=" start create";}
        if(Has("settings")&&!Has("voice settings")){description="Change application appearance, defaults, model budgets and benchmark RAM reserve.";aliases+=" theme dark light font memory reserve";}
        if(Has("model connections")){description="Configure the model API endpoint and connection.";aliases+=" localhost server lm studio provider";}
        if(Has("search the web")){description="Search up to five approved queries, inspect source snippets, and save selected results to the research notebook.";aliases+=" deep research wikipedia brave internet";}
        if(Has("interactive response")){description="Render bounded JSON as native charts, tables, checklists and flashcards; no generated scripts.";aliases+=" openui visualisation visualization structured output";}
        if(Has("ask a document")){description="Retrieve answers from a selected document folder with source context.";aliases+=" pdf word spreadsheet file rag";}
        if(Has("run queue")){description="Manage queued jobs and optionally wait for the PC to become idle.";aliases+=" pending job queue background idle encode gaming";}
        if(Has("manuscript continuity")){category="Knowledge & research";description="Compare exact cited chapter excerpts side by side; no rewrite or model needed.";aliases="writing chapter timeline canon continuity citations";}
        if(Has("model status and performance")){category="Models & resources";description="Review requested and running models, memory readiness and matched Basalt speed evidence.";aliases="model backend health speed tokens drafting benchmark";}
        if(Has("inspect draft context")){description="Preview and adjust the context included in a draft before sending.";aliases+=" context prompt inspect exclude pin";}
        if(Has("private prompt templates")){description="Save and preview reusable local prompt templates with variables.";aliases+=" snippets templates variable";}
        if(Has("compact run report")){description="Preview and export user-selected run results without the original content by default.";aliases+=" handoff export compact results";}
        if(Has("proficiency")){description="Run coding, workflow and model benchmarks; resume interrupted runs and change the RAM reserve.";aliases+=" compiler regression resume checkpoint ram reserve v7 full pipeline coding";}
        if(Has("project files")){description="Search indexed project files, symbols and change-impact dependencies.";aliases+=" repository repowise dependency impact symbols code graph";}
        if(Has("writing and reasoning benchmarks")){description="Run local objective writing constraints and exact-answer reasoning fixtures; view digest-bound benchmark history.";aliases+=" writing reasoning specialist benchmark constraints format exact answers compare Basalt Gemma Qwen practical tasks performance evidence";}
        if(Has("specialist workflow")){description="Create, inspect and resume scoped text-only specialist task graphs with dynamic decomposition, bounded recovery and quality review.";aliases+=" agent team task graph plan dependency checkpoint resume delegation coordination dynamic decomposition replan quality evaluation user feedback ratings";}
        if(Has("mcp")){description="Discover and rank local MCP tools; approve each call and review uncertain outcomes before retrying.";aliases+=" universal mcp connector server discovery uncertain call clear marker recovery";}
        if(Has("evidence graph")){description="Save sourced relationships and review conflicting claims in the current scope.";aliases+=" knowledge graph provenance contradiction entities relationships";}
        if(Has("offline knowledge")){description="Search a selected offline text collection with line-level source references.";aliases+=" offline encyclopedia nomad library references";}
        if(Has("study library")){description="Save flashcards and review due items with persistent spaced repetition.";aliases+=" learning harness study revision spaced repetition flashcards";}
        string? disabled=null;
        if(!project&&Has("project files","project mcp","project checklist","project developer"))disabled="Choose a specific project folder first.";
        if(!local&&Has("proficiency","specialist workflow","writing and reasoning benchmarks"))disabled="Connect to local Ollama first.";
        string id=Has("automatic routing for this chat")?"toggle-auto-routing":Has("native llama.cpp")?"toggle-native-engine":label;
        return new(id,label,category,description,aliases,run,disabled);
    }
    static readonly HashSet<string> Stop=new(["i","me","my","the","a","an","to","for","of","and","please","can","you","how","do","want","would","change","show","open","find"],StringComparer.OrdinalIgnoreCase);
    static string[] Terms(string s,int limit=12)=>Regex.Matches(s,@"[\p{L}\p{N}]+").Select(x=>x.Value.ToLowerInvariant()).Where(t=>!Stop.Contains(t)).Distinct().Take(limit).ToArray();
    static bool Near(string term,string word){
        if(term.Length<5||word.Length<5||Math.Abs(term.Length-word.Length)>1)return false;
        int i=0,j=0,errors=0;
        while(i<term.Length&&j<word.Length){
            if(term[i]==word[j]){i++;j++;continue;}
            if(++errors>1)return false;
            if(term.Length>=word.Length)i++;
            if(word.Length>=term.Length)j++;
        }
        return errors+term.Length-i+word.Length-j<=1;
    }
    internal static PaletteEntry[] Filter(IEnumerable<PaletteEntry> entries,string category,string query,PaletteState state){
        var terms=Terms(query??"");
        int Score(PaletteEntry e,bool fuzzy){
            var label=Terms(e.Label,64);var aliases=Terms(e.Aliases,64);var detail=Terms(e.Category+" "+e.Description,64);
            int score=0;
            foreach(string t in terms){
                int point=label.Contains(t)?24:label.Any(w=>w.StartsWith(t,StringComparison.Ordinal))?16:
                    aliases.Contains(t)?10:detail.Contains(t)?7:
                    aliases.Concat(detail).Any(w=>w.StartsWith(t,StringComparison.Ordinal))?4:
                    fuzzy&&label.Concat(aliases).Any(w=>Near(t,w))?2:0;
                if(point==0)return -1;
                score+=point;
            }
            if(terms.Length>0&&e.Label.Contains(string.Join(" ",terms),StringComparison.OrdinalIgnoreCase))score+=30;
            if(category!="Recent")score+=(state.Favorites.Contains(e.Id)?2:0)+(state.Recent.Contains(e.Id)?1:0);
            return score;
        }
        var eligible=entries.Where(e=>category switch{"All"=>true,"Favourites"=>state.Favorites.Contains(e.Id),"Recent"=>state.Recent.Contains(e.Id),_=>e.Category==category}).ToArray();
        var ranked=eligible.Select(e=>(Entry:e,Score:Score(e,false))).Where(x=>x.Score>=0).ToArray();
        if(ranked.Length==0&&terms.Length>0)ranked=eligible.Select(e=>(Entry:e,Score:Score(e,true))).Where(x=>x.Score>=0).ToArray();
        return ranked.OrderBy(x=>x.Entry.Disabled!=null).ThenByDescending(x=>x.Score)
            .ThenBy(x=>category=="Recent"?state.Recent.IndexOf(x.Entry.Id):0).ThenBy(x=>x.Entry.Label,StringComparer.OrdinalIgnoreCase).Select(x=>x.Entry).ToArray();
    }
    internal static void Check(){
        var x=Describe("Model proficiency benchmark",()=>Task.CompletedTask,true,true);
        var y=Describe("Project MCP tools",()=>Task.CompletedTask,false,true);
        if(Filter([x,y],"All","ram regression",new()).Single()!=x||y.Disabled==null||Filter([x,y],"Favourites","",new()).Length!=0)throw new IOException("Command palette fixture failed.");
        var state=new PaletteState();state.Use(x.Id);if(Filter([x,y],"Recent","",state).Single()!=x)throw new IOException("Recent command fixture failed.");
        if(Filter([x,y],"All","how do I change the ram reserve",state).FirstOrDefault()!=x||Filter([x,y],"All","proficency",state).Single()!=x)throw new IOException("Natural language/typo command fixture failed.");
        var research=Describe("Research notebook and source review",()=>Task.CompletedTask,true,true);
        if(Filter([research,x],"All","saved citations",state).Single()!=research)throw new IOException("Notebook command discovery fixture failed.");
        var recovery=Describe("Workflow recovery overview",()=>Task.CompletedTask,true,true);
        var learning=Describe("Learning evidence",()=>Task.CompletedTask,true,true);
        var hub=Describe("Workspace hub",()=>Task.CompletedTask,true,true);
        if(Filter([x,y,recovery,learning,hub],"All","uncertain restart",state).FirstOrDefault()!=recovery||
            Filter([x,y,recovery,learning,hub],"All","cross session writing",state).FirstOrDefault()!=learning||
            Filter([hub,x],"All","feature hub",state).FirstOrDefault()!=hub)
            throw new IOException("Recovery and learning discovery fixture.");
        state.Use(research.Id);state.Favorites.Add(x.Id);
        if(Filter([research,x],"Recent","",state).First()!=research)throw new IOException("Recent command ordering fixture failed.");
    }
}
