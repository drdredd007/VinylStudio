#if QA
namespace VinylStudio;
internal static class Smoke
{
    // CI only. Never start or load an installed title or launcher.
    internal static void Run(string root)
    {
        static void Check(bool ok,string note){if(!ok)throw new InvalidOperationException(note);}
        if(Environment.GetEnvironmentVariable("VINYL_TEST_DRIVER")=="1")Check(Integration.DriverAvailable(),"Editor cannot detect the installed Dokan driver");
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
        Check(Installation.FindVodka(game)=="","Unexpected launcher");
        Check(Installation.Check(game,"","en").Vodka=="","Editor-only mode");
        File.WriteAllBytes(Path.Combine(host,"vodka.exe"),[0x21]);
        Check(Installation.FindVodka(sandbox)==host,"Find adjacent launcher");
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
        // Synthetic headers only. These fixtures contain no instructions.
        var fake=new byte[4096];
        fake[0]=0x4d;fake[1]=0x5a;fake[60]=128;
        fake[128]=0x50;fake[129]=0x45;fake[132]=0x64;fake[133]=0x86;
        System.Text.Encoding.ASCII.GetBytes("VODKA-BUILD-ID:v0.7.7; LARP_NO_MODS").CopyTo(fake,512);
        var core=Path.Combine(host,"vodka.exe");
        var runner=Path.Combine(host,"VinylHost.exe");
        var configPath=Path.Combine(host,"launcher-config.json");
        var lib=Path.Combine(host,"mods","VinylStudio");
        var configData=System.Text.Encoding.UTF8.GetBytes("{  \"paths\":{ \"gameDir\":"+JsonSerializer.Serialize(game)+",\"larpExe\":"+JsonSerializer.Serialize(core)+"},\n \"other\":{\"larpExe\":\"kept\"}, \"unsupported\":[1,2.0], \"shader\":false }");
        File.WriteAllBytes(core,fake);
        File.WriteAllBytes(configPath,configData);
        var hasDriver=false;
        var link=new Integration(Installation.Check(game,host,"en"),()=>hasDriver);
        var initial=link.Check();
        Check(initial.Mode==LinkMode.Available&&initial.CanInstall&&initial.NeedsDriver,"Plain Vodka detection "+initial.Info);
        try{link.Change(false);throw new Exception("Allowed install without driver");}catch(IOException){}
        Check(configData.SequenceEqual(File.ReadAllBytes(configPath))&&!File.Exists(runner),"Failed preflight modified launcher");
        hasDriver=true;
        File.WriteAllText(runner,"user owned");
        Check(link.Check().Mode==LinkMode.Invalid,"Foreign payload conflict");
        try{link.Change(false);throw new Exception("Overwrote foreign runner");}catch(IOException){}
        Check(File.ReadAllText(runner)=="user owned","Foreign payload changed");File.Delete(runner);
        link.Change(false);
        var active=link.Check();
        Check(active.Mode==LinkMode.Connected&&active.Managed&&active.Ready,"Install "+active.Info);
        Check(File.ReadAllBytes(core).SequenceEqual(fake),"Stock core was modified");
        Check(File.ReadAllText(configPath).Contains("\"other\":{\"larpExe\":\"kept\"}"),"Unrelated path changed");
        File.WriteAllText(Path.Combine(lib,"my-file.txt"),"keep");
        hasDriver=false;Check(link.Check().Mode==LinkMode.Driver,"Missing driver not detected");hasDriver=true;
        File.WriteAllText(Path.Combine(lib,"disabled"),"off");
        Check(link.Check().Mode==LinkMode.Disabled,"Disabled library reported as active");File.Delete(Path.Combine(lib,"disabled"));
        link.Change(true);
        Check(configData.SequenceEqual(File.ReadAllBytes(configPath))&&!File.Exists(runner),"Restore exact config");
        link.Change(false);
        var expected=System.Text.Encoding.UTF8.GetString(configData).Replace("\"shader\":false","\"shader\":true");
        File.WriteAllText(configPath,File.ReadAllText(configPath).Replace("\"shader\":false","\"shader\":true"));
        File.Delete(runner);
        Check(link.Check().Mode==LinkMode.Repair,"Missing runner not detected");
        link.Change(false);
        Check(link.Check().Ready,"Repair failed");
        link.Change(true);
        Check(File.ReadAllText(configPath)==expected,"Uninstall reverted another launcher setting");
        Check(File.ReadAllText(Path.Combine(lib,"my-file.txt"))=="keep","User file changed");
        Array.Resize(ref fake,5000);
        System.Text.Encoding.ASCII.GetBytes("Invalid VinylStudio selection | VinylStudio mounted read-only library").CopyTo(fake,4070);
        File.WriteAllBytes(core,fake);hasDriver=false;
        Check(link.Check().Mode==LinkMode.BuiltIn&&!link.Check().Expanded&&link.Check().CanInstall,"Previous native reader");
        Array.Resize(ref fake,6000);
        System.Text.Encoding.ASCII.GetBytes("VinylStudio extended catalogue v2").CopyTo(fake,5120);
        File.WriteAllBytes(core,fake);
        Check(link.Check().Mode==LinkMode.BuiltIn&&link.Check().Expanded&&!link.Check().CanInstall,"Native reader with cards");
        // A private build may include a companion for a known core. Work only
        // inside this disposable folder and never execute either application.
        if(Environment.GetEnvironmentVariable("VINYL_FIXTURE_CORE") is {Length:>0} example){
            File.Copy(example,core,true);
            File.WriteAllBytes(configPath,configData);
            var prior=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(core));
            var status=link.Check();
            Check(status.CanInstall&&status.Native&&!status.NeedsDriver&&status.Ready&&!status.Expanded,"Native companion missing "+status.Info);
            link.Change(false);
            var managed=link.Check();
            Check(managed.Native&&managed.Managed&&managed.Expanded&&managed.Ready,"Native integration not ready "+managed.Info);
            Check(JsonDocument.Parse(File.ReadAllBytes(configPath)).RootElement.GetProperty("paths").GetProperty("larpExe").GetString()==runner,"Native path");
            Check(File.ReadAllBytes(runner).AsSpan().IndexOf("VinylStudio extended catalogue v2"u8)>=0,"Missing native v2 capability");
            Check(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(core)).SequenceEqual(prior),"Original binary altered");
            link.Change(true);
            Check(configData.SequenceEqual(File.ReadAllBytes(configPath))&&!File.Exists(runner),"Companion disconnect");
            string alt=Path.Combine(host,"CometCore");
            Directory.CreateDirectory(alt);
            string altConfig=Path.Combine(alt,"launcher-config.json");
            var altExe=Path.Combine(alt,"vodka.exe");
            File.Copy(example,altExe);
            File.WriteAllText(altConfig,JsonSerializer.Serialize(new{paths=new{larpExe=altExe,gameDir=game}}));
            var secondary=new Integration(Installation.Check(game,alt,"en"),()=>false);
            Check(secondary.Folder==lib&&secondary.Check().Native,"Companion sharing");
            link.Change(false);
            secondary.Change(false);
            Check(secondary.Check().Expanded&&link.Check().Expanded,"Independent profiles");
            secondary.Change(true);
            Check(!secondary.Check().Expanded&&link.Check().Expanded,"Independent disconnect");
            link.Change(true);
            Check(configData.SequenceEqual(File.ReadAllBytes(configPath))&&!File.Exists(runner),"Primary disconnect");
            File.WriteAllText(Path.Combine(root,"NATIVE-PASS"),"Install, disconnect, simultaneous main and secondary profiles.");
        }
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
}
#endif
