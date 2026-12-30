using System.Text.RegularExpressions;

namespace LocalDesk;

internal static class AutoRouting
{
    internal static FitChoice? Pick(IEnumerable<FitChoice> choices, string prompt, bool agent, bool vision,
        string current, int requestedContext, DeskSettings settings,int output=0)
    {
        bool complex = prompt.Length > 800 || Regex.IsMatch(prompt,
            @"\b(architect|refactor|debug|implement|compare|analy[sz]e|reason|complex|multi.step|optim[isz]e)\b",
            RegexOptions.IgnoreCase);
        complex |= LocalEffort.MoreThought(prompt);
        int minimum = Math.Max(output>0?output*2+1:0,agent || complex ? Math.Min(requestedContext, 16384) : Math.Min(requestedContext, 4096));
        bool speedFirst=settings.RoutingStrategy=="Speed",qualityFirst=settings.RoutingStrategy=="Quality";
        double Speed(FitChoice item) {
            var rates=(settings.Benchmarks.GetValueOrDefault(item.Model.Id)??[])
                .Where(s=>s.Context==item.Context&&s.Rate>0&&double.IsFinite(s.Rate)).Select(s=>s.Rate).Order().ToArray();
            if(rates.Length==0)return 0;
            return (rates[(rates.Length-1)/2]+rates[rates.Length/2])/2;
        }
        return choices.Where(x => x.Fits && x.Context >= minimum && (!agent || x.Tools) && (!vision || x.Vision))
            .OrderByDescending(x => speedFirst && x.Measured)
            .ThenByDescending(x => speedFirst ? Speed(x) : 0)
            .ThenByDescending(x => !speedFirst&&!qualityFirst&&agent && x.Model.Id == LocalModel.Fast.Id)
            .ThenByDescending(x => !speedFirst&&(complex||qualityFirst)&&x.Quality.HasValue)
            .ThenByDescending(x => !speedFirst&&(complex||qualityFirst)?x.Quality??-1:-1)
            .ThenByDescending(x => !speedFirst&&(complex||qualityFirst)&&x.Measured&&x.Model.Id==LocalModel.Large.Id)
            .ThenByDescending(x => x.Measured)
            .ThenByDescending(x => x.Model.Id == current)
            .ThenByDescending(Speed).ThenByDescending(x => x.Context).FirstOrDefault();
    }

    internal static void Check()
    {
        var settings = new DeskSettings();
        FitChoice[] choices = [
            new(LocalModel.Fast, 16384, "measured", true, true, true, true),
            new(LocalModel.Large, 16384, "measured", true, true, true, false),
            new(LocalModel.Gemma, 4096, "estimate", true, false, false, true)];
        if (Pick(choices,"refactor project",true,false,LocalModel.Gemma.Id,16384,settings)?.Model != LocalModel.Fast ||
            Pick(choices,"analyze complex problem",false,false,LocalModel.Fast.Id,16384,settings)?.Model != LocalModel.Large ||
            Pick(choices,"analyze image",false,true,LocalModel.Large.Id,16384,settings)?.Model != LocalModel.Fast ||
            Pick(choices.Skip(2),"implement fix",true,false,LocalModel.Fast.Id,16384,settings) != null)
            throw new Exception("Automatic routing checks failed.");
        if(Pick(choices,"hello",false,false,LocalModel.Gemma.Id,16384,settings,8192)!=null)throw new Exception("Routing silently reduced reserved output.");
        settings.RoutingStrategy="Quality";
        if(Pick([choices[0] with{Quality=0.25},choices[1] with{Quality=0.9}],"test",false,false,LocalModel.Fast.Id,16384,settings)?.Model!=LocalModel.Large)throw new Exception("Quality strategy ignored measured proficiency.");
    }
}

public sealed partial class MainWindow
{
    Task ToggleAutomaticRouting()
    {
        if (current.Messages.Count > 0) { status.Text = "Automatic routing applies to the first request in a new chat. Use Choose best model for draft to change an existing chat."; return Task.CompletedTask; }
        current.AutoRoute = !current.AutoRoute;
        Save();
        status.Text = current.AutoRoute
            ? "Automatic model routing enabled for this chat. The first request selects a model; later turns and retries keep it."
            : "Automatic model routing disabled for this chat.";
        return Task.CompletedTask;
    }

    async Task<bool> RouteBeforeSend(string prompt)
    {
        if (!current.AutoRoute || current.AgentSession != null || ollama.Compatible ||
            ollama.Http.BaseAddress?.IsLoopback != true || current.Messages.Count > 0) return true;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        cancellation = stop; manuallyStopped = false; SetBusy(true);
        SetMiniPhase("Selecting model"); status.Text = "Checking model fit and capabilities…";
        try
        {
            var pick = AutoRouting.Pick(await FindModelFits(stop.Token), prompt, current.Mode == "agent",
                pendingImages.Count > 0, current.Model, current.ContextTokens, preferences,current.OutputTokens);
            if (pick == null)
            {
                AddActivity("routing", "No compatible measured fit at the required context; retaining the selected model.");
                return true;
            }
            int selectedContext=Math.Min(current.ContextTokens,pick.Context);
            if (pick.Model.Id != current.Model || selectedContext != current.ContextTokens)
            {
                int output=current.OutputTokens;
                CaptureDraft();
                current.Model = pick.Model.Id;
                ApplyProfile(pick.Model.Id);
                current.ContextTokens = selectedContext;
                current.OutputTokens = output;
                loadedModel = null;
                Show(current);
            }
            AddActivity("routing", preferences.RoutingStrategy+" strategy · Selected " + pick.Model.Name + " · " + pick.Reason +
                " · capability/fit ranking; exact-answer benchmark used where available, not a broad reasoning score.");
            Save(); return true;
        }
        catch (OperationCanceledException) { return !manuallyStopped && !closingWorkspace; }
        catch (Exception e) { AddActivity("routing", "Model routing unavailable; keeping selected model: " + e.Message); return true; }
        finally { cancellation = null; SetBusy(false); }
    }
}
