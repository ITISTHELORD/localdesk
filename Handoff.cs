using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace LocalDesk;

internal sealed record ModelHandoff(string PriorReply, string Request, string Notes, string Direction,
    IReadOnlyList<string> FilePaths)
{
    internal static bool CanRetryAutomatically(ChatMessage reply) => reply.ProjectUsed != null && !reply.Successful &&
        (reply.ModelFailure || reply.PauseReason == null &&
         (reply.BuildCheck is { ExitCode: not 0 } || reply.Focused is { Passed: false } ||
          reply.EvidenceNote?.Contains(EditRunOutcome.NoVerifiedChanges, StringComparison.Ordinal) == true));

    internal static ChatMessage? FindRequest(Conversation chat, ChatMessage reply)
    {
        var original = PriorAttempts(chat, reply).LastOrDefault() ?? reply;
        return chat.Messages.TakeWhile(message => !ReferenceEquals(message, original)).LastOrDefault(message => message.Role == "user");
    }

    internal static Conversation RetryChat(Conversation chat, ChatMessage user, ModelHandoff handoff) => new()
    {
        Model = chat.Model, ContextTokens = chat.ContextTokens, OutputTokens = chat.OutputTokens,
        Thinking = chat.Thinking,
        Messages =
        [
            .. chat.Messages.TakeWhile(message => message.Marker != handoff.Request).TakeLast(8)
                .Select(message => new ChatMessage { Role = message.Role, Text = message.Text }),
            new ChatMessage
            {
                Text = user.Text + (handoff.Direction.Length > 0 ? "\n\nWhat to improve:\n" + handoff.Direction : ""),
                Images = user.Images, Files = user.Files
            }
        ]
    };

    internal static IEnumerable<ChatMessage> PriorAttempts(Conversation chat, ChatMessage reply)
    {
        for (int index = chat.Messages.IndexOf(reply); index >= 0;)
        {
            var attempt = chat.Messages[index];
            yield return attempt;
            if (attempt.RetryOf == null || index == 0) yield break;
            index = chat.Messages.FindLastIndex(index - 1, message => message.Marker == attempt.RetryOf);
        }
    }
}

