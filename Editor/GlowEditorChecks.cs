#if QA
using System.Windows.Controls;

namespace VinylStudio;
public partial class MainWindow
{
    // Use --offline with a disposable root. An optional reference.vinyl
    // and its raw reference.glow exercise preservation of an existing card.
    async Task GlowEditorChecks(string root,Action<string> log,bool publish)
    {
        Expect(Path.GetFullPath(store.Folder)==Path.GetFullPath(Path.Combine(root,"Library")),"Isolated library required");
        string At(string name)=>Path.Combine(root,name);
        static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Tick(CheckBox box){
            box.IsChecked=box.IsChecked!=true;
            box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        var image=Design.NewId();
        var layer=new Decal{Shape=Shape.Image,Asset=image,Plane=Plane.Atlas,Width=100,Height=100,Name="Two colours"};
        var d=new Design{Layers=[layer]};
        d.Assets[image]=Atlas.Encode(4,1,[0xffff0080,0xffff0080,0xff00ff40,0xff00ff40]);
        await LoadDesign(d,null);
        SetLighting(Lighting.Day);
        Tick(GlowToggle);
        Expect(layer.Glowing&&lighting==Lighting.Night&&dirty,"Enable glow");
        GlowLevel.Value=4;
        Expect(layer.Glow?.Level==4,"Set brightness");
        Click(lightingButtons[Lighting.GlowOnly]);
        Click(GlowPicker);
        Expect(samplingGlow&&PreviewLighting==Lighting.Day,"Daylight colour picker");
        await Shot(root,"picker",1100,650);
        Point? hit=null;
        for(int y=15;y<Stage.ActualHeight&&hit==null;y+=4)
        for(int x=50;x<Stage.ActualWidth;x+=4){
            var p=HitPart(new Point(x,y));
            if(p is {Part:0} surface && surface.Uv.X is >.01f and <.3f && surface.Uv.Y is >.01f and <.99f){
                hit=new Point(x,y);break;
            }
        }
        Expect(hit!=null,"Missing 3D sample");
        SampleGlowAt(hit!.Value);
        Expect(!samplingGlow&&layer.Glow?.Colour=="#FF0080"&&PreviewLighting==Lighting.GlowOnly,"3D colour selection");
        GlowRange.Value=7;
        Expect(layer.Glow?.Tolerance==7,"Colour tolerance");
        History(past,future);Expect(Current?.Glow?.Tolerance==12,"Undo tolerance");
        History(future,past);Expect(Current?.Glow?.Tolerance==7,"Redo tolerance");
        await Shot(root,"selector");
        Click(ClearGlowColour);Expect(Current?.Glow?.Colour==null,"Clear filter");
        SetView("UV");Click(GlowPicker);await Settle();
        var area=SelectionOverlay.Viewport(Stage.ActualWidth,Stage.ActualHeight,true);
        var uv=vehicle!.Faces.Where(f=>f.Kind==1)
            .Select(f=>vehicle.Interpolate(f,1/3f,1/3f).Uv)
            .First(v=>v.X is >.7f and <.99f && v.Y is >.01f and <.99f);
        SampleGlowAt(new Point(area.X+area.Width*uv.X,area.Y+area.Height*uv.Y));
        Expect(Current?.Glow?.Colour=="#00FF40","UV colour selection");
        await Shot(root,"uv-light");
        var sample=doc.Copy();
        sample.Name="Light sample";
        sample.Save(At("sample.vinyl"));
        var car=vehicle;
        var testInk=new Artwork(sample,car,sprites);
        var export=await Task.Run(()=>Atlas.ForMod(car,testInk));
        Expect(export.Glow!=null&&export.Glow.Contains((byte)4),"Nonempty export");
        Expect((await Task.Run(()=>Atlas.Png(car,testInk))).SequenceEqual(export.Png),"Day PNG mismatch");
        log("3D + UV sampling, level, history, colour tolerance and atlas parity passed");
        await LoadDesign(Design.Sample(),null);
        SetLighting(Lighting.Day);
        Tick(GlowToggle);
        await Shot(root,"text-light",1220,740);
        Tick(GlowToggle);
        Click(lightingButtons[Lighting.GlowOnly]);
        await Shot(root,"no-light");
        Expect(!doc.HasGlow&&EmptyGlow.IsVisible,"No-light hint");
        if(File.Exists(At("reference.vinyl"))){
            var existing=Design.Load(At("reference.vinyl"));
            var mask=File.ReadAllBytes(At("reference.glow"));
            GlowData.Check(mask);
            existing.GlowMap=mask;existing.UseGlowMap=true;
            existing.Save(At("lit.vinyl"));
            await LoadDesign(Design.Load(At("lit.vinyl")),At("lit.vinyl"));
            Expect(doc.Id==existing.Id&&doc.Version==3&&doc.GlowMap!.SequenceEqual(mask),"Save fixed map");
            Tick(FixedGlowToggle);Expect(!doc.HasGlow,"Disable reference map");
            Tick(FixedGlowToggle);Expect(doc.HasGlow,"Enable reference map");
            ChooseTool(EditTool.Pointer);
            foreach(var mode in Enum.GetValues<Lighting>()){
                SetLighting(mode);await Shot(root,mode.ToString());
            }
            SetView("Left");await Shot(root,"side-light");
            var ink=new Artwork(doc,vehicle!,sprites);
            var pair=await Task.Run(()=>Atlas.ForMod(vehicle!,ink));
            File.WriteAllBytes(At("baked.glow"),pair.Glow!);
            File.WriteAllBytes(At("day.png"),pair.Png);
            Expect(pair.Glow!.SequenceEqual(mask),"Mask changed on export");
            log($"Reference map round trip passed for {mask.Count(x=>x!=0)} texels");
            if(publish){
                var old=store.Current();
                var entry=old.Works.Single(i=>i.Id==doc.Id);
                string FileOf(Studio.Library lib,string id)=>Path.Combine(store.Folder,"sets",lib.Generation,"projects",id+".vinyl");
                Expect(Design.ReadAtlas(FileOf(old,doc.Id)).SequenceEqual(pair.Png),"Original atlas changed");
                await store.Publish(doc,pair.Png,log,pair.Glow);
                var next=store.Current();
                Expect(next.Works.Count==old.Works.Count&&next.Works.Single(i=>i.Id==doc.Id).Token==entry.Token,"Card identity");
                foreach(var sibling in old.Works.Where(i=>i.Id!=doc.Id)){
                    Expect(File.ReadAllBytes(FileOf(old,sibling.Id)).SequenceEqual(File.ReadAllBytes(FileOf(next,sibling.Id))),"Sibling changed");
                }
                Expect(store.OpenItem(doc.Id).GlowMap!.SequenceEqual(mask),"Missing embedded project");
                Expect(GlowData.ReadBaked(FileOf(next,doc.Id)).SequenceEqual(mask),"Missing baked mask");
                log("Reference ID, token, daylight, mask and unedited siblings preserved");
            }
        }
        if(!publish)return;
        await store.Publish(sample,export.Png,log,export.Glow);
        var first=store.Current();
        Expect(first.Works.Single(x=>x.Id==sample.Id).Glow,"Published mask");
        await store.Rebuild(log);
        var rebuilt=store.Current();
        foreach(var item in first.Works.Where(x=>x.Glow)){
            byte[] Read(Studio.Library lib)=>GlowData.ReadBaked(Path.Combine(store.Folder,"sets",lib.Generation,"projects",item.Id+".vinyl"));
            Expect(Read(first).SequenceEqual(Read(rebuilt)),"Mask changed after rebuild");
        }
        Expect(!Directory.Exists(Path.Combine(store.Folder,"sets",rebuilt.Generation,"images")),"Temporary masks left behind");
        store.Rollback();Expect(store.Current().Generation==first.Generation,"Rollback");
        log("Added design, rebuilt all lit projects and rolled back");
    }
}
#endif
