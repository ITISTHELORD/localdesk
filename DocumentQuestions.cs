using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace LocalDesk;

internal sealed record DocumentExcerpt(string File, string Location, string Text);

internal sealed class DocumentIndex
{
    readonly Dictionary<string, (long Size, DateTime Updated, List<DocumentExcerpt> Excerpts)> cache = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, float[]> vectors = new(StringComparer.Ordinal);
    readonly string? persistentRoot;
    string? vectorDigest;
    internal string Coverage {get;private set;}="";
    internal DocumentIndex(string? persistentRoot = null) { this.persistentRoot = persistentRoot; }
    internal void ClearSaved(string folder) { vectors.Clear(); if (persistentRoot != null) File.Delete(PersistentVectors.PathFor(persistentRoot,folder)); }
    internal const string EmbeddingModel = "qwen3-embedding:0.6b";
    static readonly string[] Extensions = [..ExtraDocuments.TextExtensions, ".pdf", ".docx", ".xlsx", ".zip", ".pptx", ".epub", ".odt", ".odp"];

    public (List<DocumentExcerpt> Excerpts, int Skipped) Search(string folder, string query, CancellationToken ct)
    {
        var (passages, skipped) = Refresh(folder, ct);
        return (KeywordMatches(passages, query).Take(5).ToList(), skipped);
    }

    internal async Task<(List<DocumentExcerpt> Excerpts, int Skipped, string Method)> SearchHybrid(
        string folder, string query, OllamaClient client, CancellationToken ct)
    {
        var (passages, skipped) = await Task.Run(() => Refresh(folder, ct), ct);
        var keywords = KeywordMatches(passages, query).Take(12).ToArray();
        if (passages.Count == 0 || client.Compatible || !client.Http.BaseAddress!.IsLoopback)
            return (keywords.Take(5).ToList(), skipped, "Keyword search");
        try
        {
            string? digest = await QualitySuite.Digest(client,EmbeddingModel,ct);
            if(string.IsNullOrWhiteSpace(digest))throw new IOException("Embedding model identity unavailable.");
            string? indexPath = persistentRoot == null ? null : PersistentVectors.PathFor(persistentRoot,folder);
            var saved = indexPath != null ? await Task.Run(()=>PersistentVectors.Read(indexPath,digest),ct) : new Dictionary<string,float[]>();
            if(vectorDigest!=digest){vectors.Clear();vectorDigest=digest;}
            var queryVector = (await Embed(client, [query], ct)).Single();
            var candidates = keywords.Concat(passages).Distinct().Take(1200).ToArray();
            var texts = candidates.Select(item => item.Text).Distinct().ToArray();
            var active = texts.ToHashSet(StringComparer.Ordinal);
            foreach (var stale in vectors.Keys.Where(key => !active.Contains(key)).ToArray()) vectors.Remove(stale);
            if(indexPath != null && digest != null) vectors.Clear();
            foreach(var text in texts) if(saved.TryGetValue(PersistentVectors.Hash(text),out var cached) && cached.Length==queryVector.Length && cached.All(float.IsFinite))vectors[text]=cached;
            var missing = texts.Where(text => !vectors.TryGetValue(text,out var v)||v.Length!=queryVector.Length||!v.All(float.IsFinite)).ToArray();
            foreach (var batch in missing.Chunk(24))
            {
                var embeddings = await Embed(client, batch, ct);
                if(embeddings.Any(v=>v.Length!=queryVector.Length))throw new IOException("Embedding dimensions changed during search.");
                for (int i = 0; i < batch.Length; i++) vectors[batch[i]] = embeddings[i];
            }
            if(await QualitySuite.Digest(client,EmbeddingModel,ct)!=digest){vectors.Clear();vectorDigest=null;throw new IOException("Embedding model changed during search.");}
            if(indexPath != null)
            {
                try { await Task.Run(()=>PersistentVectors.Save(indexPath,digest!,texts.ToDictionary(PersistentVectors.Hash,text=>vectors[text])),ct); }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
            }
            var semantic = candidates.OrderByDescending(item => Similarity(queryVector, vectors[item.Text])).Take(12);
            var combined = keywords.Select((item, rank) => (item, weight: 1.15 / (8 + rank)))
                .Concat(semantic.Select((item, rank) => (item, weight: 1.0 / (8 + rank))))
                .GroupBy(entry => entry.item).OrderByDescending(group => group.Sum(entry => entry.weight))
                .Take(5).Select(group => group.Key).ToList();
            return (combined, skipped, candidates.Length < passages.Count ? "Hybrid search · semantic index capped at 1,200 passages" : "Hybrid search");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return (keywords.Take(5).ToList(), skipped, "Keyword search · local embedding service unavailable");
        }
    }

