using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Buffers;

namespace VinylStudio;

internal enum LinkMode { None, Invalid, Available, BuiltIn, Connected, Repair, Driver, Disabled }
internal sealed record LinkStatus(LinkMode Mode,string Build,string Info,bool Managed=false,bool CanInstall=false,bool NeedsDriver=false,bool Expanded=false,bool Native=false)
{
    internal bool Ready=>Mode is LinkMode.BuiltIn or LinkMode.Connected;
    internal string Title=>Mode switch{
        LinkMode.BuiltIn when !Expanded=>T("Встроен · v1","Built in · v1"),
        LinkMode.BuiltIn=>T("Встроен","Built in"),
        LinkMode.Connected=>T("Подключено","Connected"),
        LinkMode.Driver=>T("Нужен Dokan","Dokan needed"),
        LinkMode.None=>T("Не выбрана","Not linked"),
        LinkMode.Available=>T("Не установлен","Not installed"),
        LinkMode.Disabled=>T("Отключено","Disabled"),
        LinkMode.Repair=>T("Обновить","Update"),
        _=>T("Проверить","Check setup")
    };
}

internal sealed class Integration
{
    const string Runner="VinylHost.exe";
    readonly Installation location;
    readonly string folder,config,core,payload,receipt,backup;
    internal string Folder=>folder;
    string Home=>location.Vodka;
    static readonly Lazy<byte[]> Hosted=new(()=>Resource("VinylHost"));
    static readonly Lazy<byte[]> Local=new(()=>Resource("Native"));
    static readonly string? LocalFor=typeof(Integration).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a=>a.Key=="VinylNativeFor")?.Value;
    static byte[] Resource(string name){
        using var s=typeof(Integration).Assembly.GetManifestResourceStream("VinylStudio."+name);
        if(s==null)return [];
        using var data=new MemoryStream();s.CopyTo(data);return data.ToArray();
    }
    static readonly Lazy<string> LocalHash=new(()=>Hash(Local.Value));
    static readonly Lazy<string> Known=new(()=>Hash(Hosted.Value));
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    static string Digest(string path){
        using var f=File.OpenRead(path);
        if(f.Length>128<<20)throw new IOException(T("Слишком большой файл интеграции.","Unexpected integration file size."));
        return Convert.ToHexString(SHA256.HashData(f));
    }
    sealed record Record(string Format,string Game,string Previous,string Host,string Original,string Applied);
    static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    static bool PointsTo(string? path,string target)=>path!=null&&Path.IsPathFullyQualified(path)&&Same(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),target);
    readonly Func<bool> detectDriver;
    internal Integration(Installation where, Func<bool>? testDriver=null){
        detectDriver=testDriver??DriverAvailable;
        location=where;
        folder=Path.Combine(where.ModRoot,"VinylStudio");
        core=Path.Combine(Home,"vodka.exe");
        config=Path.Combine(Home,"launcher-config.json");
        payload=Path.Combine(Home,Runner);
        receipt=Path.Combine(folder,where.Companion?"integration.comet.json":"integration.json");
        backup=Path.Combine(folder,where.Companion?"launcher-config.comet.before-vinyl.json":"launcher-config.before-vinyl.json");
    }
    // The marker is embedded by Vodka itself. Inspect data only, never load
    // the launcher or run code from the selected directory.
    (long size,DateTime time,string id,bool builtIn,bool expanded,bool native)? scan;
    (string id,bool builtIn,bool expanded,bool native) InspectCore(){
        var info=new FileInfo(core);
        if(scan is {} old&&old.size==info.Length&&old.time==info.LastWriteTimeUtc)return (old.id,old.builtIn,old.expanded,old.native);
        using var f=File.OpenRead(core);
        if(f.Length<256||f.Length>512L<<20)throw new InvalidDataException(T("Проверь файл vodka.exe.","Check vodka.exe."));
        using var r=new BinaryReader(f,Encoding.UTF8,true);
        if(r.ReadUInt16()!=0x5a4d)throw new InvalidDataException("Invalid vodka.exe");
        f.Seek(60,SeekOrigin.Begin);var offset=r.ReadUInt32();
        if(offset>f.Length-8)throw new InvalidDataException("Invalid vodka.exe");
        f.Position=offset;
        if(r.ReadUInt32()!=0x4550||r.ReadUInt16()!=0x8664)throw new InvalidDataException(T("Нужна Vodka для Windows x64.","Select a Windows x64 build of Vodka."));
        string id="";
        bool mount=false,header=false,menu=false,expanded=false;
        var block=ArrayPool<byte>.Shared.Rent(512*1024);
        try{
            int tail=0;
            while(true){
                int got=f.Read(block.AsSpan(tail));
                if(got==0)break;
                var data=block.AsSpan(0,tail+got);
                int ix=data.IndexOf("VODKA-BUILD-ID:"u8);
                if(id.Length==0&&ix>=0){
                    var str=data[(ix+15)..];
                    var end=str.IndexOf((byte)';');
                    if(end is >0 and <150){
                        var label=Encoding.ASCII.GetString(str[..end]);
                        if(Regex.IsMatch(label,@"^[a-zA-Z0-9._+/-]+$"))id=label;
                    }
                }
                mount|=data.IndexOf("VinylStudio mounted read-only library"u8)>=0;
                header|=data.IndexOf("Invalid VinylStudio selection"u8)>=0||
                        data.IndexOf("VinylStudio generation has mismatched files"u8)>=0;
                expanded|=data.IndexOf("VinylStudio extended catalogue v2"u8)>=0;
                menu|=data.IndexOf("LARP_NO_MODS"u8)>=0;
                tail=Math.Min(256,data.Length);data[^tail..].CopyTo(block);
            }
        }finally{ArrayPool<byte>.Shared.Return(block);}
        if(id.Length==0&&!menu)throw new InvalidDataException(T("Не удалось распознать Vodka в этой папке.","Could not identify Vodka in this folder."));
        if(id.Length==0)id="x64";
        bool native=mount&&header&&!expanded&&LocalFor is {Length:64}&&Same(Digest(core),LocalFor)&&Local.Value.Length>1024;
        scan=(info.Length,info.LastWriteTimeUtc,id,mount&&header,expanded,native);
        return (id,mount&&header,expanded,native);
    }
    internal static void Ordinary(string item){
        for(string? p=Path.GetFullPath(item);!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p)){
            try{
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException(T("Для интеграции нужна обычная папка. Обнаружена ссылка.","Integration requires a regular folder. A filesystem link was found."));
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate uint VersionFn();
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void InitFn();
    internal static bool DriverAvailable(){
        // Match the portable runner's API and driver checks. A leftover DLL
        // alone cannot establish that the driver is present and responsive.
        var library=Path.Combine(Environment.SystemDirectory,"dokan2.dll");
        if(!File.Exists(library)||!NativeLibrary.TryLoad(library,typeof(Integration).Assembly,DllImportSearchPath.System32,out var module))return false;
        try{
            TFn Read<TFn>(string name) where TFn:Delegate=>Marshal.GetDelegateForFunctionPointer<TFn>(NativeLibrary.GetExport(module,name));
            var version=Read<VersionFn>("DokanVersion");var driver=Read<VersionFn>("DokanDriverVersion");
            var close=Read<InitFn>("DokanShutdown");
            Read<InitFn>("DokanInit")();
            try{return version() is >=200 and <300&&driver()>=200;}
            finally{close();}
        }catch(EntryPointNotFoundException){return false;}
        finally{NativeLibrary.Free(module);}
    }
    internal const string DriverUrl="https://github.com/dokan-dev/dokany/releases/tag/v2.3.1.1000";
    static string ActiveError=>T("Сначала закрой Vodka и её лаунчер. Настройки открытого лаунчера могут перезаписать подключение.","Close Vodka and its launcher first. An open launcher can overwrite the integration settings.");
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
    byte[] Config(){
        if(!File.Exists(config)||new FileInfo(config).Length>4<<20)
           throw new IOException(T("Открой лаунчер Vodka, укажи игру и закрой лаунчер, чтобы он сохранил настройки.","Open the Vodka launcher, select the game, then close the launcher to save its settings."));
        return File.ReadAllBytes(config);
    }
    static int Bom(byte[] b)=>b.AsSpan().StartsWith(Encoding.UTF8.Preamble)?3:0;
    // Replace just paths.larpExe. Preserve the formatting and bytes of unrelated settings.
    static byte[] SelectRunner(byte[] original,string path){
        var skip=Bom(original);
        var r=new Utf8JsonReader(original.AsSpan(skip));
        bool paths=false;int start=-1,end=-1;
        while(r.Read()){
            if(r.TokenType!=JsonTokenType.PropertyName)continue;
            if(r.CurrentDepth==1)paths=r.ValueTextEquals("paths"u8);
            else if(r.CurrentDepth==2&&paths&&r.ValueTextEquals("larpExe"u8)){
                if(start>=0||!r.Read()||r.TokenType!=JsonTokenType.String)throw new InvalidDataException("Invalid paths.larpExe");
                start=skip+(int)r.TokenStartIndex;end=skip+(int)r.BytesConsumed;
            }
        }
        if(start<0)throw new InvalidDataException(T("В настройках лаунчера нет paths.larpExe.","This launcher has no paths.larpExe setting."));
        return [..original.AsSpan(0,start),..JsonSerializer.SerializeToUtf8Bytes(path),..original.AsSpan(end)];
    }
    Record? Receipt(){
        if(!File.Exists(receipt))return null;
        if(new FileInfo(receipt).Length>32768)throw new IOException("Invalid integration.json");
        var state=JsonSerializer.Deserialize<Record>(File.ReadAllBytes(receipt),Design.Json);
        if(state==null||state.Format!="VinylStudio/1"||!PointsTo(state.Previous,core)||
            !File.Exists(backup)||new FileInfo(backup).Length>4<<20||Digest(backup)!=state.Original)
            throw new InvalidDataException(T("Резервная копия или запись установки повреждена.","The installation receipt or backup is damaged."));
        return state;
    }
    public LinkStatus Check(){
        if(Home.Length==0)return new(LinkMode.None,"",T("Укажи папку с vodka.exe в настройках.","Choose a folder containing vodka.exe in Settings."));
        string build="";
        try{
            if(Installation.Inside(location.Game,Home)||!Path.IsPathFullyQualified(Home))throw new IOException(T("Выбери папку Vodka вне игры.","Choose a Vodka folder outside the game."));
            foreach(var p in new[]{config,core,folder,payload,backup,receipt,location.Game})Ordinary(p);
            var (id,built,expanded,native)=InspectCore();build=id;
            var raw=Config();
            var doc=JsonNode.Parse(raw.AsSpan(Bom(raw)));
            var paths=doc?["paths"];var chosen=paths?["larpExe"]?.GetValue<string>();
            var game=paths?["gameDir"]?.GetValue<string>();
            var mine=PointsTo(chosen,payload);
            if(!mine&&!PointsTo(chosen,core))throw new IOException(T("В Vodka выбрано другое ядро. Проверь «Настройки → Папки» в лаунчере.","Vodka uses another core. Check Settings → Folders in the launcher."));
            var record=Receipt();
            if(File.Exists(payload)&&(record==null||record.Host!=Digest(payload)))throw new IOException(T("В папке уже есть другой VinylHost.exe. Файл сохранён без изменений.","This folder contains a different VinylHost.exe. It was left untouched."));
            if(record==null&&(mine||File.Exists(backup)))throw new IOException(T("Обнаружена незавершённая установка. Проверь файлы интеграции.","Incomplete installation detected. Check the integration files."));
            if(!PointsTo(game,location.Game))return new(LinkMode.Invalid,id,T("В Vodka и редакторе выбраны разные папки Game.","The editor and Vodka use different game folders."),record!=null);
            if(File.Exists(Path.Combine(folder,"disabled"))||doc?["launch"]?["disableNativeMods"]?.GetValue<bool>()==true||Environment.GetEnvironmentVariable("LARP_NO_MODS")=="1")
                return new(LinkMode.Disabled,id,T("Проверь отключение модов в Vodka, LARP_NO_MODS и файл VinylStudio\\disabled.","Check the mods setting in Vodka, LARP_NO_MODS and VinylStudio\\disabled."),record!=null);
            if(built&&expanded&&!mine&&record==null)
                return new(LinkMode.BuiltIn,id,T("Загрузчик поддерживает отдельные карточки и замену штатных окрасок.","The built-in reader supports new cards and stock replacements."),Expanded:true);
            if(location.Companion&&!native&&record==null)
                throw new IOException(T("Выбери основную папку Vodka. Эта сборка не поддерживает дополнительный профиль SAMURAI.","Select the main Vodka folder. This build cannot manage the secondary SAMURAI profile."));
            if(!native&&Hosted.Value.Length<1024)throw new IOException(T("В редакторе отсутствует компонент VinylHost.","The editor is missing its VinylHost component."));
            bool driver=native||detectDriver();
            if(record!=null){
                if(!mine||!File.Exists(payload)||record.Host!=(native?LocalHash.Value:Known.Value)||!PointsTo(record.Game,location.Game))
                    return new(LinkMode.Repair,id,T("Подключение изменилось. Обнови его или верни исходное ядро.","The integration changed. Update it or restore the original core."),true,true,!driver,Native:native);
                if(!driver)return new(LinkMode.Driver,id,T("Установи Dokan 2 x64 и вернись в редактор.","Install Dokan 2 x64 and return to the editor."),true,false,true);
                return new(LinkMode.Connected,id,native?
                    T("Локальный загрузчик поддерживает отдельные карточки. Установка Dokan не требуется.","The local reader supports separate cards. No Dokan driver is required."):
                    T("Подключён VinylHost. Отдельные карточки и замена штатных окрасок доступны.","VinylHost is connected. New cards and stock replacements are available."),true,Expanded:true,Native:native);
            }
            if(built)return new(LinkMode.BuiltIn,id,
                T("Встроенный загрузчик поддерживает замену. Для отдельных карточек нажми «Установить».","The built-in reader supports replacements. Choose Install for separate cards."),CanInstall:true,NeedsDriver:!driver,Native:native);
            return new(LinkMode.Available,id,T("В этой сборке загрузчик Vinyl Studio не подключён.","Vinyl Studio is not connected to this build."),false,true,!driver);
        }catch(Exception e){return new(LinkMode.Invalid,build,e.GetBaseException().Message);}
    }
    static void Write(string path,byte[] content)=>Design.Atomic(path,s=>s.Write(content));
    static void CheckUnchanged(string path,byte[] original){
        if(!File.ReadAllBytes(path).AsSpan().SequenceEqual(original))throw new IOException(T("Настройки изменились. Повтори попытку.","The settings changed. Please retry."));
    }
    static byte[]? Saved(string path)=>File.Exists(path)?File.ReadAllBytes(path):null;
    static void Restore(string file,byte[]? data){
        if(data==null){File.Delete(file);return;}
        Write(file,data);
    }
    public void Change(bool remove){
        if(string.IsNullOrEmpty(Home))throw new IOException("Missing Vodka folder");
        RequireIdle();
        Ordinary(folder);
        if(Installation.Inside(location.Game,Home))throw new IOException("Invalid mods path");
        Directory.CreateDirectory(folder);
        var mutex=Path.Combine(folder,"integrate.lock");Ordinary(mutex);
        using var guard=new FileStream(mutex,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
        var status=Check();
        if(remove?!status.Managed:!status.CanInstall)throw new IOException(status.Info);
        if(!remove&&status.NeedsDriver)throw new IOException(T("Сначала установи Dokan 2 x64.","Install Dokan 2 x64 first."));
        var before=Config();
        var paths=JsonNode.Parse(before.AsSpan(Bom(before)))?["paths"];
        var prior=paths?["larpExe"]?.GetValue<string>()??"";
        var existing=Receipt();
        if(!PointsTo(prior,core)&&!PointsTo(prior,payload))throw new InvalidDataException("Unknown launcher target");
        var binaryBefore=Saved(payload);var stateBefore=Saved(receipt);var backupBefore=Saved(backup);
        var changed=false;
        try{
            if(remove){
                if(existing==null||backupBefore==null)throw new IOException("Missing integration backup");
                var original=Hash(before)==existing.Applied&&Hash(backupBefore)==existing.Original
                    ?backupBefore:SelectRunner(before,existing.Previous);
                CheckUnchanged(config,before);
                Write(config,original);changed=true;
                if(binaryBefore!=null&&Hash(binaryBefore)==existing.Host)File.Delete(payload);
                File.Delete(receipt);File.Delete(backup);
            }else{
                if(status.Native&&!Same(Digest(core),LocalFor!))throw new IOException("Vodka changed during install");
                var component=status.Native?Local.Value:Hosted.Value;
                var hash=status.Native?LocalHash.Value:Known.Value;
                var next=SelectRunner(before,payload);
                var record=new Record("VinylStudio/1",location.Game,existing?.Previous??prior,hash,existing?.Original??Hash(before),
                         existing?.Applied??Hash(next));
                if(existing==null)Write(backup,before);
                Write(payload,component);
                if(Digest(payload)!=hash)throw new IOException("VinylHost checksum mismatch");
                Write(receipt,JsonSerializer.SerializeToUtf8Bytes(record,Design.Json));
                CheckUnchanged(config,before);
                Write(config,next);changed=true;
                var linked=Check();
                if(!linked.Ready)throw new IOException(linked.Info);
            }
        }catch{
            if(changed)Write(config,before);
            Restore(payload,binaryBefore);Restore(receipt,stateBefore);Restore(backup,backupBefore);
            throw;
        }
    }
}
