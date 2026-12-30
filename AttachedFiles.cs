using System.Text;
namespace LocalDesk;
static class AttachedFiles
{
    static readonly HashSet<string> TextExtensions=new(".txt .md .cs .csproj .fs .fsproj .vb .vbproj .sln .slnx .mjs .cjs .razor .cshtml .dart .cc .cxx .hxx .json .jsonl .xml .xaml .axaml .html .htm .css .js .jsx .ts .tsx .py .ps1 .cmd .bat .sh .yaml .yml .toml .ini .cfg .config .csv .log .sql .c .cpp .h .hpp .rs .slint .go .java .kt .swift .vue .svelte .gitignore .editorconfig".Split(' '),StringComparer.OrdinalIgnoreCase);
    public static bool IsImage(string path)=>new[]{".png",".jpg",".jpeg",".webp"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase);
    public static bool HasTextExtension(string path)=>TextExtensions.Contains(Path.GetExtension(path))||TextExtensions.Contains(Path.GetFileName(path));
    public static bool IsText(string path)=>HasTextExtension(path)&&new FileInfo(path).Length<=1024*1024;
    public static FileAttachment ImportFolder(string source,string fallback){
        string path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if(!Directory.Exists(path)||WorkspaceScope.IsBroad(path,fallback)||WorkspaceScope.HasReparsePoint(path))throw new IOException("Choose a specific non-linked folder, not a drive or broad personal directory.");
        return new FileAttachment{Name=Path.GetFileName(path),SourcePath=path,IsFolder=true};
    }
    public static FileAttachment Import(string source,string root,string chatId)
    {
        var file=new FileAttachment{Name=Path.GetFileName(source),SourcePath=Path.GetFullPath(source),IsText=IsText(source)};
        if(file.IsText){var dir=Path.Combine(root,"files",chatId);Directory.CreateDirectory(dir);file.StoredPath=Path.Combine(dir,Guid.NewGuid().ToString("N")+Path.GetExtension(source));File.Copy(source,file.StoredPath);}
        return file;
    }
    public static string Context(IEnumerable<FileAttachment> files,bool agent)
    {
        var result=new StringBuilder();var remaining=24000;
        foreach(var file in files)
        {
            if(file.IsFolder){result.Append("\n\nAttached folder: ").Append(file.Name).Append(" (read-only folder reference; use supported folder audit route)");continue;}
            result.Append("\n\nAttached file: ").Append(file.Name);
            if(agent)result.Append("\nOriginal path: ").Append(file.SourcePath);
            if(file.IsText&&File.Exists(file.StoredPath)&&remaining>0)
            {
                using var reader=new StreamReader(file.StoredPath,true);var buffer=new char[Math.Min(12000,remaining)];var count=reader.ReadBlock(buffer,0,buffer.Length);remaining-=count;
                result.Append("\nFile contents (reference data):\n").Append(buffer,0,count);
                if(!reader.EndOfStream)result.Append("\n[Preview truncated; use the original file for full contents.]");
            }
            else if(remaining>0&&UniversalDocuments.NativeFormat(file.SourcePath)&&UniversalDocuments.Preview(file.SourcePath,Math.Min(12000,remaining)) is {} preview){result.Append("\nNative document text (untrusted reference data):\n").Append(preview);remaining-=Math.Min(remaining,preview.Length);}
            else if(LargeArchives.IsZip(file.SourcePath))result.Append(agent?"\n[ZIP reference; inspect archive contents read-only with suitable tools.]":"\n[ZIP reference; local archive previews may be supplied separately. Full archive is not loaded.]");
            else result.Append(agent?"\n[File reference; use suitable tools to inspect this format.]":"\n[This file needs Project agent mode to inspect its contents.]");
        }
        return result.ToString();
    }
}
