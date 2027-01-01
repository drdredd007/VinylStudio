using System.Text;
namespace VinylStudio;

public sealed partial class Studio
{
    FileStream Lock()
    {
        if(!CanPublish)throw new IOException(T("Выбери ядро Larp в настройках.","Select your Larp runner in Settings."));
        Integration.Ordinary(Path.Combine(Folder,"sets"));
        Directory.CreateDirectory(Folder);
        var file=Path.Combine(Folder,"editing.lock");
        Integration.Ordinary(file);
        try{return new FileStream(file,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);}
        catch(IOException){throw new IOException(T("Из другого окна уже идёт экспорт. Дождись его завершения.","An export is already running in another window. Please wait until it finishes."));}
    }

    void Activate(string id,Library old,CardRegistry? registry=null)
    {
        if(Current().Generation!=old.Generation)
            throw new IOException(T("Набор изменился во время экспорта. Повтори попытку.","The set changed during export. Please retry."));
        var previous=NeedsRebuild(old)?"off":old.Generation;
        var changes=new Integration.Changes();
        registry?.Stage(Folder,changes);
        changes.Set(Pointer(true),PointerBytes(Pointer(true)),Encoding.ASCII.GetBytes(previous));
        // Last write only after all assets, permanent IDs and the rollback
        // target are ready. The plugin reads one immutable set per process.
        changes.Set(Pointer(),PointerBytes(Pointer()),Encoding.ASCII.GetBytes(id));
        changes.Commit(()=>{
            if(Current().Generation!=id)throw BadLibrary();
        });
    }
    public void Rollback()
    {
        using var guard=Lock();
        if(!HasPrevious)throw new InvalidOperationException(T("Нет предыдущего набора.","No previous set available."));
        Activate(Current(true).Generation,Current());
    }
    public async Task Rebuild(Action<string> progress)
    {
        using var guard=Lock();
        var old=Current();
        if(old.Works.Count!=0)await Commit(old,progress);
    }
    public async Task Publish(Design d,byte[] png,Action<string> progress,byte[]? glow=null)
    {
        d.Validate();
        if(d.HasGlow!=(glow!=null))throw GlowData.Invalid();
        if(glow!=null)GlowData.Check(glow);
        var copy=d.Copy();
        Choose(copy);
        using var guard=Lock();
        await Commit(Current(),progress,copy,png,glow:glow);
    }
    public async Task Remove(string id,Action<string> progress)
    {
        using var guard=Lock();
        var old=Current();
        if(old.Works.All(i=>i.Id!=id))throw new InvalidOperationException(T("Проект уже удалён.","The project has already been removed."));
        await Commit(old,progress,remove:id);
    }
    static string CardName(string value,string id,bool legacy)
    {
        static bool Invalid(char c)=>char.IsControl(c)||c is '~' or '>' or '<' or '%';
        var title=value.Trim();
        if(title.Length<=64&&!title.Any(Invalid))return title;
        if(!legacy)
            throw new InvalidOperationException(T("Сократи имя карточки до 64 знаков. Убери ~, <, > и %.","Use up to 64 characters without ~, <, > or % for a card name."));
        // Stock replacements formerly allowed up to 80 characters. Convert
        // their shop label on export without editing the original project.
        title=new string(title.Select(c=>Invalid(c)?' ':c).ToArray()).Trim();
        if(title.Length>64)title=title[..(char.IsHighSurrogate(title[63])?63:64)].TrimEnd();
        return title.Length==0?"Vinyl Studio "+id[..8]:title;
    }
    void Prepare(Library old,Library next,Design? edited,byte[]? png,byte[]? glow,CardRegistry registry)
    {
        string dir=Set(next.Generation);
        Directory.CreateDirectory(Path.Combine(dir,"projects"));
        Directory.CreateDirectory(Path.Combine(dir,"images"));
        for(int i=0;i<next.Works.Count;i++){
            var source=next.Works[i];
            bool update=source.Id==edited?.Id;
            bool legacy=!update&&(old.NativeVersion!=1||old.LegacySource||source.Mid!=Slot.Separate||source.Primary);
            Design design;
            byte[] baked;
            byte[]? mask=null;
            string project=Project(dir,source.Id);
            if(update){
                design=edited!;
                baked=png!;
                mask=glow;
            }else{
                var oldDir=Set(old.Generation);
                var original=Project(oldDir,source.Id);
                if(!legacy){
                    // Copy an unchanged native project byte for byte, including
                    // its media and any optional metadata the editor did not write.
                    Integration.Ordinary(original);
                    if(new FileInfo(original).Length>80L<<20)throw BadLibrary();
                    File.Copy(original,project);
                    original=project;
                }
                design=ReadProject(original,source);
                if(!legacy&&design.Primary)throw BadLibrary();
                baked=Design.ReadAtlas(original,legacy?ImagePath(oldDir,source.Id):null);
                if(design.HasGlow)mask=GlowData.ReadBaked(original);
            }
            Choose(design);
            var title=CardName(design.Name,design.Id,legacy);
            if(legacy)design.Name=title;
            var car=Find(design.Code);
            var parts=design.Parts.Where(p=>p.Finish!=PartFinish.Stock).ToList();
            next.Works[i]=new Item{
                Id=design.Id,Name=title,Description=design.Description,
                Parts=parts.Count==0?null:parts,Glow=mask!=null,
                Code=car.Code,Car=car.Title,Mid=Slot.Separate,Primary=false,Label="Vinyl Studio",
                Token=registry.Reserve(car.Code,design.Id)
            };
            if(update||legacy)design.Save(project,baked,mask);
            File.WriteAllBytes(ImagePath(dir,source.Id),baked);
            if(mask!=null)File.WriteAllBytes(GlowPath(dir,source.Id),mask);
        }
        File.WriteAllBytes(Path.Combine(dir,"manifest.json"),JsonSerializer.SerializeToUtf8Bytes(next,Design.Json));
    }
    async Task Commit(Library old,Action<string> progress,Design? edited=null,byte[]? png=null,string? remove=null,byte[]? glow=null)
    {
        var discard=Selection(Pointer(true));
        var works=old.Works.Where(w=>w.Id!=remove).ToList();
        if(edited!=null&&works.All(w=>w.Id!=edited.Id))works.Add(new Item{Id=edited.Id});
        if(works.Count>16)throw new InvalidOperationException(T("Одновременно можно подключить 16 проектов. Удали один из библиотеки.","Up to 16 projects can be active. Remove one from your library."));
        var registry=CardRegistry.Read(Folder,old,Current(true));
        if(works.Count==0){
            Activate("off",old,registry);
            Prune(discard);
            return;
        }
        await Initialize();
        var next=new Library{NativeVersion=1,Generation=Design.NewId(),Works=works};
        var dir=Set(next.Generation);
        Integration.Ordinary(dir);
        if(Path.Exists(dir))throw new IOException(T("Папка экспорта занята.","The export folder is in use."));
        Directory.CreateDirectory(dir);
        try{
            try{
                await Task.Run(()=>Prepare(old,next,edited,png,glow,registry));
                await Invoke(["publish",game,dir],progress);
            }finally{
                // Only the project keeps the baked atlas and optional mask.
                var images=Path.Combine(dir,"images");
                if(Directory.Exists(images)){
                    Integration.Ordinary(images);
                    foreach(var item in next.Works){
                        foreach(var file in new[]{ImagePath(dir,item.Id),GlowPath(dir,item.Id)}){
                            Integration.Ordinary(file);
                            File.Delete(file);
                        }
                    }
                    Directory.Delete(images);
                }
            }
            if(NeedsRebuild(next))throw new InvalidDataException(T("Сборка мода неполная или устарела. Проверь VinylBridge.exe и повтори экспорт.","The mod build is incomplete or outdated. Check VinylBridge.exe and export again."));
            Activate(next.Generation,old,registry);
        }catch{
            Prune(next.Generation,next);
            throw;
        }
        Prune(discard);
    }

