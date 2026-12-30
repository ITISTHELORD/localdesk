using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LocalDesk;

static class ProjectBenchmark
{
    private sealed record Scenario(string Name, string Source, string Expected, string Request);

    internal static async Task RunSuite(int context, string[] models)
    {
        if (context is < 4096 or > 65536) throw new ArgumentOutOfRangeException(nameof(context));
        var root = Path.Combine(AppContext.BaseDirectory, "benchmarks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var scenarios = new[]
        {
            new Scenario("exclusive-scroll-limit", "function canScroll(position, maximum) { return position <= maximum; }\n",
                "function canScroll(position, maximum) { return position < maximum; }\n",
                "Fix canScroll so it stops when position equals maximum. Change only the comparison operator."),
            new Scenario("preserve-zero", "function retryDelay(options) { return options.delay || 500; }\n",
                "function retryDelay(options) { return options.delay ?? 500; }\n",
                "Fix retryDelay so an explicit zero is kept. Use 500 only for null or undefined. Change only the fallback operator.")
        };
        var rows = new List<object>();
        foreach (var model in models)
        foreach (var scenario in scenarios)
        {
            var caseDirectory = Path.Combine(root, rows.Count.ToString());
            var project = Path.Combine(caseDirectory, "project");
            Directory.CreateDirectory(project);
            var file = Path.Combine(project, "behavior.js");
            await File.WriteAllTextAsync(file, scenario.Source);
            var evidence = new ProjectEvidence(project, root, []);
            var chat = new Conversation { Model = model, Mode = "agent", Project = project, ContextTokens = context,
                OutputTokens = Math.Min(4096, context / 4) };
            var client = new OllamaClient();
            var metrics = new RunCollector(0);
            var timer = Stopwatch.StartNew();
            double loadSeconds = 0;
            string? error = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try
            {
                await client.Load(model, timeout.Token, context);
                loadSeconds = timer.Elapsed.TotalSeconds;
                using var bridge = new LocalBridge(client) { ActiveCancellation = timeout.Token,
                    ReviewGate = new ToolReviewGate((_, _) => Task.FromResult(true), project) };
                bridge.Window.ActiveTask = scenario.Request;
                bridge.Window.ReduceDuplicateReads = true;
                bridge.Inference += metrics.Inference;
                bridge.Window.CompactionCompleted += metrics.Compact;
                using var agent = new AgentClient();
                agent.ToolFinished += metrics.Tool;
                await agent.Start(chat, bridge, Path.Combine(caseDirectory, "state"), timeout.Token);
                await agent.Send(scenario.Request + "\nEdit behavior.js with the file editor and finish. Do not change any other file.", timeout.Token);
                error = bridge.ReviewGate.Blocked;
            }
            catch (Exception e) { error = e is OperationCanceledException ? "Timed out" : e.Message; }
            var elapsed = timer.Elapsed.TotalSeconds;
            var files = evidence.Finish();
            bool passed = files.Count == 1 && files[0].Path == file && File.Exists(file) &&
                (await File.ReadAllTextAsync(file)).Replace("\r\n", "\n").TrimEnd() == scenario.Expected.TrimEnd();
            var result = metrics.Finish(elapsed, 0, 0, 0);
            rows.Add(new { model, context, scenario = scenario.Name, passed, loadSeconds, elapsed,
                result.ModelCalls, result.CompletedTools, result.Compaction, result.Compactions, error });
            await File.WriteAllTextAsync(Path.Combine(root, "results.json"), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    public static async Task Run(string model, string project)
    {
        string target = Path.Combine(project, "src", "Example.Desktop", "MainWindow.axaml");
        string buildTarget = Path.Combine(Path.GetDirectoryName(target)!, "Example.Desktop.csproj");
        string expected = File.ReadAllText(target).Replace("Content=\"Check for updates\" Click=\"CheckUpdates\"", "Content=\"Check for app updates\" Click=\"CheckUpdates\"");
        string results = project + "-result.json";
        string trace = project + "-activity.log";
        File.WriteAllText(trace, "");
        var client = new OllamaClient();
        var chat = new Conversation { Model = model, Mode = "agent", Project = project, ContextTokens = 16384, OutputTokens = 4096 };
        var evidence = new ProjectEvidence(project, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), []);
        var watch = Stopwatch.StartNew();
        double loadSeconds = 0, agentSeconds = 0;
        string? error = null;
        int? exitCode = null;
        var speeds = new List<double>();
        var response = new StringBuilder();

        try
        {
            using var load = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await client.Load(model, load.Token, chat.ContextTokens);
            loadSeconds = watch.Elapsed.TotalSeconds;
            using var run = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            using var bridge = new LocalBridge(client) { ActiveCancellation = run.Token };
            bridge.Speed += speed => { if (speed.Finished && speed.TokensPerSecond > 0) lock(speeds) speeds.Add(speed.TokensPerSecond); };
            using var agent = new AgentClient();
            agent.Update += (kind, detail) =>
            {
                if (kind == "text") response.Append(detail);
                else File.AppendAllText(trace, $"{DateTime.Now:HH:mm:ss} {kind}: {detail}\n");
            };
            await agent.Start(chat, bridge, project + "-state", run.Token);
            await agent.Send("In the selected Example source copy, rename the About page's “Check for updates” button to “Check for app updates”. Change only the visible button label and keep its handler and behavior. Search the desktop source, edit exactly one file, and finish after inspecting the edited line. LocalDesk will build it separately. Do not run the app or any build, and do not contact remote services.", run.Token);
        }
        catch (Exception e) { error = e is OperationCanceledException ? "Timed out" : e.Message; }
        agentSeconds = Math.Max(0, watch.Elapsed.TotalSeconds - loadSeconds);

        var edits = evidence.Finish();
        var correctEdit = File.ReadAllText(target) == expected && edits.Count == 1 && edits[0].Path == target;
        try
        {
            using var build = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            exitCode = (await ProjectEvidence.Build(buildTarget, project, project + "-build.log", build.Token)).ExitCode;
        }
        catch (Exception e) { error = (error + " Build: " + e.Message).Trim(); }
        File.WriteAllText(results, JsonSerializer.Serialize(new {
            model, correctEdit, exitCode, loadSeconds, agentSeconds, totalSeconds = watch.Elapsed.TotalSeconds,
            meanTokensPerSecond = speeds.Count == 0 ? (double?)null : speeds.Average(),
            error, changes = edits.Select(f => new { f.Path, f.Change }), response = response.ToString()
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
