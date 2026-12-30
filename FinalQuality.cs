using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
namespace LocalDesk;
internal static class FinalQuality
{
    internal static string? Clean(string claim)
    {
        claim=Regex.Replace(claim.Trim(),@"\s+"," ");
        // Strip a trailing copied quotation or redundant interpretation label, not substantive sentences.
        var tail=Regex.Match(claim,@"\s+(?:The excerpt reads:|The raw\b|Interpretation:|Interpret\b|The excerpt confirms the\b)",RegexOptions.IgnoreCase);
        if(tail.Success)claim=claim[..tail.Index].Trim();
        if(claim.Length>=285||claim.Count(c=>c==(char)96)%2!=0||Regex.IsMatch(claim,@"\b(?:the|and|or|with|from|at|to|of|a|an|which|that|based on|Interpret)\s*[.,:]?$",RegexOptions.IgnoreCase)){
            var matches=Regex.Matches(claim,@"[.!?](?=\s|$)").Cast<Match>().Where(m=>m.Index>=15).ToArray();
            if(matches.Length==0)return null;
            claim=claim[..(matches[^1].Index+1)].Trim();
        }
        if(claim.Length<5||claim.Count(c=>c==(char)96)%2!=0||Regex.IsMatch(claim,@"\b(?:the|and|or|with|from|at|to|of|a|an|Interpret)\s*[.,:]?$",RegexOptions.IgnoreCase))return null;
        return claim;
    }
    internal static bool NeedsAttention(bool gap,int rejected,bool missing,string reviewer,bool explicitlyIndependent,bool auditUnresolved)
        =>gap||rejected>0||missing||auditUnresolved||(explicitlyIndependent&&(reviewer=="Unavailable"||reviewer.StartsWith("0 accepted")||reviewer.Contains("truncated")));
    internal static string QueryKey(string q)=>string.Join(" ",Regex.Matches(q.ToLowerInvariant(),@"[\p{L}\p{N}_\.]+").Select(m=>m.Value).Distinct().OrderBy(x=>x,StringComparer.Ordinal));
    internal static void Check()
    {
        if(Clean("The renderer supports animation. The excerpt reads: 'Its main'")!="The renderer supports animation."||Clean("The data confirms the")!=null||NeedsAttention(false,0,false,"3 accepted, 1 rejected",false,false)||!NeedsAttention(false,1,false,"4 accepted",false,false)||QueryKey("motion, keys")!=QueryKey("keys motion"))throw new Exception("Final quality regression.");
    }
}
internal static class DeskMath
{
    internal static decimal Evaluate(string expression)
    {
        if(expression.Length>256)throw new FormatException("Expression too long.");
        int pos=0,depth=0;
        void Space(){while(pos<expression.Length&&char.IsWhiteSpace(expression[pos]))pos++;}
        bool Eat(char c){Space();if(pos<expression.Length&&expression[pos]==c){pos++;return true;}return false;}
        decimal Atom(){
            if(++depth>24)throw new FormatException("Expression nesting too deep.");
            try{
                if(Eat('+'))return Atom();if(Eat('-'))return -Atom();
                if(Eat('(')){var v=Sum();if(!Eat(')'))throw new FormatException("Missing closing parenthesis.");return v;}
                Space();int start=pos;while(pos<expression.Length&&(char.IsAsciiDigit(expression[pos])||expression[pos]=='.'))pos++;
                if(start==pos||!decimal.TryParse(expression[start..pos],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number))throw new FormatException("Enter numbers and arithmetic operators only.");
                return number;
            }finally{depth--;}
        }
        decimal Product(){var n=Atom();while(true){if(Eat('*'))n*=Atom();else if(Eat('/'))n/=Atom();else if(Eat('%'))n%=Atom();else return n;}}
        decimal Sum(){var n=Product();while(true){if(Eat('+'))n+=Product();else if(Eat('-'))n-=Product();else return n;}}
        var result=Sum();Space();if(pos!=expression.Length)throw new FormatException("Unexpected character.");return result;
    }
    internal static void Check(){if(Evaluate("(80*0.85)*1.10")!=74.8m||Evaluate("17*24-35")!=373||Evaluate("-(2+3)*4")!=-20)throw new Exception("Calculator test failed.");try{Evaluate("1/0");throw new Exception("Division guard failed.");}catch(DivideByZeroException){}}
}
public sealed partial class MainWindow
{
    readonly DispatcherTimer idleWarmTimer=new(){Interval=TimeSpan.FromSeconds(30)};
    bool warmAttempted;
    void ConfigureIdleWarmup(bool preview)
    {
        if(preview)return;
        idleWarmTimer.Tick+=async(_,_)=>{
            if(basaltEngine!=null||basaltDialogOpen||basaltChat==current.Id){
                if(basaltEngine!=null&&!basaltDialogOpen&&!busy&&!sendingRequest&&basaltIdleMinutes>0&&DateTime.UtcNow-basaltEngine.LastUsed>TimeSpan.FromMinutes(basaltIdleMinutes)){
                    StopBasalt(keepSelection:true);status.Text="Basalt released after inactivity. Selected chat will reload on demand.";
                }
                return;
            }
            if(manualUnload||writerHost.IsVisible||warmAttempted||!preferences.IdleWarmup||busy||sendingRequest||closingWorkspace||!ollamaReady||ollama.Compatible||ollama.Http.BaseAddress?.IsLoopback!=true||preferences.ModelKeepAliveMinutes<=0||current.Mode!="chat"||current.Messages.Count!=0||!string.IsNullOrWhiteSpace(input.Text)||session.Pending.Count>0)return;
            warmAttempted=true;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
            try{
                var resident=await ResourceReader.Residents(ollama.Http,timeout.Token);
                if(resident==null||resident.Any())return; // Never evict another session.
                var fits=await FindModelFits(timeout.Token);
                var target=current;
                var fit=fits.FirstOrDefault(f=>f.Model.Id==target.Model&&f.Fits&&f.Measured&&f.Context>=8192);
                if(manualUnload||writerHost.IsVisible||fit==null||busy||sendingRequest||closingWorkspace||current!=target||target.Messages.Count!=0||!string.IsNullOrWhiteSpace(input.Text))return;
                int context=Math.Min(fit.Context,16384);
                // Only preload a measured context, without changing the saved profile or chat.
                if(!preferences.Benchmarks.GetValueOrDefault(target.Model,[]).Any(s=>s.Context==context&&s.ModelVramBytes>0))return;
                SetBusy(true);cancellation=timeout;status.Text="Optional idle warm-up — Stop cancels.";
                try{await ollama.Load(target.Model,timeout.Token,context);status.Text="Idle warm-up completed; matching requests can reuse the resident model.";}
                finally{loadedModel=null;cancellation=null;SetBusy(false);}
            }catch(Exception e) when(e is IOException or HttpRequestException or OperationCanceledException or InvalidOperationException){status.Text="Idle warm-up not completed.";}
        };
        idleWarmTimer.Start();Closed+=(_,_)=>idleWarmTimer.Stop();
    }
    void ConfigureHistoryMenu(ListBox list)
    {
        list.ContextRequested+=(_,e)=>{
            if(busy||sendingRequest)return;
            var item=(e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
            if(item?.Content is not Conversation chat||!store.Chats.Contains(chat))return;
            var menu=ChatHistoryMenu(chat);
            e.Handled=true;menu.Open(item);
        };
    }
    ContextMenu ChatHistoryMenu(Conversation chat,Window? owner=null,Action? refreshed=null)
    {
        var delete=new MenuItem{Header="Delete chat"};
        delete.Click+=async(_,_)=>{await DeleteChat(chat,owner);refreshed?.Invoke();};
        return new ContextMenu{ItemsSource=new[]{delete}};
    }
    async Task ShowCalculator()
    {
        var dlg=UtilityWindow("Local calculator",560,340);
        var expression=new TextBox{PlaceholderText="(80 * 0.85) * 1.10"};
        var result=EvidenceText("Supports +, -, *, /, remainder (%) and parentheses. No model or code execution.");
        var compute=Button("Calculate",(_,_)=>{try{result.Text=DeskMath.Evaluate(expression.Text??"").ToString("G29",CultureInfo.InvariantCulture);}catch(Exception e) when(e is FormatException or ArithmeticException){result.Text=e.Message;}});
        dlg.Content=new StackPanel{Margin=new Thickness(18),Spacing=9,Children={expression,compute,result,Button("Close",(_,_)=>dlg.Close())}};await dlg.ShowDialog(this);
    }
}
