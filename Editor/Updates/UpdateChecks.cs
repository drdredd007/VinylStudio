#if QA
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
namespace VinylStudio;

// Exercises the real GitHub response parser, the download and the cross-process
// handoff with local fixtures. These entry points are absent from the shipped app.
internal static class UpdateChecks
{
    static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
    sealed class Fixture(EditorRelease release,byte[] archive):HttpMessageHandler
    {
        internal string? OverrideChecksum;
        internal bool RedirectAway;
        internal bool Draft;
        internal bool Preview;
        internal string Name=release.Archive;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            string url=request.RequestUri!.AbsoluteUri;
            Check(request.Method==HttpMethod.Get&&request.Headers.Authorization==null,"Update request");
            var checksum=Encoding.ASCII.GetBytes((OverrideChecksum??release.Digest)+"  "+release.Archive+"\n");
            if(url==ReleaseFeed.Endpoint)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new {
                    tag_name=release.Tag,draft=Draft,prerelease=Preview,assets=new[]{
                        new {name=Name,browser_download_url=release.Download,size=archive.Length,state="uploaded",digest="sha256:"+release.Digest},
                        new {name=Name+".sha256",browser_download_url=release.Download+".sha256",size=checksum.Length,state="uploaded",digest=""}
                    }
                }))
            });
            if(url==release.Download)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect){
                Headers={Location=new Uri(RedirectAway?"https://example.invalid/zip":"https://release-assets.githubusercontent.com/zip")}
            });
            Check(url==release.Download+".sha256"||url=="https://release-assets.githubusercontent.com/zip","Unexpected download host");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(url.EndsWith(".sha256")?checksum:archive)});
        }
    }

    static async Task Reject(Func<Task> action,string reason)
    {
        try{await action();}
        catch(InvalidDataException){return;}
        throw new InvalidOperationException("Accepted "+reason);
    }
    static EditorRelease Package(Version v,byte[] bytes)=>new(v,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes)));
    internal static async Task Smoke(string dir)
    {
        byte[] zip=[1,3,7];
        var release=Package(new Version(1,2,10),zip);
        Check(release.IsNewerThan("1.2.9")&&release.IsNewerThan("1.2.10-dev+123")&&
              !release.IsNewerThan("1.2.10")&&!release.IsNewerThan("1.3.0-dev"),"Numeric version ordering");
        var fixture=new Fixture(release,zip);
        using var client=new HttpClient(fixture);
        var feed=new ReleaseFeed(client);
        var info=await feed.Latest(default);
        Check(info==release,"Release parsed");
        fixture.Draft=true;await Reject(()=>feed.Latest(default),"draft");fixture.Draft=false;
        fixture.Preview=true;await Reject(()=>feed.Latest(default),"prerelease");fixture.Preview=false;
        fixture.Name="source.zip";await Reject(()=>feed.Latest(default),"wrong package");fixture.Name=release.Archive;
        Task Download()=>feed.Download(release,Path.Combine(dir,Guid.NewGuid().ToString("N")+".zip"),null,default);
        fixture.RedirectAway=true;await Reject(Download,"foreign redirect");fixture.RedirectAway=false;
        fixture.OverrideChecksum=new string('a',64);await Reject(Download,"digest mismatch");fixture.OverrideChecksum=null;
        zip[0]=0;await Reject(Download,"corrupt archive");
        await Reject(()=>feed.Download(release with{Bytes=4},Path.Combine(dir,"short.zip"),null,default),"truncated download");
        foreach(var name in new[]{"../bad.dll","Docs/../bad.dll","Projects/file.vinyl","settings.local.json","mods/VinylStudio.asi",
            @"..\bad.dll","C:/bad.dll","con.dll","README.md:extra","unexpected.exe","Cache/test.dll"}){
            Check(!EditorPackage.OwnedName(name),"Unexpected package ownership "+name);
        }
        var bad=Path.Combine(dir,"invalid.zip");
        using(var z=ZipFile.Open(bad,ZipArchiveMode.Create)){
            using var stream=z.CreateEntry("VinylStudio/../escape.dll").Open();
            stream.WriteByte(3);
        }
        await Reject(()=>Task.Run(()=>EditorPackage.Unpack(bad,Path.Combine(dir,"invalid"),release,default)),"invalid ZIP path");
        Check(!File.Exists(Path.Combine(dir,"escape.dll")),"Archive escaped its folder");
        // Simulate the short lock left by a terminating editor during rollback.
        var live=Path.Combine(dir,"locked.exe");
        var backup=Path.Combine(dir,"restore.tmp");
        File.WriteAllText(live,"new");
        File.WriteAllText(backup,"old");
        int attempts=0;
        using(var reader=File.OpenRead(live)){
            EditorUpdate.WhenWritable(()=>{
                attempts++;
                try{File.Move(backup,live,true);}
                finally{reader.Dispose();}
            });
        }
        Check(attempts==2 && File.ReadAllText(live)=="old","Rollback under temporary lock");
        Console.WriteLine("Restored the original file after a temporary Windows lock.");
        var old=JsonSerializer.Deserialize<Installation>("""{"game":"a","vodka":"b","language":"ru"}""",Design.Json)!;
        Check(old.CheckUpdates&&old.HostFolder=="b"&&old.RunnerName=="vodka.exe","Old settings default");
        var saved=JsonSerializer.Serialize(old with{CheckUpdates=false},Design.Json);
        Check(!JsonSerializer.Deserialize<Installation>(saved,Design.Json)!.CheckUpdates,"Startup preference");
    }

    const string TestRoot="VINYL_QA_UPDATE_ROOT";
    internal static bool FailStartup {get;private set;}
    internal static int? Run(string[] args)
    {
        var root=Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string FileAt(string name)=>Path.Combine(root,name);
        if(args.FirstOrDefault()=="--qa-latest"&&args.Length==2){
            var release=ReleaseFeed.GitHub.Latest(default).GetAwaiter().GetResult();
            File.WriteAllText(args[1],$"{EditorRelease.Current} | {release.Tag} | update={release.IsNewerThan(EditorRelease.Current)}");
            return 0;
        }
        if(!File.Exists(FileAt("fixture.mode")))return null;
        var mode=File.ReadAllText(FileAt("fixture.mode")).Trim();
        if(args.Length==3&&args[0]=="--qa-upgrade"){
            try{
                var blob=File.ReadAllBytes(args[1]);
                var package=Package(Version.Parse(args[2]),blob);
                using var client=new HttpClient(new Fixture(package,blob));
                var feed=new ReleaseFeed(client);
                var version=feed.Latest(default).GetAwaiter().GetResult();
                var job=new EditorUpdate(root);
                job.Create();
                feed.Download(version,job.Archive,null,default).GetAwaiter().GetResult();
                var hashes=job.Prepare(version,default);
                Environment.SetEnvironmentVariable(TestRoot,root);
                job.HandOff(hashes,FileAt(@"Projects\QA project.vinyl"));
                return 0;
            }catch(Exception e){File.WriteAllText(FileAt("failure.txt"),e.ToString());return 2;}
        }
        if(Environment.GetEnvironmentVariable(TestRoot)!=root)return null;
        if(args.FirstOrDefault()=="--after-update"&&mode=="rollback"){
            FailStartup=true;
            return null;
        }
        if(args.LastOrDefault()!=FileAt(@"Projects\QA project.vinyl"))return 14;
        File.WriteAllText(FileAt("restarted.txt"),EditorRelease.Current);
        using var signal=EditorUpdate.StartupSignal(args);
        signal?.Set();
        return 0;
    }
}
#endif
