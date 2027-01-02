using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VinylStudio;

internal enum LinkMode { None, Invalid, Available, Connected, Repair, Disabled }
internal sealed record LinkStatus(LinkMode Mode,string Build,string Info,bool Managed=false,bool CanInstall=false,bool Expanded=false,bool Native=false,bool Migration=false)
{
    internal bool Ready=>Mode==LinkMode.Connected;
    internal string Title=>Mode switch{
        LinkMode.Connected=>T("ASI подключён","ASI connected"),
        LinkMode.None=>T("Не выбрана","Not linked"),
        LinkMode.Available when Migration=>T("Переход на ASI","Switch to ASI"),
        LinkMode.Available=>T("Не установлен","Not installed"),
        LinkMode.Disabled=>T("Отключено","Disabled"),
        LinkMode.Repair=>T("Обновить","Update"),
        _=>T("Проверить","Check setup")
    };
}

internal sealed partial class Integration
{
    const string PluginName="VinylStudio.asi";
    const string Format="VinylStudio.ASI/1";
    const int MaxPlugin=128<<20, MaxConfig=4<<20;
    sealed record NativeRecord(string Format,string Plugin);
    readonly Installation location;
    readonly string folder,config,core,payload,receipt;
    internal string Folder=>folder;
    string Home=>location.HostFolder;
    string InFolder(string name)=>Path.Combine(folder,name);
    internal Integration(Installation where){
        location=where;
        folder=Path.Combine(where.ModRoot,"VinylStudio");
        core=location.RunnerPath;
        config=Path.Combine(Home,"launcher-config.json");
        payload=Path.Combine(where.ModRoot,PluginName);
        receipt=InFolder("integration.native.json");
    }

