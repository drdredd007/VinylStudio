#if QA
namespace VinylStudio;
internal static class Smoke
{
    static void Check(bool ok,string note){if(!ok)throw new InvalidOperationException(note);}

    // CI only. Never start or load an installed title or launcher.
    internal static void Run(string root)
    {
        ImageChecks.Smoke(root).GetAwaiter().GetResult();
        GlowChecks.Smoke(root);
        UpdateChecks.Smoke(root).GetAwaiter().GetResult();
        var choice=new PartPaint("spoiler_02","spoiler",PartFinish.Solid,"#1A473B");
        var tuned=Design.Sample();tuned.Parts.Add(choice);
        var pathWithPart=Path.Combine(root,"Parts.vinyl");
        tuned.Save(pathWithPart);
        var savedPart=Design.Load(pathWithPart);
        Check(savedPart.Version==2&&savedPart.Parts.SequenceEqual([choice]),"Part finish was lost");
        var independent=tuned.Copy();independent.Parts.Clear();
        Check(tuned.Parts.Count==1,"Shared part list");
        independent.Save(pathWithPart);
        Check(Design.Load(pathWithPart).Version==1,"Stock project compatibility");
        foreach(PartPaint[] bad in new PartPaint[][]{
             [choice with{Id="../bad"}],[choice with{Group=""}],[choice with{Color="red"}],
             [choice with{Finish=(PartFinish)82}],[choice,choice with{Id="spoiler_01"}],
             [choice,choice with{Group="splitter"}]}){
            var invalidPart=tuned.Copy();
            invalidPart.Parts=[..bad];
            try{invalidPart.Validate();throw new InvalidOperationException("Accepted invalid part or duplicate group");}
            catch(InvalidDataException){}
        }
        // Old v2 and current v2 use the same receipt. Only the latter
        // contains the inventory entry, even for one separate design.
        static MemoryStream Story(bool indexed){
            var s=new MemoryStream();
            using var w=new BinaryWriter(s,System.Text.Encoding.ASCII,true);
            w.Write("COMETv1\0"u8);w.Write(3);w.Write(indexed?4:3);
            w.Write(20_022_508_672L);w.Write(new byte[32]);
            foreach(long at in new long[]{1,2,3,indexed?16_692_207_616L:0}){
                if(at==0)break;
                w.Write(at);w.Write(1);w.Write(new byte[33]);
            }
            w.Write(new byte[32]);w.Flush();s.Position=0;return s;
        }
        using(var old=Story(false))Check(!Studio.HasInventoryPatch(old),"Legacy story IDs");
        using(var fresh=Story(true)){
            Check(Studio.HasInventoryPatch(fresh),"Extended inventory");
            fresh.Position=0;fresh.SetLength(fresh.Length-1);
            Check(!Studio.HasInventoryPatch(fresh),"Truncated inventory");
        }
        var layer=new Decal{Width=12,Height=6};
        new LayerDrag(EditTool.Move,layer.Copy(),new(),new(),1).Apply(layer,new(),new(.25f,-.5f),false);
        Check(layer.X==75&&layer.Y==0,"Move in projected coordinates");
        new LayerDrag(EditTool.Rotate,layer.Copy(),new(0,-40),new(),-1).Apply(layer,new(40,0),new(),true);
        Check(layer.Angle==-90,"Mirror rotation");
        var scale=new LayerDrag(EditTool.Scale,layer.Copy(),new(40,0),new(),1);
        scale.Apply(layer,new(60,0),new(),false);
        Check(layer.Width==18&&layer.Height==9,"Uniform scale");
        scale.Apply(layer,new(4000,0),new(),false);
        Check(layer.Width==500&&layer.Height==250,"Scale bounds");
        Console.WriteLine("Layer move, mirror rotation and proportional scale passed.");
        Projection Lens(Camera view)=>new(view,new(-1,-2,0),new(2,4,1.4f),0,
            [new(new(-1,-2,0),Vector3.UnitZ,default),new(new(1,2,1.4f),Vector3.UnitZ,default)],930,602,48);
        var orbit=new Camera(46,-13,1.1f,.1f,-.05f);
        var lens=Lens(orbit);
        for(int i=0;i<36;i++){
            var rotated=Lens(orbit.Orbit(i*10/.46f,i*4));
            Check(rotated.Scale==lens.Scale&&rotated.InverseDistance==lens.InverseDistance&&
                rotated.Pivot==lens.Pivot&&rotated.Project(rotated.Target,out _)==lens.Pivot,"Orbit changed framing");
        }
        float Span(Projection lens,float distance){
            var p=lens.Target+lens.Eye*distance;
            return Vector2.Distance(lens.Project(p,out _),lens.Project(p+lens.Up,out _));
        }
        Check(Span(lens,1)>Span(lens,0)&&Span(lens,0)>Span(lens,-1),"Reversed perspective");
        var flat=Lens(Camera.Flat(0,0));
        Check(Math.Abs(Span(flat,1)-Span(flat,-1))<.001f,"Orthographic view distortion");
        var a=new Vector3(.9f,-1,0);var b=new Vector3(.9f,1,.25f);var c=new Vector3(.9f,.4f,1.15f);
        var triangle=new Tri(lens.Project(a,out float za),lens.Project(b,out float zb),
            lens.Project(c,out float zc),930,602);
        var sample=lens.Project(.2f*a+.3f*b+.5f*c,out var expectedDepth);
        Check(triangle.Inside(sample.X,sample.Y,out var u,out var v),"Projected decal missed");
        float z=za+u*(zb-za)+v*(zc-za);
        var weights=lens.Weights(u,v,z,zb,zc);
        Check(Math.Abs(z-expectedDepth)<.0001f&&Vector2.Distance(weights,new(.3f,.5f))<.0001f,"Perspective UV mismatch");
        var diff=lens.Project(b,out _)-lens.Project(a,out _);
        var basis=lens.Basis(Vector3.UnitY,Vector3.UnitZ,a,diff);
        Check(Vector2.Distance((2*basis.a+.25f*basis.b)*lens.Scale,diff)<.001f,"Projected drag drift");
        Console.WriteLine("Fixed orbit, depth, perspective-correct UVs, drag and orthographic presets passed.");
        string sandbox=Path.Combine(root,"Test folder — каталог");
        string game=Path.Combine(sandbox,"Game");
        string host=Path.Combine(sandbox,"Vodka");
        string settings=Path.Combine(root,"test.json");
        Directory.CreateDirectory(game); Directory.CreateDirectory(host);
        Check(Installation.Load(settings)==null,"No settings on first run");
        try{Installation.Check(game,"","ru");throw new Exception("Accepted incomplete directory");}
        catch(FileNotFoundException){}
        foreach(var name in Installation.Required) {
            var f=Path.Combine(game,name);
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllBytes(f,[0x21]);
        }
        Check(Installation.FindRunner(game)=="","Unexpected launcher");
        Check(Installation.Check(game,"","en").HostFolder=="","Editor-only mode");
        var tequilaCore=Path.Combine(sandbox,"Tequila","tequila.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(tequilaCore)!);
        File.WriteAllBytes(tequilaCore,[0x21]);
        Check(Installation.FindRunner(game)==tequilaCore,"Tequila folder not detected");
        File.Delete(tequilaCore);
        File.WriteAllBytes(Path.Combine(host,"vodka.exe"),[0x21]);
        Check(Installation.FindRunner(sandbox)==Path.Combine(host,"vodka.exe"),"Find adjacent launcher");
        foreach(var language in new[]{"en","ru"}){
            Ui.Language=language;
            var config=Installation.Check(sandbox,host,language);
            Check(config==Installation.Check("\""+game+"\"",host,language),"Direct and parent selections differ");
            config.Save(settings);
            Check(Installation.Load(settings)==config,"Settings were not remembered");
            var d=Design.Sample();var project=Path.Combine(root,"Apex 73 "+language+".vinyl");
            d.Save(project);
            var result=Design.Load(project);
            Check(JsonSerializer.Serialize(result)==JsonSerializer.Serialize(d),"Lost project data during round trip");
            Check(!Installation.Inside(game,project)&&Installation.Inside(game,Path.Combine(game,"x")),"Directory boundary");
        }
        var lib=CheckIntegration(root,game,host);
        var entries=CardRegistry.Read(lib);
        string firstId=Design.NewId();
        Check(entries.Reserve("sample",firstId)==0,"First reservation");
        entries.Save(lib);
        var recovered=CardRegistry.Read(lib);
        Check(recovered.Reserve("sample",firstId)==0,"Same ID on re-export");
        Check(recovered.Reserve("other",firstId)==1,"New model needs a different item");
        for(int n=2;n<CardRegistry.Limit;n++)Check(recovered.Reserve("sample",Design.NewId())==n,"Token already used");
        try{recovered.Reserve("sample",Design.NewId());throw new Exception("Card ID recycled");}catch(InvalidOperationException){}
        var invalid=new Studio.Library{Works=[new Studio.Item{Id=Design.NewId(),Code="sample",Token=0,Mid=Slot.Separate}]};
        try{CardRegistry.Read(lib,invalid);throw new Exception("Conflicting card assigned");}catch(InvalidDataException){}
        File.WriteAllText(settings,"{");
        Check(Installation.Load(settings)==null,"Corrupt configuration needs a new path prompt");
        Check(Directory.EnumerateFiles(game,"*",SearchOption.AllDirectories).All(f=>File.ReadAllBytes(f).SequenceEqual(new byte[]{0x21})),"Input was changed");
        File.WriteAllText(Path.Combine(root,"PASS"),"First-run selection, saved settings, editor-only mode, project round trips, install, repair and disconnect passed.");
    }

    static string CheckIntegration(string root,string game,string host)
    {
        // Synthetic x64 headers only. Treat the embedded ASI as data, never load it.
        static void Reject(Action operation,string reason){
            try{operation();}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){return;}
            throw new InvalidOperationException(reason);
        }
        static string Hash(byte[] bytes)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        static byte[] Core(string? label=null){
            var fake=new byte[1024];
            fake[0]=0x4d;fake[1]=0x5a;fake[60]=128;
            fake[128]=0x50;fake[129]=0x45;fake[132]=0x64;fake[133]=0x86;
            if(label!=null)System.Text.Encoding.ASCII.GetBytes("VODKA-BUILD-ID:"+label+";").CopyTo(fake,512);
            return fake;
        }
        var core=Path.Combine(host,"vodka.exe");
        var runner=Path.Combine(host,"VinylHost.exe");
        var configPath=Path.Combine(host,"launcher-config.json");
        var mods=Path.Combine(host,"mods");
        var lib=Path.Combine(mods,"VinylStudio");
        var asi=Path.Combine(mods,"VinylStudio.asi");
        var receipt=Path.Combine(lib,"integration.native.json");
        var backup=Path.Combine(lib,"launcher-config.before-native.json");
        var active=Path.Combine(lib,"active.txt");
        var legacy=Path.Combine(lib,"legacy-active.txt");
        var native=Path.Combine(lib,"native.txt");
        var previous=Path.Combine(lib,"previous.txt");
        var disabled=Path.Combine(lib,"disabled");
        var busy=Path.Combine(lib,"editing.lock");
        byte[] Config(string path,bool shader=false,bool off=false,string priority="")=>[..System.Text.Encoding.UTF8.Preamble,
            ..System.Text.Encoding.UTF8.GetBytes("{  \"paths\":{ \"gameDir\":"+JsonSerializer.Serialize(game)+
              ",\"modsDir\":"+JsonSerializer.Serialize(priority)+",\"larpExe\":"+JsonSerializer.Serialize(path)+
              "},\n \"other\":{\"larpExe\":\"kept\"}, \"unsupported\":[1,2.0], \"shader\":"+JsonSerializer.Serialize(shader)+
              ",\"launch\":{\"disableNativeMods\":"+JsonSerializer.Serialize(off)+"} }")];
        // Generic runners have no obligation to ship Vodka's GUI or config.
        var generic=Path.Combine(root,"Larp");
        Directory.CreateDirectory(generic);
        var larp=Path.Combine(generic,"larp.exe");
        var fork=Path.Combine(generic,"Моя сборка-launcher.exe");
        var customConfig=Path.Combine(generic,"launcher-config.json");
        var alternativeAsi=Path.Combine(generic,"mods","VinylStudio.asi");
        var profile=Path.Combine(root,"fork.json");
        var sample=Core();
        File.WriteAllBytes(larp,sample);
        var plain=Installation.Check(game,generic,"en");
        Check(plain.RunnerPath==larp&&plain==Installation.Check(game,larp,"en"),"Wrong Larp runner");
        var nativeLink=new Integration(plain);
        nativeLink.Change(false);
        Check(nativeLink.Check().Ready&&File.Exists(alternativeAsi)&&!File.Exists(customConfig),"Larp without a config");
        nativeLink.Change(true);
        File.WriteAllBytes(fork,sample);
        File.WriteAllBytes(Path.Combine(generic,"vodka.exe"),sample);
        Reject(()=>Installation.Check(game,generic,"en"),"Guessed among runners");
        File.Delete(larp); File.Delete(Path.Combine(generic,"vodka.exe"));
        Reject(()=>Installation.Check(game,generic,"en"),"Auto-selected an unknown executable");
        var selected=Installation.Check(game,fork,"ru");
        selected.Save(profile);
        var restored=Installation.Load(profile)!;
        Check(restored==selected&&Installation.Check(game,restored.RunnerPath,"ru")==selected,"Lost the fork on restart");
        Check(selected.ModRoot==Path.Combine(generic,"mods"),"Incorrect mods folder for a fork");
        var other=new Integration(restored);
        other.Change(false);
        Check(other.Check().Ready&&!File.Exists(customConfig)&&File.ReadAllBytes(fork).SequenceEqual(sample),"Changed fork files");
        File.WriteAllBytes(customConfig,Config(fork,off:true));
        Check(other.Check().Mode==LinkMode.Disabled,"A fork ignored disableNativeMods");
        File.WriteAllBytes(customConfig,Config(core));
        Check(other.Check().Mode==LinkMode.Invalid,"A fork ignored another runner");
        var wrongGame=JsonSerializer.SerializeToUtf8Bytes(new{paths=new{gameDir=root}});
        File.WriteAllBytes(customConfig,wrongGame);
        Check(other.Check().Mode==LinkMode.Invalid,"A fork ignored mismatched game roots");
        File.WriteAllText(customConfig,"{}");
        Check(other.Check().Ready,"Required optional launcher settings");
        other.Change(true);
        Check(!File.Exists(alternativeAsi)&&File.ReadAllText(customConfig)=="{}","Failed to unlink a fork cleanly");
        Reject(()=>Installation.Check(game,Path.Combine(game,"game_scarlett_master.exe"),"ru"),"Selected the game as runner");
        File.WriteAllBytes(Path.Combine(generic,"vodka-launcher.exe"),sample);
        Reject(()=>Installation.Check(game,Path.Combine(generic,"vodka-launcher.exe"),"en"),"Accepted GUI instead of core");
        File.WriteAllText(profile,"""{"game":"a","vodka":"b","language":"ru","runnerName":"../other.exe"}""");
        Check(Installation.Load(profile)==null,"Runner escaped the configured folder");
        Console.WriteLine("Larp folder, explicit fork EXE, optional config, mismatches and profile reload passed.");
        var tequila=Path.Combine(Path.GetDirectoryName(game)!,"Tequila");
        var child=Path.Combine(tequila,"native");
        var engine=Path.Combine(child,"tequila_native.dll");
        var outer=Path.Combine(tequila,"tequila.exe");
        var tqConfig=Path.Combine(tequila,"launcher-config.json");
        var tqMods=Path.Combine(tequila,"mods");
        var innerMods=Path.Combine(child,"mods");
        Directory.CreateDirectory(child);
        File.WriteAllBytes(outer,sample);
        Check(Installation.FindRunner(game)=="","Silently switched runners when both exist");
        var where=Installation.Check(game,tequila,"en");
        Check(where.IsTequila&&where.RunnerPath==outer&&where==Installation.Check(game,outer,"en"),"Wrong Tequila runner");
        where.Save(profile);
        Check(Installation.Load(profile)==where,"Lost Tequila selection on restart");
        var adapter=new Integration(where);
        Reject(()=>adapter.Change(false),"Installed without Tequila Native");
        File.WriteAllBytes(engine,sample);
        Reject(()=>adapter.Change(false),"Installed against an EXE instead of a native DLL");
        var module=Core(); module[151]=0x20;
        File.WriteAllBytes(engine,module);
        foreach(var invalid in new[]{Path.Combine(tequila,"tequila-launcher.exe"),
            Path.Combine(child,"tequila-native.exe"),Path.Combine(child,"tequila.exe")}){
            File.WriteAllBytes(invalid,sample);
            Reject(()=>Installation.Check(game,invalid,"ru"),"Accepted Tequila GUI, helper or generated title");
        }
        var clean=JsonSerializer.SerializeToUtf8Bytes(new{paths=new{gameDir=game,larpExe=outer},launch=new{engine="native"}});
        File.WriteAllBytes(tqConfig,clean);
        Directory.CreateDirectory(innerMods);
        foreach(var conflict in new[]{Path.Combine(tqMods,"all-off.txt"),Path.Combine(innerMods,"all-off.txt"),
            Path.Combine(innerMods,"VinylStudio.asi"),Path.Combine(tqMods,"disabled","VinylStudio.asi"),
            Path.Combine(innerMods,".disabled","VinylStudio.asi"),
            Path.Combine(tqMods,"rpf","data.rpf"),Path.Combine(innerMods,"rpf",Installation.Required[^1])}){
            Directory.CreateDirectory(Path.GetDirectoryName(conflict)!);
            File.WriteAllText(conflict,"keep");
            Reject(()=>adapter.Change(false),"Ignored disabled or duplicate Tequila mod");
            Check(File.ReadAllText(conflict)=="keep","Changed another mod");
            File.Delete(conflict);
        }
        adapter.Change(false);
        var pluginPath=Path.Combine(tqMods,"VinylStudio.asi");
        Check(adapter.Check().Ready&&File.Exists(pluginPath)&&!Directory.Exists(mods),"Wrong mod directory");
        adapter.Change(true);
        Check(!File.Exists(pluginPath)&&File.ReadAllBytes(tqConfig).SequenceEqual(clean)
            &&File.ReadAllBytes(engine).SequenceEqual(module)&&File.ReadAllBytes(outer).SequenceEqual(sample),"Tequila files changed");
        Console.WriteLine("Tequila selection, split host, mod conflicts, installation and removal passed.");
        var stock=Config(core);
        File.WriteAllBytes(configPath,stock);
        File.WriteAllBytes(core,Core());
        var link=new Integration(Installation.Check(game,host,"en"));
        var x86=Core();x86[132]=0x4c;x86[133]=0x01;
        var dll=Core();dll[151]=0x20;
        foreach(var bad in new[]{Array.Empty<byte>(),new byte[1024],x86,dll}){
            File.WriteAllBytes(core,bad);
            Check(link.Check().Mode==LinkMode.Invalid,"Non-x64 executable accepted");
            Reject(()=>link.Change(false),"Installed against an invalid executable");
            Check(!Directory.Exists(mods),"Invalid installation was modified");
        }
        foreach(var label in new[]{"v0.7.2-local-uw-map1794-gym-vinyl","v0.7.20","v0.8.1","da4549a76632-20261219050901","dev"}){
            File.WriteAllBytes(core,Core(label));
            Check(link.Check().CanInstall,"Build stamp restricted installation: "+label);
        }
        var fake=Core();
        File.WriteAllBytes(core,fake);
        var initial=link.Check();
        Check(initial.Mode==LinkMode.Available&&initial.CanInstall&&initial.Native&&!initial.Migration,"Plain Vodka detection "+initial.Info);
        Directory.CreateDirectory(lib);
        File.WriteAllText(asi,"user owned");
        Reject(()=>link.Change(false),"Overwrote foreign ASI");
        Check(File.ReadAllText(asi)=="user owned","Foreign plugin changed");File.Delete(asi);
        File.WriteAllText(busy,"occupied");
        Reject(()=>link.Change(false),"Ignored an active export");
        Check(File.ReadAllText(busy)=="occupied","Export lock was changed");File.Delete(busy);
        var priority=Path.Combine(root,"other-mods");Directory.CreateDirectory(priority);
        File.WriteAllText(Path.Combine(priority,"VinylStudio.asi"),"other");
        File.WriteAllBytes(configPath,Config(core,priority:priority));
        Check(link.Check().Mode==LinkMode.Invalid,"Ignored a higher-priority ASI");
        File.WriteAllBytes(configPath,Config(core,off:true));
        Check(link.Check().Mode==LinkMode.Disabled,"Disabled native mods reported as active");
        File.WriteAllBytes(configPath,stock);

        // A clean install, repair and disconnect must work even when the
        // config cannot be replaced. The plugin and receipt are the only writes.
        using(var lease=File.Open(configPath,FileMode.Open,FileAccess.Read,FileShare.Read)){
            link.Change(false);
            var installed=link.Check();
            Check(installed.Managed&&installed.Ready&&installed.Expanded&&installed.Native,"Install "+installed.Info);
            File.WriteAllBytes(core,Core("some-future-build"));
            Check(link.Check().Ready,"A launcher update invalidated the installed ASI");
            File.WriteAllBytes(core,fake);
            using var embedded=typeof(Integration).Assembly.GetManifestResourceStream("VinylStudio.asi")!;
            Check(System.Security.Cryptography.SHA256.HashData(embedded).SequenceEqual(
                System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(asi))),"Plugin differs from the embedded resource");
            Check(File.Exists(receipt)&&!File.Exists(runner)&&!File.Exists(backup)&&!File.Exists(active)&&!File.Exists(native),"Unexpected installer side effects");
            File.WriteAllText(disabled,"");
            Check(link.Check().Mode==LinkMode.Disabled&&link.Check().Managed,"Disabled library reported as active");
            File.Delete(disabled);
            File.WriteAllText(asi,"modified");
            Reject(()=>link.Change(true),"Removed a modified ASI");
            Reject(()=>link.Change(false),"Replaced a modified ASI");
            Check(File.ReadAllText(asi)=="modified","Modified ASI not preserved");File.Delete(asi);
            Check(link.Check().Mode==LinkMode.Repair,"Missing ASI not detected");
            link.Change(false);
            Check(link.Check().Ready,"Repair failed");
            File.WriteAllText(native,"off");
            link.Change(true);
            Check(!File.Exists(asi)&&!File.Exists(receipt)&&File.ReadAllText(native)=="off","Disconnect touched the library");File.Delete(native);
        }
        Check(File.ReadAllBytes(configPath).SequenceEqual(stock)&&File.ReadAllBytes(core).SequenceEqual(fake),"Stock config or executable changed");

