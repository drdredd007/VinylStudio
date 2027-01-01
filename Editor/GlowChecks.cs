#if QA
using System.IO.Compression;

namespace VinylStudio;

internal static class GlowChecks
{
    // One small UV triangle. CI never needs game or user assets.
    static Vehicle Fixture()
    {
        using var s=new MemoryStream();
        using var w=new BinaryWriter(s);
        w.Write(0x33484556);w.Write(0);w.Write(3);w.Write(1);w.Write(3);w.Write(1);
        foreach(var p in new[]{Vector3.Zero,Vector3.UnitX,new Vector3(0,1,1)}){
            w.Write(p.X);w.Write(p.Y);w.Write(p.Z);
            w.Write(0f);w.Write(0f);w.Write(1f);
            w.Write(p.X);w.Write(p.Y);w.Write((byte)0);
        }
        w.Write(0);w.Write(1);w.Write(2);w.Write((byte)1);
        return new Vehicle(s.ToArray());
    }
    static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
    static void Invalid(Action load)
    {
        try{load();throw new InvalidOperationException("Accepted invalid glow data");}
        catch(InvalidDataException){}
    }
    internal static void Smoke(string root)
    {
        var car=Fixture();
        var cache=new SpriteCache();
        var key=Design.NewId();
        var image=new Decal{Shape=Shape.Image,Asset=key,Plane=Plane.Atlas,Width=100,Height=100,Glow=new(true,4,"#FF0080",0)};
        var design=new Design{Layers=[image]};
        design.Assets[key]=Atlas.Encode(2,1,[0xffff0080,0xff00ff40]);
        Artwork Art()=>new(design,car,cache,0);
        var left=Atlas.SurfaceAt(car,new(.25f,.125f))??throw new Exception("UV pick failed");
        var right=left with{Uv=new(.75f,.125f)};
        Check(Atlas.SurfaceAt(car,new(.9f,.9f))==null,"UV pick outside painted mesh");
        Vector4 Render(Surface point,out float power){
            var art=Art();
            var pixel=art.SampleLit(point,out power);
            Check(pixel==art.Sample(point),"Glow changed daylight ink");
            return pixel;
        }
        var rgb=Render(left,out var amount);
        Check(amount==GlowData.Gain[4]&&GlowPreview.Emission(rgb,amount).X>1,"Brightness");
        Check(Art().SelectedColour(left) is {} sampled&&Vector3.Distance(sampled,Artwork.Rgb("#FF0080"))<.001f,"Unlit eyedropper");
        Render(right,out amount);Check(amount==0,"Non-matching colour");
        image.Glow=image.Glow with{Tolerance=100};
        Render(right,out amount);Check(amount==GlowData.Gain[4],"Colour tolerance");
        image.Glow=image.Glow with{Tolerance=0};
        var top=new Decal{Plane=Plane.Atlas,Width=100,Height=100};
        design.Layers.Add(top);
        Render(left,out amount);Check(amount==0&&Art().SelectedColour(left)==null,"Occluded ink");
        top.Opacity=50;
        Render(left,out amount);Check(amount==GlowData.Gain[4]*.5f,"Partial occlusion");
        top.Visible=false;image.Visible=false;
        Render(left,out amount);Check(amount==0&&!Art().HasGlow,"Hidden ink");
        image.Visible=true;
        image.Opacity=50;
        Check(Render(left,out amount).W==.5f&&amount==GlowData.Gain[4]*.5f,"Ink opacity");
        image.Opacity=100;
        var copy=design.Copy();copy.Layers[0].Glow=new(false,2);
        Check(!copy.HasGlow&&design.HasGlow,"Layer history shares glow");
        var mask=new byte[64*64];
        var lit=Atlas.Bake(car,Art(),64,false,null,mask);
        Check(lit.SequenceEqual(Atlas.Bake(car,new Artwork(copy,car,cache),64)),"Day pixels changed");
        Check(mask[8*64+12]==4&&mask[8*64+48]==0,"Masked UV bake");
        var file=Path.Combine(root,"Lighting.vinyl");
        design.Save(file);var saved=Design.Load(file);
        Check(saved.Version==3&&saved.Layers[0].Glow==image.Glow,"Missing project lighting");
        foreach(var invalid in new GlowSettings[]{new(Level:0),new(Level:6),new(Colour:"pink"),new(Tolerance:101)}){
            copy.Layers[0].Glow=invalid;
            Invalid(copy.Validate);
        }
        var fixedMap=new byte[GlowData.Size];
        fixedMap[256*Atlas.Dimension+1536]=5;
        design.GlowMap=fixedMap;design.UseGlowMap=true;
        Render(right,out amount);Check(amount==GlowData.Gain[5],"Fixed UV overlay");
        design.Save(file);saved=Design.Load(file);
        Check(saved.UseGlowMap==true&&fixedMap.SequenceEqual(saved.GlowMap!),"Embedded UV mask round trip");
        saved.UseGlowMap=false;saved.Save(file);
        Check(Design.Load(file).UseGlowMap==false,"Disabled UV mask");
        using(var z=ZipFile.Open(file,ZipArchiveMode.Update))z.GetEntry(GlowData.Fixed)!.Delete();
        Invalid(()=>Design.Load(file));
        Invalid(()=>GlowData.Check([1]));
        fixedMap[0]=6;
        Invalid(()=>GlowData.Check(fixedMap));
        var halo=new GlowPreview.Bloom(17,17);
        var transparent=new uint[17*17];
        halo.Add(8*17+8,Vector3.One);
        halo.Apply(transparent);
        Check(transparent.Any(p=>p>>24>0)&&transparent.All(p=>p>>24<255),"Opaque halo in night preview");
        Console.WriteLine("Glow, colour filter, occlusion, UV picking, daylight parity and v3 projects passed.");
    }
}
#endif