    static readonly Lazy<byte[]> Component=new(()=>{
        using var s=typeof(Integration).Assembly.GetManifestResourceStream(PluginName);
        if(s==null||s.Length<256||s.Length>MaxPlugin)
            throw new InvalidDataException(T("В редакторе нет VinylStudio.asi.","VinylStudio.asi is missing from this editor."));
        var bytes=new byte[(int)s.Length];s.ReadExactly(bytes);
        using var file=new MemoryStream(bytes,false);
        InspectHeader(file,true);
        return bytes;
    });
    static readonly Lazy<string> Known=new(()=>Hash(Component.Value));
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    static bool PointsTo(string? path,string target)=>path!=null&&Path.IsPathFullyQualified(path)&&Same(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),target);
    // Inspect the PE as data. Never load a selected executable or plugin in the editor.
    static void InspectHeader(Stream file,bool dll){
        using var r=new BinaryReader(file,Encoding.UTF8,true);
        if(file.Length>=256&&file.Length<=(512L<<20)&&r.ReadUInt16()==0x5a4d){
            file.Position=60;var offset=r.ReadUInt32();
            if(offset<=file.Length-24){
                file.Position=offset;
                if(r.ReadUInt32()==0x4550&&r.ReadUInt16()==0x8664){
                    file.Position=offset+22;
                    if(((r.ReadUInt16()&0x2000)!=0)==dll)return;
                }
            }
        }
        throw new InvalidDataException(dll?T("Повреждён компонент VinylStudio.asi.","Invalid VinylStudio.asi component."):
            T("Нужно ядро Larp для Windows x64.","Select a Windows x64 Larp runner."));
    }
    string InspectCore(){
        using var f=File.OpenRead(core);
        InspectHeader(f,false);
        if(location.IsTequila){
            var engine=Path.Combine(Home,"native","tequila_native.dll");
            Ordinary(engine);
            if(!File.Exists(engine))throw new IOException(T(
                @"В папке Tequila отсутствует native\tequila_native.dll. Проверь установку Tequila Native.",
                @"Missing native\tequila_native.dll. Check your Tequila Native installation."));
            using var storage=File.OpenRead(engine);
            try{InspectHeader(storage,true);}
            catch(InvalidDataException){throw new InvalidDataException(T(
                "Неверный формат tequila_native.dll. Нужна сборка Tequila Native для Windows x64.",
                "Invalid tequila_native.dll. Use a Windows x64 Tequila Native build."));}
        }
        // The launcher version is a display hint only. The ASI checks the
        // actual runtime's file APIs, including on unstamped local builds.
        try{
            var launcher=location.IsVodka?Path.Combine(Home,"vodka-launcher.exe"):
                location.IsTequila?Path.Combine(Home,"tequila-launcher.exe"):core;
            if(!File.Exists(launcher))return "";
            Ordinary(launcher);
            var label=FileVersionInfo.GetVersionInfo(launcher).ProductVersion??"";
            return Regex.Match(label,@"^v?\d+\.\d+\.\d+").Value;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or BadImageFormatException){
            return "";
        }
    }
    internal static void Ordinary(string item){
        for(string? p=Path.GetFullPath(item);!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p)){
            try{
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException(T("Для интеграции нужна обычная папка. Обнаружена ссылка.","Integration requires a regular folder. A filesystem link was found."));
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
    }
    static string ActiveError=>T("Сначала закрой игру и лаунчер.","Close the game and its launcher first.");
    void RequireIdle(){
        var runner=Path.GetFileNameWithoutExtension(location.RunnerName);
        var names=new[]{runner,runner+"-launcher","vodka-launcher","vodka","larp","VinylHost"};
        if(location.IsTequila)names=[..names,"tequila-native"];
        foreach(var name in names.Distinct(StringComparer.OrdinalIgnoreCase)){
            foreach(var p in Process.GetProcessesByName(name))using(p){
                string? path;
                try{path=p.MainModule?.FileName;}
                catch(InvalidOperationException){continue;}
                catch(System.ComponentModel.Win32Exception){throw new IOException(ActiveError);}
                if(path!=null&&(Same(Path.GetDirectoryName(path)??"",Home)||
                    (location.IsTequila&&Same(Path.GetDirectoryName(path)??"",Path.Combine(Home,"native")))))
                    throw new IOException(ActiveError);
            }
        }
    }
    static int Bom(byte[] b)=>b.AsSpan().StartsWith(Encoding.UTF8.Preamble)?3:0;
    static JsonNode Settings(byte[] raw)=>JsonNode.Parse(raw.AsSpan(Bom(raw)),documentOptions:new JsonDocumentOptions{AllowDuplicateProperties=false})
        ??throw new InvalidDataException("Invalid launcher-config.json");
    void CheckLocation(){
        if(!Path.IsPathFullyQualified(Home)||!Path.IsPathFullyQualified(location.Game)||Installation.Inside(location.Game,Home)||
            Installation.Inside(location.Game,folder)||Installation.Inside(location.Game,payload))
            throw new IOException(T("Выбери ядро Larp вне папки игры.","Select a Larp runner outside the game folder."));
        if(location.Companion||Same(Path.GetFileName(Path.TrimEndingDirectorySeparator(Home)),"CometCore"))
            throw new IOException(T("Профиль CometCore сохранён для SAMURAI. Выбери основную папку Vodka.","CometCore is reserved for the legacy SAMURAI mod. Select the main Vodka folder."));
        foreach(var p in new[]{core,config,folder,payload,receipt,location.Game})Ordinary(p);
    }
    // Larp checks the configured directory first and deduplicates by file name.
    void CheckPriority(JsonNode? paths){
        var external=paths?["modsDir"]?.GetValue<string>();
        if(string.IsNullOrWhiteSpace(external))external=Environment.GetEnvironmentVariable("LARP_MODS_DIR");
        if(string.IsNullOrWhiteSpace(external))return;
        var shadow=Path.GetFullPath(Path.Combine(external,PluginName),Home);
        if(!Same(shadow,payload)&&File.Exists(shadow))
            throw new IOException(T("В приоритетной папке модов уже есть VinylStudio.asi. Проверь файл ","A higher-priority mod folder contains another VinylStudio.asi. Check ")+shadow);
    }
    LinkStatus? TequilaConflict(string build,bool managed){
        var inner=Path.Combine(Home,"native","mods");
        var dirs=new List<string>{location.ModRoot,inner};
        var external=Environment.GetEnvironmentVariable("LARP_MODS_DIR");
        if(!string.IsNullOrWhiteSpace(external))dirs.Add(Path.GetFullPath(external,Path.Combine(Home,"native")));
        foreach(var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase)){
            var off=Path.Combine(dir,"all-off.txt");
            if(Path.Exists(off))return new(LinkMode.Disabled,build,
                T("В Tequila отключены все моды. Проверь файл ","All Tequila mods are disabled. Check ")+off,managed);
            foreach(var name in new[]{"disabled",".disabled"}){
                var parked=Path.Combine(dir,name,PluginName);
                if(File.Exists(parked))return new(LinkMode.Disabled,build,
                    T("Включи Vinyl Studio в списке модов Tequila. Найден файл ","Enable Vinyl Studio in Tequila's mod list. Found ")+parked,managed);
            }
            var other=Path.Combine(dir,PluginName);
            if(!Same(other,payload)&&File.Exists(other))return new(LinkMode.Invalid,build,
                T("У Tequila уже есть другая копия VinylStudio.asi. Проверь файл ","Tequila has another copy of VinylStudio.asi. Check ")+other,managed);
            if((Same(dir,inner)||Same(dir,location.ModRoot))&&Environment.GetEnvironmentVariable("LARP_MODS_RPF")?.Trim()!="0"){
                foreach(var target in new[]{"packs.rpf","data.rpf",@"pack\story000\story000.rpf",@"data\ttdb\vehicles\ttdb_vehicles_loose_1_1.ttpf"}){
                    var replacement=Path.Combine(dir,"rpf",target);
                    if(File.Exists(replacement))return new(LinkMode.Invalid,build,
                        T("Другой мод Tequila заменяет архив для винилов. Проверь файл ","Another Tequila mod replaces a livery archive. Check ")+replacement,managed);
                }
            }
        }
        return null;
    }
    public LinkStatus Check(){
        if(Home.Length==0)return new(LinkMode.None,"",T("Выбери ядро Larp в настройках.","Choose your Larp runner in Settings."));
        if(location.Companion)return new(LinkMode.Disabled,"",T("CometCore использует прежний мод SAMURAI. Для установки ASI выбери основную папку Vodka.","CometCore keeps the legacy SAMURAI mod. Choose the main Vodka folder to install the ASI."));
        string build="";
        try{
            CheckLocation();
            build=InspectCore();
            return Inspect(build);
        }catch(Exception e){return new(LinkMode.Invalid,build,e.GetBaseException().Message);}
    }
    LinkStatus Inspect(string build,Changes? changes=null,bool remove=false){
        var old=Read(payload,MaxPlugin);
        var saved=Read(receipt,32768);
        var record=saved==null?null:JsonSerializer.Deserialize<NativeRecord>(saved,Design.Json);
        if(saved!=null&&(record?.Format!=Format||record.Plugin is not {Length:64}||!record.Plugin.All(Uri.IsHexDigit)))
            throw new InvalidDataException(T("Повреждена запись установки ASI.","The ASI installation receipt is damaged."));
        var managed=record!=null;
        if(old!=null&&Hash(old)!=record?.Plugin)
            throw new IOException(T("В mods уже есть сторонний или изменённый VinylStudio.asi. Файл оставлен без изменений.","An unmanaged or modified VinylStudio.asi is already in mods. It was left untouched."));
        if(remove&&managed){
            changes!.Set(payload,old,null);
            changes.Set(receipt,saved,null);
            return new(LinkMode.Disabled,build,"",true);
        }
        // The native loader works without a launcher. Honour known settings
        // when present, but never create a launcher profile for another runner.
        var raw=Read(config,MaxConfig);
        var doc=raw==null?null:Settings(raw);
        var paths=doc?["paths"];
        var game=paths?["gameDir"]?.GetValue<string>();
        if(!string.IsNullOrWhiteSpace(game)&&!PointsTo(Path.GetFullPath(game,Home),location.Game))
            return new(LinkMode.Invalid,build,T("В лаунчере и редакторе выбраны разные папки Game.","The editor and launcher use different game folders."),managed);
        if(doc?["launch"]?["disableNativeMods"]?.GetValue<bool>()==true||Environment.GetEnvironmentVariable("LARP_NO_MODS")?.Trim()=="1"||Path.Exists(InFolder("disabled")))
            return new(LinkMode.Disabled,build,T("Проверь нативные моды в лаунчере, LARP_NO_MODS и файл VinylStudio\\disabled.","Check native mods in your launcher, LARP_NO_MODS and VinylStudio\\disabled."),managed);
        if(location.IsTequila){
            if(TequilaConflict(build,managed) is {} conflict)return conflict;
        }else CheckPriority(paths);
        bool migration=PrepareMigration(raw,paths?["larpExe"]?.GetValue<string>(),changes);
        var digest=Known.Value;
        if(old!=null&&record!.Plugin==digest&&!migration)
            return new(LinkMode.Connected,build,T("Файл ASI проверен. Новые окраски подключаются при следующем запуске игры.","ASI file verified. New liveries load on the next game launch."),true,Expanded:true,Native:true);
        changes?.Set(receipt,saved,JsonSerializer.SerializeToUtf8Bytes(new NativeRecord(Format,digest),Design.Json));
        changes?.Set(payload,old,Component.Value);
        var message=migration?T("Найдено прежнее подключение Vinyl Studio. Для перехода на ASI нужна миграция.","A previous Vinyl Studio setup was found. Migrate to use the native ASI."):
            managed?T("Нужно обновить или восстановить VinylStudio.asi.","Update or restore VinylStudio.asi."):
                    T("В папке модов нет VinylStudio.asi.","VinylStudio.asi is not installed in the mods folder.");
        return new(managed?LinkMode.Repair:LinkMode.Available,build,message,managed,true,Native:true,Migration:migration);
    }
    public void Change(bool remove){
        CheckLocation();
        RequireIdle();
        var initial=Check();
        if(remove?!initial.Managed:!initial.CanInstall)throw new IOException(initial.Info);
        Directory.CreateDirectory(folder);
        FileStream Lock(string name){
            var path=InFolder(name);Ordinary(path);
            return new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
        }
        using var guard=Lock("integrate.lock");
        using var editing=Lock("editing.lock");
        var changes=new Changes();
        var status=Inspect(InspectCore(),changes,remove);
        if(remove?!status.Managed:!status.CanInstall)throw new IOException(status.Info);
        RequireIdle();
        changes.Commit(()=>{
            if(remove)return;
            var linked=Check();
            if(!linked.Ready)throw new IOException(linked.Info);
        });
    }
}
