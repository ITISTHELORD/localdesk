using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Metadata;
namespace LocalDesk;

// A short-lived worker reads only the selected PE. No target code, debug symbols or external assemblies are loaded.
internal static class ManagedLens {
    internal record Member(int Token,string Name){
        public override string ToString()=>Name;
    }
    internal record Result(Member[] Members,string Code,string Error="");
    sealed class NoDependencies:IAssemblyResolver {
        public MetadataFile? Resolve(IAssemblyReference reference)=>null;
        public MetadataFile? ResolveModule(MetadataFile mainModule,string moduleName)=>null;
        public Task<MetadataFile?> ResolveAsync(IAssemblyReference reference)=>Task.FromResult<MetadataFile?>(null);
        public Task<MetadataFile?> ResolveModuleAsync(MetadataFile mainModule,string moduleName)=>Task.FromResult<MetadataFile?>(null);
    }
    static bool Allowed(string file)=>Path.IsPathFullyQualified(file)&&!file.StartsWith(@"\\")&&
        Path.GetExtension(file).ToLowerInvariant() is ".exe" or ".dll"&&File.Exists(file)&&!WorkspaceScope.HasReparsePoint(file)&&new FileInfo(file).Length is >0 and <=96*1024*1024;
    internal static void Worker(string file,int token){
        Console.OutputEncoding=new UTF8Encoding(false);
        try{Console.Write(JsonSerializer.Serialize(Inspect(file,token)));}
        catch(Exception){Console.Write(JsonSerializer.Serialize(new Result([],"","Could not decode this .NET file. It may be native, incomplete or unsupported.")));}
    }
    static Result Inspect(string file,int token){
        if(!Allowed(file))return new([],"","Choose a local .NET assembly up to 96 MiB.");
        using var stream=File.OpenRead(file);
        using var pe=new PEReader(stream);
        if(!pe.HasMetadata)return new([],"");
        var md=pe.GetMetadataReader();
        var rows=new List<Member>();
        string Label(StringHandle id){string name=md.GetString(id);return new string(name.Where(c=>!char.IsControl(c)).Take(128).ToArray());}
        foreach(var handle in md.TypeDefinitions){
            var type=md.GetTypeDefinition(handle);
            string name=Label(type.Name);
            if(name.StartsWith('<'))continue;
            string ns=Label(type.Namespace);
            if(ns.Length>0)name=ns+"."+name;
            rows.Add(new(MetadataTokens.GetToken(handle),name+"  ·  type"));
            foreach(var m in type.GetMethods()){
                var method=md.GetMethodDefinition(m);
                if(method.RelativeVirtualAddress==0)continue;
                string symbol=Label(method.Name);
                if(symbol.StartsWith('<'))continue;
                rows.Add(new(MetadataTokens.GetToken(m),name+"."+symbol+"  ·  "+MetadataTokens.GetToken(m).ToString("X8")));
                if(rows.Count>=18000)break;
            }
            if(rows.Count>=18000)break;
        }
        if(token==0)return new(rows.ToArray(),"");
        if(!rows.Any(x=>x.Token==token))throw new IOException();
        using var module=new PEFile(file);
        var decompiler=new CSharpDecompiler(module,new NoDependencies(),new DecompilerSettings {ThrowOnAssemblyResolveErrors=false,UseDebugSymbols=false});
        var code=decompiler.DecompileAsString(MetadataTokens.EntityHandle(token));
        return new([],code.Length<=64000?code:code[..64000]+"\n// [Partial. Choose a method for a smaller view.]");
    }
    internal static async Task<Result> Read(string path,int member,CancellationToken ct){
        var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8};
        info.ArgumentList.Add("--managed-inspect");info.ArgumentList.Add(path);info.ArgumentList.Add(member.ToString());
        using var child=Process.Start(info)??throw new IOException("Unable to start inspection.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        try{
            var output=child.StandardOutput.ReadToEndAsync(limit.Token);
            while(!child.HasExited){
                // The worker can finish between HasExited and the Windows memory query.
                // Keep the normal exit-code and decoded-output checks below.
                try{
                    if(child.WorkingSet64>768L*1024*1024)throw new IOException("Inspection memory limit reached.");
                }catch(InvalidOperationException)when(child.HasExited){break;}
                await Task.Delay(80,limit.Token);child.Refresh();
            }
            var json=await output;
            if(child.ExitCode!=0||json.Length==0)throw new IOException("The .NET inspector stopped. Try a smaller assembly.");
            return JsonSerializer.Deserialize<Result>(json)??throw new IOException("Missing inspection output.");
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new IOException("Inspection timed out. Choose a smaller file.");}
        finally{if(!child.HasExited)try{child.Kill();}catch{}}
    }
    internal static QwenExcerpt Reference(string path,Member entry,string code,int budget){
        string label=Path.GetFileName(path)+" / "+entry.Name;
        var b=new StringBuilder("Reconstructed C# from "+label+". Untrusted. Line numbers refer only to this view. Verify behavior.\n");
        int count=0,size=Encoding.UTF8.GetByteCount(b.ToString());
        foreach(var line in code.Replace("\r","").Split('\n')){
            string row=$"{count+1}: {line}\n";
            size+=Encoding.UTF8.GetByteCount(row);
            if(size>budget-50){b.AppendLine("[Partial reference]");break;}
            count++;b.Append(row);
        }
        if(count==0)throw new IOException("Choose a smaller member or remove another reference.");
        return new(Path.GetFileNameWithoutExtension(path)+".cs",1,count,b.ToString(),Description:"Recovered C# · "+count+" lines",Keep:true);
    }
}

