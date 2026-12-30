using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalDesk;

internal sealed record PromptTemplate(string Id,string Name,string Body,string? ChatId){
    public override string ToString()=>Name+" ("+(ChatId==null?"any chat":"this chat only")+")";
}

internal static class PromptTemplateLibrary{
    const int FileLimit=8_000_000, BodyLimit=8000, RenderLimit=24000;
    static readonly Regex Token=new(@"\{\{([A-Za-z][A-Za-z0-9_]{0,31})\}\}",RegexOptions.CultureInvariant);
    static string FileAt(string root)=>Path.Combine(root,"private-prompt-templates.json");
    internal static PromptTemplate Make(string? id,string? name,string? body,string? chatId){
        var item=new PromptTemplate(id??Guid.NewGuid().ToString("N"),name?.Trim()??"",body?.Trim()??"",chatId);
        Validate(item);return item;
    }
    static void Validate(PromptTemplate item){
        if(!Guid.TryParseExact(item.Id,"N",out _)||string.IsNullOrWhiteSpace(item.Name)||item.Name.Length>100||
            item.Name.Any(char.IsControl)||string.IsNullOrWhiteSpace(item.Body)||item.Body.Length>BodyLimit||
            item.ChatId!=null&&!Guid.TryParseExact(item.ChatId,"N",out _))
            throw new IOException("Enter a name (up to 100 characters) and prompt (up to 8,000 characters), within a valid chat scope.");
        var remainder=Token.Replace(item.Body,"");
        if(remainder.Contains("{{")||remainder.Contains("}}")||Variables(item).Length>12)
            throw new IOException("Use at most 12 variables like {{topic}}; names start with a letter.");
    }
    internal static bool Visible(PromptTemplate item,string chatId)=>item.ChatId==null||item.ChatId==chatId;
    internal static string[] Variables(PromptTemplate item)=>Token.Matches(item.Body).Select(m=>m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();
    internal static string Render(PromptTemplate item,string chatId,IReadOnlyDictionary<string,string?> values){
        Validate(item);
        if(!Visible(item,chatId))throw new IOException("This prompt belongs to another chat.");
        var bindings=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var name in Variables(item)){
            if(!values.TryGetValue(name,out var value)||string.IsNullOrWhiteSpace(value)||value.Length>4000)
                throw new IOException("Fill in "+name+" (up to 4,000 characters).");
            bindings.Add(name,value);
        }
        // Replace once; user-entered values are never recursively interpolated or saved.
        string result=Token.Replace(item.Body,m=>bindings[m.Groups[1].Value]);
        if(result.Length>RenderLimit)throw new IOException("The filled prompt exceeds 24,000 characters.");
        return result;
    }
    internal static List<PromptTemplate> Read(string root){
        string path=FileAt(root);
        if(!File.Exists(path))return [];
        using var stream=File.OpenRead(path);
        if(stream.Length>FileLimit)throw new IOException("The private prompt library is too large.");
        var items=JsonSerializer.Deserialize<List<PromptTemplate>>(stream)??throw new IOException("The private prompt library is invalid.");
        CheckItems(items);return items;
    }
    static void CheckItems(List<PromptTemplate> items){
        if(items.Count>100||items.Any(x=>x==null)||items.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=items.Count)
            throw new IOException("The private prompt library has invalid or too many entries.");
        foreach(var item in items)Validate(item);
    }
    internal static void Save(string root,List<PromptTemplate> items){
        CheckItems(items);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(items);
        if(bytes.Length>FileLimit)throw new IOException("The private prompt library is too large.");
        Directory.CreateDirectory(root);
        string path=FileAt(root),temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){stream.Write(bytes);stream.Flush(true);}File.Move(temp,path,true);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

internal static class CompactRunExport{
    internal sealed record Selection(int Ordinal,ChatMessage Run,ChatMessage? Request){
        public override string ToString()=>$"Run {Ordinal}  |  "+(Run.ReadOnlyAudit?"Read-only audit":Run.Successful?"Finished":"Needs attention or unfinished");
    }
    internal static Selection[] Select(Conversation conversation){
        ChatMessage? request=null;int ordinal=0;var rows=new List<Selection>();
        foreach(var message in conversation.Messages){
            if(message.Role=="user")request=message;
            else if(message.Role=="assistant")rows.Add(new(++ordinal,message,request));
        }
        return rows.TakeLast(100).Reverse().ToArray();
    }
    static string Limited(string? s){if(string.IsNullOrEmpty(s))return "";const int cap=12000;if(s.Length<=cap)return s;return s[..(char.IsHighSurrogate(s[cap-1])?cap-1:cap)]+"\n[Excerpt truncated]";}
    // Indented code blocks keep opted-in text inert even if an external Markdown reader renders it.
    static void AppendPlain(StringBuilder output,string label,string? source){
        output.AppendLine().AppendLine("## "+label+" (user-selected, untrusted text)").AppendLine();
        foreach(var line in Limited(source).Replace("\r\n","\n").Replace('\r','\n').Split('\n'))
            output.Append("    ").AppendLine(line);
    }
    internal static string Create(Selection selected,bool includeRequest=false,bool includeReply=false){
        var reply=selected.Run;
        // Allowlist derived values, never user/model strings, names, IDs, paths, prompts, diffs, logs or attachments.
        var text=new StringBuilder("# LocalDesk run report\n\n");
        text.AppendLine("- Outcome: "+(reply.Successful?"Finished":reply.CompletedAt.HasValue?"Needs attention":"Completion not recorded"));
        text.AppendLine("- Scope: "+(reply.ReadOnlyAudit?"Read-only audit":"Conversation or project run"));
        text.AppendLine("- Build: "+(reply.BuildCheck==null?"Not recorded":reply.BuildCheck.ExitCode==0?"Passed":"Failed"));
        text.AppendLine("- Focused check: "+(reply.Focused==null?"Not recorded":reply.Focused.Passed?"Passed":"Failed"));
        text.AppendLine("- Verified file changes: "+reply.VerifiedFiles.Count(x=>!x.Undone));
        text.AppendLine("- Document references: "+Math.Max(reply.DocumentSources.Count,reply.DocumentEvidence.Count));
        text.AppendLine("- Recorded agent stages: "+reply.IntelligenceSteps.Count);
        if(!includeRequest&&!includeReply)text.AppendLine("\nSource content excluded.");
        if(includeRequest)AppendPlain(text,"Preceding user message",selected.Request?.Text);
        if(includeReply)AppendPlain(text,"Original reply",reply.Text);
        return text.ToString();
    }
}
