namespace LocalDesk;

// Only lifetime events. Never store prompts, arguments, file paths or exception messages.
internal static class WorkspaceExitLog
{
    static bool enabled;
    static readonly object gate=new();
    public static void Start(){
        enabled=true;
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{
            if(e.ExceptionObject is Exception ex){
                var location=ex.TargetSite;
                Record($"Unhandled {ex.GetType().Name} in {location?.DeclaringType?.Name}.{location?.Name}");
            }
        };
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>Record("Process exit "+Environment.ExitCode);
        Record("Desktop starting");
    }
    public static void Record(string message){
        if(!enabled)return;
        try{
            lock(gate){
                var dir=Path.Combine(AppContext.BaseDirectory,"data","diagnostics");
                Directory.CreateDirectory(dir);
                var log=Path.Combine(dir,"workspace-lifetime.log");
                if(File.Exists(log)&&new FileInfo(log).Length>256*1024)File.Move(log,log+".previous",true);
                File.AppendAllText(log,$"{DateTimeOffset.Now:O} pid={Environment.ProcessId} {message}{Environment.NewLine}");
            }
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or NotSupportedException){}
    }
}
