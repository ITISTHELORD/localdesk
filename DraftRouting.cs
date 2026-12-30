using Avalonia.Controls;

namespace LocalDesk;

public sealed partial class MainWindow
{
    // Do not change the model halfway through an existing agent session.
    async Task RouteDraft()
    {
        if (busy || sendingRequest || ollama.Compatible) return;
        var agentMode = current.Mode == "agent";
        var vision = pendingImages.Count > 0;
        var dialog = UtilityWindow("Choose a model for this draft", 720, 490);
        var note = EvidenceText("Checking capability and memory fit. Saved benchmark results take precedence over estimates.");
        var list = new ListBox { Height = 290 };
        var use = Button("Use selected model", (_, _) => dialog.Close(list.SelectedItem));
        use.IsEnabled = false;
        dialog.Content = new StackPanel { Margin = new Avalonia.Thickness(22), Spacing = 12,
            Children = { note, list, use, Button("Cancel", (_, _) => dialog.Close()) } };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        dialog.Closed += (_, _) => stop.Cancel();
        dialog.Opened += async (_, _) =>
        {
            try
            {
                var picks = (await FindModelFits(stop.Token))
                    .Where(x => x.Fits && (!agentMode || x.Tools) && (!vision || x.Vision))
                    .OrderByDescending(x => agentMode && x.Model.Id == LocalModel.Fast.Id)
                    .ThenByDescending(x => x.Measured)
                    .ThenByDescending(x => preferences.Benchmarks.GetValueOrDefault(x.Model.Id)?
                        .Where(b => b.Context == x.Context).Select(b => b.Rate).DefaultIfEmpty(0).Max() ?? 0)
                    .ThenByDescending(x => x.Context).ToList();
                list.ItemsSource = picks; list.SelectedIndex = picks.Count == 0 ? -1 : 0;
                use.IsEnabled = picks.Count > 0;
                note.Text = picks.Count == 0 ? "No verified or estimated compatible fit found. Benchmark a smaller model or reduce other GPU usage."
                    : "Suggested ranking uses required capabilities, measured memory fit and speed. It is not a reasoning-quality score. Switching resets the working agent session.";
            }
            catch (Exception e) { note.Text = "Model selection unavailable: " + e.Message; }
        };
        if (await dialog.ShowDialog<object?>(this) is not FitChoice pick) return;
        current.Model = pick.Model.Id;
        ApplyProfile(pick.Model.Id);
        current.ContextTokens = pick.Context;
        current.OutputTokens = Math.Min(current.OutputTokens, pick.Context / 3);
        loadedModel = null;
        Show(current);
        Save();
    }
}
