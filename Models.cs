using System.Security.Cryptography;
using System.Text.Json;
namespace LocalDesk;
public record LocalModel(string Id,string Name,string Note)
{
    public static readonly LocalModel Fast = new("qwen3.5:9b-q5km", "Qwen3.5 · 9B",
        "Best for everyday chat, screenshots and small project edits. A good first choice on this PC.");
    public static readonly LocalModel Large = new("codex-bench-qwen36-35b:q4km", "Qwen3.6 · 35B",
        "Best tried on harder edits or when you want a second approach. Some model weights run outside GPU memory on this PC, which can slow long tasks.");
    public static readonly LocalModel Gemma = new("gemma4:12b", "Gemma 4 · 12B",
        "Try for explaining screenshots, reviewing code or getting a second opinion. For long project runs, Qwen3.5 9B is the more proven starting point on this PC.");

    public static LocalModel FromTag(string tag) => tag switch
    {
        GlimmerSession.Alias or GlimmerSession.Id => new(tag,"Glimmer Ora · llama.cpp","Glimmer 1.5 30B · Ora 3.1 bpw"),
        GlimmerBasalt24.Alias or GlimmerBasalt24.Id => new(tag,"Glimmer STQ · Basalt","Glimmer 1.5 30B · STQ"),
        Qwen4BasaltPreset.Alias or QwenProjectSession.Id or Qwen4BasaltPreset.Id or Qwen4BasaltPreset.EverydayId or Qwen4BasaltPreset.LongId or Qwen4BasaltPreset.PerformanceId => new(tag,"Qwen4 35B · Basalt","Qwen4 35B"),
        NanoSession.Alias or NanoSession.Id => new(tag,"Mistral 5 Nano · Basalt","Mistral 5 Nano"),
        BasaltEngine.Alias => new(tag,"Inkling 2 Mini · Basalt","Inkling 2 Mini"),
        "qwen3.5:9b-q5km" or "qwen3.5:9b" => Fast with { Id = tag },
        "codex-bench-qwen36-35b:q4km" or "qwen3.6:35b" => Large with { Id = tag },
        "gemma4:12b" => Gemma,
        "qwen3.8-27b-unsloth:ud-q3-k-xl" => new(tag,"Qwen3.8 · 27B Q3","Local second opinion. Long contexts use substantial memory."),
        "gemma4-styletune:12b-q5km" => new(tag,"Gemma 4 · StyleTune 12B","Local prose and style rewrites."),
        "hemmingway-1.5:q3km" => new(tag,"Hemmingway 1.5 · Q3","Local drafting and rewriting."),
        "wayfarer-2-12b:q5km" => new(tag,"Wayfarer 2 · 12B","Local creative writing."),
        _ => new(tag, tag, "Use the capabilities below to choose a mode for this model.")
    };
    public override string ToString()=>Name;
}
public class ChatMessage
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WorkRecord? Work {get;set;}
    public string Role {get;set;}="user";
    public string Text {get;set;}="";
    public List<string> Images {get;set;}=[];
    public List<FileAttachment> Files {get;set;}=[];
    public string? Summary {get;set;}
    public int SummaryOffset {get;set;}
    public string? ProjectUsed {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,int>? ReadPositions {get;set;}
    public string[]? ProjectReadNames {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? ProjectReferenceNames {get;set;}
    public DateTime? CompletedAt {get;set;}
    public string? RunModel {get;set;}
    public bool UsedPi {get;set;}
    public bool UsedDFlash {get;set;}
    public string? RetryOf { get; set; }
    public bool SummaryFromRun { get; set; }
    public RunCheckSetup? CheckSetup { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] internal bool ModelFailure { get; set; }
    public double? RunSeconds {get;set;}
    public RunDiagnostics? Diagnostics {get;set;}
    public GenerationSpeed? Generation {get;set;}
    public RateSummary? Rates {get;set;}
    public string? AnswerQualityStatus {get;set;}
    public List<AnswerRequirement> AnswerRequirements {get;set;}=[];
    public ChatCompileResult? CodeVerification {get;set;}
    public ChatCompileResult? TestVerification {get;set;}
    public List<string> ReviewDiagnostics {get;set;}=[];
    public string? EvidenceNote {get;set;}
    public List<VerifiedFile> VerifiedFiles {get;set;}=[];
    public BuildResult? BuildCheck {get;set;}
    public FocusedResult? Focused {get;set;}
    public int RepairAttempts {get;set;}
    public string? PauseReason {get;set;}
    public string AcceptanceCriteria { get; set; } = "";
    public bool Successful {get;set;}
    public bool ExpectedEdits {get;set;}
    public string? ProjectBlocker {get;set;}
    public bool ReadOnlyAudit {get;set;}
    public List<ArchiveCoverage> ArchiveCoverage {get;set;}=[];
    public List<ArchiveEvidence> ArchiveEvidence {get;set;}=[];
    public string? ArchiveVerification {get;set;}
    public string? ArchiveCompletion {get;set;}
    public List<string> DocumentSources {get;set;}=[];
    public List<EvidenceReference> DocumentEvidence {get;set;}=[];
    public string? WritingQualityStatus {get;set;}
    public string? IntelligenceRoute {get;set;}
    public string? IntelligenceReason {get;set;}
    public List<IntelligenceStep> IntelligenceSteps {get;set;}=[];
    public List<AgentMessage> AgentMessages {get;set;}=[];
    public string? CollaborationState {get;set;}
    public bool PeerReviewRequired {get;set;}
    public bool TestReviewRequired {get;set;}
    public string? TestReviewVerdict {get;set;}
    public string? TestReviewFindings {get;set;}
    public string? PeerReviewVerdict {get;set;}
    public string? PeerReviewFindings {get;set;}
    public List<ArtifactLink> Artifacts {get;set;}=[];
    public string Marker {get;set;}=Guid.NewGuid().ToString("N");
}
public sealed record RunCheckSetup(string? BuildTarget, FocusedCheck? FocusedCheck, bool ReviewBeforeChanges);
public class Conversation
{
    public string Id {get;set;}=Guid.NewGuid().ToString("N");
    public string Title {get;set;}="New chat";
    public string Model {get;set;}=LocalModel.Fast.Id;
    public string? ParentChat {get;set;}
    public string? WriterModel {get;set;}
    public string? WriterScope {get;set;}
    public bool PreferBasalt {get;set;}
    public bool FromPhone {get;set;}
    public bool QwenProject {get;set;}
    public bool GlimmerProject {get;set;}
    public bool OraProject {get;set;}
    public bool UsePi24 {get;set;}
    public bool DFlash24 {get;set;}
    public bool WaitForGpu24 {get;set;}=true;
    public bool NanoProject {get;set;}
    public bool OfferCopyChecks {get;set;}
    public bool IndependentLocalReview {get;set;}
    public CopyBuildNote? LastCopyBuild {get;set;}
    public bool AutonomousCopy {get;set;}
    public bool AutoRepairBuild {get;set;}
    public int BasaltContext {get;set;}=16384;
    public string BasaltEffort {get;set;}="none";
    public string? BasaltRoot {get;set;}
    public string? BranchFolder {get;set;}
    public bool Pinned {get;set;}
    public bool AllowWebSearch { get; set; }
    public bool AutoRoute {get;set;}
    public bool SpeakReplies {get;set;}
    bool? indexChoice;
    public bool UseRepositoryContext {get=>indexChoice??Mode=="agent";set=>indexChoice=value;}
    public int IndexRevision {get;set;}
    public string CollaborationMode {get;set;}="Off";
    public int CollaborationMinutes {get;set;}=3;
    public string? PeerReviewerModel {get;set;}
    public string? TestSpecialistModel {get;set;}
    public bool EscalateRepair {get;set;}
    public bool SemanticMemoryEnabled {get;set;}
    public bool EscalateChat {get;set;}
    public List<ProjectPlanItem> Plan {get;set;}=[];
    public bool Thinking {get;set;}
    public string EffortMode {get;set;}="Manual";
    public SamplingProfile? Sampling {get;set;}
    public int? ConfiguredContextBeforeRun {get;set;}
    public int? ConfiguredOutputBeforeRun {get;set;}
    public int ContextTokens {get;set;}=32768;
    public int OutputTokens {get;set;}=8192;
    public int TimeLimitMinutes {get;set;}=0;
    public Dictionary<string,string> DocumentNotes {get;set;}=new(StringComparer.Ordinal);
    public Dictionary<string,StoryChapter> StoryBible {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,WritingCacheEntry> WritingCache {get;set;}=new(StringComparer.Ordinal);
    public Dictionary<string,WritingPerformance> WritingPerformance {get;set;}=new(StringComparer.Ordinal);
    public string ContextSummary {get;set;}="";
    [System.Text.Json.Serialization.JsonIgnore] internal string? ArchiveContext {get;set;}
    [System.Text.Json.Serialization.JsonIgnore] internal string? DocumentContext { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] internal string? LocalMemoryContext { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] internal string? LocalSkillsContext { get; set; }
    public int CompactedMessageCount {get;set;}
    public string BridgeSummary {get;set;}="";
    public string BridgeBoundary {get;set;}="";
    public int LastContextUsed {get;set;}
    public bool ContextUsageEstimated {get;set;}=true;
    public int ContextOverheadTokens {get;set;}
    public bool ContextNotesOnly {get;set;}
    public ContextBreakdown? LastBreakdown {get;set;}
    public string AcceptanceCriteria { get; set; } = "";
    public FocusedCheck? AcceptanceCheck { get; set; }
    public bool ReviewBeforeChanges { get; set; }
    public string Mode {get;set;}="chat";
    public string Project {get;set;}="";
    public string? BuildProject {get;set;}
    public string? AgentSession {get;set;}
    public List<ChatMessage> Messages {get;set;}=[];
    public List<ActivityEntry> Activity {get;set;}=[];
    public string Draft { get; set; } = "";
    public List<string> DraftImages { get; set; } = [];
    public List<FileAttachment> DraftFiles { get; set; } = [];
    public DateTime Updated {get;set;}=DateTime.Now;
    public override string ToString()=>Pinned?"★  "+Title:Title;
}
public record ActivityEntry(DateTime Time,string Kind,string Text);
public class FileAttachment
{
    public string Name {get;set;}="";
    public string SourcePath {get;set;}="";
    public string StoredPath {get;set;}="";
    public bool IsText {get;set;}
    public bool IsFolder {get;set;}
}
public sealed class ChatStore
{
    public string Root {get;}
    public List<Conversation> Chats {get;private set;}=[];
    public ChatStore() : this(Path.Combine(AppContext.BaseDirectory, "data")) { }
    internal ChatStore(string root)
    {
        Root=root;
        Directory.CreateDirectory(Root);
        Chats=SqlHistory.Load(Root);
        // A managed llama server is session-local; a crash must not leave an unavailable model selected on restart.
        foreach(var chat in Chats.Where(c=>c.Model==NativeLlama.Alias)) chat.Model=LocalModel.Fast.Id;
        // History errors are surfaced rather than silently discarding chats.
        foreach (var chat in Chats)
        {
            AdaptiveRunLimits.Recover(chat);
            var expectsChanges = false;
            foreach (var message in chat.Messages)
            {
                if (message.Role == "user") expectsChanges = EditRunOutcome.ExpectsChanges(message.Text, expectsChanges);
                else if (message.Role == "assistant")
                {
                    message.ExpectedEdits |= expectsChanges && message.ProjectUsed != null;
                    if (message.Successful) EditRunOutcome.MarkUnverified(message, message.ExpectedEdits);
                    expectsChanges = message.ExpectedEdits || message.VerifiedFiles.Count > 0;
                }
            }
        }
    }
    public void Save()=>SqlHistory.Save(Root,Chats);
    internal void Save(Conversation chat){int position=Chats.IndexOf(chat);if(position>=0)SqlHistory.SaveOne(Root,chat,position);else Save();}
    public string ImportImage(string file, string chatId)
    {
        var directory = Path.Combine(Root, "images", chatId);
        Directory.CreateDirectory(directory);
        using var source = File.OpenRead(file);
        var fingerprint = Convert.ToHexString(SHA256.HashData(source));
        var destination = Path.Combine(directory, fingerprint + Path.GetExtension(file).ToLowerInvariant());
        if (File.Exists(destination)) return destination;

        // Publish only complete copies, including when two imports arrive at the same time.
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            source.Position = 0;
            using (var output = File.Create(temporary)) source.CopyTo(output);
            try { File.Move(temporary, destination); }
            catch (IOException) when (File.Exists(destination)) { }
            return destination;
        }
        finally { File.Delete(temporary); }
    }
    public void Delete(Conversation chat){Chats.Remove(chat);Save();var dir=Path.Combine(Root,"images",chat.Id);if(Directory.Exists(dir))Directory.Delete(dir,true);}
}

public sealed class DeskSettings
{
 public bool LoadModelAtStartup {get;set;}=false;
 public bool DefaultOraWorkflow {get;set;}
    public bool StartInAgent {get;set;}=false;
 public bool ShowActivity {get;set;}
    public bool SimpleLayoutInitialized {get;set;}
 public bool RunNotifications { get; set; } = true;
 public bool ReduceDuplicateReads { get; set; } = true;
 public int RecommendedDefaultsVersion {get;set;}=RecommendedDefaults.Version;
 public bool AutomaticModelHandoff { get; set; }=true;
 public bool AutoRouteNewChats { get; set; }=true;
 public string DefaultCollaborationMode {get;set;}="Collaborative";
 public bool DefaultPeerReview {get;set;}=true;
 public bool DefaultTestReview {get;set;}=true;
 public bool DefaultEscalateRepair {get;set;}=true;
 public bool DefaultEscalateChat {get;set;}=true;
 public bool UsePiperVoice { get; set; }
 public int ModelKeepAliveMinutes {get;set;}=10;
 public string DefaultEffortMode {get;set;}="Intelligent";
 public string RoutingStrategy {get;set;}="Balanced";
 public bool IntelligentTeams {get;set;}=true;
 public string BasaltResourcePolicy {get;set;}="Automatic";
 public int BasaltWaitSeconds {get;set;}=8;
    public int BasaltRamReserveGiB {get;set;}=4;
    public int BasaltIdleMinutes {get;set;}=0;
 public bool BasaltIndependentReview {get;set;}=true;
 public bool ArchiveNativeDecode {get;set;}=false;
 public Dictionary<string,string> TrustedArchives {get;set;}=new(StringComparer.OrdinalIgnoreCase);
 public Dictionary<string,WritingRunEvidence> WritingRuns {get;set;}=new(StringComparer.Ordinal);
 public Dictionary<string,RoleObservation> RoleResults {get;set;}=new(StringComparer.Ordinal);
 public Dictionary<string,RoleBenchmarkResult> RoleBenchmarks {get;set;}=new(StringComparer.OrdinalIgnoreCase);
 public Dictionary<string,ContributionObservation> Contributions {get;set;}=new(StringComparer.Ordinal);
 public bool IdleWarmup {get;set;}
 public bool IndependentUncertaintyAudit {get;set;}
 public Dictionary<string,ResidencyObservation> ResidencyResults {get;set;}=new(StringComparer.Ordinal);
 public string? IntelligentReviewer {get;set;}
 public int IntelligentTeamMinutes {get;set;}=3;
    public Dictionary<string,CodingWorkflowResult> CodingWorkflows {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,CodingResult> CodingBenchmarks {get;set;}=new(StringComparer.OrdinalIgnoreCase);
 public Dictionary<string,QualityResult> QualityBenchmarks {get;set;}=new(StringComparer.OrdinalIgnoreCase);
 public string? ComfyModelsFolder { get; set; }
 public string Theme { get; set; } = "System";
 public int ChatTextSize { get; set; } = 16;
 public int BenchmarkRamReserveGiB { get; set; }=2;
 public int WorkflowStartupRamMiB { get; set; }=WorkflowRam.DefaultMiB;
 public decimal ModelRamGiB { get; set; }
 public decimal ModelVramGiB { get; set; }
 public string? DefaultModel { get; set; }
 public string? ServerOrigin { get; set; }
 public bool CompatibleServer { get; set; }
 public Dictionary<string,SamplingProfile> SamplingProfiles {get;set;}=new(StringComparer.OrdinalIgnoreCase);
 public Dictionary<string,ModelProfile> Profiles {get;set;}=new(StringComparer.OrdinalIgnoreCase);
 public Dictionary<string,List<GpuBenchmarkSample>> Benchmarks {get;set;}=new(StringComparer.OrdinalIgnoreCase);
 public string WorkingFolder {get;set;}=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
 public static DeskSettings Load(string root)
 {
     var path=Path.Combine(root,"settings.json");
     DeskSettings settings;bool migrate;
     try{if(!File.Exists(path))return new();var json=File.ReadAllText(path);settings=JsonSerializer.Deserialize<DeskSettings>(json)??new();using var doc=JsonDocument.Parse(json);migrate=!doc.RootElement.TryGetProperty(nameof(RecommendedDefaultsVersion),out var version)||version.GetInt32()<RecommendedDefaults.Version;}
     catch{return new();}
     if(migrate){RecommendedDefaults.Apply(settings);try{var backup=path+".before-recommended-defaults";if(!File.Exists(backup))File.Copy(path,backup);settings.Save(root);}catch(IOException){}catch(UnauthorizedAccessException){}}
     return settings;
 }
 public void Save(string root){var path=Path.Combine(root,"settings.json");File.WriteAllText(path+".tmp",JsonSerializer.Serialize(this));File.Move(path+".tmp",path,true);}
 [System.Text.Json.Serialization.JsonIgnore] public string Folder=>string.IsNullOrWhiteSpace(WorkingFolder)?Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments):WorkingFolder.Trim();
}