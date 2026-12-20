using System.Text.Json.Serialization;
namespace VinylStudio;

[JsonConverter(typeof(JsonStringEnumConverter<PartFinish>))]
public enum PartFinish { Stock, Solid, Livery }

// Only the choice and the finish travel with the project. Geometry, capability
// flags and texture coordinates always come from the selected local vehicle.
public sealed record PartPaint(string Id,string Group,PartFinish Finish=PartFinish.Stock,string Color="#E7E8DE")
{
    internal static bool IsKey(string? s)=>s is {Length:>0 and <=96}&&
        s.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-');
    internal static void Validate(List<PartPaint>? choices)
    {
        static InvalidDataException Bad()=>new(T("Проверь детали кузова в проекте.","Check the body parts in this project."));
        if(choices==null||choices.Count>24)throw Bad();
        var groups=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parts=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in choices){
            if(p==null||!IsKey(p.Id)||!IsKey(p.Group)||!groups.Add(p.Group)||!parts.Add(p.Id)||!Enum.IsDefined(p.Finish))throw Bad();
            Design.Parse(p.Color);
        }
    }
}

public sealed class BodyPart
{
    public string Id {get;set;}="";
    public string Group {get;set;}="";
    public string Name {get;set;}="";
    public int Painted {get;set;}
    public int Livery {get;set;}
    public string Support {get;set;}="preview";
    public string PaintMethod {get;set;}="preview";
    public bool CanExport {get;set;}
    public bool CanProject {get;set;}
    internal bool Accepts(PartFinish finish)=>finish switch {
        PartFinish.Stock=>true,
        PartFinish.Solid=>CanExport&&PaintMethod is "material" or "atlas",
        PartFinish.Livery=>CanExport&&CanProject&&PaintMethod=="atlas",
        _=>false
    };
}

public sealed partial class Studio
{
    internal async Task<BodyPart[]> ReadParts(string code)
    {
        Find(code);
        var bytes=await Invoke(["parts",game,code]);
        var parts=JsonSerializer.Deserialize<BodyPart[]>(bytes,Design.Json);
        if(parts==null||parts.Length>512||parts.Any(p=>p==null||!PartPaint.IsKey(p.Id)||!PartPaint.IsKey(p.Group)
           ||string.IsNullOrWhiteSpace(p.Name)||p.Painted<0||p.Livery<0
           ||p.PaintMethod is not ("material" or "atlas" or "preview")
           ||p.CanExport!=(p.PaintMethod!="preview")||p.CanProject!=(p.PaintMethod=="atlas"))
           ||parts.Select(p=>p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=parts.Length)
           throw new InvalidDataException(T("Не удалось прочитать список деталей.","Could not read the body part list."));
        return parts;
    }
    internal async Task<Vehicle> ReadPart(string code,BodyPart part)
    {
        Find(code);
        var bytes=await Invoke(["part",game,code,part.Id]);
        return await Task.Run(()=>new Vehicle(bytes,true));
    }
}

// One cache per open vehicle. Undo can revisit older choices without rereading
// game files. Recolouring does not duplicate or reproject the vehicle mesh.
internal sealed class PartPreview(Studio store,string code,Vehicle body)
{
    internal readonly Vehicle Body=body;
    internal BodyPart[]? Items {get;private set;}
    readonly Dictionary<string,Vehicle> cache=new(StringComparer.Ordinal);
    (string Id,bool Atlas)[]? previous;
    Vehicle? combined;
    internal async Task Discover()=>Items??=await store.ReadParts(code);
    internal BodyPart? Find(PartPaint p)=>Items?.FirstOrDefault(a=>a.Id==p.Id&&a.Group==p.Group);
    internal async Task Load(BodyPart part)
    {
        if(!cache.ContainsKey(part.Id))cache.Add(part.Id,await store.ReadPart(code,part));
    }
    internal async Task Restore(Design doc)
    {
        if(doc.Parts.Count==0)return;
        await Discover();
        foreach(var p in doc.Parts)if(Find(p) is {} item)await Load(item);
    }
    internal bool Available(PartPaint p)=>Find(p)!=null&&cache.ContainsKey(p.Id);
    internal bool UsesMaterial(Design doc)=>doc.Parts.Any(p=>
        p.Finish==PartFinish.Solid&&Available(p)&&Find(p)?.PaintMethod=="material");
    internal bool MaterialOnly(Design doc)=>UsesMaterial(doc)
        &&!doc.Layers.Any(l=>l.Visible&&l.Opacity>0)&&Warning(doc)==null;
    internal static string ProjectionWarning=>T("Рисунок виден только в редакторе. Для экспорта выбери «Заливка» или «Штатное».",
        "Livery preview only. Choose Solid or Stock to export this part.");
    internal string? Warning(Design doc)
    {
        foreach(var p in doc.Parts){
            if(p.Finish==PartFinish.Stock)continue;
            var a=Find(p);
            if(p.Finish==PartFinish.Livery&&Available(p)&&a?.PaintMethod=="material")
                return a.Name+" · "+ProjectionWarning;
            if(a==null||!Available(p)||!a.Accepts(p.Finish))
                return (a?.Name??p.Id)+T(" · Выбранное покрытие доступно только для просмотра. Выбери «Штатное» или сними деталь перед экспортом.",
                    " · This finish is preview only. Choose Stock or remove the part before export.");
        }
        return null;
    }
    internal Vehicle Compose(Design doc)
    {
        if(doc.Parts.Count==0)return Body;
        var key=doc.Parts.Select(p=>{
            var part=Find(p);
            bool atlas=part?.PaintMethod=="atlas"&&p.Finish!=PartFinish.Stock&&part.Accepts(p.Finish);
            return (Id:p.Id,Atlas:atlas);
        }).ToArray();
        if(previous!=null&&combined!=null&&previous.SequenceEqual(key))return combined;
        var meshes=key.Select(p=>(Mesh:cache.GetValueOrDefault(p.Id),p.Atlas)).ToArray();
        var next=new Vehicle(Body,meshes);
        previous=key;combined=next;
        return combined;
    }
}
