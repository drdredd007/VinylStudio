global using System.IO;
global using System.Globalization;
global using System.Numerics;
global using System.Text.Json;
global using System.Windows;
global using System.Windows.Media;
global using System.Windows.Media.Imaging;
using System.IO.Compression;
using System.Text.Json.Serialization;
namespace VinylStudio;

public sealed class Car
{
    public string Code {get;set;}="";
    public string Title {get;set;}="";
    public List<Slot> Slots {get;set;}=[];
    public override string ToString()=>Title;
}
public sealed class Slot
{
    internal const string Separate="new";
    [JsonIgnore] public bool IsNew=>Mid==Separate;
    public string Mid {get;set;}="";
    public string Style {get;set;}="";
    public string Name {get;set;}="";
    public string Group {get;set;}="";
    public int Count {get;set;}
    [JsonIgnore] public string Suffix {get;set;}="";
    public override string ToString()=>Name + Suffix + (Count>1 ? T("  ·  комплект","  ·  bundle") : "");
}
public enum Shape { Box, Oval, Slash, Text, Image, Chevron, Star, Ring }
public enum Plane { Sides, Right, Left, Top, Hood, Tail, Wrap, Atlas }
public sealed class Decal
{
    public static string[] Kinds=>[T("Прямоугольник","Rectangle"),T("Эллипс","Ellipse"),T("Полоса","Stripe"),T("Текст","Text"),T("Изображение","Image"),T("Шеврон","Chevron"),T("Звезда","Star"),T("Кольцо","Ring")];
    public static string[] Planes=>[T("Оба борта","Both sides"),T("Правый борт","Right side"),T("Левый борт","Left side"),T("Сверху","Top"),T("Спереди","Front"),T("Сзади","Rear"),T("По кругу","Wrap"),T("UV-развёртка","UV atlas")];
    public string Name {get;set;}="";
    public Shape Shape {get;set;}
    public Plane Plane {get;set;}
    public bool Visible {get;set;}=true;
    public bool Flip {get;set;}
    public bool Readable {get;set;}=true;
    public double X {get;set;}=50;
    public double Y {get;set;}=50;
    public double Width {get;set;}=20;
    public double Height {get;set;}=22;
    public double Angle {get;set;}
    public double Opacity {get;set;}=100;
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public GlowSettings? Glow {get;set;}
    [JsonIgnore] public bool Glowing=>Glow is {Enabled:true};
    public string Color {get;set;}="#EBFF48";
    public string Text {get;set;}="73";
    public string Asset {get;set;}="";
    public int Font {get;set;}
    public bool Italic {get;set;}
    [JsonIgnore] public string Caption => Name.Length>0?Name:Shape==Shape.Text ? Text : Kinds[(int)Shape];
    [JsonIgnore] public string Sub => Planes[(int)Plane] + "   ·   "+ Math.Round(Opacity)+"%";
    [JsonIgnore] public string Icon=> Shape switch {Shape.Text=>"T",Shape.Oval=>"●",Shape.Image=>"◩",Shape.Slash=>"▰",Shape.Star=>"★",Shape.Chevron=>"❯",Shape.Ring=>"○",_=>"■"};
    [JsonIgnore] public string Eye=>Visible?"◉":"○";
    [JsonIgnore] public double Dim=>Visible?1:0.45;
    public Decal Copy()=> (Decal)MemberwiseClone();
}

