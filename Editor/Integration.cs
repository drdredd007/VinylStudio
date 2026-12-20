using System.Buffers;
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
    string Home=>location.Vodka;
    string InFolder(string name)=>Path.Combine(folder,name);
    internal Integration(Installation where){
        location=where;
        folder=Path.Combine(where.ModRoot,"VinylStudio");
        core=Path.Combine(Home,"vodka.exe");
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
            T("Нужна Vodka для Windows x64.","Select a Windows x64 build of Vodka."));
    }
    (long size,DateTime time,string id)? scan;
    string InspectCore(){
        var info=new FileInfo(core);
        if(scan is {} old&&old.size==info.Length&&old.time==info.LastWriteTimeUtc)return old.id;
        using var f=File.OpenRead(core);
        InspectHeader(f,false);
        f.Position=0;
        var block=ArrayPool<byte>.Shared.Rent(512*1024);
        try{
            int tail=0;
            while(true){
                int got=f.Read(block.AsSpan(tail));
                if(got==0)break;
                var data=block.AsSpan(0,tail+got);
                int ix=data.IndexOf("VODKA-BUILD-ID:"u8);
                if(ix>=0){
                    var str=data[(ix+15)..];
                    var end=str.IndexOf((byte)';');
                    if(end is >0 and <150){
                        var label=Encoding.ASCII.GetString(str[..end]);
                        if(Regex.IsMatch(label,@"^[a-zA-Z0-9._+/-]+$")){
                            scan=(info.Length,info.LastWriteTimeUtc,label);
                            return label;
                        }
                    }
                }
                tail=Math.Min(256,data.Length);data[^tail..].CopyTo(block);
            }
        }finally{ArrayPool<byte>.Shared.Return(block);}
        throw new InvalidDataException(T("Не удалось определить версию Vodka.","Could not identify the Vodka build."));
    }
    internal static void Ordinary(string item){
        for(string? p=Path.GetFullPath(item);!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p)){
            try{
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException(T("Для интеграции нужна обычная папка. Обнаружена ссылка.","Integration requires a regular folder. A filesystem link was found."));
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
    }
    static string ActiveError=>T("Сначала закрой Vodka и её лаунчер.","Close Vodka and its launcher first.");
    void RequireIdle(){
        foreach(var name in new[]{"vodka-launcher","vodka","VinylHost"}){
            foreach(var p in Process.GetProcessesByName(name))using(p){
                string? path;
                try{path=p.MainModule?.FileName;}
                catch(InvalidOperationException){continue;}
                catch(System.ComponentModel.Win32Exception){throw new IOException(ActiveError);}
                if(path!=null&&Same(Path.GetDirectoryName(path)??"",Home))throw new IOException(ActiveError);
            }
        }
    }
    static int Bom(byte[] b)=>b.AsSpan().StartsWith(Encoding.UTF8.Preamble)?3:0;
    static JsonNode Settings(byte[] raw)=>JsonNode.Parse(raw.AsSpan(Bom(raw)),documentOptions:new JsonDocumentOptions{AllowDuplicateProperties=false})
        ??throw new InvalidDataException("Invalid launcher-config.json");
    void CheckLocation(){
        if(!Path.IsPathFullyQualified(Home)||!Path.IsPathFullyQualified(location.Game)||Installation.Inside(location.Game,Home)||
            Installation.Inside(location.Game,folder)||Installation.Inside(location.Game,payload))
            throw new IOException(T("Выбери папку Vodka вне игры.","Choose a Vodka folder outside the game."));
        if(location.Companion||Same(Path.GetFileName(Path.TrimEndingDirectorySeparator(Home)),"CometCore"))
            throw new IOException(T("Профиль CometCore сохранён для SAMURAI. Выбери основную папку Vodka.","CometCore is reserved for the legacy SAMURAI mod. Select the main Vodka folder."));
        foreach(var p in new[]{core,config,folder,payload,receipt,location.Game})Ordinary(p);
    }
    // Vodka checks the configured directory first and deduplicates by file name.
    void CheckPriority(JsonNode? paths){
        var external=paths?["modsDir"]?.GetValue<string>();
        if(string.IsNullOrWhiteSpace(external))external=Environment.GetEnvironmentVariable("LARP_MODS_DIR");
        if(string.IsNullOrWhiteSpace(external))return;
        var shadow=Path.GetFullPath(Path.Combine(external,PluginName),Home);
        if(!Same(shadow,payload)&&File.Exists(shadow))
            throw new IOException(T("В приоритетной папке модов уже есть VinylStudio.asi. Проверь файл ","A higher-priority mod folder contains another VinylStudio.asi. Check ")+shadow);
    }
    public LinkStatus Check(){
        if(Home.Length==0)return new(LinkMode.None,"",T("Укажи папку с vodka.exe в настройках.","Choose a folder containing vodka.exe in Settings."));
        if(location.Companion)return new(LinkMode.Disabled,"",T("CometCore использует прежний мод SAMURAI. Для установки ASI выбери основную папку Vodka.","CometCore keeps the legacy SAMURAI mod. Choose the main Vodka folder to install the ASI."));
        string build="";
        try{
            CheckLocation();
            build=InspectCore();
            return Inspect(build);
        }catch(Exception e){return new(LinkMode.Invalid,build,e.GetBaseException().Message);}
    }
    LinkStatus Inspect(string build,Changes? changes=null,bool remove=false){
        // Keep this in sync with the plugin's build marker in Plugin/imports.rs.
        if(build!="v0.7.2"&&!build.StartsWith("v0.7.2-",StringComparison.Ordinal))
            throw new IOException(T("Эта версия мода рассчитана на Vodka 0.7.2.","This plugin requires Vodka 0.7.2."));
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
        var raw=Read(config,MaxConfig)??throw new IOException(T("Открой лаунчер Vodka, укажи игру и закрой лаунчер, чтобы он сохранил настройки.","Open the Vodka launcher, select the game, then close the launcher to save its settings."));
        var doc=Settings(raw);
        var paths=doc["paths"];
        if(!PointsTo(paths?["gameDir"]?.GetValue<string>(),location.Game))
            return new(LinkMode.Invalid,build,T("В Vodka и редакторе выбраны разные папки Game.","The editor and Vodka use different game folders."),managed);
        if(doc["launch"]?["disableNativeMods"]?.GetValue<bool>()==true||Environment.GetEnvironmentVariable("LARP_NO_MODS")?.Trim()=="1"||Path.Exists(InFolder("disabled")))
            return new(LinkMode.Disabled,build,T("Проверь настройку модов в Vodka, LARP_NO_MODS и файл VinylStudio\\disabled.","Check the mods setting in Vodka, LARP_NO_MODS and VinylStudio\\disabled."),managed);
        CheckPriority(paths);
        bool migration=PrepareMigration(raw,paths?["larpExe"]?.GetValue<string>(),changes);
        var digest=Known.Value;
        if(old!=null&&record!.Plugin==digest&&!migration)
            return new(LinkMode.Connected,build,T("Файл ASI проверен. Новые окраски подключаются при следующем запуске Vodka.","ASI file verified. New liveries load on the next Vodka launch."),true,Expanded:true,Native:true);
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
