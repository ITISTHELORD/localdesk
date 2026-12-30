using System.Security.Cryptography;
using System.Text;

namespace LocalDesk;

internal sealed record EditHunk(int Start,int Remove,int AfterStart,string[] After)
{
    internal string Label => $"Original line {Start+1}: -{Remove}, +{After.Length}";
}

internal sealed record BranchEditSelection(string BeforeHash,string BranchHash,byte[] Content);

internal sealed class TextEditPreview
{
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly byte[] Bom=[0xef,0xbb,0xbf];
    internal const int LimitBytes=262144;
    readonly string[] before;
    readonly bool beforeBom;
    readonly string beforeHash,afterHash;
    readonly IReadOnlyList<EditHunk> hunks;
    internal IReadOnlyList<EditHunk> Hunks=>hunks;

    TextEditPreview(string[] before,bool beforeBom,string beforeHash,string afterHash,IReadOnlyList<EditHunk> hunks)
    {
        this.before=before;this.beforeBom=beforeBom;this.beforeHash=beforeHash;this.afterHash=afterHash;this.hunks=hunks;
    }
    static string[] Lines(string s)
    {
        var lines=new List<string>();
        int start=0;
        for(int i=0;i<s.Length;i++)if(s[i] is '\r' or '\n')
        {
            if(s[i]=='\r'&&i+1<s.Length&&s[i+1]=='\n')i++;
            lines.Add(s[start..(i+1)]);start=i+1;
        }
        if(start<s.Length)lines.Add(s[start..]);
        return lines.ToArray();
    }
    internal static TextEditPreview Create(byte[] previous,byte[] proposed)
    {
        if(previous.Length>LimitBytes||proposed.Length>LimitBytes)throw new IOException("Partial selection only supports UTF-8 files up to 256 KiB.");
        bool pb=previous.AsSpan().StartsWith(Bom),ab=proposed.AsSpan().StartsWith(Bom);
        if(pb!=ab)throw new IOException("The UTF-8 encoding marker changed. Use whole-file review for this edit.");
        try
        {
            string pre=Utf8.GetString(previous.AsSpan(pb?3:0)),post=Utf8.GetString(proposed.AsSpan(ab?3:0));
            if(pre.Contains('\0')||post.Contains('\0'))throw new IOException("Binary text is not eligible for partial review.");
            var a=Lines(pre);var b=Lines(post);
            if(a.Length>1800||b.Length>1800||(long)(a.Length+1)*(b.Length+1)>1_500_000)
                throw new IOException("Too many lines for partial review. Use whole-file review for this edit.");
            int[,] grid=new int[a.Length+1,b.Length+1];
            for(int i=a.Length-1;i>=0;i--)
                for(int j=b.Length-1;j>=0;j--)
                    grid[i,j]=a[i]==b[j]?1+grid[i+1,j+1]:Math.Max(grid[i+1,j],grid[i,j+1]);
            var list=new List<EditHunk>();int x=0,y=0;
            while(x<a.Length||y<b.Length)
            {
                if(x<a.Length&&y<b.Length&&a[x]==b[y]){x++;y++;continue;}
                int first=x,afterFirst=y;
                var adds=new List<string>();
                while(x<a.Length||y<b.Length)
                {
                    if(x<a.Length&&y<b.Length&&a[x]==b[y])break;
                    if(y<b.Length&&(x==a.Length||grid[x,y+1]>grid[x+1,y]))adds.Add(b[y++]);
                    else x++;
                }
                list.Add(new(first,x-first,afterFirst,adds.ToArray()));
                if(list.Count>80)throw new IOException("Too many separate changes for partial review.");
            }
            return new(a,pb,Hash(previous),Hash(proposed),list);
        }
        catch(DecoderFallbackException e){throw new IOException("The file is not valid UTF-8. Use whole-file review.",e);}
    }

    internal static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    internal (string Before,string After) Display(EditHunk item)=>
        (string.Concat(before.Skip(item.Start).Take(item.Remove)),string.Concat(item.After));

    internal BranchEditSelection Select(ISet<int> indices)
    {
        if(indices.Count==0||indices.Any(i=>i<0||i>=Hunks.Count))throw new IOException("Choose at least one valid edit.");
        int pos=0;var result=new StringBuilder();
        for(int i=0;i<Hunks.Count;i++)
        {
            if(!indices.Contains(i))continue;
            var h=Hunks[i];
            while(pos<h.Start)result.Append(before[pos++]);
            pos+=h.Remove;
            foreach(string item in h.After)result.Append(item);
        }
        while(pos<before.Length)result.Append(before[pos++]);
        var bytes=Utf8.GetBytes(result.ToString());
        if(beforeBom)bytes=[..Bom,..bytes];
        return new(beforeHash,afterHash,bytes);
    }
}
