using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace LocalDesk;

internal static class IdleQueueGate
{
    internal const int IdleSeconds = 120, RamFloorMiB = 8192, GpuFloorMiB = 4096;
    internal sealed record Gpu(int Free, int Busy, int Encode, int Decode);
    internal sealed record Sample(int? LastInput, int? Cpu, long? FreeRam, IReadOnlyList<Gpu> Gpus, string? Active);
    internal static string? Block(Sample s)
    {
        if(s.Active is {} active) return active;
        if(s.LastInput is null) return "Desktop idle time is unavailable.";
        if(s.LastInput < IdleSeconds) return $"Waiting for {IdleSeconds} seconds without keyboard or mouse activity.";
        if(s.Cpu is null) return "CPU telemetry is unavailable.";
        if(s.Cpu >= 40) return $"CPU is busy ({s.Cpu}%).";
        if(s.FreeRam is null) return "Free system RAM telemetry is unavailable.";
        if(s.FreeRam < RamFloorMiB) return $"Only {s.FreeRam} MiB RAM free; waiting for {RamFloorMiB} MiB.";
        if(s.Gpus.Count==0) return "NVIDIA GPU telemetry is unavailable.";
        if(s.Gpus.Any(g=>g.Encode>0 || g.Decode>0 || g.Busy>=15)) return "GPU compute, video encoding or decoding is active.";
        if(s.Gpus.Any(g=>g.Free<GpuFloorMiB)) return $"Waiting for at least {GpuFloorMiB} MiB free GPU memory.";
        return null;
    }
    [StructLayout(LayoutKind.Sequential)] struct LastInputInfo { public uint Size, Time; }
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetLastInputInfo(ref LastInputInfo info);
    [StructLayout(LayoutKind.Sequential)] struct FileTime { public uint Low, High; public readonly ulong Value=>((ulong)High<<32)|Low; }
    [DllImport("kernel32.dll")] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetSystemTimes(out FileTime idle,out FileTime kernel,out FileTime user);
    static int? LastInput()
    {
        if(!OperatingSystem.IsWindows())return null;
        var info=new LastInputInfo{Size=(uint)Marshal.SizeOf<LastInputInfo>()};
        if(!GetLastInputInfo(ref info))return null;
        int elapsed=unchecked(Environment.TickCount-(int)info.Time);
        return elapsed<0?null:elapsed/1000;
    }
    [StructLayout(LayoutKind.Sequential)] struct ScreenRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public uint Size; public ScreenRect Full, Work; public uint Flags; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out ScreenRect rect);
    static bool ForegroundFullScreen()
    {
        if(!OperatingSystem.IsWindows())return false;
        var h=GetForegroundWindow();
        if(h==IntPtr.Zero||h==GetShellWindow()||h==GetDesktopWindow()||!GetWindowRect(h,out var window))return false;
        var m=MonitorFromWindow(h,0);
        var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};
        if(m==IntPtr.Zero||!GetMonitorInfo(m,ref info))return false;
        return window.Left<=info.Full.Left+1&&window.Top<=info.Full.Top+1&&
               window.Right>=info.Full.Right-1&&window.Bottom>=info.Full.Bottom-1;
    }
    static string? Active()
    {
        if(ForegroundFullScreen())return "A full-screen foreground window is active.";
        foreach(var name in new[]{"mf_capture","mf_capture_color","obs64","Veyra","veyra_qml_ui","ComfyUI"})
        {
            var processes=Process.GetProcessesByName(name);
            try{if(processes.Length!=0)return name is "ComfyUI"?"ComfyUI is open.":"A capture or video tool is open.";}
            finally{foreach(var p in processes)p.Dispose();}
        }
        return null;
    }
    static async Task<int?> Cpu(CancellationToken ct)
    {
        if(!OperatingSystem.IsWindows()||!GetSystemTimes(out var i,out var k,out var u))return null;
        await Task.Delay(750,ct).ConfigureAwait(false);
        if(!GetSystemTimes(out var i2,out var k2,out var u2))return null;
        if(i2.Value<i.Value||k2.Value<k.Value||u2.Value<u.Value)return null;
        var total=(k2.Value-k.Value)+(u2.Value-u.Value);var idle=i2.Value-i.Value;
        return total==0||idle>total ? null : (int)Math.Round((total-idle)*100.0/total);
    }
    internal static IReadOnlyList<Gpu> Parse(string raw)
    {
        var list=new List<Gpu>();
        foreach(var line in raw.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            var cols=line.Split(',',StringSplitOptions.TrimEntries);
            if(cols.Length!=4||cols.Any(c=>!int.TryParse(c,NumberStyles.None,CultureInfo.InvariantCulture,out _)))return [];
            int[] n=cols.Select(c=>int.Parse(c,CultureInfo.InvariantCulture)).ToArray();
            if(n[0]<0||n.Skip(1).Any(i=>i<0||i>100))return [];
            list.Add(new(n[0],n[1],n[2],n[3]));
        }
        return list;
    }
    static async Task<IReadOnlyList<Gpu>> ReadGpu(CancellationToken ct)
    {
        var system=Environment.GetFolderPath(Environment.SpecialFolder.System);
        var installed=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var executable=new[]{
            Path.Combine(system,"nvidia-smi.exe"),
            Path.Combine(installed,"NVIDIA Corporation","NVSMI","nvidia-smi.exe")
        }.FirstOrDefault(candidate=>Path.IsPathFullyQualified(candidate)&&File.Exists(candidate));
        if(executable==null)return [];
        using var p=new Process{StartInfo=new ProcessStartInfo(executable,
            "--query-gpu=memory.free,utilization.gpu,utilization.encoder,utilization.decoder --format=csv,noheader,nounits")
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=system}};
        try
        {
            if(!p.Start())return [];
            var text=p.StandardOutput.ReadToEndAsync(ct);var errors=p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            return p.ExitCode==0?Parse(await text.ConfigureAwait(false)):[];
        }
        catch(OperationCanceledException){try{if(!p.HasExited)p.Kill();}catch(InvalidOperationException){}return [];}
        catch(System.ComponentModel.Win32Exception){return [];}
    }
    internal static async Task<string?> Read()
    {
        using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var known=Active();if(known!=null)return known;
            int? input=LastInput();
            if(input is null||input<IdleSeconds)return Block(new(input,null,null,[],null));
            var cpu=await Cpu(timer.Token).ConfigureAwait(false);
            var ram=ResourceReader.Ram();
            var gpus=await ReadGpu(timer.Token).ConfigureAwait(false);
            return Block(new(LastInput(),cpu,ram is {} m?(long)((m.Total-m.Used)/1048576):null,gpus,Active()));
        }
        catch(Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {return "Idle resource checks are temporarily unavailable.";}
    }
    internal static void Check()
    {
        Sample allowed=new(150,12,19000,[new(12000,2,0,0)],null);
        if(Block(allowed)!=null||Block(allowed with { LastInput=2 })==null||
            Block(allowed with { LastInput=null })==null||Block(allowed with { Cpu=70 })==null||
            Block(allowed with { FreeRam=7900 })==null||Block(allowed with { Gpus=[] })==null||
            Block(allowed with { Gpus=[new(12000,2,1,0)] })==null||
            Block(allowed with { Gpus=[new(1024,2,0,0)] })==null||
            Block(allowed with { Active="capture" })!="capture"||
            Parse("13018, 7, 0, 0\r\n").Count!=1||Parse("13018, [N/A], 0, 0").Count!=0)
            throw new IOException("Idle queue gate fixture failed.");
    }
}
