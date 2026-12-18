using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;
namespace VinylStudio;
public sealed class Studio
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
       CanPublish=isolation!=null||location.Vodka.Length!=0;
       var mods=CanPublish?location.ModRoot:Path.Combine(home,"NoLauncher");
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
        if(progress==null)await child.StandardOutput.BaseStream.CopyToAsync(output);
        else while(await child.StandardOutput.ReadLineAsync() is string line)progress(line);
        await child.WaitForExitAsync();
        var msg=(await error).Trim();
        if(child.ExitCode!=0)throw new InvalidOperationException(msg.Length>0?msg[..Math.Min(640,msg.Length)]:T("Модуль экспорта завершился с ошибкой.","Export module failed."));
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
        public string Code {get;set;}="";
        public string Mid {get;set;}="";
        public bool Primary {get;set;}
        public int? Token {get;set;}
        public string Label {get;set;}="";
        public string Car {get;set;}="";
        [JsonIgnore] public string Subtitle=>Car+"   /   "+Label;
    }
    public sealed class Library
    {
        public string Generation {get;set;}="off";
        public List<Item> Works {get;set;}=[];
    }
    string Set(string id)=>Design.IsId(id)?Path.Combine(Folder,"sets",id):throw new InvalidDataException(T("Неверный номер библиотеки.","Invalid library identifier."));
    string Pointer(bool old=false)=>Path.Combine(Folder,old?"previous.txt":"active.txt");
    public bool Disabled=>File.Exists(Path.Combine(Folder,"disabled"));
    public bool HasPrevious=>File.Exists(Pointer(true))&&File.ReadAllText(Pointer(true)).Trim()!=Current().Generation;
    public Library Current(bool previous=false)
    {
        if(!CanPublish)return new Library();
        string p=Pointer(previous);
        string id=File.Exists(p)?File.ReadAllText(p).Trim():"off";
        if(id=="off"||id=="")return new Library();
        string dir=Set(id);
        var lib=JsonSerializer.Deserialize<Library>(File.ReadAllBytes(Path.Combine(dir,"manifest.json")),Design.Json);
        if(lib==null||lib.Generation!=id||lib.Works==null||lib.Works.Count>16||lib.Works.Any(i=>!Design.IsId(i.Id))||!File.Exists(Path.Combine(dir,"ready")))
           throw new InvalidDataException(T("Не удалось прочитать опубликованную библиотеку.","Could not read the published library."));
        return lib;
    }
    static string Project(string dir,string key)=>Path.Combine(dir,"projects",key+".vinyl");
    static string ImagePath(string dir,string key)=>Path.Combine(dir,"images",key+".png");
    public Design OpenItem(string id)
    {
        var l=Current();var item=l.Works.Single(x=>x.Id==id);
        var d=Design.Load(Project(Set(l.Generation),id));
        if(d.Id!=id||d.Code!=item.Code||d.Mid!=item.Mid)throw new InvalidDataException(T("Проект не соответствует описанию.","The project does not match its description."));
        return d;
    }
    public List<Slot> Available(Design d)
    {
        var ids=Current().Works.Where(i=>i.Code==d.Code&&i.Id!=d.Id&&i.Token==null).Select(x=>x.Mid).ToHashSet();
        var result=Find(d.Code).Slots.Where(s=>!ids.Contains(s.Mid)).ToList();
        if(!d.Primary)result.Insert(0,new Slot{Mid=Slot.Separate,Group="Vinyl Studio",Name=T("＋  Отдельная карточка  ·  β","＋  New card  ·  beta")});
        return result;
    }
    public void Choose(Design d)
    {
        var options=Available(d);var installed=Current().Works.FirstOrDefault(q=>q.Id==d.Id&&q.Code==d.Code);
        if(!options.Any(x=>x.Mid==d.Mid))d.Mid=installed?.Mid??options.FirstOrDefault()?.Mid??"";
    }
    FileStream Lock()
    {
        if(!CanPublish)throw new IOException(T("Выбери папку Vodka в настройках.","Select a Vodka folder in Settings."));
        Directory.CreateDirectory(Folder);
        foreach(var p in new[]{Folder,Path.GetDirectoryName(Folder)!,Path.Combine(Folder,"sets")})
            if(Directory.Exists(p)&&File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(T("Для библиотеки нужна обычная папка.","Choose a regular directory for the library."));
        try{return new FileStream(Path.Combine(Folder,"editing.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);}
        catch(IOException){throw new IOException(T("Из другого окна уже идёт экспорт. Дождись его завершения.","An export is already running in another window. Please wait until it finishes."));}
    }
    void Activate(string id,string prior)
    {
        if(id==prior)return;
        Design.Atomic(Pointer(true),s=>s.Write(Encoding.ASCII.GetBytes(prior)));
        Design.Atomic(Pointer(),s=>s.Write(Encoding.ASCII.GetBytes(id)));
    }
    public void Rollback()
    {
        using var guard=Lock();
        if(!HasPrevious)throw new InvalidOperationException(T("Нет предыдущего набора.","No previous set available."));
        Activate(Current(true).Generation,Current().Generation);
    }
    public async Task Publish(Design d,byte[] png,Action<string> progress)
    {
        d.Validate();
        using var guard=Lock();
        var old=Current();var car=Find(d.Code);
        var slot=Available(d).FirstOrDefault(s=>s.Mid==d.Mid)??throw new InvalidOperationException(T("Нет свободной карточки. Выбери другую.","This card is unavailable. Select another one."));
        if(slot.IsNew&&(d.Name.Trim().Length>64||d.Name.Any(c=>char.IsControl(c)||c is '~' or '>' or '<' or '%')))
            throw new InvalidOperationException(T("Сократи имя карточки до 64 знаков. Убери ~, <, > и %.","Use up to 64 characters without ~, <, > or % for a card name."));
        var item=new Item{Id=d.Id,Name=d.Name.Trim(),Code=d.Code,Mid=d.Mid,Car=car.Title,Label=slot.IsNew?"Vinyl Studio":slot.Name,Primary=d.Primary};
        CardRegistry? registry=null;
        if(slot.IsNew){
            registry=CardRegistry.Read(Folder,old,Current(true));
            item.Token=registry.Reserve(item.Code,item.Id);
        }
        var next=new Library{Generation=Design.NewId(),Works=old.Works.Where(x=>x.Id!=d.Id).Append(item).ToList()};
        if(next.Works.Count>16)throw new InvalidOperationException(T("Одновременно можно подключить 16 проектов. Удали один из библиотеки.","Up to 16 projects can be active. Remove one from your library."));
        await Commit(old,next,d,png,progress,registry);
    }
    public async Task Remove(string id,Action<string> progress)
    {
        using var guard=Lock();
        var old=Current();var keep=old.Works.Where(i=>i.Id!=id).ToList();
        if(keep.Count==old.Works.Count)throw new InvalidOperationException(T("Проект уже удалён.","The project has already been removed."));
        await Commit(old,new Library{Generation=Design.NewId(),Works=keep},null,null,progress);
    }
    async Task Commit(Library old,Library next,Design? doc,byte[]? png,Action<string> progress,CardRegistry? registry=null)
    {
        string discard=File.Exists(Pointer(true))?File.ReadAllText(Pointer(true)).Trim():"off";
        if(next.Works.Count==0){Activate("off",old.Generation);Prune(discard);return;}
        string folder=Set(next.Generation);
        if(Directory.Exists(folder))throw new IOException(T("Папка экспорта занята.","The export folder is in use."));
        Directory.CreateDirectory(folder);
        try {
            Directory.CreateDirectory(Path.Combine(folder,"projects"));
            Directory.CreateDirectory(Path.Combine(folder,"images"));
            foreach(var item in next.Works){
                string p=Project(folder,item.Id),im=ImagePath(folder,item.Id);
                if(doc!=null&&item.Id==doc.Id){
                   doc.Save(p);await File.WriteAllBytesAsync(im,png!);
                }else{
                   var root=Set(old.Generation);
                   File.Copy(Project(root,item.Id),p);File.Copy(ImagePath(root,item.Id),im);
                }
            }
            await File.WriteAllBytesAsync(Path.Combine(folder,"manifest.json"),JsonSerializer.SerializeToUtf8Bytes(next,Design.Json));
            await Invoke(["publish",game,folder,comet],progress);
            var ready=File.ReadAllLines(Path.Combine(folder,"ready"));
            bool expanded=next.Works.Any(w=>w.Token!=null);
            if(ready.Length!=(expanded?10:8)||ready[0]!=(expanded?"VINYL2":"VINYL1")||ready[1]!=next.Generation||
               (expanded&&(!File.Exists(Path.Combine(folder,"story.smr"))||!File.Exists(Path.Combine(folder,"text.smr")))))throw new InvalidDataException(T("Неполная сборка мода.","The mod build is incomplete."));
            registry?.Save(Folder);
            Activate(next.Generation,old.Generation);
        } catch { Prune(next.Generation,next);throw; }
        Prune(discard);
    }
    // Remove only files described by an obsolete, editor-owned generation.
    // Unknown files or folders and any reparse points are never traversed.
    void Prune(string id,Library? aborted=null)
    {
        try {
           if(!Design.IsId(id)||id==Current().Generation||id==Current(true).Generation)return;
           string dir=Set(id);
           bool Safe(string p)=>!File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint);
           if(!Directory.Exists(dir)||!Safe(dir))return;
           var manifest=Path.Combine(dir,"manifest.json");
           var list=aborted??JsonSerializer.Deserialize<Library>(File.ReadAllBytes(manifest),Design.Json);
           if(list?.Generation!=id||list.Works.Any(q=>!Design.IsId(q.Id)))return;
           var known=new HashSet<string>{manifest,Path.Combine(dir,"ready"),Path.Combine(dir,"shop.smr"),Path.Combine(dir,"paint.smr"),Path.Combine(dir,"comet","shop.smr"),Path.Combine(dir,"story.smr"),Path.Combine(dir,"text.smr")};
           foreach(var w in list.Works){known.Add(Project(dir,w.Id));known.Add(ImagePath(dir,w.Id));}
           var subs=new[]{"images","projects","comet"}.Select(p=>Path.Combine(dir,p)).Where(Directory.Exists).ToArray();
           if(subs.Any(p=>!Safe(p))||Directory.EnumerateDirectories(dir).Except(subs).Any()||subs.Any(p=>Directory.EnumerateDirectories(p).Any()))return;
           var files=subs.Append(dir).SelectMany(p=>Directory.EnumerateFiles(p)).ToList();
           if(files.Any(f=>!Safe(f)||!known.Contains(f)))return;
           foreach(string file in files)File.Delete(file);
           foreach(string sub in subs)Directory.Delete(sub);
           Directory.Delete(dir);
        } catch { /* An occupied or edited generation is left alone. */ }
    }
}