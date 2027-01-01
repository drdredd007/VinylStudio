using System.IO.Compression;
using System.Text.Json.Serialization;

namespace VinylStudio;

// Immutable so a history snapshot or duplicate never shares mutable layer options.
public sealed record GlowSettings(bool Enabled=true,int Level=3,string? Colour=null,int Tolerance=12)
{
    internal void Validate()
    {
        if(Level is <1 or >GlowData.Levels||Tolerance is <0 or >100)throw GlowData.Invalid();
        if(Colour!=null)Design.Parse(Colour);
    }
}

public sealed partial class Design
{
    // A fixed UV mask can also travel with an existing layered project.
    // Null means the project has no such attachment. The bytes are immutable.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseGlowMap {get;set;}
    [JsonIgnore] internal byte[]? GlowMap {get;set;}
    [JsonIgnore] internal bool HasGlowSettings=>UseGlowMap!=null||Layers.Any(d=>d.Glow!=null);
    [JsonIgnore] internal bool HasGlow=>UseGlowMap==true||Layers.Any(d=>d.Visible&&d.Opacity>0&&d.Glowing);
}

internal static class GlowData
{
    internal const int Levels=5,Size=Atlas.Dimension*Atlas.Dimension;
    internal const string Fixed="glow-map.bin",Baked="glow.bin";
    // Match the native material entries. The mask stores a selector per
    // texel, never a second paint colour or a replacement for coverage.
    internal static ReadOnlySpan<float> Gain=>[0,.115f,.38f,.92f,2.55f,13.4f];
    internal static byte Level(float gain)
    {
        var levels=Gain;
        for(byte i=0;i<Levels;i++)
            if(gain<(levels[i]+levels[i+1])*.5f)return i;
        return Levels;
    }
    internal static InvalidDataException Invalid()=>new(T("Повреждены параметры или маска свечения. Проверь файл .vinyl.","Invalid glow settings or mask. Check the .vinyl file."));
    internal static void Check(byte[] bytes)
    {
        if(bytes.Length!=Size||bytes.AsSpan().ContainsAnyExceptInRange((byte)0,(byte)Levels))throw Invalid();
    }
    internal static byte[] Read(ZipArchive zip,string name)
    {
        if(zip.GetEntry(name) is not {Length:Size} entry||zip.Entries.Count(e=>e.FullName==name)!=1)throw Invalid();
        using var s=entry.Open();
        var bytes=new byte[Size];
        s.ReadExactly(bytes);
        if(s.ReadByte()!=-1)throw Invalid();
        Check(bytes);
        return bytes;
    }
    internal static void Write(ZipArchive zip,string name,byte[] bytes)
    {
        Check(bytes);
        using var s=zip.CreateEntry(name,CompressionLevel.Fastest).Open();
        s.Write(bytes);
    }
    internal static byte[] ReadBaked(string path)
    {
        using var zip=ZipFile.OpenRead(path);
        return Read(zip,Baked);
    }

    internal static float At(byte[] map,Vector2 uv)
    {
        const int n=Atlas.Dimension;
        int x=Math.Clamp((int)(uv.X*n),0,n-1),y=Math.Clamp((int)(uv.Y*n),0,n-1);
        return Gain[map[y*n+x]];
    }
}
