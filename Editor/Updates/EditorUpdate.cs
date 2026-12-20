using System.Diagnostics;

namespace VinylStudio;

// A new private folder inside the portable installation keeps all replacements
// on one filesystem. The verified backup doubles as the out-of-process worker.
internal sealed class EditorUpdate
{
    const string Prefix="VinylStudio-backup-";
    internal string Root {get;}
    internal string Folder {get;}
    internal string Previous=>Path.Combine(Folder,"previous");
    internal string Next=>Path.Combine(Folder,"next");
    internal string Archive=>Path.Combine(Folder,"package.zip");
    internal string Id {get;}
    internal EditorUpdate(string root,string? id=null)
    {
        Root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Id=id??Guid.NewGuid().ToString("N");
        if(!Guid.TryParseExact(Id,"N",out _))throw new InvalidDataException();
        Folder=Path.Combine(Root,Prefix+Id);
    }
    internal void Create()
    {
        EditorPackage.Ordinary(Root);
        EditorPackage.Ordinary(Folder);
        if(Path.Exists(Folder))throw new IOException(Folder);
        Directory.CreateDirectory(Folder);
    }
    internal (string before,string after) Prepare(EditorRelease release,CancellationToken cancel)
    {
        var current=new EditorPackage(Root,cancel);
        if(!release.IsNewerThan(current.Build))throw new InvalidOperationException(T("Эта версия уже установлена.","This version is already installed."));
        var next=EditorPackage.Unpack(Archive,Next,release,cancel);
        File.Delete(Archive);
        current.CheckDestinations(next);
        current.CopyTo(Previous,cancel);
        return (current.Fingerprint,next.Fingerprint);
    }

