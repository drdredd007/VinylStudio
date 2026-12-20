#if QA
namespace VinylStudio;
public partial class MainWindow
{
    // Test a saved design against a copy of an earlier native library.
    // The test runner supplies both under a fresh QA root.
    async Task CheckPartUpgrade(string root,Action<string> log)
    {
        Expect(Path.GetFullPath(store.Folder)==Path.GetFullPath(Path.Combine(root,"Library")),
            "The library must be isolated");
        var old=store.Current();
        Expect(old.Works.Count>0&&old.NativeVersion==1&&!store.NeedsRebuild(old),"Missing original native set");
        string FileFor(Studio.Library set,string id)=>Path.Combine(store.Folder,"sets",set.Generation,"projects",id+".vinyl");
        var originals=old.Works.ToDictionary(w=>w.Id,w=>File.ReadAllBytes(FileFor(old,w.Id)));
        var source=Path.Combine(root,"PartDemo.vinyl");
        var loaded=Design.Load(source);
        Expect(loaded.Parts.Count!=0&&!originals.ContainsKey(loaded.Id),"Expected a separate project");
        await LoadDesign(loaded,source);await OpenParts();
        Expect(partPreview!.Warning(doc)==null&&partPreview.UsesMaterial(doc),"Unexpected preview-only colour");
        var ink=new Artwork(doc,vehicle!,sprites);
        var materialOnly=partPreview.MaterialOnly(doc);
        var png=await Task.Run(()=>Atlas.Png(vehicle!,ink,materialOnly:materialOnly));
        Expect(png.SequenceEqual(Design.ReadAtlas(source)),"Stored atlas differs from this renderer");
        await store.Publish(doc,png,log);
        var current=store.Current();
        Expect(current.Works.Count==old.Works.Count+1&&!store.NeedsRebuild(current),"Expected one extra card");
        foreach(var prior in old.Works){
            var item=current.Works.Single(w=>w.Id==prior.Id);
            Expect(item.Token==prior.Token&&item.Name==prior.Name,"Original card changed");
            Expect(File.ReadAllBytes(FileFor(current,item.Id)).SequenceEqual(originals[item.Id]),"Original project changed");
            log($"Kept {item.Name} · token {item.Token} · byte-identical");
        }
        var extra=current.Works.Single(w=>w.Id==doc.Id);
        Expect(store.OpenItem(extra.Id).Parts.SequenceEqual(doc.Parts),"Part finish missing after publish");
        Expect(!old.Works.Any(w=>w.Token==extra.Token),"Token collision");
        log($"Added {doc.Name} · token {extra.Token} · generation {current.Generation}");
        store.Rollback();Expect(store.Current().Generation==old.Generation,"Rollback to previous set");
        store.Rollback();Expect(store.Current().Generation==current.Generation,"Return to new set");
        RefreshCards();SetPartView(-56,20,1.12f);
        await Shot(root,"upgraded");
    }

