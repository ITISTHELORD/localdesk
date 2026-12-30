using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
namespace LocalDesk;
public sealed record DeskSkill(string Id,string Name,string Description,string Keywords,string Instructions,bool Enabled)
{
    public override string ToString()=>(Enabled?"Enabled · ":"Disabled · ")+Name;
}
internal static class SkillLibrary
{
    static string FileFor(string root)=>Path.Combine(root,"skills-library.json");
    internal static DeskSkill[] Builtins()=>[
        new("author-voice","Author voice","Improve prose while preserving author voice.","rewrite,polish,creative writing,edit prose","Preserve the author's individual register, rhythm and dialogue. Keep concrete details. Flag only repetitive phrasing that genuinely weakens the passage. Avoid stock rhetorical contrasts, generic imagery and dramatic filler. Do not equate style patterns with proof of AI authorship.",true),
        new("research-evidence","Evidence-first research","Structure grounded answers and distinguish evidence from inference.","research,literature review,compare sources","Identify the question and relevant evidence. Distinguish source facts, inference and unknowns. Cite only sources actually consulted. Do not claim to have searched or verified anything that was not available.",true),
        new("interface-review","Interface review","Practical interface design review.","interface design,ui design,accessibility,redesign,typography","Focus on the task the user wants to complete. Check hierarchy, spacing, text contrast, responsive layout, keyboard focus, readable error states and accessibility. Avoid decorative cards or animations that impede use. Offer a concrete improvement and a verification checklist.",true),
        new("learning-coach","Learning coach","Adaptive learning and explanations.","teach me,help me learn,tutor,learning plan","Identify prerequisites, explain concepts in manageable steps, and use short practice questions where useful. Adjust difficulty to evidence of understanding. Do not infer permanent ability from a single response.",true),
        new("code-review","Code review","Maintainable, minimal changes.","code review,refactor,regression test","Prioritise correctness, scope, maintainability and minimal changes. Identify dependencies and affected tests. Separate verified results from proposed changes. Do not run tools or claim to edit files without the relevant capability and approval.",true)];
    internal static List<DeskSkill> Read(string root)
    {
        var path=FileFor(root);
        if(!File.Exists(path))return Builtins().ToList();
        if(new FileInfo(path).Length>1_000_000)throw new IOException("Skill library is too large.");
        return JsonSerializer.Deserialize<List<DeskSkill>>(File.ReadAllText(path))??[];
    }
    internal static void Save(string root,List<DeskSkill> items)
    {
        if(items.Count>100||items.Any(s=>s.Id.Length>100||s.Name.Length>100||s.Description.Length>500||s.Keywords.Length>500||s.Instructions.Length>16000))throw new IOException("Skill library limits exceeded.");
        Directory.CreateDirectory(root);
        string path=FileFor(root),tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(tmp,JsonSerializer.Serialize(items));File.Move(tmp,path,true);}finally{File.Delete(tmp);}
    }
    internal static DeskSkill Parse(string markdown)
    {
        if(markdown.Length>20000)throw new IOException("SKILL.md exceeds the 20,000-character import limit.");
        var m=Regex.Match(markdown.Replace("\r\n","\n"),@"\A---\n(?<meta>[\s\S]*?)\n---\n(?<body>[\s\S]+)\z");
        if(!m.Success)throw new IOException("Expected SKILL.md YAML front matter delimited by ---.");
        string name=Regex.Match(m.Groups["meta"].Value,@"(?m)^name:\s*([a-z0-9][a-z0-9-]{0,62})\s*$").Groups[1].Value;
        if(name.Length==0)throw new IOException("Expected a simple lowercase skill name.");
        string desc=Regex.Match(m.Groups["meta"].Value,@"(?m)^description:[ \t]*([^\n]+)$").Groups[1].Value.Trim();
        if(desc is "|" or ">" or "|-" or ">-")desc="Imported skill; review its instructions.";
        if(desc.Length>500)desc=desc[..500];
        var body=m.Groups["body"].Value.Trim();if(body.Length>16000)throw new IOException("Skill instructions exceed 16,000 characters.");
        return new(Guid.NewGuid().ToString("N"),name,desc,"",body,false);
    }
    internal static DeskSkill[] Match(IEnumerable<DeskSkill> skills,string prompt)
        =>skills.Where(s=>s.Enabled&&s.Keywords.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Any(k=>k.Length>=3&&Regex.IsMatch(prompt,@"(?<![\p{L}\p{N}])"+Regex.Escape(k)+@"(?![\p{L}\p{N}])",RegexOptions.IgnoreCase))).Take(2).ToArray();
    internal static string Context(IEnumerable<DeskSkill> skills,string prompt)
    {
        var matches=Match(skills,prompt);var text=new System.Text.StringBuilder();
        foreach(var skill in matches){
            string content=skill.Instructions[..Math.Min(skill.Instructions.Length,1800)];
            text.AppendLine("Approved local skill guidance ("+skill.Name+"): "+content);
        }
        return text.ToString();
    }
    internal static void Check(string root)
    {
        var dir=Path.Combine(root,"skill-fixture-"+Guid.NewGuid().ToString("N"));
        try{
            var item=Parse("---\nname: sample-skill\ndescription: sample\n---\nUse an example.");
            if(item.Enabled||Match([item],"sample").Length!=0)throw new IOException("Imported skill enabled by default.");
            item=item with{Enabled=true,Keywords="sample task"};
            Save(dir,[item]);
            if(Match(Read(dir),"Please do a sample task.").Length!=1||Match(Read(dir),"unrelated").Length!=0)throw new IOException("Skill routing fixture failed.");
        }finally{if(Directory.Exists(dir))Directory.Delete(dir,true);}
    }
}
public sealed partial class MainWindow
{
    internal static DeskSkill? WorkflowSkill(ChatMessage message){
        if(!message.Successful||message.Role!="assistant")return null;
        var steps=new List<string>();
        string title,triggers;
        if(message.ReadOnlyAudit){
            title="Read-only project audit";triggers="review this extension,review this project";
            steps.Add("Inventory the selected sources and identify the review scope.");
            if(message.Text.Contains("ZIP inventories",StringComparison.Ordinal))steps.Add("Compare source and release archive inventories, including their test paths.");
            if(message.Text.Contains("Project code map",StringComparison.Ordinal))steps.Add("Use the code map to select file locations, then verify them against source.");
            if(message.Text.Contains("Source archive contains test files",StringComparison.Ordinal))steps.Add("Separate test inventory and saved results from checks actually run during the review.");
            steps.Add("Rank actionable findings by impact and cite the file and line. List existing features and historical checks separately.");
            steps.Add("Identify runtime evidence still needed before changing the project.");
        }else if(message.DocumentSources.Count>0||message.IntelligenceRoute?.Contains("attachment analysis",StringComparison.OrdinalIgnoreCase)==true){
            title="Document evidence review";triggers="review these documents,read these chapters";
            steps.Add("Identify the requested documents and record extraction coverage.");
            steps.Add("Retrieve relevant passages across the document and preserve source locations.");
            steps.Add("Check each claim against its passage and explain any coverage gaps.");
        }else if(message.CodeVerification!=null||message.IntelligenceSteps.Count>0){
            title="Reviewed local workflow";triggers="review this workflow";
            foreach(var step in message.IntelligenceSteps.Where(s=>s.Stage.Length is >0 and <=70 && s.Stage.All(c=>char.IsLetterOrDigit(c)||" -/".Contains(c))).Select(s=>s.Stage).Distinct().Take(8))
                steps.Add("Carry out the "+step+" stage and record its result.");
            if(message.CodeVerification!=null)steps.Add("Check compilation and report the observed result separately from behavioral tests.");
            if(steps.Count==0)return null;
        }else return null;
        return new(Guid.NewGuid().ToString("N"),title,"Editable draft from a completed "+(message.IntelligenceRoute??"local")+" run.",triggers,string.Join("\n",steps.Select((s,i)=>$"{i+1}. {s}")),false);
    }
    Task ShowSkillLibrary()=>EditSkillLibrary(null);
    async Task EditSkillLibrary(DeskSkill? draft)
    {
        if(busy||sendingRequest)return;
        var dlg=UtilityWindow("Local skill library",820,750);
        var note=EvidenceText("Text-only skills. Imported instructions are disabled until you review, set matching phrases and enable them. Only local chat and native writing use this library. Skills never grant tool permissions or execute scripts.");
        List<DeskSkill> items;
        try{items=SkillLibrary.Read(store.Root);}catch(Exception e){status.Text=e.Message;return;}
        var list=new ListBox{Height=145};
        var name=new TextBox{PlaceholderText="Name",MaxLength=100};
        var desc=new TextBox{PlaceholderText="Description",MaxLength=500};
        var keywords=new TextBox{PlaceholderText="Comma-separated trigger phrases",MaxLength=500};
        var body=new TextBox{AcceptsReturn=true,MinHeight=170,MaxLength=16000,TextWrapping=Avalonia.Media.TextWrapping.Wrap};
        var enabled=new CheckBox{Content="Enable automatic matching",IsChecked=false};
        var import=new TextBox{AcceptsReturn=true,MinHeight=75,MaxLength=20000,TextWrapping=Avalonia.Media.TextWrapping.Wrap,PlaceholderText="Paste SKILL.md (including --- metadata ---)"};
        string? selected=null;
        void Refresh(){list.ItemsSource=items.ToArray();}
        void Select(DeskSkill s){selected=s.Id;name.Text=s.Name;desc.Text=s.Description;keywords.Text=s.Keywords;body.Text=s.Instructions;enabled.IsChecked=s.Enabled;}
        list.SelectionChanged+=(_,_)=>{if(list.SelectedItem is DeskSkill s)Select(s);};
        var add=Button("New skill",(_,_)=>{list.SelectedIndex=-1;Select(new(Guid.NewGuid().ToString("N"),"","","","",false));});
        var save=Button("Save reviewed skill",(_,_)=>{
            try{
                if(string.IsNullOrWhiteSpace(name.Text)||string.IsNullOrWhiteSpace(body.Text))throw new IOException("Enter a name and instructions.");
                var skill=new DeskSkill(selected??Guid.NewGuid().ToString("N"),name.Text.Trim(),desc.Text??"",keywords.Text??"",body.Text,enabled.IsChecked==true);
                if(skill.Enabled&&string.IsNullOrWhiteSpace(skill.Keywords))throw new IOException("Enabled skills need trigger phrases.");
                var next=items.Where(x=>x.Id!=skill.Id).Append(skill).ToList();SkillLibrary.Save(store.Root,next);items=next;Refresh();Select(skill);note.Text="Skill saved.";
            }catch(Exception e){note.Text=e.Message;}
        });
        var remove=Button("Delete selected skill",(_,_)=>{
            if(selected==null)return;
            try{var next=items.Where(x=>x.Id!=selected).ToList();SkillLibrary.Save(store.Root,next);items=next;Refresh();selected=null;name.Text=body.Text=keywords.Text=desc.Text="";enabled.IsChecked=false;note.Text="Skill removed.";}catch(Exception e){note.Text=e.Message;}
        });
        var parse=Button("Preview pasted SKILL.md",(_,_)=>{try{list.SelectedIndex=-1;Select(SkillLibrary.Parse(import.Text??""));note.Text="Imported text preview only. Review it, choose triggers, enable if wanted, then save.";}catch(Exception e){note.Text=e.Message;}});
        dlg.Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(22),Spacing=8,Children={note,list,add,name,desc,keywords,body,enabled,save,remove,import,parse,Button("Close",(_,_)=>dlg.Close())}}};
        Refresh();if(draft!=null){Select(draft);note.Text="Review these proposed steps and triggers. Save the draft to keep it. Automatic matching is optional.";}await dlg.ShowDialog(this);
    }
    string LocalSkillContext(string prompt)
    {
        if(ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true)return "";
        try{
            var skills=SkillLibrary.Read(store.Root);var matches=SkillLibrary.Match(skills,prompt);
            if(matches.Length>0)AddActivity("skills","Matched approved local skills: "+string.Join(", ",matches.Select(s=>s.Name)));
            return SkillLibrary.Context(matches,prompt);
        }catch(Exception e){AddActivity("skills","Skill library unavailable: "+AdaptiveIntelligence.ClipReason(e.Message));return "";}
    }
}
