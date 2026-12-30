using System.Text.Json;
using Avalonia;
using Avalonia.Controls;

namespace LocalDesk;

// Explicitly saved facts only; never infer or persist a user's private details automatically.
internal static class DeskMemory
{
    internal static string PathFor(string root) => Path.Combine(root, "memory.json");
    internal static string Read(string root)
    {
        var path = PathFor(root);
        return File.Exists(path) ? JsonSerializer.Deserialize<string>(File.ReadAllText(path)) ?? "" : "";
    }
    internal static void Save(string root, string notes)
    {
        if (notes.Length > 12000) throw new InvalidDataException("Memory is limited to 12,000 characters.");
        var path = PathFor(root);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(notes));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static string Relevant(string notes, string prompt, int limit = 1800)
    {
        var terms = System.Text.RegularExpressions.Regex.Matches(prompt.ToLowerInvariant(), @"[\p{L}\p{N}]{4,}")
            .Select(m => m.Value).Distinct().Take(100).ToArray();
        var lines = notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => (Line: line, Score: terms.Count(t => line.Contains(t, StringComparison.OrdinalIgnoreCase))))
            .Where(item => item.Score > 0).OrderByDescending(item => item.Score);
        var result = new System.Text.StringBuilder();
        foreach (var item in lines)
        {
            if (result.Length + item.Line.Length + 1 > limit) continue;
            result.AppendLine(item.Line);
        }
        return result.ToString();
    }

    internal static void Check(string root)
    {
        Save(root, "Use PowerShell for Windows.\nUse SQLite for LocalDesk.");
        if (!Relevant(Read(root), "How can LocalDesk store messages?").Contains("SQLite") ||
            Relevant(Read(root), "How can LocalDesk store messages?").Contains("PowerShell"))
            throw new Exception("Memory relevance check failed.");
    }
}

public sealed partial class MainWindow
{
    async Task EditDeskMemory()
    {
        if (busy || sendingRequest) return;
        var dialog = UtilityWindow("Local memory", 700, 500);
        var note = EvidenceText("Optional facts and preferences, one per line. Only matching lines are sent in ordinary chat requests. Disable memory for non-local servers. Edit or delete anything at any time.");
        var edit = new TextBox { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Height = 300 };
        try { edit.Text = DeskMemory.Read(store.Root); }
        catch (Exception e) { status.Text = "Memory could not be loaded: " + e.Message; return; }
        var search = new TextBox { PlaceholderText = "Find matching memories or preview a prompt" };
        var matches = new SelectableTextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        void Preview() { var query = search.Text ?? ""; matches.Text = query.Trim().Length == 0 ? "" : DeskMemory.Relevant(edit.Text ?? "", query, 3000); if (query.Trim().Length > 0 && string.IsNullOrEmpty(matches.Text)) matches.Text = "No matching saved memories."; }
        search.TextChanged += (_, _) => Preview(); edit.TextChanged += (_, _) => Preview();
        var save = Button("Save memory", null);
        save.Click += (_, _) =>
        {
            try { DeskMemory.Save(store.Root, edit.Text ?? ""); dialog.Close(); }
            catch (Exception e) { note.Text = e.Message; }
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(22), Spacing = 10, Children = { note, edit, search, new ScrollViewer { MaxHeight = 110, Content = matches }, save,
            Button("Cancel", (_, _) => dialog.Close()) } } };
        await dialog.ShowDialog(this);
    }

    async Task PrepareDeskMemory(Conversation chat, string prompt,CancellationToken ct)
    {
        chat.LocalMemoryContext = null;
        chat.LocalSkillsContext = null;
        if (ollama.Compatible || ollama.Http.BaseAddress?.IsLoopback != true || chat.Mode != "chat") return;
        chat.LocalSkillsContext=LocalSkillContext(prompt);
        try { var records=MemoryLibrary.Read(store.Root);var notes=DeskMemory.Relevant(DeskMemory.Read(store.Root),prompt,1200);var matched=MemoryLibrary.Retrieve(records,prompt,chat.Project,2400);if(chat.SemanticMemoryEnabled){try{using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(25));matched=await SemanticMemory.Retrieve(store.Root,records,prompt,chat.Project,ollama,timeout.Token);}catch(Exception e) when(!ct.IsCancellationRequested){AddActivity("memory","Semantic retrieval unavailable; keyword fallback: "+e.Message);}}chat.LocalMemoryContext=notes+"\n"+matched; }
        catch (Exception e) { status.Text = "Local memory unavailable: " + e.Message; }
    }
}