    // Only remove files our staging routine can create. Leave unexpected files in place.
    static void ClearPayload(string dir)
    {
        if(!Directory.Exists(dir))return;
        EditorPackage.Ordinary(dir);
        foreach(string sub in new[]{"Docs",""}){
            string path=Path.Combine(dir,sub);
            if(!Directory.Exists(path))continue;
            EditorPackage.Ordinary(path);
            foreach(string file in Directory.EnumerateFiles(path)){
                var name=Path.GetRelativePath(dir,file).Replace('\\','/');
                if(name==EditorPackage.Manifest||EditorPackage.OwnedName(name))File.Delete(file);
            }
            if(!Directory.EnumerateFileSystemEntries(path).Any())Directory.Delete(path);
        }
    }
    internal void Cleanup(bool keepBackup)
    {
        try{
            EditorPackage.Ordinary(Folder);
            File.Delete(Archive);
            ClearPayload(Next);
            if(!keepBackup)ClearPayload(Previous);
            if(!Directory.EnumerateFileSystemEntries(Folder).Any())Directory.Delete(Folder);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }

    // Windows may keep the executable mapped briefly even after the process has exited.
    // Retry only transient file access errors, never validation failures or the launch.
    internal static void WhenWritable(Action change)
    {
        var elapsed=Stopwatch.StartNew();
        int delay=50;
        while(true){
            try{change();return;}
            catch(Exception e) when(e is IOException or UnauthorizedAccessException &&
                (e.HResult&0xffff) is 5 or 32 or 33 or 1224 && elapsed.ElapsedMilliseconds<8000){
                Thread.Sleep(delay);
                delay=Math.Min(delay*2,500);
            }
        }
    }

    internal void Apply(string before,string after,Action restart)
    {
        EditorPackage.Ordinary(Folder);
        var original=new EditorPackage(Root,expected:before);
        var backup=new EditorPackage(Previous,expected:before);
        var next=new EditorPackage(Next,expected:after);
        if(!new EditorRelease(Version.Parse(next.Build),0,null).IsNewerThan(original.Build))throw new InvalidDataException();
        original.CheckDestinations(next);
        var changed=new Stack<string>();
        var paths=original.Files.Keys.Union(next.Files.Keys,StringComparer.OrdinalIgnoreCase)
            .OrderBy(name=>name==EditorPackage.Manifest);
        try{
            foreach(var name in paths){
                original.Files.TryGetValue(name,out var oldHash);
                next.Files.TryGetValue(name,out var newHash);
                if(oldHash==newHash)continue;
                var file=original.FilePath(name);
                var dir=Path.GetDirectoryName(file)!;
                EditorPackage.Ordinary(dir);
                Directory.CreateDirectory(dir);
                WhenWritable(()=>{
                    if(oldHash==null){File.Move(next.FilePath(name),file);return;}
                    if(EditorPackage.Hash(file)!=oldHash)throw new IOException(name);
                    if(newHash==null)File.Delete(file);
                    else File.Replace(next.FilePath(name),file,null);
                });
                changed.Push(name);
            }
            _=new EditorPackage(Root,expected:after);
            restart();
        }catch(Exception failure){
            var errors=new List<string>();
            foreach(var name in changed){
                try{
                    var file=original.FilePath(name);
                    EditorPackage.Ordinary(Path.GetDirectoryName(file)!);
                    EditorPackage.Ordinary(file);
                    if(!original.Files.ContainsKey(name)){
                        WhenWritable(()=>{
                            if(EditorPackage.Hash(file)!=next.Files[name])throw new IOException(name);
                            File.Delete(file);
                        });
                    }else{
                        var temp=Path.Combine(Folder,Path.GetRandomFileName());
                        File.Copy(backup.FilePath(name),temp);
                        try{WhenWritable(()=>File.Move(temp,file,true));}finally{File.Delete(temp);}
                    }
                }catch(Exception e){errors.Add($"{name} (0x{e.HResult:X8})");}
            }
            if(errors.Count!=0)throw new IOException(T("Не удалось вернуть файлы. ","Could not restore files. ")+string.Join(", ",errors),failure);
            _=new EditorPackage(Root,expected:before);
            throw;
        }
    }

    static string Signal(string id,string phase)=>@"Local\VinylStudio."+id+"."+phase;
    static Process Launch(string dir,params string[] args)
    {
        var info=new ProcessStartInfo(Path.Combine(dir,EditorPackage.Exe)){UseShellExecute=false,WorkingDirectory=dir};
        foreach(var arg in args)if(arg.Length!=0)info.ArgumentList.Add(arg);
        return Process.Start(info)??throw new IOException(T("Не удалось запустить редактор.","Could not start the editor."));
    }
    static bool Wait(EventWaitHandle signal,Process child,int? seconds=null)
    {
        var watch=Stopwatch.StartNew();
        while(seconds==null||watch.Elapsed.TotalSeconds<seconds.Value){
            if(signal.WaitOne(250))return true;
            if(child.HasExited)return signal.WaitOne(0);
        }
        return false;
    }

    internal void HandOff((string before,string after) hashes,string? project)
    {
        using var prepared=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(Id,"ready"));
        using var commit=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(Id,"commit"));
        using var worker=Launch(Previous,"--apply-update",Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
            hashes.before,hashes.after,Ui.Language,project??"");
        if(!Wait(prepared,worker,60))
            throw new IOException(T("Не удалось подготовить перезапуск. Текущая версия сохранена.","Could not prepare the restart. Your current version was kept."));
        commit.Set();
    }

    // A worker can only update the live parent that started it, in this specific
    // portable folder. No destination path or command is supplied on the command line.
    internal static int RunWorker(string[] args)
    {
        try{
            var here=new DirectoryInfo(AppContext.BaseDirectory);
            if(args.Length is not (5 or 6)||here.Name!="previous"||here.Parent?.Parent==null||
                !here.Parent.Name.StartsWith(Prefix,StringComparison.Ordinal))return 2;
            var job=new EditorUpdate(here.Parent.Parent.FullName,here.Parent.Name[Prefix.Length..]);
            Ui.Language=args[4]=="ru"?"ru":"en";
            using var parent=Process.GetProcessById(int.Parse(args[1],CultureInfo.InvariantCulture));
            if(!string.Equals(parent.MainModule?.FileName,Path.Combine(job.Root,EditorPackage.Exe),StringComparison.OrdinalIgnoreCase))return 2;
            using var prepared=EventWaitHandle.OpenExisting(Signal(job.Id,"ready"));
            using var commit=EventWaitHandle.OpenExisting(Signal(job.Id,"commit"));
            _=new EditorPackage(job.Previous,expected:args[2]);
            _=new EditorPackage(job.Next,expected:args[3]);
            prepared.Set();
            if(!commit.WaitOne(TimeSpan.FromSeconds(60))||!parent.WaitForExit(60000))return 3;
            var project=args.Length==6&&Path.IsPathFullyQualified(args[5])&&args[5].EndsWith(".vinyl",StringComparison.OrdinalIgnoreCase)&&File.Exists(args[5])?args[5]:"";
            return job.Finish(args[2],args[3],project);
        }catch(Exception){return 2;}
    }

    int Finish(string before,string after,string project)
    {
        try{
            using var gate=new Mutex(true,Signal(before,"install"),out bool acquired);
            if(!acquired)throw new IOException(T("Другое обновление уже запущено.","Another update is already running."));
            Apply(before,after,()=>{
                using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(Id,"started"));
                using var editor=Launch(Root,"--after-update",Id,project);
                // The first catalogue read can be slow. Only an explicit ready signal
                // confirms launch. Never restore files under a running editor.
                if(!Wait(ready,editor))
                    throw new IOException(T("Новая версия завершилась при запуске.","The new version exited during startup."));
            });
            return 0;
        }catch(Exception e){
            var restored=false;
            try{_=new EditorPackage(Root,expected:before);restored=true;}catch(Exception){}
            var note=restored?T("Сохранена предыдущая версия.","The previous version was kept."):
                T("Проверь резервную копию перед запуском.","Check the backup before restarting.");
            string message=note+"\n"+e.Message+"\n"+Previous;
#if QA
            File.WriteAllText(Path.Combine(Folder,"rollback.txt"),message);
#else
            MessageBox.Show(message,"Vinyl Studio",MessageBoxButton.OK,MessageBoxImage.Warning);
#endif
            if(restored)Launch(Root,project).Dispose();
            return 1;
        }finally{Cleanup(true);}
    }

    internal static EventWaitHandle? StartupSignal(string[] args)
    {
        if(args.Length<2||args[0]!="--after-update"||!Guid.TryParseExact(args[1],"N",out _))return null;
        EventWaitHandle.TryOpenExisting(Signal(args[1],"started"),out var signal);
        return signal;
    }
}
