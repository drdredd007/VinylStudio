using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace VinylStudio;

// Only package files can be moved. Projects, mods, cache and settings have no entry here.
internal sealed class EditorPackage
{
    internal const string Manifest="VinylStudio.files.txt";
    internal const string Exe="VinylStudio.exe";
    static readonly string[] Required=[Exe,"VinylStudio.dll","VinylStudio.deps.json",
        "VinylStudio.runtimeconfig.json","VinylBridge.exe"];
    static readonly HashSet<string> Documents=[
        "BUILD.md","ThirdParty.txt","README.md","README.ru.md","OpenRage-LICENSE.txt",
        "Docs/BodyParts.md","Docs/OpenRage-LICENSE.txt","Docs/setup.png","Docs/setup-ru.png",
        "Docs/harbour.png","Docs/harbour-ru.png"
    ];
    const int FileLimit=1024, ManifestLimit=256*1024;
    internal readonly string Root;
    internal readonly Dictionary<string,string> Files=new(StringComparer.OrdinalIgnoreCase);
    internal string Fingerprint=>Files[Manifest];
    internal string Build {get;}
    internal string FilePath(string name)=>Path.Combine(Root,name);

    static InvalidDataException Invalid(string name)=>new(T("Проверка комплекта не пройдена. Файл ","Package validation failed for ")+name);
    internal static string Hash(string file){
        using var s=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s));
    }
    internal static void Ordinary(string path)
    {
        try{
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw Invalid(Path.GetFileName(path));
        }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
    }
    internal static bool OwnedName(string file)
    {
        if(Documents.Contains(file)||Required.Contains(file)||file=="createdump.exe")return true;
        if(!Regex.IsMatch(file,@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,155}\.dll\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return false;
        return !Regex.IsMatch(file,@"\A(?:(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\.|dokan|VinylHost|VinylCheck|vinyl_studio\.)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }

    internal EditorPackage(string path,CancellationToken cancel=default,string? expected=null)
    {
        Root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        Ordinary(Root);Ordinary(FilePath("Docs"));
        var index=FilePath(Manifest);
        Ordinary(index);
        if(!File.Exists(index)||new FileInfo(index).Length>ManifestLimit)throw Invalid(Manifest);
        foreach(var line in File.ReadLines(index)){
            if(line.Length<=66||line[64..66]!="  "||!line[..64].All(Uri.IsHexDigit)||
               !OwnedName(line[66..])||!Files.TryAdd(line[66..],line[..64].ToUpperInvariant())||Files.Count>=FileLimit)
                throw Invalid(Manifest);
        }
        foreach(var file in Required)
            if(!Files.ContainsKey(file))throw Invalid(file);
        Files.Add(Manifest,Hash(index));
        if(expected!=null&&Fingerprint!=expected)throw Invalid(Manifest);
        foreach(var (name,hash) in Files){
            cancel.ThrowIfCancellationRequested();
            string file=FilePath(name);
            Ordinary(file);
            if(!File.Exists(file)||Hash(file)!=hash)throw Invalid(name);
        }
        var editor=FileVersionInfo.GetVersionInfo(FilePath("VinylStudio.dll"));
        var host=FileVersionInfo.GetVersionInfo(FilePath(Exe));
        if(editor.ProductName!="Vinyl Studio"||string.IsNullOrEmpty(editor.ProductVersion)||
           host.ProductVersion!=editor.ProductVersion)throw Invalid(Exe);
        Build=editor.ProductVersion.Split('+')[0];
    }

    internal void CheckDestinations(EditorPackage incoming)
    {
        foreach(string name in incoming.Files.Keys){
            var file=FilePath(name);
            Ordinary(file);
            if(!Files.ContainsKey(name)&&Path.Exists(file))throw new IOException(
                T("Файл с таким именем уже есть в папке редактора. Он сохранён. ","An unrelated file already exists in the editor folder. It was kept. ")+name);
        }
    }

    internal static EditorPackage Unpack(string archive,string destination,EditorRelease release,CancellationToken cancel)
    {
        const string prefix="VinylStudio/";
        const long totalLimit=512L<<20;
        if(Path.Exists(destination))throw Invalid("VinylStudio");
        Directory.CreateDirectory(destination);
        using var zip=ZipFile.OpenRead(archive);
        if(zip.Entries.Count>FileLimit+2)throw Invalid(Manifest);
        HashSet<string> seen=new(StringComparer.OrdinalIgnoreCase);
        long total=0;
        var buffer=new byte[81920];
        foreach(var entry in zip.Entries){
            cancel.ThrowIfCancellationRequested();
            if(!entry.FullName.StartsWith(prefix,StringComparison.Ordinal)||
               (entry.ExternalAttributes&0xf0000000)==0xa0000000||
               (entry.ExternalAttributes&(int)FileAttributes.ReparsePoint)!=0)throw Invalid(Manifest);
            var name=entry.FullName[prefix.Length..];
            if(name is "" or "Docs/" && entry.Length==0)continue;
            if((name!=Manifest&&!OwnedName(name))||!seen.Add(name)||entry.Length<=0||
                entry.Length>totalLimit-total||name==Manifest&&entry.Length>ManifestLimit)throw Invalid(Manifest);
            total+=entry.Length;
            var target=Path.Combine(destination,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Ordinary(Path.GetDirectoryName(target)!);
            using var input=entry.Open();
            using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            long left=entry.Length;
            while(left>0){
                cancel.ThrowIfCancellationRequested();
                int n=input.Read(buffer,0,(int)Math.Min(left,buffer.Length));
                if(n==0)throw Invalid(name);
                output.Write(buffer,0,n);
                left-=n;
            }
            if(input.ReadByte()!=-1)throw Invalid(name);
        }
        var next=new EditorPackage(destination,cancel);
        if(!seen.SetEquals(next.Files.Keys)||next.Build!=release.Version.ToString())throw Invalid(Manifest);
        return next;
    }

    internal void CopyTo(string destination,CancellationToken cancel)
    {
        if(Path.Exists(destination))throw Invalid(Manifest);
        Directory.CreateDirectory(destination);
        foreach(var name in Files.Keys){
            cancel.ThrowIfCancellationRequested();
            string output=Path.Combine(destination,name);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            Ordinary(Path.GetDirectoryName(output)!);
            File.Copy(FilePath(name),output);
        }
        _=new EditorPackage(destination,cancel,Fingerprint);
    }
}
