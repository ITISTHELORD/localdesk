using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LocalDesk;

public sealed record ModelProfile(int Context, int Output, bool Thinking)
{
    internal static ModelProfile DefaultFor(string modelId, bool projectAgent) =>
        !projectAgent && string.Equals(modelId, LocalModel.Fast.Id, StringComparison.OrdinalIgnoreCase)
            ? new(32768, 8192, false)
            : new(16384, 4096, false);
}

public sealed partial class MainWindow
{
    ModelProfile ProfileFor(string modelId, bool projectAgent) =>
        preferences.Profiles.GetValueOrDefault(modelId, ModelProfile.DefaultFor(modelId, projectAgent));

    void ApplyProfile(string modelId)
    {
        var profile = ProfileFor(modelId, current.Mode == "agent");
        current.ContextTokens = profile.Context;
        current.OutputTokens = profile.Output;
        current.Thinking = profile.Thinking;
        current.Sampling = preferences.SamplingProfiles.GetValueOrDefault(modelId);
        current.LastContextUsed = 0;
        current.LastBreakdown = null;
        current.BridgeSummary = "";
        current.BridgeBoundary = "";
        current.AgentSession = null;
        agent.Dispose();
        UpdateContext(new(0, current.ContextTokens, true));
    }

    async Task SwitchModel(string modelId)
    {
        if(modelId is QwenProjectSession.Id or GlimmerSession.Id or GlimmerBasalt24.Id or NanoSession.Id){SelectQwenProject(modelId is GlimmerSession.Id or GlimmerBasalt24.Id,modelId==NanoSession.Id,modelId==GlimmerSession.Id);return;}
        if(modelId!=BasaltPickerId)current.QwenProject=false;
        if(modelId is Qwen4BasaltPreset.EverydayId or Qwen4BasaltPreset.Id or Qwen4BasaltPreset.PerformanceId or Qwen4BasaltPreset.LongId or Qwen4Preset.Id){
            if(busy||sendingRequest)return;
            bool fast=modelId!=Qwen4Preset.Id;
            bool performance=modelId is Qwen4BasaltPreset.PerformanceId or Qwen4BasaltPreset.LongId;
            int context=modelId==Qwen4BasaltPreset.EverydayId?Qwen4BasaltPreset.EverydayContext:modelId==Qwen4BasaltPreset.LongId?Qwen4BasaltPreset.LongContext:Qwen4Preset.Context;
            if(beforeQwen is {} previous){
                if(previous.Fast==fast&&previous.Performance==performance&&previous.SessionContext==context)return;
                StopQwenSession();
            }
            await SelectQwen4(fast,performance,context);return;
        }
        if(beforeQwen!=null){
            if(modelId==NativeLlama.Alias)return;
            StopQwenSession();
            await RefreshModels();
        }
        if(modelId==BasaltPickerId){await SelectBasaltFromPicker();return;}
        if(current.PreferBasalt){current.PreferBasalt=false;StopBasalt();current.AutoRoute=false;}
        if (!string.Equals(current.Model, modelId, StringComparison.OrdinalIgnoreCase))
        {
            current.AutoRoute = false;
            current.PreferBasalt=false;if(basaltChat==current.Id)basaltChat=null;
            current.Model = modelId;
            ApplyProfile(modelId);
        }
        SyncMainModelPicker();
        Save();
        await LoadModel();
    }
}

public static class ChatCatalog
{
    public static IReadOnlyList<Conversation> Search(IEnumerable<Conversation> items, string? query)
    {
        var term = query?.Trim() ?? "";
        bool Has(string? text) => text?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
        return items.Where(chat => term.Length == 0 || Has(chat.Title) || Has(chat.Project) ||
            chat.Messages.Any(message => Has(message.Text) || Has(message.Summary) ||
                message.Files.Any(file => Has(file.Name) || Has(file.SourcePath)) ||
                message.Artifacts.Any(file => Has(file.Name) || Has(file.Path)) ||
                message.VerifiedFiles.Any(file => Has(file.Path))))
            .OrderByDescending(chat => chat.Pinned).ThenByDescending(chat => chat.Updated).ToList();
    }
}

public sealed partial class MainWindow
{
    readonly TextBox chatSearch = new() { PlaceholderText = "Search chats or files…", Margin = new Thickness(0, 3, 0, 4) };
    Button pinChat = null!;

    void UpdatePin()
    {
        if (pinChat != null) pinChat.Content = current.Pinned ? "Unpin chat" : "Pin chat";
    }

    void TogglePin()
    {
        if (busy) return;
        current.Pinned = !current.Pinned;
        store.Save();
        UpdatePin();
        RefreshHistory();
    }
}