using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace LocalDesk;

// A loopback-only ComfyUI client. Jobs are submitted only after explicit user action.
internal sealed class ComfyWorkspaceClient : IDisposable
{
    static readonly Uri Origin = new("http://127.0.0.1:8288/");
    readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { BaseAddress = Origin, Timeout = TimeSpan.FromSeconds(15) };
    readonly string clientId = Guid.NewGuid().ToString();
    internal static JsonObject ParseWorkflow(string text)
    {
        if (JsonNode.Parse(text) is not JsonObject root || root.Count == 0 ||
            root.Any(pair => pair.Value is not JsonObject node || node["class_type"] is not JsonValue || node["inputs"] is not JsonObject))
            throw new InvalidDataException("Use ComfyUI's API-format workflow JSON, not its visual editor workflow.");
        return root;
    }
    internal async Task<JsonObject> Get(string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(path, ct);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject
            ?? throw new InvalidDataException("ComfyUI returned an unexpected response.");
    }
    internal async Task<string> Queue(JsonObject workflow, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("prompt", new { prompt = workflow, client_id = clientId }, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("ComfyUI rejected the workflow: " + body[..Math.Min(body.Length, 2000)]);
        return JsonNode.Parse(body)?["prompt_id"]?.GetValue<string>() is { } id && Guid.TryParse(id, out _)
            ? id : throw new InvalidDataException("No valid job ID returned.");
    }
    internal async Task CancelPending(string id, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("queue", new { delete = new[] { id } }, ct);
        response.EnsureSuccessStatusCode();
    }
    internal async Task<JsonObject?> History(string id, CancellationToken ct) =>
        (await Get("history/" + Uri.EscapeDataString(id), ct))[id] as JsonObject;
    internal static List<Uri> Outputs(JsonObject history)
    {
        var links = new List<Uri>();
        if (history["outputs"] is not JsonObject outputs) return links;
        foreach (var node in outputs.Select(pair => pair.Value).OfType<JsonObject>())
        foreach (var group in node.Select(pair => pair.Value).OfType<JsonArray>())
        foreach (var file in group.OfType<JsonObject>())
        {
            var name = file["filename"]?.ToString();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var type = file["type"]?.ToString() ?? "output";
            if (type is not ("output" or "temp")) continue;
            var subfolder = file["subfolder"]?.ToString() ?? "";
            links.Add(new Uri(Origin, "view?filename=" + Uri.EscapeDataString(name) +
                "&subfolder=" + Uri.EscapeDataString(subfolder) + "&type=" + Uri.EscapeDataString(type)));
        }
        return links.Distinct().ToList();
    }
    public void Dispose() => http.Dispose();
}

public sealed partial class MainWindow
{
    Task ShowComfyWorkspace()=>ShowImageWorkspace(false);
    async Task ShowImageWorkspace(bool turbo)
    {
        if (busy || sendingRequest) return;
        var dialog = UtilityWindow("Image and video generation", 760, 748);
        var note = EvidenceText("Local ComfyUI · 127.0.0.1:8288. Select an API-format workflow you trust. Its nodes may run code; models must already be installed.");
        var file = new TextBox { PlaceholderText = "Path to API workflow JSON" };
        var outputs = new ListBox { Height = 145 };
        var mode = new ComboBox { ItemsSource = new[] { "Prompt to image (SD 1.5 / SDXL)", "API workflow (image or video)", "Krea 2 Turbo · local · 8 steps" }, SelectedIndex = turbo?2:0 };
        var positive = new TextBox { PlaceholderText = "Describe the image", AcceptsReturn = true, MinHeight = 75, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var negative = new TextBox { PlaceholderText = "Negative prompt (optional)" };
        var checkpoints = new ComboBox { PlaceholderText = "Select SD 1.5 or SDXL base checkpoint" };
        NumericUpDown N(decimal value,decimal min,decimal max,decimal inc)=>new(){Value=value,Minimum=min,Maximum=max,Increment=inc};
        var width=N(1024,256,1536,64);var height=N(turbo?768:1024,256,1536,64);var steps=N(24,1,100,1);var cfg=N(7,1,20,0.5m);var seed=N(-1,-1,int.MaxValue,1);
        var baseHint=EvidenceText("Stable Diffusion base checkpoint");
        var guide=EvidenceText("Steps / guidance");
        var promptPanel=new StackPanel{Spacing=8,Children={baseHint,checkpoints,positive,negative,EvidenceText("Width / height"),new WrapPanel{ItemSpacing=8,Children={width,height}},guide,new WrapPanel{ItemSpacing=8,Children={steps,cfg}},EvidenceText("Seed (−1 for random)"),seed}};
        System.Diagnostics.Process? localWorker=null;
        var folder=Button("Open Krea output folder",(_,_)=>{
            if(Directory.Exists(KreaTurbo.Output))System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(KreaTurbo.Output){UseShellExecute=true});
            else note.Text="Krea saves images here after the first successful generation.";
        });
        var check = Button("Check server", null);
        var browse = Button("Choose workflow", null);
        var submit = Button("Run workflow", null);
        var cancel = Button("Cancel queued job / stop monitoring", null);
        var open = Button("Open selected output", null);
        cancel.IsEnabled = false;
        string? activeId = null;
        CancellationTokenSource? monitoring = null;
        using var lifetime = new CancellationTokenSource();
        using var client = new ComfyWorkspaceClient();
        dialog.Closed += (_, _) => {
            lifetime.Cancel();
            if(localWorker!=null)_=KreaTurbo.CloseIfIdle(localWorker);
        };
        check.Click += async (_, _) =>
        {
            check.IsEnabled = false;
            try { await client.Get("system_stats", lifetime.Token);
                if(mode.SelectedIndex==2){note.Text="ComfyUI is available on this PC.";return;}
                var names=ImageWorkflow.Checkpoints(await client.Get("object_info/CheckpointLoaderSimple",lifetime.Token)); checkpoints.ItemsSource=names; checkpoints.SelectedIndex=names.Length>0?0:-1; note.Text=names.Length>0?"ComfyUI is available. Select a compatible base checkpoint.":"ComfyUI is available, but no checkpoint is installed. Add a compatible SD 1.5 or SDXL checkpoint in ComfyUI/models/checkpoints and check again."; }
            catch (Exception e) { note.Text = "Cannot connect: " + e.Message; }
            finally { check.IsEnabled = true; }
        };
        browse.Click += async (_, _) =>
        {
            var selected = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose ComfyUI API workflow", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON workflow") { Patterns = ["*.json"] }]
            });
            if (selected.FirstOrDefault()?.TryGetLocalPath() is { } path) file.Text = path;
        };
        open.Click += (_, _) =>
        {
            if (outputs.SelectedItem is Uri url)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        };
        cancel.Click += async (_, _) =>
        {
            try
            {
                if (activeId != null) await client.CancelPending(activeId, lifetime.Token);
                note.Text = "Removed this job if still queued. Running jobs must be interrupted in ComfyUI to avoid stopping someone else's job.";
            }
            catch (Exception e) { note.Text = "Cancellation request failed: " + e.Message; }
            finally { monitoring?.Cancel(); }
        };
        void ShowMode(){
            bool k=mode.SelectedIndex==2;
            promptPanel.IsVisible=mode.SelectedIndex!=1;
            file.IsVisible=browse.IsVisible=mode.SelectedIndex==1;
            baseHint.IsVisible=guide.IsVisible=negative.IsVisible=checkpoints.IsVisible=steps.IsVisible=cfg.IsVisible=!k;
            folder.IsVisible=k;
            submit.Content=k?"Generate with Krea 2 Turbo":"Run workflow";
            note.Text=k?"Krea 2 Turbo · 8 steps · Starts local ComfyUI on demand. Leave the GPU free during generation.":"Local ComfyUI · 127.0.0.1:8288. Use a trusted API workflow or choose a checkpoint.";
        }
        mode.SelectionChanged+=(_,_)=>ShowMode();ShowMode();
        submit.Click += async (_, _) =>
        {
            submit.IsEnabled = mode.IsEnabled = check.IsEnabled = false;
            cancel.IsEnabled = false;
            outputs.ItemsSource = null;
            using var run = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            monitoring = run;
            try
            {
                JsonObject workflow;
                if(mode.SelectedIndex==2){
                    long kSeed=(long)(seed.Value??-1);
                    if(kSeed<0)kSeed=System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MaxValue);
                    workflow=KreaTurbo.Create(positive.Text??"",(int)(width.Value??1024),(int)(height.Value??768),kSeed);
                    note.Text="Connecting to local ComfyUI…";
                    var started=await KreaTurbo.EnsureServer(client,run.Token,elapsed=>note.Text=$"Starting local ComfyUI · {elapsed}s / 180s");
                    if(started!=null){localWorker?.Dispose();localWorker=started;}
                    run.Token.ThrowIfCancellationRequested();
                }
                else if(mode.SelectedIndex==0)
                {
                    var randomSeed=(long)(seed.Value??-1);
                    if(randomSeed<0)randomSeed=System.Security.Cryptography.RandomNumberGenerator.GetInt32(int.MaxValue);
                    workflow=ImageWorkflow.Create(checkpoints.SelectedItem as string??"",positive.Text??"",negative.Text??"",(int)(width.Value??1024),(int)(height.Value??1024),(int)(steps.Value??24),(double)(cfg.Value??7),randomSeed);
                }
                else
                {
                    var info = new FileInfo(file.Text?.Trim() ?? "");
                    if (!info.Exists || info.Length > 4_000_000) throw new IOException("Choose a workflow JSON file no larger than 4 MB.");
                    workflow = ComfyWorkspaceClient.ParseWorkflow(await File.ReadAllTextAsync(info.FullName, run.Token));
                }
                activeId = await client.Queue(workflow, run.Token);
                cancel.IsEnabled = true;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    note.Text = $"Queued or running · {clock.Elapsed:hh\\:mm\\:ss} · {activeId}";
                    var history = await client.History(activeId, run.Token);
                    if (history != null)
                    {
                        outputs.ItemsSource = ComfyWorkspaceClient.Outputs(history);outputs.SelectedIndex=0;
                        var state = history["status"]?["status_str"]?.ToString();
                        note.Text = state == "success" ? "Generation finished. Select an output to open it." : "ComfyUI job status: " + (state ?? "unknown");
                        break;
                    }
                    await Task.Delay(1500, run.Token);
                }
            }
            catch (OperationCanceledException) { if (!lifetime.IsCancellationRequested) note.Text = "Monitoring stopped; check the ComfyUI queue for any running job."; }
            catch (Exception e) { note.Text = "Generation request failed: " + e.Message; }
            finally { activeId = null; monitoring = null; cancel.IsEnabled = false; submit.IsEnabled = mode.IsEnabled = check.IsEnabled = true; }
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel
        {
            Margin = new Thickness(22), Spacing = 10,
            Children = { note, check, mode, promptPanel, file, browse, submit, cancel, EvidenceText("Generated files"), outputs, open, folder,
                Button("Close", (_, _) => dialog.Close()) }
        } };
        await dialog.ShowDialog(this);
    }
}