        var alt=Path.Combine(host,"CometCore");
        Directory.CreateDirectory(alt);
        var altExe=Path.Combine(alt,"vodka.exe");
        var altConfig=Path.Combine(alt,"launcher-config.json");
        var altData=Config(altExe,priority:mods);
        File.WriteAllBytes(altExe,fake);File.WriteAllBytes(altConfig,altData);
        var secondary=new Integration(Installation.Check(game,alt,"en"));
        Check(secondary.Check().Mode==LinkMode.Disabled&&!secondary.Check().CanInstall,"CometCore offered native installation");
        Reject(()=>secondary.Change(false),"Installed in CometCore");

        // Legacy migration with an unrelated launcher change after installation.
        // Lock the plugin to fail after the config and pointer have changed.
        link.Change(false);
        File.WriteAllText(asi,"old plugin");
        var stale=JsonSerializer.SerializeToUtf8Bytes(new{format="VinylStudio.ASI/1",plugin=Hash(File.ReadAllBytes(asi))});
        File.WriteAllBytes(receipt,stale);
        Check(link.Check().Mode==LinkMode.Repair,"Outdated plugin not detected");
        var current=Config(runner,true);
        var oldConfig=Path.Combine(lib,"launcher-config.before-vinyl.json");
        var oldReceipt=Path.Combine(lib,"integration.json");
        File.WriteAllBytes(configPath,current);
        File.WriteAllText(runner,"old host");
        var proof=JsonSerializer.SerializeToUtf8Bytes(new{format="VinylStudio/1",game,previous=core,
            host=Hash(File.ReadAllBytes(runner)),original=Hash(stock),applied=Hash(Config(runner))});
        File.WriteAllBytes(oldReceipt,proof);
        File.WriteAllText(oldConfig,"invalid");
        Reject(()=>link.Change(false),"Accepted an invalid legacy backup");
        File.WriteAllBytes(oldConfig,stock);
        var generation=Design.NewId();
        File.WriteAllText(active,generation);File.WriteAllText(previous,"off");
        var source=Path.Combine(lib,"sets",generation,"projects",Design.NewId()+".vinyl");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllText(source,"keep");
        var migration=link.Check();
        Check(migration.Migration&&migration.CanInstall&&!migration.Ready,"Migration "+migration.Info);
        using(var lease=File.Open(asi,FileMode.Open,FileAccess.Read,FileShare.Read)){
            Reject(()=>link.Change(false),"Replaced a locked ASI");
            Check(File.ReadAllBytes(configPath).SequenceEqual(current)&&File.ReadAllText(active)==generation&&
                File.ReadAllBytes(receipt).SequenceEqual(stale)&&!File.Exists(backup)&&!File.Exists(legacy),"Migration rollback failed");
        }
        link.Change(false);
        Check(link.Check().Ready&&File.ReadAllBytes(configPath).SequenceEqual(Config(core,true))&&
            File.ReadAllBytes(backup).SequenceEqual(current),"Selective settings restore failed");
        Check(File.ReadAllText(active)=="off"&&File.ReadAllText(legacy)==generation&&!File.Exists(native)&&
            File.ReadAllText(source)=="keep"&&File.ReadAllText(previous)=="off","Legacy set activated or project lost");
        Check(File.ReadAllBytes(oldConfig).SequenceEqual(stock)&&File.ReadAllBytes(oldReceipt).SequenceEqual(proof)&&
            File.ReadAllText(runner)=="old host","Legacy files changed");
        Reject(()=>secondary.Change(true),"CometCore disconnected the main profile");
        Check(link.Check().Ready&&!Directory.Exists(Path.Combine(alt,"mods"))&&File.ReadAllBytes(altConfig).SequenceEqual(altData),"CometCore changed");
        link.Change(true);
        Check(!File.Exists(asi)&&File.ReadAllText(legacy)==generation&&File.ReadAllBytes(configPath).SequenceEqual(Config(core,true)),"Disconnect reactivated the legacy loader");
        link.Change(false);
        Check(link.Check().Ready&&File.ReadAllBytes(backup).SequenceEqual(current),"Reinstall changed the backup");
        link.Change(true);
        Check(File.ReadAllBytes(core).SequenceEqual(fake)&&!File.Exists(busy)&&!File.Exists(Path.Combine(lib,"integrate.lock")),"Core changed or locks left behind");
        File.WriteAllText(Path.Combine(root,"NATIVE-PASS"),"Larp, custom runner, optional config, ASI install and update, conflicts, migration, rollback and CometCore isolation passed.");
        return lib;
    }
}
#endif
