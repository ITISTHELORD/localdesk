using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class CsvEdgeEvidence
{
    internal static StaticRisk[] Risks(string[] sources){
        var risks=new List<StaticRisk>();
        for(int file=0;file<sources.Length;file++){
            var root=CSharpSourceRoles.Parse(sources[file]);
            foreach(var m in root.DescendantNodes().OfType<MethodDeclarationSyntax>()){
                if(!Regex.IsMatch(m.Identifier.ValueText,"Parse|Read",RegexOptions.IgnoreCase))continue;
                var variables=BehaviorEvidence.Direct(m).OfType<VariableDeclaratorSyntax>().ToArray();
                var quote=variables.FirstOrDefault(v=>Regex.IsMatch(v.Identifier.ValueText,@"^(?:inQuotes?|isQuoted|insideQuotes?|insideQuotedField)$",RegexOptions.IgnoreCase));
                if(quote==null)continue;
                var loops=BehaviorEvidence.Direct(m).OfType<ForStatementSyntax>().Cast<StatementSyntax>().Concat(BehaviorEvidence.Direct(m).OfType<ForEachStatementSyntax>()).Concat(BehaviorEvidence.Direct(m).OfType<WhileStatementSyntax>()).ToArray();
                if(loops.Length==0)continue;
                // Exact narrow pattern: final emission guarded solely by two
                // nonzero collection/buffer counts. Empty quoted-only input has no content.
                foreach(var test in BehaviorEvidence.Direct(m).OfType<IfStatementSyntax>().Where(x=>x.SpanStart>loops.Max(l=>l.Span.End))){
                    if(test.Condition is BinaryExpressionSyntax or&&or.IsKind(SyntaxKind.LogicalOrExpression)&&CountPositive(or.Left)&&CountPositive(or.Right)&&BehaviorEvidence.Direct(test.Statement).OfType<InvocationExpressionSyntax>().Any(c=>BehaviorEvidence.Name(c)=="Add")){
                        if(!variables.Any(v=>Regex.IsMatch(v.Identifier.ValueText,"fieldStarted|hasField|recordStarted|hasRecord|quoteClosed|wasQuoted",RegexOptions.IgnoreCase)))
                            risks.Add(new("csv-empty-record",file,test.GetLocation().GetLineSpan().StartLinePosition.Line+1,"Final record emission depends on nonempty field/record buffers only. An input consisting of one empty quoted field may disappear; track field presence independently of text length."));
                    }
                }
                // Identify a quote-opening branch that only switches the bool on,
                // without checking whether the unquoted field already has text.
                string name=quote.Identifier.ValueText;
                foreach(var test in BehaviorEvidence.Direct(m).OfType<IfStatementSyntax>()){
                    if(test.Condition is not BinaryExpressionSyntax comparison||!comparison.IsKind(SyntaxKind.EqualsExpression)||
                        !Regex.IsMatch(comparison.ToString(),"quote|\\u0027\\u0022\\u0027",RegexOptions.IgnoreCase))continue;
                    var body=test.Statement is BlockSyntax b?b.Statements.ToArray():[test.Statement];
                    if(body.Length==1&&body[0] is ExpressionStatementSyntax e&&e.Expression is AssignmentExpressionSyntax a&&a.Left.ToString()==name&&a.Right.IsKind(SyntaxKind.TrueLiteralExpression)&&
                        !test.Ancestors().OfType<IfStatementSyntax>().Any(x=>x.Condition.ToString().Contains("Length",StringComparison.Ordinal)||x.Condition.ToString().Contains("fieldStart",StringComparison.OrdinalIgnoreCase))){
                        risks.Add(new("csv-quote-state",file,test.GetLocation().GetLineSpan().StartLinePosition.Line+1,"Quote-opening branch unconditionally enters quoted state. Check malformed embedded quotes and enforce delimiter/newline/EOF immediately after the closing quote."));break;
                    }
                }
            }
        }
        return risks.GroupBy(r=>(r.Id,r.File,r.Line)).Select(g=>g.First()).Take(4).ToArray();
    }
    static bool CountPositive(ExpressionSyntax x)=>x is BinaryExpressionSyntax b&&b.IsKind(SyntaxKind.GreaterThanExpression)&&b.Left is MemberAccessExpressionSyntax a&&a.Name.Identifier.ValueText is "Count" or "Length"&&b.Right.ToString()=="0";
    internal static void Check(){
        string unsafeCode="class Parser { void Parse(string input){bool inQuotes=false; foreach(char c in input){if(c==quote){inQuotes=true;}} if(field.Length>0 || fields.Count>0){records.Add(fields);}} }";
        if(!Risks([unsafeCode]).Select(r=>r.Id).ToHashSet().SetEquals(["csv-empty-record","csv-quote-state"]))throw new IOException("CSV edge warning fixture failed.");
        string safeCode="class Parser { void Parse(string input){bool inQuotes=false; bool fieldStarted=false; foreach(char c in input){if(c==quote){if(field.Length>0)throw new System.Exception();inQuotes=true;}} if(fieldStarted || fields.Count>0){records.Add(fields);}} }";
        if(Risks([safeCode]).Length!=0)throw new IOException("CSV safe fixture flagged.");
    }
}
