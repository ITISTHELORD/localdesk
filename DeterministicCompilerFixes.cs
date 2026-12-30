using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class DeterministicCompilerFixes
{
    internal static string Propose(string draft,ChatCompileResult? compile,out string[] actions){
        actions=[];
        if(compile?.Status!="Compiler errors")return draft;
        var source=ChatAnswerChecks.Sources(draft);
        var trees=source.Select(CSharpSourceRoles.Parse).ToArray();
        var result=draft;var changes=new List<string>();
        var diagnostics=Regex.Matches(compile.Detail,@"Source(\d+)\.cs\((\d+),(\d+)\): error (CS1061|CS0117|CS0246|CS0103|CS1547|CS1520): ([^\r\n]+)");
        foreach(Match d in diagnostics){
            if(!int.TryParse(d.Groups[1].Value,out int f)||f>=trees.Length||!int.TryParse(d.Groups[2].Value,out int line)||!int.TryParse(d.Groups[3].Value,out int col))continue;
            var tree=trees[f];var lines=tree.SyntaxTree.GetText().Lines;
            if(line<1||line>lines.Count||col<1||col>lines[line-1].Span.Length+1)continue;
            int pos=lines[line-1].Start+col-1;
            var token=tree.FindToken(pos);
            string idText=token.ValueText;
            if(d.Groups[4].Value=="CS1520"){
                var ctor=token.Parent?.AncestorsAndSelf().OfType<ConstructorDeclarationSyntax>().FirstOrDefault();
                if(ctor?.Parent is TypeDeclarationSyntax owner&&ctor.Identifier.ValueText!=owner.Identifier.ValueText&&
                   ctor.Identifier.ValueText.StartsWith(owner.Identifier.ValueText,StringComparison.Ordinal)&&
                   Regex.IsMatch(ctor.Identifier.ValueText[owner.Identifier.ValueText.Length..],@"^_?(?:Refined|Final|Improved|Corrected|Revised|V[2-9])$")&&
                   !owner.Members.OfType<ConstructorDeclarationSyntax>().Any(c=>c!=ctor&&c.ParameterList.Parameters.Select(p=>p.Type?.ToString()).SequenceEqual(ctor.ParameterList.Parameters.Select(p=>p.Type?.ToString())))){
                    var corrected=ctor.WithIdentifier(SyntaxFactory.Identifier(owner.Identifier.ValueText).WithTriviaFrom(ctor.Identifier));
                    if(Replace(f,tree.ReplaceNode(ctor,corrected),"Corrected unambiguous mismatched constructor name to "+owner.Identifier.ValueText+"."))break;
                }
            }
            if(d.Groups[4].Value=="CS1547"){
                // Only repair Task<void>, not arbitrary generic types or custom Task declarations.
                var invalid=tree.DescendantNodes().OfType<GenericNameSyntax>().Where(g=>g.Identifier.ValueText=="Task"&&g.TypeArgumentList.Arguments.Count==1&&g.TypeArgumentList.Arguments[0].ToString()=="void").ToArray();
                bool custom=trees.Any(t=>t.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(n=>n.Identifier.ValueText=="Task")||t.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u=>u.Alias?.Name.Identifier.ValueText=="Task"));
                if(invalid.Any(g=>g.FullSpan.Contains(pos))&&!custom){
                    var next=tree.ReplaceNodes(invalid,(g,_)=>SyntaxFactory.IdentifierName("Task").WithTriviaFrom(g));
                    if(!next.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u=>u.Name?.ToString()=="System.Threading.Tasks"))
                        next=AddUsing(next,"System.Threading.Tasks",source[f]);
                    if(Replace(f,next,"Replaced invalid Task<void> with Task and ensured its framework import."))break;
                }
            }
            if(d.Groups[4].Value is "CS0246" or "CS0103"){
                var known=new Dictionary<string,string>{
                    ["DateTime"]="System",["DateTimeOffset"]="System",["TimeSpan"]="System",["ArgumentException"]="System",["ArgumentNullException"]="System",["InvalidOperationException"]="System",["Exception"]="System",["IDisposable"]="System",["Func"]="System",["Action"]="System",
                    ["Task"]="System.Threading.Tasks",["ValueTask"]="System.Threading.Tasks",["CancellationToken"]="System.Threading",["CancellationTokenSource"]="System.Threading",["SemaphoreSlim"]="System.Threading",["Interlocked"]="System.Threading",
                    ["List"]="System.Collections.Generic",["Dictionary"]="System.Collections.Generic",["IEnumerable"]="System.Collections.Generic",["LinkedList"]="System.Collections.Generic",["LinkedListNode"]="System.Collections.Generic",
                    ["File"]="System.IO",["Path"]="System.IO",["FileStream"]="System.IO",["IOException"]="System.IO",["StringBuilder"]="System.Text",["JsonSerializer"]="System.Text.Json"};
                if(known.TryGetValue(idText,out var ns)&&d.Groups[5].Value.Contains("'"+idText+"'",StringComparison.Ordinal)
                    &&!tree.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u=>u.Name?.ToString()==ns)){
                    if(Replace(f,AddUsing(tree,ns,source[f]),"Added "+ns+" for compiler-identified "+idText+"."))break;
                }
            }
            var access=token.Parent?.AncestorsAndSelf().OfType<MemberAccessExpressionSyntax>().FirstOrDefault();
            if(access==null)continue;
            if(d.Groups[4].Value=="CS1061"&&access.Name.Identifier.ValueText=="First"&&Regex.IsMatch(d.Groups[5].Value,@"'ICollection<[^']+>' does not contain a definition for 'First'")&&
                !tree.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u=>u.Name?.ToString()=="System.Linq")){
                var added=tree.AddUsings(SyntaxFactory.UsingDirective(SyntaxFactory.ParseName("System.Linq")).NormalizeWhitespace().WithTrailingTrivia(SyntaxFactory.EndOfLine(source[f].Contains("\r\n")?"\r\n":"\n")));
                if(Replace(f,added,"Added System.Linq for compiler-identified ICollection.First."))break;
            }
            if(d.Groups[4].Value=="CS0117"&&access.Expression is IdentifierNameSyntax id&&Regex.IsMatch(id.Identifier.ValueText,@"(?:ErrorType|ErrorKind|ErrorCode)$")&&
                Regex.IsMatch(access.Name.Identifier.ValueText,@"^(?:Unexpected|Invalid|Malformed)[A-Z]\w+$")&&access.Ancestors().OfType<ThrowStatementSyntax>().Any()&&
                d.Groups[5].Value.Contains("'"+id.Identifier.ValueText+"' does not contain a definition for '"+access.Name.Identifier.ValueText+"'",StringComparison.Ordinal)){
                var enums=trees.SelectMany((t,i)=>t.DescendantNodes().OfType<EnumDeclarationSyntax>().Where(e=>e.Identifier.ValueText==id.Identifier.ValueText).Select(e=>(Index:i,Enum:e))).ToArray();
                if(enums.Length!=1)continue;
                var (index,en)=enums[0];
                if(en.AttributeLists.Count!=0||en.BaseList!=null||en.Members.Any(m=>m.EqualsValue!=null||m.Identifier.ValueText==access.Name.Identifier.ValueText))continue;
                // Only append to a local, implicit-value error enum. Existing values
                // remain unchanged; never guess missing members of external types.
                var replacement=en.AddMembers(SyntaxFactory.EnumMemberDeclaration(access.Name.Identifier.ValueText)).NormalizeWhitespace(eol:source[index].Contains("\r\n")?"\r\n":"\n").WithTriviaFrom(en);
                if(Replace(index,trees[index].ReplaceNode(en,replacement),"Appended explicitly referenced local error enum member "+access.Name.Identifier.ValueText+"."))break;
            }
        }
        actions=changes.ToArray();return result;
        bool Replace(int file,CompilationUnitSyntax updated,string description){
            var loc=ChatAnswerChecks.SourceLocations(draft)[file];
            string old=loc.Text,code=updated.ToFullString();if(old==code)return false;
            result=result.Remove(loc.Start,loc.Length).Insert(loc.Start,code);changes.Add(description);return true;
        }
    }
    static CompilationUnitSyntax AddUsing(CompilationUnitSyntax tree,string ns,string source)=>tree.AddUsings(
        SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(ns)).NormalizeWhitespace().WithTrailingTrivia(SyntaxFactory.EndOfLine(source.Contains("\r\n")?"\r\n":"\n")));
    internal static bool RemovesBlockingTaskVoid(ChatCompileResult? before,ChatCompileResult? after,string[] actions)=>actions.Any(a=>a.StartsWith("Replaced invalid Task<void>"))&&before?.Status=="Compiler errors"&&before.Detail.Contains("error CS1547")&&after is {Status:"Compiled" or "Compiler errors"}&&!after.Detail.Contains("error CS1547");
    internal static async Task Check(CancellationToken ct){
        var f=new string((char)96,3);
        string Fence(string s)=>f+"csharp\n"+s+"\n"+f;
        string[] fixtures=[
            Fence("using System.Collections.Generic;\npublic class Fixture { public int First(ICollection<int> values) => values.First(); }"),
            Fence("using System;\npublic enum ParseErrorType { None, InvalidInput }\npublic class Fixture { public void Parse(){ throw new Exception(ParseErrorType.UnexpectedCharacter.ToString()); } }"),
            Fence("public class Fixture { public DateTime Now()=>DateTime.UtcNow; }"),
            Fence("using System.Threading.Tasks;\npublic interface Fixture { Task<void> Save(); Task<void> Close(); }"),
            Fence("public class Fixture { public Fixture_Refined(int n) { } }")
        ];
        foreach(var draft in fixtures){
            var before=await ChatAnswerChecks.Compile("Write C#",draft,ct);
            var fixedDraft=Propose(draft,before,out var actions);
            var after=await ChatAnswerChecks.Compile("Write C#",fixedDraft,ct);
            if(before?.Status!="Compiler errors"||actions.Length!=1||after?.Status!="Compiled"||!CSharpSourceRoles.PreservesSyntax(draft,fixedDraft))throw new IOException("Deterministic compiler fixture failed: "+before+" / "+after+" / "+string.Join(";",actions));
        }
    }
}