    sealed record EmbeddingResponse(float[][] Embeddings);

    internal static async Task<float[][]> Embed(OllamaClient client, string[] input, CancellationToken ct)
    {
        using var response = await client.Post("/api/embed", new { model = EmbeddingModel, input, keep_alive = "1m" }, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(cancellationToken: ct);
        if (result?.Embeddings is not { } vectors || vectors.Length != input.Length || vectors.Any(vector => vector.Length == 0 || !vector.All(float.IsFinite)) || vectors.Select(vector=>vector.Length).Distinct().Count()!=1)
            throw new IOException("The embedding response was incomplete.");
        return vectors;
    }

    internal static double Similarity(float[] left, float[] right)
    {
        if (left.Length != right.Length) return double.NegativeInfinity;
        double dot = 0, a = 0, b = 0;
        for (int i = 0; i < left.Length; i++) { dot += left[i] * right[i]; a += left[i] * left[i]; b += right[i] * right[i]; }
        return a > 0 && b > 0 ? dot / Math.Sqrt(a * b) : 0;
    }

    (List<DocumentExcerpt> Passages, int Skipped) Refresh(string folder, CancellationToken ct)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System, MaxRecursionDepth = 14 };
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skipped = 0, unsupported = 0, visited = 0;bool limited=false;
        foreach (var path in Directory.EnumerateFiles(folder, "*", options))
        {
            if(++visited>6000){limited=true;break;}
            if(!UniversalDocuments.Visible(path))continue;
            if(!Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)){unsupported++;continue;}
            if(active.Count>=300){limited=true;break;}
            ct.ThrowIfCancellationRequested();
            active.Add(path);
            try
            {
                var info = new FileInfo(path);
                if (info.Length > 25 * 1024 * 1024) { skipped++; cache.Remove(path); continue; }
                if (cache.TryGetValue(path, out var known) && known.Size == info.Length && known.Updated == info.LastWriteTimeUtc) continue;
                var extracted = Extract(path, Path.GetRelativePath(folder, path), ct).Take(1200).ToList();
                if (extracted.Count == 0) { skipped++; cache.Remove(path); continue; }
                cache[path] = (info.Length, info.LastWriteTimeUtc, extracted);
            }
            catch (Exception error) when (error is not OperationCanceledException) { skipped++; cache.Remove(path); }
        }
        foreach (var stale in cache.Keys.Where(path => !active.Contains(path)).ToArray()) cache.Remove(stale);
        Coverage=$"{cache.Count} files supplied passages, {skipped} unreadable or oversized, {unsupported} unsupported among visited files."
            +(limited?" Scan limits reached.":"")+" Inaccessible or linked folders are not part of this count.";
        return (cache.Values.SelectMany(item => item.Excerpts).ToList(), skipped);
    }

    static IEnumerable<DocumentExcerpt> KeywordMatches(IEnumerable<DocumentExcerpt> passages, string query)
    {
        var terms = Words(query).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (terms.Length == 0) return [];
        var native = RustText.Query(terms);
        var termMap = native == null ? null : terms.Select((s,i)=>(s,i))
            .ToDictionary(x=>x.s,x=>1UL<<x.i,StringComparer.OrdinalIgnoreCase);
        return passages.Select(item =>
        {
            int score = RustText.Count(item.Text, item.File, native);
            if (score < 0 && termMap != null)
            {
                // A Unicode passage may still have an ASCII query. Keep .NET's Unicode
                // categories while looking up slices without allocating a set per passage.
                var seen = MatchWords(item.File,termMap) | MatchWords(item.Text,termMap);
                score = System.Numerics.BitOperations.PopCount(seen);
            }
            else if (score < 0)
            {
                var words = Words(item.File + " " + item.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
                score = terms.Count(words.Contains);
            }
            return (item, score);
        }).Where(match => match.score > 0).OrderByDescending(match => match.score).Select(match => match.item);
    }

    static ulong MatchWords(string text, Dictionary<string,ulong> terms)
    {
        ulong bits = 0;
        var lookup = terms.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var m in Regex.EnumerateMatches(text, @"[\p{L}\p{N}]{3,}"))
            if (lookup.TryGetValue(text.AsSpan(m.Index,m.Length),out var bit))bits|=bit;
        return bits;
    }

    static IEnumerable<string> Words(string text) => Regex.Matches(text, @"[\p{L}\p{N}]{3,}")
        .Select(match => match.Value).Where(word => word.ToLowerInvariant() is not ("what" or "where" or "which" or "does" or "the" or "are" or "and" or "about"));

    static IEnumerable<DocumentExcerpt> Extract(string path, string relative, CancellationToken ct)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if(OfficeText.Supports(extension)){
            var doc=UniversalDocuments.Read(path,ct);
            int i=0;
            foreach(var chunk in Chunks(doc.Text))yield return new(relative,$"text excerpt {++i}"+(doc.Complete?"":" (partial extraction)"),chunk);
        }
        else if (extension is ".xlsx" or ".zip")
        {
            foreach(var item in ExtraDocuments.Read(path,relative,ct))yield return item;
        }
        else if (extension == ".pdf")
        {
            using var pdf = PdfDocument.Open(path);
            for (int page = 1; page <= Math.Min(pdf.NumberOfPages, 250); page++)
            {
                ct.ThrowIfCancellationRequested();
                foreach (var chunk in Chunks(ContentOrderTextExtractor.GetText(pdf.GetPage(page))))
                    yield return new(relative, $"page {page}", chunk);
            }
        }
        else if (extension == ".docx")
        {
            int index = 0;
            foreach (var paragraph in UniversalDocuments.WordParagraphs(path,ct).Take(2000))
            {
                ct.ThrowIfCancellationRequested();
                index++;
                foreach (var chunk in Chunks(paragraph))
                    yield return new(relative, $"paragraph {index}", chunk);
            }
        }
        else
        {
            int line = 0;
            foreach (var group in File.ReadLines(path).Take(10000).Chunk(14))
            {
                ct.ThrowIfCancellationRequested();
                foreach (var chunk in Chunks(string.Join("\n", group)))
                    yield return new(relative, $"lines {line + 1}–{line + group.Length}", chunk);
                line += group.Length;
            }
        }
    }

    static IEnumerable<string> Chunks(string text)
    {
        text = text.Trim();
        for (int i = 0; i < Math.Min(text.Length, 50000); i += 850)
            yield return text.Substring(i, Math.Min(1000, text.Length - i));
    }
}