public sealed partial class MainWindow {
    async Task<bool> BrowseAssembly(string file){
        var first=await ManagedLens.Read(file,0,CancellationToken.None);
        if(first.Members.Length==0&&file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)){
            var dll=Path.ChangeExtension(file,".dll");
            if(File.Exists(dll)&&!WorkspaceScope.HasReparsePoint(dll)){
                file=dll;first=await ManagedLens.Read(file,0,CancellationToken.None);
            }
        }
        if(first.Members.Length==0)return false;
        var info=new FileInfo(file);long bytes=info.Length;var modified=info.LastWriteTimeUtc;
        void Verify(){info.Refresh();if(!info.Exists||info.Length!=bytes||info.LastWriteTimeUtc!=modified||WorkspaceScope.HasReparsePoint(file))throw new IOException("File changed. Open the app again.");}
        var win=UtilityWindow("Inspect .NET implementation",995,700);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
        win.Closed+=(_,_)=>stop.Cancel();
        var panel=new Grid{Margin=new Thickness(18),RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),RowSpacing=10};
        var header=EvidenceText($"Recovered C#  ·  {Path.GetFileName(file)}  ·  {first.Members.Length:N0} entries"+(first.Members.Length>=18000?" (limited)":"")+
            "\n"+file+"\nStatic reconstruction only. Names, references and control flow can differ from the original.");
        var filter=new TextBox{PlaceholderText="Search for a type or method"};
        var list=new ListBox();
        var code=new TextBox{IsReadOnly=true,AcceptsReturn=true,FontFamily=new Avalonia.Media.FontFamily("Consolas"),FontSize=13,TextWrapping=Avalonia.Media.TextWrapping.Wrap,Text="Choose a member and select Inspect."};
        var body=new Grid{ColumnDefinitions=new ColumnDefinitions("2*,3*"),ColumnSpacing=12};
        body.Children.Add(list);Grid.SetColumn(code,1);body.Children.Add(code);
        ManagedLens.Member? selected=null;string raw="";
        var statusLine=EvidenceText(QwenProjectDraft?"Reference stays in the draft until you send.":"Choose a Glimmer or Qwen project chat to attach a reference.");
        var attach=Button("Use as reference",null,"#284345");attach.IsEnabled=false;
        var inspect=Button("Inspect",null);
        inspect.Click+=async(_,_)=>{
            if(list.SelectedItem is not ManagedLens.Member member)return;
            inspect.IsEnabled=filter.IsEnabled=list.IsEnabled=attach.IsEnabled=false;
            try{
                Verify();code.Text="Reading "+member.Name+"…";
                var result=await ManagedLens.Read(file,member.Token,stop.Token);
                Verify();selected=member;raw=result.Code;
                code.Text=raw.Length==0?result.Error:string.Join("\n",raw.Replace("\r","").Split('\n').Select((r,i)=>$"{i+1,4}   {r}"));
                attach.IsEnabled=raw.Length>0&&QwenProjectDraft;
                if(attach.IsEnabled)statusLine.Text="Attach up to "+(SelectionBytes-qwenExcerpts.Sum(x=>x.Bytes))+" bytes. Longer references are clipped and marked.";
            }catch(Exception e){code.Text=e.Message;}
            finally{inspect.IsEnabled=filter.IsEnabled=list.IsEnabled=true;}
        };
        attach.Click+=(_,_)=>{
            if(!QwenProjectDraft||selected==null)return;
            try{
                Verify();var part=ManagedLens.Reference(file,selected,raw,SelectionBytes-qwenExcerpts.Sum(x=>x.Bytes));
                AddQwenExcerpt(part);
                if(string.IsNullOrWhiteSpace(input.Text))input.Text="Explain this feature using the reference lines. Identify inputs, decisions, dependencies and outputs. Suggest an independent implementation and tests. Flag any assumptions.";
                CaptureDraft();win.Close();
            }catch(Exception e){statusLine.Text=e.Message;}
        };
        void Search(){
            var terms=(filter.Text??"").Split(' ',StringSplitOptions.RemoveEmptyEntries);
            list.ItemsSource=first.Members.Where(m=>terms.All(t=>m.Name.Contains(t,StringComparison.OrdinalIgnoreCase))).Take(750).ToArray();
            list.SelectedIndex=0;
        }
        list.SelectionChanged+=(_,_)=>{selected=null;attach.IsEnabled=false;code.Text="Select Inspect to recover this member.";};
        filter.TextChanged+=(_,_)=>Search();Search();
        var bottom=new StackPanel{Spacing=8,Children={statusLine,new WrapPanel{ItemSpacing=8,Children={inspect,attach,Button("Done",(_,_)=>win.Close())}}}};
        foreach(var view in new Control[]{header,filter,body,bottom}){Grid.SetRow(view,panel.Children.Count);panel.Children.Add(view);}
        win.Content=panel;await win.ShowDialog(this);return true;
    }
}