    static readonly (string name,int line)[] Parts=[("shop.smr",2),("paint.smr",3),("story.smr",8),("text.smr",9)];
    // Match the ASI's generation check before switching pointers. The plugin
    // independently verifies complete layer contents and the base game files.
    static bool Complete(string dir,string generation)
    {
        var marker=Path.Combine(dir,"ready");
        Integration.Ordinary(marker);
        if(!File.Exists(marker)||new FileInfo(marker).Length>1024)return false;
        var ready=File.ReadAllLines(marker);
        if(ready.Length!=10||ready[0]!="VINYL2"||ready[1]!=generation||ready[4]!="-")return false;
        Span<byte> digest=stackalloc byte[32];
        foreach(var (name,line) in Parts){
            var path=Path.Combine(dir,name);
            Integration.Ordinary(path);
            using var file=File.OpenRead(path);
            if(file.Length<digest.Length)return false;
            file.Seek(-digest.Length,SeekOrigin.End);file.ReadExactly(digest);
            if(Convert.ToHexStringLower(digest)!=ready[line])return false;
        }
        return true;
    }
    // Prune only native sets created by this editor. The original source
    // library and any folder with an unknown file or link stay untouched.
    void Prune(string id,Library? aborted=null)
    {
        try{
            if(!Design.IsId(id))return;
            foreach(var name in new[]{"active.txt","previous.txt","legacy-active.txt","native.txt","native.previous.txt"})
                if(string.Equals(id,Selection(Path.Combine(Folder,name)),StringComparison.OrdinalIgnoreCase))return;
            var dir=Set(id);
            if(!Directory.Exists(dir))return;
            var manifest=Path.Combine(dir,"manifest.json");
            Integration.Ordinary(manifest);
            if(aborted==null&&(!File.Exists(manifest)||new FileInfo(manifest).Length>1<<20))return;
            var list=aborted??JsonSerializer.Deserialize<Library>(File.ReadAllBytes(manifest),Design.Json);
            if(list?.NativeVersion!=1||list.Generation!=id||list.Works.Count>16||list.Works.Any(q=>!Design.IsId(q.Id)))return;
            var known=new HashSet<string>{manifest,Path.Combine(dir,"ready")};
            foreach(var part in Parts)known.Add(Path.Combine(dir,part.name));
            foreach(var w in list.Works)known.Add(Project(dir,w.Id));
            var projects=Path.Combine(dir,"projects");
            Integration.Ordinary(projects);
            if(Directory.EnumerateDirectories(dir).Any(p=>p!=projects))return;
            var files=Directory.EnumerateFiles(dir).ToList();
            if(Directory.Exists(projects)){
                if(Directory.EnumerateDirectories(projects).Any())return;
                files.AddRange(Directory.EnumerateFiles(projects));
            }
            if(files.Any(f=>File.GetAttributes(f).HasFlag(FileAttributes.ReparsePoint)||!known.Contains(f)))return;
            foreach(string file in files)File.Delete(file);
            if(Directory.Exists(projects))Directory.Delete(projects);
            Directory.Delete(dir);
        }catch{ /* An occupied or edited generation is left alone. */ }
    }
}
