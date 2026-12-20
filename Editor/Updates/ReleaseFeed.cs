using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VinylStudio;

internal sealed record EditorRelease(Version Version,long Bytes,string? Digest)
{
    internal const string Repository="drdredd007/VinylStudio";
    internal static readonly string Current=typeof(App).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    internal string Tag=>"v"+Version;
    internal string Archive=>$"VinylStudio-{Tag}-windows-x64.zip";
    internal string Notes=>$"https://github.com/{Repository}/releases/tag/{Tag}";
    internal string Download=>$"https://github.com/{Repository}/releases/download/{Tag}/{Archive}";

    internal bool IsNewerThan(string build)
    {
        var parts=build.Split('+')[0].Split('-',2);
        var installed=Version.Parse(parts[0]);
        return Version>installed||(Version==installed&&parts.Length>1);
    }
}

// GitHub Releases is the only update source. Do not send settings, paths or credentials.
internal sealed class ReleaseFeed(HttpClient client)
{
    const int MaxIndex=2<<20, MaxArchive=256<<20;
    internal const string Endpoint="https://api.github.com/repos/"+EditorRelease.Repository+"/releases/latest";
    internal static readonly ReleaseFeed GitHub=new(new HttpClient(new HttpClientHandler {
        AllowAutoRedirect=false,UseCookies=false
    }){Timeout=Timeout.InfiniteTimeSpan});

    static InvalidDataException BadRelease()=>new(T("Не удалось проверить файлы выпуска GitHub.","Could not verify the GitHub release assets."));

    internal static EditorRelease Parse(JsonElement data)
    {
        var tag=data.GetProperty("tag_name").GetString();
        if(data.GetProperty("draft").GetBoolean()||data.GetProperty("prerelease").GetBoolean()||
           tag==null||!Regex.IsMatch(tag,@"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")||
           !Version.TryParse(tag[1..],out var ver)||"v"+ver!=tag)throw BadRelease();
        var release=new EditorRelease(ver,0,null);
        JsonElement Asset(string suffix,long limit)
        {
            var matches=data.GetProperty("assets").EnumerateArray().Where(a=>
                a.GetProperty("name").GetString()==release.Archive+suffix).ToArray();
            if(matches.Length!=1)throw BadRelease();
            var a=matches[0];
            var size=a.GetProperty("size").GetInt64();
            if(a.GetProperty("state").GetString()!="uploaded"||size<=0||size>limit||
               a.GetProperty("browser_download_url").GetString()!=release.Download+suffix)throw BadRelease();
            return a;
        }
        var zip=Asset("",MaxArchive);
        Asset(".sha256",4096);
        var digest=zip.TryGetProperty("digest",out var field)?field.GetString():null;
        if(digest!=null&&!Regex.IsMatch(digest,@"\Asha256:[a-fA-F0-9]{64}\z"))throw BadRelease();
        return release with {Bytes=zip.GetProperty("size").GetInt64(),Digest=digest?[7..]};
    }

    async Task<HttpResponseMessage> Fetch(string url,CancellationToken cancel)
    {
        var next=new Uri(url);
        for(int count=0;count<=4;count++){
            using var request=new HttpRequestMessage(HttpMethod.Get,next);
            request.Headers.UserAgent.ParseAdd("VinylStudio/"+EditorRelease.Current);
            if(url==Endpoint)request.Headers.Accept.ParseAdd("application/vnd.github+json");
            var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel).ConfigureAwait(false);
            if(reply.StatusCode==HttpStatusCode.OK)return reply;
            using(reply){
                if(reply.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.SeeOther){
                    if(url==Endpoint||reply.Headers.Location is not Uri location)throw BadRelease();
                    next=new Uri(next,location);
                    if(next.Scheme!="https"||!next.IsDefaultPort||next.UserInfo.Length!=0||
                       next.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                        throw BadRelease();
                    continue;
                }
                if(reply.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
                    throw new IOException(T("GitHub ограничил запросы. Повтори проверку позже.","GitHub limited requests. Try again later."));
                reply.EnsureSuccessStatusCode();
                throw BadRelease();
            }
        }
        throw BadRelease();
    }

    async Task<byte[]> ReadSmall(string url,int limit,CancellationToken cancel)
    {
        using var result=await Fetch(url,cancel).ConfigureAwait(false);
        if(result.Content.Headers.ContentLength>limit)throw BadRelease();
        await using var stream=await result.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        byte[] buffer=new byte[limit+1];
        int n=await stream.ReadAtLeastAsync(buffer,buffer.Length,false,cancel).ConfigureAwait(false);
        if(n==0||n>limit)throw BadRelease();
        return buffer[..n];
    }

    internal async Task<EditorRelease> Latest(CancellationToken cancel)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var json=await ReadSmall(Endpoint,MaxIndex,timeout.Token).ConfigureAwait(false);
        using var data=JsonDocument.Parse(json);
        return Parse(data.RootElement);
    }

    internal async Task Download(EditorRelease release,string destination,IProgress<int>? percent,CancellationToken cancel)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var token=timeout.Token;
        var line=Encoding.ASCII.GetString(await ReadSmall(release.Download+".sha256",4096,token).ConfigureAwait(false)).TrimEnd('\r','\n');
        if(line.Length!=66+release.Archive.Length||line[64..66] is not ("  " or " *")||
           line[66..]!=release.Archive||!line[..64].All(Uri.IsHexDigit))throw BadRelease();
        var expected=line[..64];
        if(release.Digest!=null&&!string.Equals(release.Digest,expected,StringComparison.OrdinalIgnoreCase))throw BadRelease();

        using var reply=await Fetch(release.Download,token).ConfigureAwait(false);
        if(reply.Content.Headers.ContentLength is long length&&length!=release.Bytes)throw BadRelease();
        await using var input=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[81920];
        long received=0;
        int progress=-1;
        while(true){
            int n=await input.ReadAsync(buffer,token).ConfigureAwait(false);
            if(n==0)break;
            received+=n;
            if(received>release.Bytes||received>MaxArchive)throw BadRelease();
            hash.AppendData(buffer,0,n);
            await output.WriteAsync(buffer.AsMemory(0,n),token).ConfigureAwait(false);
            int current=(int)(received*100/release.Bytes);
            if(current!=progress){percent?.Report(current);progress=current;}
        }
        if(received!=release.Bytes||!string.Equals(Convert.ToHexString(hash.GetHashAndReset()),expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T("SHA-256 архива не совпадает. Установка отменена.","Archive SHA-256 mismatch. Installation cancelled."));
    }
}
