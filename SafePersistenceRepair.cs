using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
namespace LocalDesk;
internal static class SafePersistenceRepair
{
    // Only the precise same-directory temporary-file pattern:
    // var temp = destination + ".tmp"; if(File.Exists(destination)) File.Delete(destination);
    // File.Move(temp,destination);. Never replace arbitrary delete operations.
    internal static string Propose(string draft,out string action){
        action="";
        var all=ChatAnswerChecks.Sources(draft).Select(CSharpSourceRoles.Parse).ToArray();
        if(all.Any(r=>r.DescendantNodes().Any(n=>n is BaseTypeDeclarationSyntax t&&t.Identifier.ValueText=="File"||
            n is VariableDeclaratorSyntax v&&v.Identifier.ValueText=="File"||n is ParameterSyntax p&&p.Identifier.ValueText=="File"||
            n is PropertyDeclarationSyntax prop&&prop.Identifier.ValueText=="File"||n is UsingDirectiveSyntax u&&u.Alias?.Name.Identifier.ValueText=="File")))return draft;
        foreach(var loc in ChatAnswerChecks.SourceLocations(draft)){
            var root=CSharpSourceRoles.Parse(loc.Text);
            // Avoid guessing the meaning of shadowed/aliased File.
            if(root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t=>t.Identifier.ValueText=="File")||root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u=>u.Alias?.Name.Identifier.ValueText=="File"))continue;
            foreach(var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>()){
                foreach(var block in BehaviorEvidence.Direct(method).OfType<BlockSyntax>()){
                    for(int i=0;i+1<block.Statements.Count;i++){
                        if(block.Statements[i] is not IfStatementSyntax guard||guard.Else!=null||guard.Condition is not InvocationExpressionSyntax exists||!Call(exists,"Exists",1)||
                            block.Statements[i+1] is not ExpressionStatementSyntax moveStmt||moveStmt.Expression is not InvocationExpressionSyntax move||!Call(move,"Move",2))continue;
                        var single=guard.Statement is BlockSyntax b&&b.Statements.Count==1?b.Statements[0]:guard.Statement;
                        if(single is not ExpressionStatementSyntax delStmt||delStmt.Expression is not InvocationExpressionSyntax del||!Call(del,"Delete",1))continue;
                        if(new[]{exists,del,move}.Any(c=>BehaviorEvidence.Receiver(c)=="File")&&!root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u=>u.Name?.ToString()=="System.IO"&&u.Alias==null))continue;
                        string dest=move.ArgumentList.Arguments[1].Expression.ToString();
                        if(dest!=exists.ArgumentList.Arguments[0].Expression.ToString()||dest!=del.ArgumentList.Arguments[0].Expression.ToString()||
                           move.ArgumentList.Arguments[1].Expression is not (IdentifierNameSyntax or MemberAccessExpressionSyntax)||move.ArgumentList.Arguments[0].Expression is not IdentifierNameSyntax temp)continue;
                        string destName=dest.StartsWith("this.",StringComparison.Ordinal)?dest[5..]:dest;
                        if(!method.ParameterList.Parameters.Any(p=>p.Identifier.ValueText==destName&&p.Type?.ToString()=="string"&&p.Modifiers.Count==0)&&
                           !method.Ancestors().OfType<TypeDeclarationSyntax>().First().Members.OfType<FieldDeclarationSyntax>().Any(f=>f.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)&&f.Declaration.Type.ToString()=="string"&&f.Declaration.Variables.Any(v=>v.Identifier.ValueText==destName)))continue;
                        if(BehaviorEvidence.Direct(method).OfType<ArgumentSyntax>().Any(a=>a.RefKindKeyword.RawKind!=0&&(a.Expression.ToString()==dest||a.Expression.ToString()==temp.ToString())))continue;
                        var declarations=BehaviorEvidence.Direct(method).OfType<VariableDeclaratorSyntax>().Where(v=>v.Identifier.ValueText==temp.Identifier.ValueText&&v.SpanStart<guard.SpanStart).ToArray();
                        bool localTemp=declarations.Length==1&&SameDirectory(declarations[0].Initializer?.Value,dest);
                        if(!localTemp&&!ReadonlyTemp(method,temp.Identifier.ValueText,dest))continue;
                        // No intervening assignment to either path.
                        if(BehaviorEvidence.Direct(method).OfType<AssignmentExpressionSyntax>().Any(a=>a.SpanStart>(localTemp?declarations[0].SpanStart:method.SpanStart)&&a.SpanStart<move.SpanStart&&(a.Left.ToString()==dest||a.Left.ToString()==temp.ToString())))continue;
                        var replacement="global::System.IO.File.Move("+temp+", "+dest+", overwrite: true);";
                        action="Replaced same-directory delete-then-move with a single overwrite move; crash durability still unverified.";
                        return draft.Remove(loc.Start+guard.SpanStart,moveStmt.Span.End-guard.SpanStart).Insert(loc.Start+guard.SpanStart,replacement);
                    }
                }
            }
        }
        return draft;
    }
    static bool SameDirectory(ExpressionSyntax? expr,string dest)=>expr is BinaryExpressionSyntax add&&add.IsKind(SyntaxKind.AddExpression)&&add.Left.ToString()==dest&&add.Right is LiteralExpressionSyntax suffix&&suffix.Token.ValueText==".tmp";
    static bool ReadonlyTemp(MethodDeclarationSyntax method,string temp,string dest){
        var type=method.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if(type==null||type.Modifiers.Any(SyntaxKind.PartialKeyword)||dest.Contains('.'))return false;
        var fields=type.Members.OfType<FieldDeclarationSyntax>().Where(f=>f.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)&&!f.Modifiers.Any(SyntaxKind.StaticKeyword)&&f.Declaration.Type.ToString()=="string").SelectMany(f=>f.Declaration.Variables).ToArray();
        if(!fields.Any(v=>v.Identifier.ValueText==temp&&v.Initializer==null)||!fields.Any(v=>v.Identifier.ValueText==dest&&v.Initializer==null))return false;
        if(method.ParameterList.Parameters.Any(p=>p.Identifier.ValueText==temp||p.Identifier.ValueText==dest)||BehaviorEvidence.Direct(method).OfType<VariableDeclaratorSyntax>().Any(v=>v.Identifier.ValueText==temp||v.Identifier.ValueText==dest))return false;
        var ctors=type.Members.OfType<ConstructorDeclarationSyntax>().ToArray();
        if(ctors.Length!=1||ctors[0].Initializer!=null||ctors[0].Body==null||ctors[0].ParameterList.Parameters.Any(p=>p.Identifier.ValueText==dest||p.Identifier.ValueText==temp)||BehaviorEvidence.Direct(ctors[0]).OfType<VariableDeclaratorSyntax>().Any(v=>v.Identifier.ValueText==dest||v.Identifier.ValueText==temp))return false;
        var assignments=ctors[0].Body!.Statements.OfType<ExpressionStatementSyntax>().Select(s=>s.Expression).OfType<AssignmentExpressionSyntax>().ToArray();
        var da=assignments.Where(a=>a.Left.ToString()==dest||a.Left.ToString()=="this."+dest).ToArray();
        var ta=assignments.Where(a=>a.Left.ToString()==temp||a.Left.ToString()=="this."+temp).ToArray();
        if(da.Length!=1||ta.Length!=1||da[0].SpanStart>=ta[0].SpanStart||!SameDirectory(ta[0].Right,dest))return false;
        return BehaviorEvidence.Direct(ctors[0]).OfType<AssignmentExpressionSyntax>().Count(a=>a.Left.ToString() is var l&&(l==dest||l=="this."+dest||l==temp||l=="this."+temp))==2;
    }
    static bool Call(InvocationExpressionSyntax call,string name,int count)=>BehaviorEvidence.Name(call)==name&&BehaviorEvidence.Receiver(call) is "File" or "System.IO.File" or "global::System.IO.File"&&call.ArgumentList.Arguments.Count==count;
    internal static async Task Check(CancellationToken ct){
        var f=new string((char)96,3);
        string draft=f+"csharp\nusing System.IO; public class Fixture { void Save(string path){var temp=path+\".tmp\";File.WriteAllText(temp,\"value\");if(File.Exists(path)){File.Delete(path);}File.Move(temp,path);} }\n"+f;
        var next=Propose(draft,out var action);
        if(action.Length==0||!next.Contains("overwrite: true")||BehaviorEvidence.Risks(ChatAnswerChecks.Sources(next)).Any(r=>r.Id=="delete-before-move")|| (await ChatAnswerChecks.Compile("Write C#",next,ct))?.Status!="Compiled")throw new IOException("Atomic replacement fixture failed.");
        if(Propose(draft.Replace("path+\".tmp\"","\"other.tmp\""),out _)!=draft.Replace("path+\".tmp\"","\"other.tmp\""))throw new IOException("Unsafe unrelated path rewrite.");
        string fields=f+"csharp\nusing System.IO; public class Fixture { readonly string path; readonly string temp; public Fixture(string input){path=Path.GetFullPath(input);temp=path+\".tmp\";} void Save(){File.WriteAllText(temp,\"value\");if(File.Exists(path))File.Delete(path);File.Move(temp,path);} }\n"+f;
        var fixedFields=Propose(fields,out action);
        if(action.Length==0||(await ChatAnswerChecks.Compile("Write C#",fixedFields,ct))?.Status!="Compiled")throw new IOException("Readonly field atomic replacement fixture failed.");
        string wrong=fields.Replace("temp=path+\".tmp\"","temp=\"other.tmp\"");
        if(Propose(wrong,out _)!=wrong)throw new IOException("Unrelated readonly temporary file accepted.");
    }
}
