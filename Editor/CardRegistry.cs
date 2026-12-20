namespace VinylStudio;

// Keep ownership keys stable across a rename, removal, rollback and export.
// Only the local library needs these keys. A portable project never reserves
// another installation's product on import.
internal sealed class CardRegistry
{
    internal const int Limit=46;
    public int Version {get;set;}=1;
    public Dictionary<string,int> Entries {get;set;}=[];
    byte[]? original;
    static string Key(string code,string id){
        if(code is not {Length:>0 and <=60}||code.Contains('/')||!Design.IsId(id))throw Broken();
        return code+"/"+id;
    }
    static string FileName(string folder)=>Path.Combine(folder,"card-ids.json");
    static InvalidDataException Broken()=>new(T("Повреждён список номеров карточек. Проверь card-ids.json в папке мода.",
        "The card ID list is damaged. Check card-ids.json in the mod folder."));

    internal static CardRegistry Read(string folder,params Studio.Library[] libraries)
    {
        var path=FileName(folder);
        Integration.Ordinary(path);
        CardRegistry result=new();
        if(File.Exists(path)){
            if(new FileInfo(path).Length>32768)throw Broken();
            var bytes=File.ReadAllBytes(path);
            result=JsonSerializer.Deserialize<CardRegistry>(bytes,Design.Json)??throw Broken();
            result.original=bytes;
            if(result.Version!=1||result.Entries==null||result.Entries.Count>Limit||
               result.Entries.Values.Distinct().Count()!=result.Entries.Count)throw Broken();
            foreach(var (key,n) in result.Entries){
                var parts=key.Split('/');
                if(n is <0 or >=Limit||parts.Length!=2||parts[0].Length is 0 or >60||!Design.IsId(parts[1]))throw Broken();
            }
        }
        foreach(var project in libraries.SelectMany(x=>x.Works)){
            if(project.Token==null&&project.Mid!=Slot.Separate)continue;
            if(project.Mid!=Slot.Separate||project.Token is not int n||n is <0 or >=Limit)throw Broken();
            var key=Key(project.Code,project.Id);
            if(result.Entries.TryGetValue(key,out var existing)){
                if(existing!=n)throw Broken();
            }else{
                if(result.Entries.ContainsValue(n))throw Broken();
                result.Entries.Add(key,n);
            }
        }
        return result;
    }

    internal int Reserve(string code,string id)
    {
        var key=Key(code,id);
        if(Entries.TryGetValue(key,out int n))return n;
        for(int i=0;i<Limit;i++){
            if(!Entries.ContainsValue(i)){Entries.Add(key,i);return i;}
        }
        throw new InvalidOperationException(T("Все 46 номеров уже закреплены за проектами. Можно обновить одну из своих работ.",
            "All 46 IDs are reserved. You can still update one of your existing projects."));
    }

    // Reserve product numbers in the same transaction that activates the set.
    // A failed export must not consume one of the finite permanent numbers.
    internal void Stage(string folder,Integration.Changes changes)=>
        changes.Set(FileName(folder),original,JsonSerializer.SerializeToUtf8Bytes(this,Design.Json));

    internal void Save(string folder)
    {
        var file=FileName(folder);
        Integration.Ordinary(file);
        Design.Atomic(file,s=>JsonSerializer.Serialize(s,this,Design.Json));
    }
}