    // Use the ordinary document, preview and publication paths. The QA host
    // supplies a separate library root and never starts the game.
    async Task CheckParts(string root,Action<string> log,bool publish)
    {
        var file=Environment.GetEnvironmentVariable("VINYL_TEST_PROJECT");
        var source=string.IsNullOrEmpty(file)?Design.Sample():Design.Load(file);
        Expect(source.Code=="cometretro"&&source.Parts.Count==0,"Expected a stock-body Comet Retro project");
        var original=source.Copy();
        var copy=source.Copy();copy.Id=Design.NewId();copy.Name+=" · Spoiler 02";
        await LoadDesign(copy,null);
        var body=vehicle!;
        var unpainted=await Bake(body,doc);
        await OpenParts();
        var parts=partPreview!.Items!;
        Expect(parts.Count(p=>p.Id=="spoiler_02"&&p.Group=="spoiler"&&p.CanExport&&
               p.PaintMethod=="material"&&!p.CanProject)==1,"Missing spoiler");
        log($"Discovered {parts.Length} parts in {parts.Select(p=>p.Group).Distinct().Count()} groups");
        await SelectVariant("spoiler_02");
        var preview=vehicle!;
        Expect(preview.Faces.Count(f=>f.Part!=0&&f.Kind==7)==11714&&preview.Faces.Count(f=>f.Part!=0&&f.Kind==0)==964,"Paint versus trim");
        Expect(body.Size==preview.Size&&body.Min==preview.Min,"Body projection moved");
        var standard=await Bake(preview,doc);
        Expect(unpainted.SequenceEqual(standard),"Stock preview changed the atlas");
        await Shot(root,"stock");
        const string green="#1A473B";
        PaintPart("1a473b");
        await Settle();
        Expect(doc.Parts.Single().Color==green&&doc.Parts[0].Finish==PartFinish.Solid&&PartHex.Text==green,"Solid finish");
        Expect(PartSummary() is {} note&&note.Contains("02")&&note.Contains(green),"Unclear part summary");
        Expect(vehicle!.Faces.Count(f=>f.Part==1&&f.Kind==7)==11714,"Missing paint mesh");
        if(!string.IsNullOrEmpty(file)){
            // Choose an actual unlit, painted body pixel with the reference colour.
            var art=new Artwork(doc,vehicle,sprites);
            var view=scene!;
            Point? selectedPoint=null;
            for(int y=0;y<view.Height&&selectedPoint==null;y+=3)
            for(int x=0;x<view.Width;x+=3){
                var hit=view.SurfaceAt(x,y);
                if(hit is not {Part:0} surface)continue;
                var rgba=art.Sample(surface);
                if(Vector4.Distance(rgba,new(Artwork.Rgb(green),1))>.001f)continue;
                selectedPoint=new Point((x+.5)*Stage.ActualWidth/view.Width,(y+.5)*Stage.ActualHeight/view.Height);
                break;
            }
            Expect(selectedPoint!=null,"The original green is not visible on the rear quarter");
            PaintPart("#CA5713");
            SamplePart(SamplePartColor,new());
            SampleAt(selectedPoint!.Value);
            Expect(!samplingPart&&CurrentPart!.Color==green,"Unlit eyedropper");
        }
        History(past,future);Expect(CurrentPart!.Color!=green,"Undo colour");
        History(future,past);Expect(CurrentPart!.Color==green,"Redo colour");
        await Shot(root,"parts");
        FocusOnPart();
        await Shot(root,"detail");
        SetPartView(-56,20,1.12f);
        await Shot(root,"compact",1120,662);
        var solid=await Bake(vehicle!,doc);
        Expect(solid.SequenceEqual(unpainted),"Native solid colour changed the body atlas");
        log($"Solid {green} · albedo only · every body pixel identical");
        var png=Atlas.Encode(2048,2048,solid);
        var project=doc.Copy();
        var saved=Path.Combine(root,"PartDemo.vinyl");
        project.Save(saved,png);
        var loaded=Design.Load(saved);
        Expect(loaded.Parts.SequenceEqual(project.Parts)&&loaded.Id!=original.Id,"Project reopened");
        await LoadDesign(loaded,saved);
        var restored=await Bake(vehicle!,doc);
        Expect(solid.SequenceEqual(restored),"Reopening changed the UV projection");
        await OpenParts();
        var no=parts.First(p=>!p.CanExport&&p.Painted+p.Livery>0&&p.Group!="spoiler");
        partGroup=no.Group;RefreshParts();await SelectVariant(no.Id);
        PaintPart("#FF0000");
        Expect(partPreview!.Warning(doc)!=null&&!PublishButton.IsEnabled,"Unsupported part did not warn");
        await Shot(root,"unsupported");
        SetPart(null);
        Expect(doc.Parts.SequenceEqual(project.Parts)&&partPreview.Warning(doc)==null,"Other part edited the spoiler");
        partGroup="spoiler";RefreshParts();
        SetPart(CurrentPart! with{Finish=PartFinish.Stock});
        Expect(PartSummary()==null,"Stock finish included as a mod");
        Expect((await Bake(vehicle!,doc)).SequenceEqual(unpainted),"Stock reset changed the body");
        SetPart(null);
        Expect(doc.Parts.Count==0&&ReferenceEquals(vehicle,partPreview.Body),"Failed to remove part");
        var plain=new Design{Name="Only spoiler",Parts=[project.Parts.Single() with {Color="#6333AB"}]};
        await LoadDesign(plain,null);
        await OpenParts();
        var plainArt=new Artwork(doc,vehicle!,sprites);
        Expect(partPreview!.MaterialOnly(doc)&&partPreview.Warning(doc)==null,"Missing material-only export");
        var empty=await Task.Run(()=>Atlas.Png(vehicle!,plainArt,materialOnly:true));
        Expect((await Bake(vehicle!,doc)).All(c=>c==0),"Material-only paint on the body");
        bool rejected=false;
        try{await Task.Run(()=>Atlas.Png(vehicle!,plainArt));}catch(InvalidOperationException){rejected=true;}
        Expect(rejected,"Ordinary empty design accepted");
        await Shot(root,"part-only");
        var bands=Design.Sample();
        bands.Layers=[new Decal{Shape=Shape.Box,Plane=Plane.Wrap,Width=500,Height=500,Color="#C14C20"},
            new Decal{Shape=Shape.Box,Plane=Plane.Top,X=50,Y=90,Width=25,Height=55,Color="#F4F4F4"}];
        await LoadDesign(bands,null);await OpenParts();await SelectVariant("spoiler_02");
        SetPart(CurrentPart! with{Finish=PartFinish.Livery});
        var artPreview=new Artwork(doc,vehicle!,sprites);
        var colours=vehicle!.Faces.Where(f=>f.Part==1&&f.Kind==7)
            .Select(f=>artPreview.Sample(vehicle.Interpolate(f,1/3f,1/3f))).Where(c=>c.W>0).Distinct().ToArray();
        Expect(colours.Length>=2,"The body pattern was not projected onto the spoiler preview");
        Expect(partPreview!.Warning(doc)!=null&&!PublishButton.IsEnabled&&PartNotice.Text==PartPreview.ProjectionWarning,
            "The unverified projection must not be published");
        var previewOnly=doc.Copy();
        var basePattern=doc.Copy();basePattern.Parts.Clear();
        var standardPattern=await Bake(partPreview.Body,basePattern);
        Expect((await Bake(vehicle!,doc)).SequenceEqual(standardPattern),"Preview leaked into body atlas");
        log($"Comet projection · {colours.Length} preview colours · unsupported export blocked");
        await Shot(root,"livery");
        var dom=Design.Sample();dom.Code="dominator7";dom.Name="Apex 73 · Splitter";
        await LoadDesign(dom,null);await OpenParts();
        Expect(partPreview!.Items!.Single(x=>x.CanProject) is {Id:"splitter_01",PaintMethod:"atlas"},"Unverified native part");
        partGroup="splitter";RefreshParts();
        var domBody=await Bake(vehicle!,doc);
        await SelectVariant("splitter_01");PaintPart("#F47322");
        Expect(partPreview.Warning(doc)==null&&vehicle!.Faces.Count(f=>f.Part==1&&f.Kind==1)==2053&&
               vehicle.Faces.Count(f=>f.Part==1&&f.Kind==0)==986,"Splitter trim");
        var splitter=await Bake(vehicle!,doc);
        int orange=0;
        for(int i=0;i<splitter.Length;i++){
            if(splitter[i]==domBody[i])continue;
            Expect(splitter[i]==0xFFF47322||splitter[i]==0,"Unexpected colour on splitter");
            if(splitter[i]==0xFFF47322)orange++;
        }
        Expect(orange>79000,"Missing splitter paint");
        await Shot(root,"splitter");
        var domDesign=doc.Copy();
        SetPart(CurrentPart! with{Finish=PartFinish.Stock});
        Expect((await Bake(vehicle!,doc)).SequenceEqual(domBody),"Splitter stock reset");
        log($"Native splitter · {orange} painted pixels · 986 trim faces excluded · stock reset identical");
        var stripe=basePattern.Copy();stripe.Id=Design.NewId();stripe.Code="dominator7";stripe.Name="Stripe";
        stripe.Layers[1].Y=7;
        await LoadDesign(stripe,null);await OpenParts();partGroup="splitter";RefreshParts();
        var stockPattern=await Bake(vehicle!,doc);
        await SelectVariant("splitter_01");SetPart(CurrentPart! with{Finish=PartFinish.Livery});
        var mapped=await Bake(vehicle!,doc);
        int added=mapped.Where((c,i)=>c!=stockPattern[i]&&c>>24>0).Count();
        Expect(added>79000&&partPreview!.Warning(doc)==null,"Missing projected livery on native splitter");
        log($"Native splitter · {added} projected pixels");
        await Shot(root,"pattern");
        if(!publish)return;
        Expect(!Directory.Exists(store.Folder),"Only run this test in an empty library");
        await store.Publish(original,Atlas.Encode(2048,2048,unpainted),log);
        var prior=store.Current();
        var stock=Path.Combine(store.Folder,"sets",prior.Generation);
        Expect(!File.Exists(Path.Combine(stock,"wing.smr"))&&!store.NeedsRebuild(prior),"Stock project emitted geometry");
        var priorFile=Path.Combine(stock,"projects",original.Id+".vinyl");
        var priorBytes=File.ReadAllBytes(priorFile);
        await store.Publish(project,png,log);
        var current=store.Current();var dir=Path.Combine(store.Folder,"sets",current.Generation);
        Expect(current.Works.Count==2&&!store.NeedsRebuild(current)&&current.Works[0].Token!=current.Works[1].Token,"Expected independent workshop cards");
        Expect(File.ReadAllBytes(Path.Combine(dir,"projects",original.Id+".vinyl")).SequenceEqual(priorBytes),"Original project changed");
        Expect(!File.Exists(Path.Combine(dir,"wing.smr"))&&store.OpenItem(project.Id).Parts.SequenceEqual(project.Parts),"Part could not be restored");
        var marker=Path.Combine(dir,"ready");
        var ready=File.ReadAllText(marker);
        Expect(ready.StartsWith("VINYL2\n"),"Native solid should not require any mesh changes");
        File.WriteAllText(marker,ready.Replace("VINYL2","VINYL3"));
        Expect(store.NeedsRebuild(current),"Incomplete set should not be activated");
        File.WriteAllText(marker,ready);
        // The normal pruning pass keeps only two generations. Snapshot
        // the minimal pair inside the QA directory for independent checks.
        var audit=Path.Combine(root,"audit",current.Generation);
        Directory.CreateDirectory(audit);
        foreach(var name in new[]{"manifest.json","ready","shop.smr","story.smr","paint.smr","text.smr"})
            File.Copy(Path.Combine(dir,name),Path.Combine(audit,name));
        store.Rollback();Expect(store.Current().Generation==prior.Generation,"Rollback to stock");
        store.Rollback();Expect(store.Current().Generation==current.Generation,"Rollback to parts");
        log("Separate cards, unchanged stock project, receipt, open and rollback passed");
        bool denied=false;
        try{await store.Publish(previewOnly,png,log);}
        catch(InvalidOperationException ex) when(ex.Message.Contains("Детали кузова")||ex.Message.Contains("Body parts")){denied=true;}
        Expect(denied&&store.Current().Generation==current.Generation&&store.Current(true).Generation==prior.Generation,"Invalid projection activated or broke rollback");
        log("Native bridge rejected incompatible projection without switching sets");
        await store.Publish(domDesign,Atlas.Encode(2048,2048,splitter),log);
        var mixed=store.Current();
        Expect(mixed.Works.Count==3&&!store.NeedsRebuild(mixed),"Mixed set");
        await store.Remove(project.Id,log);
        var factory=store.Current();
        Expect(factory.Works.Count==2&&!store.NeedsRebuild(factory)&&
               !File.Exists(Path.Combine(store.Folder,"sets",factory.Generation,"wing.smr"))&&
               store.OpenItem(domDesign.Id).Parts.SequenceEqual(domDesign.Parts),"Native splitter should be atlas-only");
        log("Mixed set, removal of last wing and atlas-only publication passed");
        await store.Publish(plain,empty,log);
        var material=store.Current();
        Expect(!store.NeedsRebuild(material)&&store.OpenItem(plain.Id).Parts.SequenceEqual(plain.Parts),"Material-only set");
        await store.Publish(project,png,log);
        var shared=store.Current();
        Expect(shared.Works.Count==4&&!store.NeedsRebuild(shared)&&
               store.OpenItem(plain.Id).Parts.Single().Color=="#6333AB"&&store.OpenItem(project.Id).Parts.Single().Color==green,
               "Independent designs on one fitted part");
        log("Material-only and two independent paints on the same spoiler passed");
        async Task<uint[]> Bake(Vehicle car,Design d){
            var art=new Artwork(d,car,sprites);
            return await Task.Run(()=>Atlas.Bake(car,art));
        }
    }
}
#endif
