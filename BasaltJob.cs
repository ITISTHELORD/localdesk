using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
namespace LocalDesk;
// A non-inheritable Windows job handle owned by LocalDesk. The OS kills all
// members when that handle closes, even if LocalDesk crashes.
internal sealed class BasaltJob : IDisposable
{
    readonly SafeFileHandle handle;
    [StructLayout(LayoutKind.Sequential)] struct Basic
    {
        public long PerProcessUserTimeLimit,PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize,MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass,SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] struct Io
    {public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount,ReadTransferCount,WriteTransferCount,OtherTransferCount;}
    [StructLayout(LayoutKind.Sequential)] struct Extended
    {public Basic BasicLimitInformation;public Io IoInfo;public UIntPtr ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;}
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern SafeFileHandle CreateJobObject(IntPtr attributes,string? name);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool SetInformationJobObject(SafeFileHandle job,int info,ref Extended data,uint size);
    [DllImport("kernel32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
    internal BasaltJob()
    {
        handle=CreateJobObject(IntPtr.Zero,null);
        if(handle.IsInvalid){handle.Dispose();throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());}
        var info=new Extended{BasicLimitInformation=new Basic{LimitFlags=0x2000}};
        if(!SetInformationJobObject(handle,9,ref info,(uint)Marshal.SizeOf<Extended>())){
            int error=Marshal.GetLastWin32Error();handle.Dispose();throw new System.ComponentModel.Win32Exception(error);
        }
    }
    internal void Assign(Process p)
    {
        if(!AssignProcessToJobObject(handle,p.Handle))throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),"Could not attach Basalt to the shutdown job.");
    }
    public void Dispose()=>handle.Dispose();
    // The supervisor cannot start children until the parent has assigned it to the job.
    // If the parent dies before signalling, it exits without loading a model.
    internal static int Supervise(string gate,string executable,string[] args)
    {
        try{
            var watch=Stopwatch.StartNew();
            while(!File.Exists(gate)){if(watch.Elapsed.TotalSeconds>15)return 2;Thread.Sleep(30);}
            var psi=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var a in args)psi.ArgumentList.Add(a);
            using var child=Process.Start(psi)??throw new IOException("Unable to start Basalt.");
            string logPath=Path.Combine(Path.GetDirectoryName(gate)!,"supervisor.log");
            object sync=new();long written=0;
            void Record(string? line){
                if(line==null)return;
                lock(sync){
                    if(written>=1024*1024)return;
                    string clipped=line[..Math.Min(2000,line.Length)]+Environment.NewLine;
                    try{File.AppendAllText(logPath,clipped);written+=clipped.Length;}catch(IOException){}
                }
            }
            child.OutputDataReceived+=(_,e)=>Record(e.Data);child.ErrorDataReceived+=(_,e)=>Record(e.Data);
            child.BeginOutputReadLine();child.BeginErrorReadLine();
            child.WaitForExit();return child.ExitCode;
        }catch(Exception e){Console.Error.WriteLine(e.Message);return 3;}
    }
}
