using System.Security.Cryptography;
using System.Text;

namespace VinylStudio;

internal sealed partial class Integration
{
    sealed record LegacyRecord(string Format,string Game,string Previous,string Host,string Original,string Applied);
    // Only the old, verified Vinyl Studio integration is allowed to change
    // paths.larpExe. Copy every other byte from the user's current settings.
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
        if(start<0)throw new InvalidDataException("Missing paths.larpExe");
        return [..original.AsSpan(0,start),..JsonSerializer.SerializeToUtf8Bytes(path),..original.AsSpan(end)];
    }
    void ValidateLegacyHost(byte[] current,string host){
        var receipt=Read(InFolder("integration.json"),32768);
        var old=receipt==null?null:JsonSerializer.Deserialize<LegacyRecord>(receipt,Design.Json);
        var backup=Read(InFolder("launcher-config.before-vinyl.json"),MaxConfig);
        var original=backup==null?null:Settings(backup)["paths"];
        Ordinary(host);
        if(old?.Format!="VinylStudio/1"||!PointsTo(old.Game,location.Game)||!PointsTo(old.Previous,core)||
            backup==null||old.Original!=Hash(backup)||!PointsTo(original?["larpExe"]?.GetValue<string>(),core)||
            !PointsTo(original?["gameDir"]?.GetValue<string>(),location.Game)||
            (old.Applied!=Hash(current)&&old.Applied!=Hash(SelectRunner(backup,host)))||
            !File.Exists(host)||new FileInfo(host).Length>MaxPlugin)
            throw new InvalidDataException(T("Не удалось проверить прежнюю установку VinylHost. Настройки не изменены.","The previous VinylHost setup could not be verified. Settings were left untouched."));
        using var file=File.OpenRead(host);
        if(Convert.ToHexString(SHA256.HashData(file))!=old.Host)
            throw new InvalidDataException(T("VinylHost.exe отличается от установленного редактором. Проверь прежнюю установку.","VinylHost.exe differs from the installed copy. Check the previous installation."));
    }
    bool PrepareMigration(byte[]? current,string? chosen,Changes? changes){
        var host=Path.Combine(Home,"VinylHost.exe");
        var selected=string.IsNullOrWhiteSpace(chosen)?null:Path.GetFullPath(chosen,Home);
        bool hosted=location.IsVodka&&current!=null&&PointsTo(selected,host);
        if(selected!=null&&!hosted&&!PointsTo(selected,core))
            throw new IOException(T("В лаунчере выбрано другое ядро. Проверь путь к EXE.","Your launcher uses another runner. Check the EXE path."));
        void Backup(string name,byte[] content){
            var file=InFolder(name);
            var prior=Read(file,MaxConfig);
            if(prior!=null&&!prior.AsSpan().SequenceEqual(content))
                throw new IOException(T("Сохранилась другая резервная копия. Проверь файл ","A different backup already exists. Check ")+file);
            changes?.Set(file,prior,content);
        }
        if(hosted){
            ValidateLegacyHost(current!,host);
            Backup("launcher-config.before-native.json",current!);
        }
        // Old sets can contain obsolete registration data. Preserve their
        // source projects for a fresh export, never select one as native.txt.
        var active=InFolder("active.txt");
        var pointer=Read(active,64);
        var id=pointer==null?"":Encoding.UTF8.GetString(pointer.AsSpan(Bom(pointer))).Trim();
        bool migrateLibrary=id is not ("" or "off");
        if(migrateLibrary){
            if(!Design.IsId(id))
                throw new InvalidDataException(T("Не удалось определить прежний набор. Проверь active.txt.","Could not identify the legacy library. Check active.txt."));
            Backup("legacy-active.txt",pointer!);
            changes?.Set(active,pointer,"off"u8.ToArray());
        }
        if(hosted)changes?.Set(config,current,SelectRunner(current!,core));
        return hosted||migrateLibrary;
    }

    static byte[]? Read(string path,int limit){
        Ordinary(path);
        if(Directory.Exists(path))throw new IOException(T("Ожидался файл. Проверь ","Expected a file. Check ")+path);
        if(!File.Exists(path))return null;
        using var file=File.OpenRead(path);
        if(file.Length>limit)throw new IOException(T("Неожиданный размер файла ","Unexpected file size for ")+path);
        var bytes=new byte[(int)file.Length];file.ReadExactly(bytes);
        return bytes;
    }
    // A transaction contains only files owned by this installation. Never
    // overwrite a changed file during installation or while undoing a failure.
    internal sealed class Changes
    {
        sealed record Edit(string Path,byte[]? Before,byte[]? After);
        readonly List<Edit> edits=[];
        static bool Equal(byte[]? a,byte[]? b)=>a==null?b==null:b!=null&&a.AsSpan().SequenceEqual(b);
        internal void Set(string file,byte[]? before,byte[]? after){
            if(!Equal(before,after))edits.Add(new(file,before,after));
        }
        static void Change(string file,byte[]? before,byte[]? after){
            if(!Equal(Read(file,before?.Length??0),before))
                throw new IOException(T("Файл изменился. Повтори попытку. ","File changed. Please retry. ")+file);
            if(after==null){File.Delete(file);return;}
            if(before!=null){Design.Atomic(file,s=>s.Write(after));return;}
            var temp=file+"."+Design.NewId()+".tmp";
            try{
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stream.Write(after);stream.Flush(true);
                }
                File.Move(temp,file,false);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal void Commit(Action verify){
            int done=0;
            try{
                foreach(var e in edits){
                    Change(e.Path,e.Before,e.After);
                    done++;
                }
                verify();
            }catch(Exception error){
                var failures=new List<string>();
                while(done>0){
                    var e=edits[--done];
                    try{Change(e.Path,e.After,e.Before);}
                    catch(Exception failure){failures.Add(e.Path+" — "+failure.Message);}
                }
                if(failures.Count>0)throw new IOException(error.Message+"\n"+T("Не удалось восстановить ","Could not restore ")+string.Join("\n",failures));
                throw;
            }
        }
    }
}
