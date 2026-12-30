namespace LocalDesk;
internal static class WorkflowRam
{
    internal const int DefaultMiB=7000;
    internal static int Minimum(int requested,int reserveGiB)=>Math.Max(Math.Clamp(requested,6000,16000),(Math.Clamp(reserveGiB,2,8)+1)*1024);
    internal static void Require(int requested,int reserveGiB,string stage){
        int minimum=Minimum(requested,reserveGiB);
        if(ResourceReader.Ram() is not {} ram||ram.Total-ram.Used<(ulong)minimum*1048576UL)
            throw new IOException($"{stage} requires {minimum:N0} MiB available RAM before loading (startup minimum and running reserve).");
    }
    internal static void Check(){
        if(Minimum(DefaultMiB,4)!=7000||Minimum(0,4)!=6000||Minimum(9000,4)!=9000||Minimum(6000,8)!=9216||Minimum(99999,2)!=16000)throw new IOException("Workflow RAM threshold fixture failed.");
    }
}
