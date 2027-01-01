using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;
namespace VinylStudio;
public sealed partial class Studio
{
    readonly string bridge,game,comet;
    public string Folder {get;}
    public string Projects {get;}
    public List<Car> Cars {get;private set;}=[];
    public Installation Location {get;}
    public bool CanPublish {get;}
    public Studio(string install,string isolation):this(new Installation(
        Path.Combine(install,"Game"), Path.Combine(install,"Vodka"),Ui.Language),isolation){}
    public Studio(Installation location,string? isolation=null)
    {
       Location=location;
       var home=Path.GetFullPath(AppContext.BaseDirectory);
       bridge=Path.Combine(home,"VinylBridge.exe");
       game=location.Game;
       CanPublish=isolation!=null||location.HostFolder.Length!=0&&!location.Companion;
       var mods=location.HostFolder.Length!=0?location.ModRoot:Path.Combine(home,"NoLauncher");
       comet=Path.Combine(mods,"CometSamurai");
       Folder=isolation==null?Path.Combine(mods,"VinylStudio"):Path.Combine(isolation,"Library");
       Projects=Path.Combine(isolation??home,"Projects");
       if(!File.Exists(bridge))throw new FileNotFoundException(T("Рядом с редактором нет VinylBridge.exe.","VinylBridge.exe is missing from the editor folder."));
       if(!File.Exists(Path.Combine(game,"levels.rpf")))throw new DirectoryNotFoundException(T("Не найдена папка с игрой.","Could not find your game."));
       try{Directory.CreateDirectory(Projects);}
       catch(UnauthorizedAccessException)when(isolation==null){
           Projects=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Vinyl Studio","Projects");
           Directory.CreateDirectory(Projects);
       }
    }
    public bool CanSave(string path)
    {
       bool Outside(string root){
          var p=Path.GetRelativePath(root,Path.GetFullPath(path));
          return Path.IsPathRooted(p)||p==".."||p.StartsWith(@"..\",StringComparison.Ordinal);
       }
       if(!Outside(game)||!Outside(Folder)||!Outside(comet))return false;
       for(var parent=new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!);parent!=null;parent=parent.Parent)
          if(parent.Exists&&parent.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
       return !File.Exists(path)||!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    }
    async Task<byte[]> Invoke(string[] args, Action<string>? progress=null)
    {
        var psi=new ProcessStartInfo(bridge){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
          StandardErrorEncoding=Encoding.UTF8,StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=AppContext.BaseDirectory};
        psi.Environment["VINYL_LANGUAGE"]=Location.Language;
        foreach(var a in args)psi.ArgumentList.Add(a);
        using var child=Process.Start(psi)??throw new InvalidOperationException(T("Не удалось запустить модуль экспорта.","Could not start the export module."));
        var error=child.StandardError.ReadToEndAsync();
        using var output=new MemoryStream();
        Exception? progressError=null;
        if(progress==null)await child.StandardOutput.BaseStream.CopyToAsync(output);
        else while(await child.StandardOutput.ReadLineAsync() is string line){
            // Even if a UI callback fails, finish draining the process before
            // cleaning up the images it is still reading.
            if(progressError==null)try{progress(line);}catch(Exception e){progressError=e;}
        }
        await child.WaitForExitAsync();
        var msg=(await error).Trim();
        if(child.ExitCode!=0)throw new InvalidOperationException(msg.Length>0?msg[..Math.Min(640,msg.Length)]:T("Модуль экспорта завершился с ошибкой.","Export module failed."));
        if(progressError!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(progressError);
        return output.ToArray();
    }
    public async Task Initialize()
    {
        if(Cars.Count>0)return;
        var json=await Invoke(["list",game,Location.Language]);
        Cars=JsonSerializer.Deserialize<List<Car>>(json,Design.Json)??throw new InvalidDataException(T("Пустой каталог.","Empty catalogue."));
        foreach(var c in Cars){
           c.Slots=c.Slots.DistinctBy(k=>k.Style).OrderBy(k=>k.Count!=1).ToList();
           foreach(var group in c.Slots.GroupBy(s=>s.Name).Where(g=>g.Count()>1)){
              int n=0;foreach(var slot in group)slot.Suffix="   ·   "+(++n);
           }
        }
    }
    public Car Find(string code)=>Cars.FirstOrDefault(c=>c.Code==code)??throw new InvalidDataException(T("Нет модели ","Unknown model · ")+code);
    public async Task<Vehicle> ReadVehicle(string code)
    {
       Find(code);
       var b=await Invoke(["mesh",game,code]);
       return await Task.Run(()=>new Vehicle(b));
    }
    public sealed class Item
    {
        public string Id {get;set;}="";
        public string Name {get;set;}="";
        public string Description {get;set;}="";
        public string Code {get;set;}="";
        public string Mid {get;set;}="";
        public bool Primary {get;set;}
        public int? Token {get;set;}
        public string Label {get;set;}="";
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
        public bool Glow {get;set;}
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
        public List<PartPaint>? Parts {get;set;}
        public string Car {get;set;}="";
        [JsonIgnore] public string Subtitle=>Car+"   /   "+Label;
    }
    public sealed class Library
    {
        // Missing in older manifests. Set explicitly only for new exports.
        public int NativeVersion {get;set;}
        public string Generation {get;set;}="off";
        public List<Item> Works {get;set;}=[];
        [JsonIgnore] internal bool LegacySource {get;set;}
    }
    string Set(string id)=>Design.IsId(id)?Path.Combine(Folder,"sets",id):throw new InvalidDataException(T("Неверный номер библиотеки.","Invalid library identifier."));
    string Pointer(bool old=false)=>Path.Combine(Folder,old?"native.previous.txt":"native.txt");
    public bool Disabled=>Path.Exists(Path.Combine(Folder,"disabled"));
    // A v2 receipt alone does not distinguish early exports that reused
    // story flags. The supported story archive has a separate inventory
    // entry. The loader independently verifies layer digests and game data.
    internal static bool HasInventoryPatch(Stream stream)
    {
        const long indexOffset=16_692_207_616;
        if(stream.Length is <88 or >160*1024*1024)return false;
        using var r=new BinaryReader(stream,Encoding.ASCII,true);
        if(!r.ReadBytes(8).AsSpan().SequenceEqual("COMETv1\0"u8)||r.ReadUInt32()!=3)return false;
        uint count=r.ReadUInt32();
        if(count is 0 or >2048)return false;
        long source=r.ReadInt64(),end=0,limit=stream.Length-32;
        stream.Position=56;
        bool found=false;
        for(uint i=0;i<count;i++){
            if(stream.Position>limit-44)return false;
            long offset=r.ReadInt64();uint size=r.ReadUInt32();
            if(offset<end||size==0||offset>source||size>source-offset||size>limit-stream.Position-32)return false;
            end=offset+size;
            found|=offset==indexOffset;
            stream.Position+=32L+size;
        }
        return found&&stream.Position==limit;
    }
    internal bool NeedsRebuild(Library lib)
    {
        if(lib.Works.Count==0)return false;
        if(lib.NativeVersion!=1||lib.LegacySource||lib.Works.Any(w=>w.Mid!=Slot.Separate||w.Primary||
            w.Token is null or <0 or >=CardRegistry.Limit)||lib.Works.Select(w=>w.Token).Distinct().Count()!=lib.Works.Count)return true;
        string dir=Set(lib.Generation);
        try{
            if(!Complete(dir,lib.Generation))return true;
            using var stream=File.OpenRead(Path.Combine(dir,"story.smr"));
            return !HasInventoryPatch(stream);
        }catch(IOException){return true;}catch(UnauthorizedAccessException){return true;}
    }
    static InvalidDataException BadLibrary()=>new(T("Не удалось прочитать опубликованную библиотеку.","Could not read the published library."));
    static byte[]? PointerBytes(string path)
    {
        Integration.Ordinary(path);
        if(!Path.Exists(path))return null;
        if(!File.Exists(path)||new FileInfo(path).Length>64)throw BadLibrary();
        return File.ReadAllBytes(path);
    }
    static string Selection(string path)
    {
        if(PointerBytes(path) is not {} bytes)return "off";
        var id=Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Trim();
        if(id==""||id=="off")return "off";
        return Design.IsId(id)?id:throw BadLibrary();
    }
    public bool HasPrevious{
        get{
            if(!CanPublish||!File.Exists(Pointer())||!File.Exists(Pointer(true)))return false;
            var prior=Current(true);
            return prior.Generation!=Current().Generation&&!NeedsRebuild(prior);
        }
    }
    public Library Current(bool previous=false)
    {
        if(!CanPublish&&!Location.Companion)return new Library();
        var path=Pointer(previous);
        // An explicit native "off" is authoritative, even if a legacy set
        // remains available on disk for recovery. Never roll back into it.
        bool legacy=!previous&&!Path.Exists(path);
        if(legacy){
            path=Path.Combine(Folder,"legacy-active.txt");
            if(!Path.Exists(path))path=Path.Combine(Folder,"active.txt");
        }
        var id=Selection(path);
        if(id=="off")return new Library();
        var dir=Set(id);
        var manifest=Path.Combine(dir,"manifest.json");
        var ready=Path.Combine(dir,"ready");
        Integration.Ordinary(manifest);Integration.Ordinary(ready);
        if(!File.Exists(ready)||!File.Exists(manifest)||new FileInfo(manifest).Length>1<<20)throw BadLibrary();
        var lib=JsonSerializer.Deserialize<Library>(File.ReadAllBytes(manifest),Design.Json);
        if(lib==null||lib.Generation!=id||lib.Works==null||lib.Works.Count>16||
           lib.Works.Any(w=>w==null||!Design.IsId(w.Id)||string.IsNullOrEmpty(w.Code)||w.Description is not {Length:<=Design.DescriptionLimit})||
           lib.Works.Select(w=>w.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=lib.Works.Count)throw BadLibrary();
        lib.LegacySource=legacy;
        return lib;
    }
    static string Project(string dir,string key)=>Path.Combine(dir,"projects",key+".vinyl");
    static string ImagePath(string dir,string key)=>Path.Combine(dir,"images",key+".png");
    static string GlowPath(string dir,string key)=>Path.Combine(dir,"images",key+".glow");
    static Design ReadProject(string file,Item item)
    {
        Integration.Ordinary(file);
        var d=Design.Load(file);
        if(d.Id!=item.Id||d.Code!=item.Code||d.Mid!=item.Mid||d.HasGlow!=item.Glow||
           !d.Parts.Where(p=>p.Finish!=PartFinish.Stock).SequenceEqual(item.Parts??[]))
            throw new InvalidDataException(T("Проект не соответствует описанию.","The project does not match its description."));
        return d;
    }
    public Design OpenItem(string id)
    {
        var lib=Current();var item=lib.Works.Single(x=>x.Id==id);
        var d=ReadProject(Project(Set(lib.Generation),id),item);
        Choose(d);
        return d;
    }
    public List<Slot> Available(Design d)
    {
        Find(d.Code);
        return [new Slot{Mid=Slot.Separate,Group="Vinyl Studio",Name=T("Отдельная карточка","New card")}];
    }
    public void Choose(Design d)
    {
        d.Mid=Slot.Separate;
        d.Primary=false;
    }
}
