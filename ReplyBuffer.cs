using System.Text;
namespace LocalDesk;
internal sealed class ReplyBuffer
{
    readonly object gate=new();
    readonly StringBuilder pending=new();
    internal void Push(string text){lock(gate)pending.Append(text);}
    internal string Drain(){lock(gate){var text=pending.ToString();pending.Clear();return text;}}
    internal static void Check()
    {
        var buffer=new ReplyBuffer();
        buffer.Push("first");buffer.Push(" second");
        if(buffer.Drain()!="first second"||buffer.Drain()!="")throw new Exception("Reply buffering lost or duplicated content.");
        Parallel.For(0,1000,_=>buffer.Push("x"));
        if(buffer.Drain().Length!=1000)throw new Exception("Concurrent reply buffering lost content.");
    }
}
