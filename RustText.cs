using System.Runtime.InteropServices;
using System.Text;
namespace LocalDesk;

// All strings are pinned for a single call. No native state or model access.
internal static unsafe class RustText
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate uint VersionFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int WordFn(char* src,int length,char* lower,uint* spans,int capacity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int CountFn(char* body,int n,char* file,int f,char* query,int m,int whole);
    static readonly WordFn? Scan;
    static readonly CountFn? CountTerms;

    static RustText()
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return;
        var folder=Path.GetDirectoryName(typeof(RustText).Assembly.Location);
        if(string.IsNullOrEmpty(folder))return;
        try {
            if(!NativeLibrary.TryLoad(Path.Combine(folder,"LocalDeskText.dll"),out var lib)) return;
            if(!NativeLibrary.TryGetExport(lib,"ld_abi",out var version) ||
               Marshal.GetDelegateForFunctionPointer<VersionFn>(version)()!=1 ||
               !NativeLibrary.TryGetExport(lib,"ld_words",out var scan) ||
               !NativeLibrary.TryGetExport(lib,"ld_count",out var count)){NativeLibrary.Free(lib);return;}
            Scan=Marshal.GetDelegateForFunctionPointer<WordFn>(scan);
            CountTerms=Marshal.GetDelegateForFunctionPointer<CountFn>(count);
        } catch(Exception e) when (e is BadImageFormatException or DllNotFoundException or EntryPointNotFoundException) { }
    }
    internal static bool Ready => CountTerms!=null && Scan!=null;
    internal static string? Query(string[] terms)
    {
        if(!Ready || terms.Length is 0 or >64 || terms.Any(t=>t.Length is 0 or >4096 || !Ascii.IsValid(t)))return null;
        string text=string.Join(' ',terms);
        return text.Length<=4096 ? text.ToLowerInvariant() : null;
    }
    internal static int Count(string line,string? file,string? query)
    {
        if(query is null || CountTerms is null)return -1;
        fixed(char* s=line, f=file, t=query)
            return CountTerms(s,line.Length,f,file?.Length??0,t,query.Length,file==null?0:1);
    }
    internal static bool AddWords(string text, int row, Dictionary<string,List<int>> index, HashSet<string> stop)
    {
        if(Scan is null || text.Length is 0 or >1000)return false;
        int n=text.Length;
        char* lower=stackalloc char[n];
        uint* spans=stackalloc uint[n];
        int count;
        fixed(char* src=text) count=Scan(src,n,lower,spans,n);
        if(count<0 || count>n) return false;
        var words=index.GetAlternateLookup<ReadOnlySpan<char>>();
        var ignored=stop.GetAlternateLookup<ReadOnlySpan<char>>();
        var buffer=new ReadOnlySpan<char>(lower,n);
        for(int i=0;i<count;i++){
            int start=(int)(spans[i]>>16), length=(int)(spans[i]&65535);
            var term=buffer.Slice(start,length);
            if(ignored.Contains(term)) continue;
            if(!words.TryGetValue(term,out var rows))words[term]=rows=[];
            if(rows.Count==0 || rows[^1]!=row)rows.Add(row);
        }
        return true;
    }
}

internal static class PreviewAssets
{
    internal static string Runtime
    {
        get
        {
            string local = Path.Combine(AppContext.BaseDirectory, "runtime");
            return Directory.Exists(local) ? local : LocalAssets.Location("RUNTIME", "runtime");
        }
    }

    internal static string Basalt => LocalAssets.Location("BASALT_LEGACY", "basalt-0.6.0");
}