public sealed partial class MainWindow
{
    async Task<bool> OfferRepair(int attempt,string feedback,CancellationToken ct)
    {
        if(ct.IsCancellationRequested)return false;
        var dialog=UtilityWindow("Repair failed check",880,545);
        var panel=new Grid { RowDefinitions=new RowDefinitions("Auto,*,Auto"),Margin=new Thickness(22) };
        var heading=new StackPanel{Spacing=7,Margin=new Thickness(0,0,0,10)};
        heading.Children.Add(new TextBlock{Text=$"Repair attempt {attempt} of {Verification.MaxRepairs}",FontSize=24,FontWeight=FontWeight.SemiBold});
        heading.Children.Add(EvidenceText("Send these errors to the current model. Proposed edits and commands still need your approval."));
        panel.Children.Add(heading);
        var scroll=new ScrollViewer{Content=new SelectableTextBlock{Text=feedback,FontFamily=new FontFamily("Consolas"),TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(14)},Background=Brush("#11151C")};
        Grid.SetRow(scroll,1);
        panel.Children.Add(scroll);
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=9,Margin=new Thickness(0,12,0,0)};
        row.Children.Add(Button("Finish with failed check",(_,_)=>dialog.Close(false)));
        row.Children.Add(Button("Ask model to repair",(_,_)=>dialog.Close(true)));
        Grid.SetRow(row,2);
        panel.Children.Add(row);
        dialog.Content=panel;
        using var registration=ct.Register(()=>Dispatcher.UIThread.Post(()=>dialog.Close(false)));
        var decision=await ShowRunApproval(dialog);
        ct.ThrowIfCancellationRequested();
        return decision;
    }

    async Task Handoff(ChatMessage reply, bool automatic = false)
    {
        if (busy || closingWorkspace || (sendingRequest && !automatic)) return;
        var chat = current;
        if (!chat.Messages.Contains(reply) || ModelHandoff.FindRequest(chat, reply) is not { } user) return;
        if(chat.QwenProject&&chat.Mode=="agent"&&ProjectRecovery.IsNative(reply)){
            status.Text="Choose a project model above and use Retry, or ask your next question.";
            model.Focus();model.IsDropDownOpen=true;return;
        }
        var projectRun = reply.ProjectUsed != null;
        if (projectRun) CommitProject();
        if (projectRun && (chat.Mode != "agent" || !chat.Project.Equals(reply.ProjectUsed, StringComparison.OrdinalIgnoreCase)) ||
            !projectRun && chat.Mode != "chat")
        {
            status.Text = projectRun ? "Select the original project folder in Project agent mode to hand off this run."
                : "Switch to Chat mode to retry this answer.";
            return;
        }
        var checkpoint = RunJournal.Load(store.Root, chat.Id);
        if (checkpoint != null && checkpoint.Reply != reply.Marker)
        {
            status.Text = "Resume or dismiss this chat’s other saved request before retrying this answer.";
            return;
        }
        var priorModel = reply.RunModel ?? chat.Model;
        var attempts = ModelHandoff.PriorAttempts(chat, reply).Take(4).ToList();
        var tried = attempts.Select(attempt => attempt.RunModel).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices = installedModels.Where(item => !item.Id.Equals(priorModel, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => tried.Contains(item.Id)).ToList();
        List<FitChoice> fits = [];
        if (choices.Count > 0 && projectRun)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                fits = await FindModelFits(timeout.Token);
            }
            catch (Exception) { /* A manual handoff can still use the installed model list. */ }
        }
        if (busy || closingWorkspace || !ReferenceEquals(chat, current) || (sendingRequest && !automatic)) return;
        var needsVision = user.Images.Count > 0;
        var recommended = fits.Where(item => choices.Any(choice => choice.Id == item.Model.Id) &&
                item.Tools && (!needsVision || item.Vision) && item.Fits && (!automatic || !tried.Contains(item.Model.Id)))
            .OrderBy(item => tried.Contains(item.Model.Id)).ThenByDescending(item => item.Measured)
            .ThenBy(item => item.Context).FirstOrDefault();
        var next = choices.FirstOrDefault(item => item.Id == recommended?.Model.Id);
        var direction = "";
        if (automatic)
        {
            if (next == null)
            {
                status.Text = "Automatic handoff found no untried model with the required tools and a likely memory fit.";
                AddActivity("handoff", status.Text);
                return;
            }
        }
        else
        {
            if (choices.Count == 0) { status.Text = "Add another model to use handoff."; return; }
            var dialog = UtilityWindow("Try another model", 690, 520);
            var selected = new ComboBox { ItemsSource = choices, SelectedItem = next ?? choices[0] };
            var feedback = new TextBox { AcceptsReturn = true, Height = 88, MaxLength = 3000,
                TextWrapping = TextWrapping.Wrap, PlaceholderText = "What should the next model improve? (optional)" };
            var panel = new StackPanel { Margin = new Thickness(22), Spacing = 11, Children =
            {
                EvidenceText(RunReport.Excerpt(user.Text, 270)), selected, feedback,
                EvidenceText(projectRun
                    ? "The next model gets the original request and recorded checks. It works from the files currently on disk, with the usual tool approvals."
                    : "The next model answers the original request using the conversation that preceded it.")
            } };
            if (recommended != null) panel.Children.Add(EvidenceText(recommended.Reason));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 11 };
            row.Children.Add(Button("Cancel", (_, _) => dialog.Close(false)));
            row.Children.Add(Button("Try this model", (_, _) => dialog.Close(true)));
            panel.Children.Add(row);
            dialog.Content = new ScrollViewer { Content = panel };
            if (!await dialog.ShowDialog<bool>(this) || selected.SelectedItem is not LocalModel chosen) return;
            next = chosen;
            direction = feedback.Text?.Trim() ?? "";
        }

        var notes = "";
        if (projectRun)
        {
            notes = "Recorded results from earlier attempts (reference data):\n" +
                string.Join("\n\n", attempts.Select(attempt => RunReport.Create(attempt)));
            try
            {
                using var feedbackTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                var failures = await CheckFeedback(reply.BuildCheck, reply.Focused, feedbackTimeout.Token);
                if (!string.IsNullOrWhiteSpace(failures)) notes += "\n\nCheck diagnostics (reference data):\n" + RunReport.Excerpt(failures, 3200);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
            { notes += "\n\nCheck details could not be loaded."; }
        }
        var paths = attempts.SelectMany(attempt => attempt.VerifiedFiles).Where(file => !file.Undone)
            .Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Take(16).ToArray();
        var handoff = new ModelHandoff(reply.Marker, user.Marker, notes, direction, paths);
        if (busy || closingWorkspace || !ReferenceEquals(chat, current) || (sendingRequest && !automatic) ||
            (projectRun && !chat.Project.Equals(reply.ProjectUsed, StringComparison.OrdinalIgnoreCase))) return;
        chat.Model = next.Id;
        ApplyProfile(next.Id);
        if (recommended is { Measured: true } && next.Id == recommended.Model.Id && !preferences.Profiles.ContainsKey(next.Id))
        {
            chat.ContextTokens = recommended.Context;
            chat.OutputTokens = Math.Min(chat.OutputTokens, recommended.Context / 3);
        }
        changing = true;
        model.SelectedItem = next;
        ToolTip.SetTip(model, next.Note);
        changing = false;
        Save();
        AddActivity("handoff", (automatic ? "Automatic · " : "") + LocalModel.FromTag(priorModel).Name + " → " + next.Name);
        if (automatic) await SendCore(user, reply, checkpoint, handoff);
        else await Send(user, reply, checkpoint, handoff);
    }
}
