using System.Text.RegularExpressions;
namespace LocalDesk;
internal static class BasaltRetryHistory
{
    internal static string Normal(string text)=>Regex.Replace(text.Trim(),@"\s+"," ").TrimEnd('.','!','?').Trim();
    internal static bool IsStandalone(string text)
        =>text.Length>=100&&Regex.IsMatch(text,@"^\s*(write|implement|create|design|generate|explain|calculate|solve)\b",RegexOptions.IgnoreCase)
        &&!Regex.IsMatch(text,@"\b(previous|earlier|above|last answer|as before|same as|continue|revise|rewrite|modify|update|that code|this code|our discussion|as discussed|again|follow.up|attached)\b",RegexOptions.IgnoreCase);
    internal static (string Role,string Text)[] Prepare(IEnumerable<(string Role,string Text)> history,string request,string notes,out bool repeat){
        var turns=history.ToArray();
        repeat=notes.Length==0&&IsStandalone(request)&&turns.Length>=3&&turns[^1].Role=="user"&&Normal(turns[^1].Text)==Normal(request)
            &&turns.Take(turns.Length-1).Any(t=>t.Role=="user"&&Normal(t.Text)==Normal(request));
        return repeat?[("user",request)]:turns;
    }
    internal static void Check(){
        const string q="Write a C# asynchronous task scheduler supporting cancellation, exponential backoff, persistent task state and a configurable concurrency limit. Include error handling and unit tests.";
        (string Role,string Text)[] turns=[("user",q),("assistant",new string('x',33000)),("user",q.TrimEnd('.'))];
        var result=Prepare(turns,q.TrimEnd('.'),"",out var repeated);
        if(!repeated||result.Length!=1||result[0].Text!=q.TrimEnd('.')||turns.Length!=3)throw new IOException("Standalone retry history regression.");
        if(Prepare(turns,q,"Preserve user preference",out repeated).Length!=3||repeated)throw new IOException("Carry-forward notes lost.");
        const string dependent="Write an improved version of the previous asynchronous task scheduler, retaining the exact API and adding cancellation tests.";
        if(Prepare([("user",dependent),("assistant","code"),("user",dependent)],dependent,"",out repeated).Length!=3||repeated)throw new IOException("Context-dependent task was isolated.");
    }
}