public sealed partial class Design
{
    public const int Limit=80;
    public const int DescriptionLimit=180;
    const int AtlasLimit=24<<20;
    public int Version {get;set;}=1;
    public string Id {get;set;}=NewId();
    public string Name {get;set;}=T("Новая окраска","New livery");
    public string Description {get;set;}="";
    public string Code {get;set;}="cometretro";
    public string Mid {get;set;}=Slot.Separate;
    public string Base {get;set;}="#E1E5EA";
    public bool Primary {get;set;}
    public List<Decal> Layers {get;set;}=[];
    public List<PartPaint> Parts {get;set;}=[];
    [JsonIgnore] public Dictionary<string,byte[]> Assets {get;set;}=new();
    public static string NewId()=>Guid.NewGuid().ToString("N");
    public Design Copy()
    {
        var copy=(Design)MemberwiseClone();copy.Layers=Layers.Select(s=>s.Copy()).ToList();
        copy.Parts=[..Parts];
        copy.Assets=Layers.Select(s=>s.Asset).Where(s=>s.Length>0).Distinct().ToDictionary(k=>k,k=>Assets[k]);
        return copy;
    }
    public static Design Sample()=>new() {
       Name="Apex 73",Base="#CBD1D0",
       Layers=[
         new(){Shape=Shape.Slash,Plane=Plane.Wrap,X=11,Y=50,Width=44,Height=165,Angle=-7,Color="#19343E",Name=T("Графит • корма","Graphite • rear")},
         new(){Shape=Shape.Slash,Plane=Plane.Wrap,X=32.4,Y=50,Width=15,Height=165,Angle=-7,Color="#F24D25",Name=T("Коралловая полоса","Coral stripe")},
         new(){Shape=Shape.Slash,Plane=Plane.Wrap,X=41.7,Y=50,Width=2.2,Height=165,Angle=-7,Color="#19343E",Name=T("Контур","Outline")},
         new(){Shape=Shape.Box,Plane=Plane.Sides,X=50,Y=90,Width=52,Height=3.0,Color="#19343E",Name=T("Нижняя линия","Lower stripe")},
         new(){Shape=Shape.Box,Plane=Plane.Sides,X=51,Y=94,Width=52,Height=2,Color="#F24D25",Name=T("Акцент","Accent")},
         new(){Shape=Shape.Oval,X=55,Y=62,Width=9.6,Height=35.1,Color="#19343E",Name=T("Круг • борт","Roundel • side")},
         new(){Shape=Shape.Oval,X=55,Y=62,Width=8.98,Height=32.8,Color="#FFFFF6",Name=T("Поле номера","Number plate")},
         new(){Shape=Shape.Text,X=55,Y=62,Width=6.9,Height=18.9,Text="73",Italic=true,Color="#19343E"},
         new(){Shape=Shape.Box,Plane=Plane.Top,X=43.7,Y=15,Width=11.2,Height=34,Color="#19343E",Name=T("Полоса • капот","Stripe • hood")},
         new(){Shape=Shape.Box,Plane=Plane.Top,X=52.8,Y=15,Width=4.8,Height=34,Color="#F24D25",Name=T("Акцент • капот","Accent • hood")},
         new(){Shape=Shape.Text,Plane=Plane.Sides,X=55,Y=82.7,Width=9.8,Height=2.55,Text="APEX  RACING",Italic=true,Color="#19343E"},
       ]
    };
    public static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web){WriteIndented=true};
    public static bool IsId(string? s)=>s is {Length:32}&&Guid.TryParseExact(s,"N",out _);
    public static Color Parse(string s)
    {
       if(s!=null && s.Length==7 && s[0]=='#' && uint.TryParse(s.AsSpan(1), NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var k))
            return Color.FromRgb((byte)(k>>16),(byte)(k>>8),(byte)k);
       throw new InvalidDataException(T("Укажи цвет в формате #RRGGBB.","Enter a colour in #RRGGBB format."));
    }
    public void Validate()
    {
        if(Version is not (1 or 2 or 3)||!IsId(Id)||string.IsNullOrWhiteSpace(Name)||Name.Length>80||Code is not {Length:>0 and <=60}||Mid==null||Layers==null||Layers.Count>Limit)
            throw new InvalidDataException(T("Проект повреждён или создан другой версией редактора.","This project is damaged or was created with a different version of the editor."));
        Description??="";
        if(Description.Length>DescriptionLimit)
            throw new InvalidDataException(T("Сократи описание до 180 знаков.","Use up to 180 characters for the description."));
        Parse(Base);
        PartPaint.Validate(Parts);
        foreach(var d in Layers){
           if(d==null||!Enum.IsDefined(d.Shape)||!Enum.IsDefined(d.Plane)||d.Text is not {Length:<=120}||d.Name is not {Length:<=80}||d.Asset==null
            || d.Font is <0 or >4||d.Width is <0.1 or >500 || d.Height is <0.1 or >500 || d.X is <-200 or >300 ||d.Y is <-200 or >300
            || d.Angle is <-360 or >360|| d.Opacity is <0 or >100 || (d.Shape==Shape.Image?!IsId(d.Asset):d.Asset.Length>0))
             throw new InvalidDataException(T("Недопустимый слой в проекте.","Invalid project layer."));
           Parse(d.Color);
           d.Glow?.Validate();
        }
        if(UseGlowMap.HasValue!=(GlowMap!=null))throw GlowData.Invalid();
    }
    public static void Atomic(string path,Action<Stream> write)
    {
       var part=path+"."+NewId()+".tmp";
       try {
          using(var s=new FileStream(part,FileMode.CreateNew,FileAccess.Write,FileShare.None)){write(s);s.Flush(true);}
          File.Move(part,path,true);
       } finally { if(File.Exists(part))File.Delete(part); }
    }
    public void Save(string path)=>Save(path,null);
    // The exported project carries the exact texture used at publish time.
    // A regular Save must not keep an atlas that predates the user's edits.
    internal void Save(string path,byte[]? atlas,byte[]? glow=null)
    {
        Validate();
        if(atlas!=null)CheckAtlas(atlas);
        if((glow!=null)!=(atlas!=null&&HasGlow))throw GlowData.Invalid();
        if(glow!=null)GlowData.Check(glow);
        // Keep plain designs readable by older editors. Versions 2 and 3
        // prevent older editors silently dropping parts or lighting.
        var saved=Copy();
        saved.Version=saved.HasGlowSettings?3:saved.Parts.Count==0?1:2;
        var assets=saved.Assets;
        if(assets.Values.Sum(x=>(long)x.Length)>48L<<20) throw new InvalidDataException(T("Изображения проекта занимают больше 48 МБ.","Project images exceed 48 MB."));
        Atomic(path,stream=>{
            using var zip=new ZipArchive(stream,ZipArchiveMode.Create,true);
            using(var meta=zip.CreateEntry("design.json").Open())JsonSerializer.Serialize(meta,saved,Json);
            if(saved.GlowMap!=null)GlowData.Write(zip,GlowData.Fixed,saved.GlowMap);
            if(glow!=null)GlowData.Write(zip,GlowData.Baked,glow);
            foreach(var pair in assets){
              using var z=zip.CreateEntry("media/"+pair.Key,CompressionLevel.NoCompression).Open();
              z.Write(pair.Value);
            }
            if(atlas!=null){
              using var z=zip.CreateEntry("atlas.png",CompressionLevel.NoCompression).Open();
              z.Write(atlas);
            }
        });
    }
    static void CheckAtlas(byte[] png)
    {
        ReadOnlySpan<byte> header=[137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,8,0,0,0,8,0];
        if(png.Length is <32 or >AtlasLimit||!png.AsSpan().StartsWith(header))
            throw new InvalidDataException(T("Нужна текстура PNG размером 2048 × 2048.","Expected a 2048 × 2048 PNG texture."));
    }
    internal static byte[] ReadAtlas(string project,string? legacyImage=null)
    {
        using var zip=ZipFile.OpenRead(project);
        byte[] bytes;
        if(zip.GetEntry("atlas.png") is {} atlas){
            using var source=atlas.Open();
            bytes=ReadExactly(source,atlas.Length,AtlasLimit);
        }else if(legacyImage!=null){
            Integration.Ordinary(legacyImage);
            using var source=File.OpenRead(legacyImage);
            bytes=ReadExactly(source,source.Length,AtlasLimit);
        }else throw new InvalidDataException(T("В проекте отсутствует atlas.png.","The published project is missing atlas.png."));
        CheckAtlas(bytes);
        return bytes;
    }
    static byte[] ReadExactly(Stream stream,long length,int max)
    {
        if(length<0||length>max)throw new InvalidDataException(T("Слишком большой проект.","Project too large."));
        var bytes=new byte[(int)length];stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new InvalidDataException(T("Повреждённое вложение.","Damaged attachment."));
        return bytes;
    }
    internal const int ImageBytes=20<<20;
    public static Design Load(string file)
    {
        using var zip=ZipFile.OpenRead(file);
        long total=0;
        byte[] Read(string name,int max) {
            var entry=zip.GetEntry(name)??throw new InvalidDataException(T("В проекте отсутствует ","Missing project entry · ")+name);
            if((total+=entry.Length)>(49L<<20))throw new InvalidDataException(T("Слишком большой проект.","Project too large."));
            using var s=entry.Open();return ReadExactly(s,entry.Length,max);
        }
        var doc=JsonSerializer.Deserialize<Design>(Read("design.json",1<<20),Json)??throw new InvalidDataException(T("Пустой проект.","Empty project."));
        if(doc.UseGlowMap.HasValue)doc.GlowMap=GlowData.Read(zip,GlowData.Fixed);
        else if(zip.GetEntry(GlowData.Fixed)!=null)throw GlowData.Invalid();
        doc.Validate();
        if(doc.Version<3&&doc.HasGlowSettings)throw GlowData.Invalid();
        foreach(var k in doc.Layers.Select(x=>x.Asset).Where(x=>x.Length>0).Distinct()){
           var b=Read("media/"+k,ImageBytes);Sprite.ValidateImage(b);doc.Assets.Add(k,b);
        }
        return doc;
    }
}