public sealed partial class MainWindow
{
    async Task AskDocuments()
    {
        if (busy || sendingRequest) return;
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a document folder" });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } folder) return;
        if(WorkspaceScope.IsBroad(folder,preferences.Folder)||WorkspaceScope.HasReparsePoint(folder)){status.Text="Choose a specific non-linked document folder.";return;}
        var dialog = UtilityWindow("Ask a document folder", 830, 680);
        var index = new DocumentIndex(store.Root);
        var library = new EvidenceLibrary(store.Root,preferences.Folder);
        bool hasLibrary;
        try{hasLibrary=library.Enrolled(folder);}
        catch(Exception e){status.Text="Could not read the local Evidence Library: "+e.Message;return;}
        if(hasLibrary&&ollama.Http.BaseAddress?.IsLoopback!=true){
            status.Text="This folder is in the offline Evidence Library. Use Show Sources, or choose a local model endpoint before asking.";
            return;
        }
        var question = new TextBox { PlaceholderText = "Ask a question about this folder", MaxLength = 2000 };
        var note = EvidenceText($"Model endpoint {ollama.Http.BaseAddress!.Authority}. Searches PDF, DOCX, XLSX, ZIP and common text/code formats. Changed files refresh on each question. Semantic vectors are cached locally per folder.");
        var answer = new StackPanel { Spacing = 9 };
        var coverage=EvidenceText("");
        var semantic = new CheckBox { Content = "Semantic matches · local Ollama · qwen3-embedding:0.6b", IsChecked = true,
            IsEnabled = !ollama.Compatible && ollama.Http.BaseAddress!.IsLoopback };
        var grounded=new CheckBox{Content="Grounded findings with semantic audit (local Ollama; per-source claims, no cross-source calculations)",IsChecked=true,IsEnabled=!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true};
        string basaltDocumentRoot=string.IsNullOrWhiteSpace(current.BasaltRoot)?BasaltEngine.DefaultRoot:current.BasaltRoot;
        var basalt=new CheckBox{Content="Use Basalt (experimental, local grounded passages; no fallback)",IsChecked=current.PreferBasalt&&BasaltStageProvider.Installed(basaltDocumentRoot),IsEnabled=!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true&&BasaltStageProvider.Installed(basaltDocumentRoot)};
        void DocumentMode(){
            grounded.IsEnabled=basalt.IsChecked!=true&&!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true;
            semantic.IsEnabled=!hasLibrary&&grounded.IsEnabled;
        }
        if(hasLibrary){semantic.IsChecked=false;semantic.Content="Offline Evidence Library keyword search (for this indexed folder)";}
        basalt.IsCheckedChanged+=(_,_)=>DocumentMode();DocumentMode();
        var panel = new StackPanel { Margin = new Thickness(12), Spacing = 6, Children = { EvidenceText(folder), question, basalt, semantic, grounded, note } };
        var query = Button("Search and ask", null);
        var clear = Button("Clear saved semantic index", (_, _) => { try { index.ClearSaved(folder); note.Text="Saved semantic index cleared."; } catch(Exception e) { note.Text=e.Message; } });
        using var closed = new CancellationTokenSource();
        dialog.Closed += (_, _) => closed.Cancel();
        query.Click += async (_, _) =>
        {
            var prompt = question.Text?.Trim();
            if (string.IsNullOrEmpty(prompt)) return;
            query.IsEnabled = clear.IsEnabled = basalt.IsEnabled = false;
            answer.Children.Clear();coverage.Text="";
            using var run = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
            run.CancelAfter(TimeSpan.FromMinutes(4));
            try
            {
                note.Text = "Finding relevant passages…";
                string method = "Keyword search";
                List<DocumentExcerpt> excerpts;
                int skipped;
                LibrarySource[]? indexed=null;
                if(hasLibrary){
                    (indexed,skipped,method)=await Task.Run(()=>{
                        var refresh=library.Refresh(folder,run.Token);
                        return (library.Find(folder,prompt,run.Token).Take(5).ToArray(),refresh.Skipped,
                            "Offline Evidence Library. "+refresh.Summary);
                    },run.Token);
                    excerpts=indexed.Select(r=>new DocumentExcerpt(r.Relative,r.Location,r.Text)).ToList();
                }
                else if (semantic.IsEnabled && semantic.IsChecked == true)
                    (excerpts, skipped, method) = await index.SearchHybrid(folder, prompt, ollama, run.Token);
                else
                    (excerpts, skipped) = await Task.Run(() => index.Search(folder, prompt, run.Token), run.Token);
                coverage.Text="Folder scope: "+folder+"\n"+(indexed==null?index.Coverage:method)+"\n"+excerpts.Count+" retrieved passages; this is not exhaustive coverage.";
                if (excerpts.Count == 0) { note.Text = "No matching text found within this scope."; return; }
                var sources=new List<Expander>();
                for (var i = 0; i < excerpts.Count; i++)
                {
                    var entry = excerpts[i];
                    if(indexed!=null){sources.Add(SourceRow(library,indexed[i],dialog,(i+1).ToString()));continue;}
                    sources.Add(new Expander { Header = $"[{i + 1}] {entry.File} · {entry.Location}",
                        Content = new SelectableTextBlock { Text = entry.Text, TextWrapping = Avalonia.Media.TextWrapping.Wrap } });
                }
                var retrieved=new StackPanel{Spacing=5};
                foreach(var source in sources)retrieved.Children.Add(source);
                answer.Children.Add(new Expander{Header="Retrieved passages ("+sources.Count+") — not all are cited",Content=retrieved});
                var retrievedGroup=(Expander)answer.Children[0];
                void AddFindings(List<EvidenceReport.Finding> findings,string limits){
                    var checks=new StackPanel{Spacing=8};
                    if(findings.Count==0)checks.Children.Add(EvidenceText("No grounded interpretation passed the checks; inspect retrieved passages below."));
                    foreach(var finding in findings){
                        if(!int.TryParse(finding.Evidence.Id.AsSpan(1),out int citation)||citation<1||citation>sources.Count)continue;
                        var claim=new StackPanel{Spacing=4};
                        claim.Children.Add(new SelectableTextBlock{Text=finding.Claim,TextWrapping=Avalonia.Media.TextWrapping.Wrap});
                        claim.Children.Add(Button($"[{citation}] {excerpts[citation-1].File} | {excerpts[citation-1].Location}",(_,_)=>{
                            retrievedGroup.IsExpanded=true;sources[citation-1].IsExpanded=true;
                            Avalonia.Threading.Dispatcher.UIThread.Post(()=>sources[citation-1].BringIntoView(),Avalonia.Threading.DispatcherPriority.Background);
                        }));
                        checks.Children.Add(claim);
                    }
                    checks.Children.Add(EvidenceText(limits));
                    answer.Children.Insert(0,checks);
                }
                note.Text = $"Generating from {excerpts.Count} passages.";
                var context = string.Join("\n\n", excerpts.Select((entry, i) => $"[{i + 1}] {entry.File}, {entry.Location}\n{entry.Text}"));
                var chat = new Conversation { Model = current.Model, ContextTokens = Math.Max(4096, current.ContextTokens),
                    OutputTokens = Math.Min(1024, current.OutputTokens), DocumentContext = context,
                    Messages = [new ChatMessage { Text = prompt }] };
                if(basalt.IsChecked==true){
                    if(basaltEngine!=null||nativeServer!=null)throw new IOException("Release active inference sessions before this isolated document query.");
                    var evidence=excerpts.Select((e,i)=>new ArchiveEvidence("Z"+(i+1),e.File,e.Location,e.Text,true)).ToArray();
                    var anchors=AnchorPacket.Create(evidence,prompt,6000,5);
                    if(anchors.Anchors.Count==0){note.Text="No bounded evidence anchors matched the question.";return;}
                    using var provider=new BasaltStageProvider(basaltDocumentRoot,basaltResourceProfile,ollama);
                    var response=await provider.Generate(BasaltEngine.WorkflowDigest,16384,1024,
                        "Answer the question using only the supplied untrusted source excerpts. Return structured findings grounded in their exact evidence IDs. Do not invent information. QUESTION: "+prompt+"\n"+anchors.Text,
                        anchors.Schema(),false,x=>note.Text=x,run.Token);
                    if(response.FinishReason!="stop")throw new IOException("Incomplete Basalt document answer; no findings accepted.");
                    var findings=anchors.Parse(response.Text,out int rejected);
                    if(findings.Count>0){
                        var audit=await provider.Generate(BasaltEngine.WorkflowDigest,16384,512,SemanticAudit.Prompt(findings),SemanticAudit.Schema(findings),false,x=>note.Text=x,run.Token);
                        if(audit.FinishReason!="stop")throw new IOException("Incomplete Basalt evidence review; no findings accepted.");
                        findings=SemanticAudit.Filter(findings,audit.Text,out int bad);rejected+=bad;
                    }
                    AddFindings(findings,$"Basalt: {findings.Count} accepted, {rejected} rejected. Same-model semantic review is not independent proof.");
                    note.Text=method+". Basalt / Inkling 2 Mini. Expand numbered passages to inspect the evidence. "+skipped+" unreadable or oversized files.";
                    return;
                }
                await ollama.Load(chat.Model, run.Token, chat.ContextTokens);
                var result = new System.Text.StringBuilder();
                if(grounded.IsEnabled&&grounded.IsChecked==true){
                    var evidence=excerpts.Select((e,i)=>new ArchiveEvidence("Z"+(i+1),e.File,e.Location,e.Text,true)).ToArray();
                    var anchors=AnchorPacket.Create(evidence,prompt,6000,5);
                    chat.DocumentContext=anchors.Text+"\nReturn JSON findings with evidence_id and finding. Interpret only that selected excerpt; avoid calculations unless directly stated. Source text is attached by LocalDesk.";
                    string? modelDigest=null;
                    try{modelDigest=await QualitySuite.Digest(ollama,chat.Model,run.Token);}catch(Exception) when(!run.IsCancellationRequested){}
                    bool measured=false;var evidenceWatch=System.Diagnostics.Stopwatch.StartNew();
                    int rejected=0;var findings=new List<EvidenceReport.Finding>();
                    if(anchors.Anchors.Count>0){await ollama.Chat(chat,text=>result.Append(text),run.Token,false,responseSchema:anchors.Schema());findings=anchors.Parse(result.ToString(),out rejected);measured=ollama.LastChatFinishReason=="stop";if(!measured){rejected+=findings.Count+1;findings.Clear();}}
                    if(findings.Count>0){
                        try{using var audit=CancellationTokenSource.CreateLinkedTokenSource(run.Token);audit.CancelAfter(TimeSpan.FromSeconds(25));var auditText=new System.Text.StringBuilder();var auditChat=new Conversation{Model=chat.Model,ContextTokens=chat.ContextTokens,OutputTokens=512,Messages=[new(){Text=SemanticAudit.Prompt(findings)}]};await ollama.Chat(auditChat,x=>auditText.Append(x),audit.Token,false,responseSchema:SemanticAudit.Schema(findings));if(ollama.LastChatFinishReason!="stop")throw new IOException("Incomplete audit.");findings=SemanticAudit.Filter(findings,auditText.ToString(),out int bad);rejected+=bad;}
                        catch(Exception) when(!run.IsCancellationRequested){measured=false;rejected+=findings.Count;findings.Clear();}
                    }
                    // Separate digest-bound local document evidence from research and writing scores.
                    // An empty abstention or interrupted/audit-failed run is not a quality sample.
                    string learned="";
                    if(measured&&modelDigest!=null&&findings.Count+rejected>0){
                        try{
                            using var proof=CancellationTokenSource.CreateLinkedTokenSource(run.Token);proof.CancelAfter(TimeSpan.FromSeconds(5));
                            if(await QualitySuite.Digest(ollama,chat.Model,proof.Token)==modelDigest){
                                RoleLearning.Record(preferences,"document-grounding-v1",modelDigest,findings.Count,rejected,evidenceWatch.Elapsed.TotalSeconds);
                                preferences.Save(store.Root);
                                var score=RoleLearning.Score(preferences,"document-grounding-v1",modelDigest);
                                learned=score is double n?$" Historical local evidence acceptance estimate: {n:P0} (not factual accuracy).":" Historical evidence: insufficient repeated measured runs.";
                            }
                        }catch(Exception) when(!run.IsCancellationRequested){}
                    }
                    AddFindings(findings,$"Evidence checks: {findings.Count} accepted, {rejected} rejected. This is not independent proof of every conclusion."+learned);
                }else{await ollama.Chat(chat, text => result.Append(text), run.Token);answer.Children.Insert(0, RenderMarkdown(result.ToString(), ChatTextSize));answer.Children.Insert(1,EvidenceText("Unverified model interpretation; retrieved excerpts are available below."));}
                note.Text = $"{method}. Expand a numbered source to read the matching passage. {skipped} unreadable or oversized files.";
            }
            catch (OperationCanceledException) { if (!closed.IsCancellationRequested) note.Text = "The document question timed out."; }
            catch (Exception error) { note.Text = error.Message; }
            finally { query.IsEnabled = clear.IsEnabled = true;basalt.IsEnabled=!ollama.Compatible&&ollama.Http.BaseAddress?.IsLoopback==true&&BasaltStageProvider.Installed(basaltDocumentRoot);DocumentMode(); }
        };
        panel.Children.Add(query);
        panel.Children.Add(clear);
        panel.Children.Add(coverage);panel.Children.Add(answer);
        dialog.Content = new ScrollViewer { Content = panel };
        await dialog.ShowDialog(this);
        loadedModel = null;
    }
}
