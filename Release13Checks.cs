using System.IO.Compression;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace LocalDesk;

internal static class Release13Checks
{
    public static void Run(string root, CancellationToken ct)
    {
        var folder = Path.Combine(root, "document-questions-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var note = Path.Combine(folder, "guide.md");
        File.WriteAllText(note, "An upstream cedar connector requires a restart.");
        using (var doc = ZipFile.Open(Path.Combine(folder, "guide.docx"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(doc.CreateEntry("word/document.xml").Open()))
            writer.Write("""<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>The reference microlens is removable.</w:t></w:r></w:p></w:body></w:document>""");
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        var page = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        page.AddText("Replace the azimuth bearing.", 14, new PdfPoint(30, 620), font);
        File.WriteAllBytes(Path.Combine(folder, "guide.pdf"), builder.Build());

        var index = new DocumentIndex();
        Require(index.Search(folder, "cedar", ct).Excerpts.Single().Location.StartsWith("lines"), "Markdown citation failed.");
        Require(index.Search(folder, "microlens", ct).Excerpts.Single().Location == "paragraph 1", "DOCX citation failed.");
        Require(index.Search(folder, "azimuth", ct).Excerpts.Single().Location == "page 1", "PDF citation failed.");
        File.WriteAllText(note, "A granite connector requires no restart.");
        Require(index.Search(folder, "cedar", ct).Excerpts.Count == 0 &&
            index.Search(folder, "granite", ct).Excerpts.Count == 1, "Document index did not refresh a changed file.");
        using var embeddings = new TestEmbeddings();
        var client = new OllamaClient(embeddings);
        var semantic = index.SearchHybrid(folder, "reboot", client, ct).GetAwaiter().GetResult();
        Require(semantic.Excerpts.First().File == "guide.md" && semantic.Method.StartsWith("Hybrid"), "Semantic matching missed a synonym.");
        index.SearchHybrid(folder, "reboot", client, ct).GetAwaiter().GetResult();
        Require(embeddings.PassageBatches == 1, "The document cache embedded unchanged passages again.");
        embeddings.Digest="changed-digest";
        index.SearchHybrid(folder,"reboot",client,ct).GetAwaiter().GetResult();
        Require(embeddings.PassageBatches==2,"Changed embedding model reused old vectors.");
        embeddings.Digest=null;
        Require(index.SearchHybrid(folder,"granite",client,ct).GetAwaiter().GetResult().Method.StartsWith("Keyword"),"Missing model identity did not fall back.");
        var script = Path.Combine(folder, "fixture.js");
        File.WriteAllText(script, "const answer = 42;");
        Require(Verification.Target(folder, new("JavaScript syntax", "fixture.js", "")) == script &&
            Verification.Target(folder, new("Node.js behavior test", "../fixture.js", "")) == null, "JavaScript check scope was incorrect.");
        Require(OllamaClient.TryOrigin("http://192.168.1.99:11434", out _) &&
            !OllamaClient.TryOrigin("https://name:secret@example.test/v1", out _) &&
            LocalMcp.TryEndpoint("http://127.0.0.1:8080/mcp", out _) &&
            !LocalMcp.TryEndpoint("http://192.168.1.99:8080/mcp", out _), "Endpoint validation failed.");
        Require(ModelProfile.DefaultFor(LocalModel.Fast.Id, true) == new ModelProfile(16384, 4096, false) &&
            ModelProfile.DefaultFor(LocalModel.Fast.Id, false) == new ModelProfile(32768, 8192, false),
            "Qwen3.5 project and chat defaults should use their respective context profiles.");

        var store = new ChatStore(Path.Combine(folder, "data"));
        var first = Path.Combine(folder, "first.png");
        var second = Path.Combine(folder, "second.PNG");
        File.WriteAllBytes(first, [1, 2, 3]);
        File.Copy(first, second);
        var saved = store.ImportImage(first, "chat");
        Require(store.ImportImage(second, "chat") == saved, "An identical attachment created another copy.");
        File.WriteAllBytes(second, [1, 2, 4]);
        Require(store.ImportImage(second, "chat") != saved && File.ReadAllBytes(saved).SequenceEqual(new byte[] { 1, 2, 3 }),
            "An attachment with different bytes overwrote the original.");
        CheckHandoff(folder);
    }

    static void CheckHandoff(string folder)
    {
        var original = new ChatMessage { Text = "Fix the button.", Images = ["fixture.png"] };
        var first = new ChatMessage { Role = "assistant", Text = "The model claimed the build passed.", ProjectUsed = folder,
            BuildCheck = new(1, "build.log"), RunModel = LocalModel.Fast.Id, VerifiedFiles = [new(Path.Combine(folder, "checked.txt"), "Modified", null)] };
        var second = new ChatMessage { Role = "assistant", RetryOf = first.Marker, RunModel = LocalModel.Large.Id };
        var chat = new Conversation
        {
            Messages = [new ChatMessage { Text = "Earlier context" }, original, first, new ChatMessage { Text = original.Text },
                second, new ChatMessage { Text = "Unrelated later task." }]
        };
        Require(ModelHandoff.FindRequest(chat, second) == original &&
            ModelHandoff.PriorAttempts(chat, second).SequenceEqual(new[] { second, first }),
            "A repeated handoff lost the original request or the earlier attempts.");
        var retry = ModelHandoff.RetryChat(chat, original, new(second.Marker, original.Marker, "", "Use a shorter explanation.", []));
        Require(retry.Messages.Count == 2 && retry.Messages[0].Text == "Earlier context" &&
            retry.Messages[1].Text.Contains("Use a shorter explanation.", StringComparison.Ordinal) &&
            retry.Messages[1].Images.SequenceEqual(original.Images),
            "An earlier answer retry lost the requested feedback or included later messages.");
        var report = RunReport.Create(first, original.Text);
        Require(report.Contains("Build failed (exit 1)", StringComparison.Ordinal) &&
            report.Contains("checked.txt", StringComparison.Ordinal) && !report.Contains(first.Text, StringComparison.Ordinal) &&
            ModelHandoff.CanRetryAutomatically(first), "The app trusted the model's claim over its recorded evidence.");
        first.PauseReason = "Tool action declined: editor";
        Require(!ModelHandoff.CanRetryAutomatically(first), "A declined tool enabled automatic handoff.");
        first.ModelFailure = true;
        Require(ModelHandoff.CanRetryAutomatically(first), "A detected model failure did not enable handoff.");
    }

    sealed class TestEmbeddings : HttpMessageHandler
    {
        internal int PassageBatches { get; private set; }
        internal string? Digest {get;set;}="fixture-digest";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if(request.RequestUri?.AbsolutePath=="/api/tags")
                return new(System.Net.HttpStatusCode.OK){Content=System.Net.Http.Json.JsonContent.Create(new{models=Digest==null?Array.Empty<object>():new object[]{new{name=DocumentIndex.EmbeddingModel,digest=Digest}}})};
            using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var input = body.RootElement.GetProperty("input").EnumerateArray().Select(value => value.GetString()!).ToArray();
            if (input.Length > 1) PassageBatches++;
            var values = input.Select(text => text == "reboot" || text.Contains("granite") ? new[] { 1, 0 } : new[] { 0, 1 });
            return new(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new { embeddings = values })
            };
        }
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
