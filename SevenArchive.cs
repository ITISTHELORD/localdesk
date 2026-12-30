using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace LocalDesk;

// Isolate the Windows 7-Zip decoder from the desktop and model. All IPC is through
// anonymous pipes. No member name is ever used as a disk or command-line path.
internal static class SevenArchive
{
    const int MaxRead=QwenZip.MaxChars*4+8;
    const int MaxNames=32*1024*1024;
    internal static void Verify(FileStream file){
        Span<byte> header=stackalloc byte[6];
        if(file.Length<32||file.Read(header)!=6||!header.SequenceEqual((ReadOnlySpan<byte>)[0x37,0x7a,0xbc,0xaf,0x27,0x1c]))
            throw new IOException("This is not a complete 7-Zip archive. Check the file format and try again.");
        file.Position=0;
    }
    static IOException Unreadable()=>new("Cannot read this 7-Zip archive. Check for damage, encryption or missing parts, or save the source files as a ZIP.");
    internal static int Scan(string path,QwenZip.Entry[] selected,Action<QwenZip.Entry,byte[]?> receive,CancellationToken cancel){
        cancel.ThrowIfCancellationRequested();
        var allowed=selected.ToHashSet();
        string exe=Environment.ProcessPath??throw Unreadable();
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true};
        if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(SevenArchive).Assembly.Location);
        start.ArgumentList.Add("--seven-reader");
        using var child=Process.Start(start)??throw Unreadable();
        void Stop(){try{if(!child.HasExited)child.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(45));
        using var registration=limit.Token.Register(Stop);
        using var monitor=new Timer(_=>{
            try{child.Refresh();if(child.PrivateMemorySize64>512L*1024*1024)Stop();}catch{}
        },null,250,250);
        try{
            using(var send=new BinaryWriter(child.StandardInput.BaseStream,Encoding.UTF8,true)){
                send.Write(path);send.Write(selected.Length);
                foreach(var e in selected)send.Write(e.Index);
            }
            child.StandardInput.Close();
            using var input=new BinaryReader(child.StandardOutput.BaseStream);
            int files=-1;
            try{
                while(true){
                    int index=input.ReadInt32();
                    if(index==-1){files=input.ReadInt32();break;}
                    if(index<0||index>=QwenZip.MaxEntries)throw Unreadable();
                    var entry=new QwenZip.Entry(index,input.ReadString(),input.ReadInt64());
                    byte[]? body=null;
                    if(selected.Length!=0){
                        if(!allowed.Remove(entry))throw new IOException("Archive changed. Reopen it and choose the files again.");
                        int length=input.ReadInt32();
                        if(length!=Math.Min(MaxRead,entry.Size))throw Unreadable();
                        body=input.ReadBytes(length);
                        if(body.Length!=length)throw Unreadable();
                    }
                    receive(entry,body);
                }
            }catch(EndOfStreamException){}
            child.WaitForExit();
            limit.Token.ThrowIfCancellationRequested();
            if(child.ExitCode==2)throw new IOException("7-Zip support is unavailable on this version of Windows. Save the files as a ZIP instead.");
            if(child.ExitCode==3)throw new IOException("This archive exceeds the preview limits. Choose a smaller archive with up to 60,000 entries.");
            if(child.ExitCode==4)throw new IOException("Password-protected archives cannot be previewed. Choose an unencrypted archive.");
            if(child.ExitCode!=0||files<0)throw Unreadable();
            if(allowed.Count!=0)throw Unreadable();
            return files;
        }catch(Exception)when(limit.IsCancellationRequested){
            cancel.ThrowIfCancellationRequested();
            throw new IOException("Preview timed out. Try a smaller archive.");
        }finally{Stop();}
    }

    internal static int Worker(){
        IntPtr reader=IntPtr.Zero;
        try{
            if(!OperatingSystem.IsWindows())return 2;
            using var request=new BinaryReader(Console.OpenStandardInput());
            string path=request.ReadString();
            if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||!QwenZip.IsSeven(path)||
               new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable)||
               WorkspaceScope.HasReparsePoint(path))return 1;
            using var guard=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(guard.Length>LargeArchives.MaxArchive)return 3;
            Verify(guard);
            int count=request.ReadInt32();
            if(count<0||count>QwenZip.MaxSearchFiles)return 1;
            var wanted=new HashSet<int>();
            for(int i=0;i<count;i++)wanted.Add(request.ReadInt32());
            using var reply=new BinaryWriter(Console.OpenStandardOutput());
            reader=archive_read_new();
            if(reader==IntPtr.Zero||archive_read_support_format_7zip(reader)!=0)return 2;
            if(archive_read_open_filename_w(reader,path,65536)!=0)return 1;
            int files=0,chars=0,locked=0;
            long totalBytes=0;
            byte[] buffer=count==0?[]:new byte[65536];
            for(int i=0;;i++){
                int rc=archive_read_next_header(reader,out var e);
                if(rc==1)break;
                if(rc!=0||e==IntPtr.Zero)return 1;
                if(i>=QwenZip.MaxEntries)return 3;
                uint kind=archive_entry_filetype(e)&0xf000;
                if(kind!=0x4000)files++;
                bool encrypted=archive_entry_is_encrypted(e)!=0;
                if(encrypted)locked++;
                long size=archive_entry_size(e);
                if(kind==0x8000&&!encrypted&&size is >0 and <=8388608 &&
                   (count==0||wanted.Contains(i))&&archive_entry_symlink_w(e)==0&&archive_entry_hardlink_w(e)==0){
                    string name=(Marshal.PtrToStringUni(archive_entry_pathname_w(e))??"").Replace('\\','/');
                    if(QwenZip.Safe(name)){
                        chars+=name.Length;
                        if(chars>MaxNames/2)return 3;
                        reply.Write(i);reply.Write(name);reply.Write(size);
                        if(count>0){
                            totalBytes+=size;
                            if(totalBytes>QwenZip.MaxSearchBytes&&count>QwenZip.MaxChoices)return 3;
                            int left=(int)Math.Min(size,MaxRead);reply.Write(left);
                            while(left>0){
                                int requestBytes=Math.Min(left,buffer.Length);
                                nint n=archive_read_data(reader,buffer,(nuint)requestBytes);
                                if(n<=0||n>requestBytes)return 1;
                                reply.Write(buffer,0,(int)n);left-=(int)n;
                            }
                            wanted.Remove(i);
                            if(wanted.Count==0)break;
                        }
                    }
                }
                if(archive_read_data_skip(reader)!=0)return 1;
            }
            if(chars==0&&locked>0)return 4;
            if(wanted.Count!=0)return 1;
            reply.Write(-1);reply.Write(files);return 0;
        }catch(DllNotFoundException){return 2;}
        catch(EntryPointNotFoundException){return 2;}
        catch(Exception){return 1;}
        finally{if(reader!=IntPtr.Zero)archive_read_free(reader);}
    }

    const string Library="archiveint.dll";
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern IntPtr archive_read_new();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern int archive_read_support_format_7zip(IntPtr r);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern int archive_read_open_filename_w(IntPtr r,[MarshalAs(UnmanagedType.LPWStr)] string path,nuint block);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern int archive_read_next_header(IntPtr r,out IntPtr entry);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern int archive_read_data_skip(IntPtr r);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern nint archive_read_data(IntPtr r,[Out] byte[] bytes,nuint length);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern int archive_read_free(IntPtr r);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern IntPtr archive_entry_pathname_w(IntPtr e);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern uint archive_entry_filetype(IntPtr e);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern long archive_entry_size(IntPtr e);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern int archive_entry_is_encrypted(IntPtr e);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern IntPtr archive_entry_symlink_w(IntPtr e);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32),DllImport(Library,CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
    static extern IntPtr archive_entry_hardlink_w(IntPtr e);
}
