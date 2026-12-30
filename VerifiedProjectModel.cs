using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace LocalDesk;

// A successful full verification is reusable while a read-only sharing lease
// prevents replacement and the path resolves to exactly the same Windows file.
internal static class VerifiedProjectModel
{
    static readonly object Sync=new();
    static FileStream? held;
    static Timer? timer;
    [StructLayout(LayoutKind.Sequential)]
    struct Identity {
        public uint attributes,ctLow,ctHigh,atLow,atHigh,wtLow,wtHigh,volume,sizeHigh,sizeLow,links,indexHigh,indexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h,out Identity info);
    internal static bool Available {get{lock(Sync)return held!=null;}}
    internal static void Clear(){
        lock(Sync){held?.Dispose();timer?.Dispose();held=null;timer=null;}
    }
    internal static FileStream? Take(string path){
        lock(Sync){
            if(held==null)return null;
            var old=held;held=null;timer?.Dispose();timer=null;
            try{
                if(!OperatingSystem.IsWindows()||WorkspaceScope.HasReparsePoint(path))return null;
                using var fresh=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(!GetFileInformationByHandle(old.SafeFileHandle,out var a)||!GetFileInformationByHandle(fresh.SafeFileHandle,out var b)||
                    a.volume!=b.volume||a.indexHigh!=b.indexHigh||a.indexLow!=b.indexLow||
                    (a.indexHigh==0&&a.indexLow==0)||a.sizeHigh!=b.sizeHigh||a.sizeLow!=b.sizeLow||
                    a.wtLow!=b.wtLow||a.wtHigh!=b.wtHigh)return null;
                var verified=old;old=null;return verified;
            }catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
            finally{old?.Dispose();}
        }
    }
    internal static void Keep(FileStream? verified){
        if(verified==null)return;
        lock(Sync){
            Clear();held=verified;
            timer=new Timer(_=>{lock(Sync){if(ReferenceEquals(held,verified))Clear();}},null,TimeSpan.FromMinutes(10),Timeout.InfiniteTimeSpan);
        }
    }
}
