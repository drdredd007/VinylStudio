#if QA
using System.IO.Compression;
using ImageMagick;
namespace VinylStudio;

internal static class ImageChecks
{
    static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}

    // Synthetic images only. Runs against both the dotnet host and the published apphost.
    internal static async Task Smoke(string root)
    {
        string dir=Directory.CreateDirectory(Path.Combine(root,"images")).FullName;
        var project=new Design();
        async Task<ImageImport> Import(string name,byte[] bytes){
            string path=Path.Combine(dir,name);
            File.WriteAllBytes(path,bytes);
            ImageImport image;
            try{image=await ImageImport.Read(path);}
            catch(Exception e){throw new InvalidDataException("Import failed for "+name,e);}
            Check(bytes.SequenceEqual(File.ReadAllBytes(path)),"Source changed");
            File.Delete(path);
            var id=Design.NewId();
            project.Layers.Add(new(){Shape=Shape.Image,Asset=id,Name=image.Name});
            project.Assets[id]=image.Bytes;
            return image;
        }
        using var sample=new MagickImage(MagickColors.Red,32,16);
        var png=sample.ToByteArray(MagickFormat.Png);
        var jpeg=sample.ToByteArray(MagickFormat.Jpeg);
        Check((await Import("test.jpg",png)).Bytes.SequenceEqual(png),"PNG was re-encoded");
        Check((await Import("test.png",jpeg)).Bytes.SequenceEqual(jpeg),"JPEG was re-encoded");
        foreach(var format in new[]{MagickFormat.WebP,MagickFormat.Avif,MagickFormat.Tiff,MagickFormat.Gif,
            MagickFormat.Bmp,MagickFormat.Psd,MagickFormat.Tga,MagickFormat.Dds,MagickFormat.Qoi}){
            string name=format==MagickFormat.Avif?"рисунок.png":"texture."+format;
            var image=await Import(name,sample.ToByteArray(format));
            Check(image.Width==32&&image.Height==16&&image.Bytes[0]==137,"Bad dimensions or encoding for "+format);
            var pixel=Sprite.FromImage(image.Bytes).Sample(.5f,.5f);
            Check(pixel.X>.8&&pixel.Y<.15&&pixel.Z<.15&&pixel.W>.95,"Colour changed for "+format);
        }
        var svg="""<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"><rect width="20" height="20" fill="#ff0000" opacity=".5"/></svg>"""u8.ToArray();
        var vector=await Import("logo",svg);
        var s=Sprite.FromImage(vector.Bytes);
        Check(s.W==2048&&s.H==1024&&s.Sample(.2f,.5f).W is >.48f and <.52f&&s.Sample(.8f,.5f).W==0,"SVG rasterization or transparency");
        using var zip=new MemoryStream();
        using(var file=new ZipArchive(zip,ZipArchiveMode.Create,true)){
            using var entry=file.CreateEntry("mergedimage.png").Open();entry.Write(png);
        }
        Check((await Import("flattened.kra",zip.ToArray())).Bytes.SequenceEqual(png),"Merged preview");
        using var animation=new MagickImageCollection();
        animation.Add(new MagickImage(MagickColors.Red,16,16));animation.Add(new MagickImage(MagickColors.Blue,16,16));
        var still=await Import("animated.gif",animation.ToByteArray(MagickFormat.Gif));
        Check(Sprite.FromImage(still.Bytes).Sample(.5f,.5f).X>.9,"Animation did not select the first frame");
        foreach(var (name,content) in new (string,byte[])[]{
            ("broken.png",[1,2,3]),("empty.jpg",[]),("document.pdf","%PDF-1.6"u8.ToArray()),
            ("broken.webp","RIFF    WEBP"u8.ToArray()),("excess.ppm","P3\n8200 1\n255\n255 0 0\n"u8.ToArray())}){
            var path=Path.Combine(dir,name);File.WriteAllBytes(path,content);
            try{await ImageImport.Read(path);throw new Exception("Invalid file accepted: "+name);}
            catch(InvalidDataException){}
        }
        string saved=Path.Combine(dir,"images.vinyl");
        project.Save(saved);
        var reopened=Design.Load(saved);
        foreach(var (key,bytes) in project.Assets)Check(reopened.Assets[key].SequenceEqual(bytes),"Round trip");
        // Optional isolated corpus for hardware/OS codec variants. Never put personal images in CI.
        string samples=Path.Combine(root,"samples");
        if(Directory.Exists(samples)){
            int failed=0;
            using var log=new StreamWriter(Path.Combine(root,"samples.txt")){AutoFlush=true};
            foreach(var file in Directory.GetFiles(samples).Order()){
                try{
                    var item=await ImageImport.Read(file);
                    var pixel=Sprite.FromImage(item.Bytes).Sample(.5f,.5f);
                    log.WriteLine($"OK {Path.GetFileName(file)} {item.Width}x{item.Height} {pixel}");
                }catch(Exception e){log.WriteLine($"FAIL {Path.GetFileName(file)} {e.Message}");failed++;}
            }
            Check(failed==0,$"{failed} sample(s) could not be decoded");
        }
        File.WriteAllText(Path.Combine(root,"IMAGES-PASS"),$"{project.Assets.Count} imports, transparency, first frame, safe rejection and project round trip passed.");
    }
}

public partial class MainWindow
{
    Func<Microsoft.Win32.OpenFileDialog,string[]>? testPicker;
    string testImportError="";
    async Task ImageLayerChecks(string root,Action<string> log)
    {
        await LoadDesign(new Design(),null);
        string source=Path.Combine(root,"input");
        var files=Directory.GetFiles(source).Order().ToArray();
        Expect(files.Length>0,"Provide an image fixture under input");
        bool picked=false;
        testPicker=dialog=>{
            picked=dialog.Multiselect&&dialog.Filter.Contains("*.avif")&&dialog.Filter.EndsWith("|*.*");
            return [files[0]];
        };
        var button=(System.Windows.Controls.Button)AddButtons.Children[1];
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        for(int i=0;i<800&&busy;i++)await Task.Delay(50);
        Expect(picked&&!busy&&doc.Layers.Count==1&&dirty,"Image button "+testImportError);
        var layer=doc.Layers[0];
        var (w,h)=Sprite.ValidateImage(doc.Assets[layer.Asset]);
        log($"Button {w}x{h}, embedded {doc.Assets[layer.Asset].Length} bytes");
        SetView("Left");await Shot(root,"artwork");
        var first=new Artwork(doc,vehicle!,sprites);
        var atlas=await Task.Run(()=>Atlas.Png(vehicle!,first));
        Expect(atlas.Length>0,"Missing UV atlas");
        File.WriteAllBytes(Path.Combine(root,"atlas.png"),atlas);
        var project=Path.Combine(root,"image.vinyl");
        doc.Save(project);
        await LoadDesign(Design.Load(project),project);
        var second=new Artwork(doc,vehicle!,new SpriteCache());
        var exported=await Task.Run(()=>Atlas.Png(vehicle!,second));
        Expect(atlas.SequenceEqual(exported),"UV atlas changed after reopening");
        log("Fresh render and export after project reload passed");
        var bad=Path.Combine(root,"invalid.png");
        File.WriteAllText(bad,"Not an image");
        var drop=new DataObject();
        drop.SetData(DataFormats.FileDrop,new[]{bad}.Concat(files).ToArray());
        await DropFiles(drop);
        Expect(!busy&&testImportError.StartsWith("invalid.png")&&!testImportError.Contains('\n')&&doc.Layers.Count==files.Length+1,"Drop "+testImportError);
        Expect(doc.Assets[layer.Asset].SequenceEqual(doc.Assets[doc.Layers[1].Asset]),"Button and drop differ");
        UndoClick(this,new RoutedEventArgs());Expect(doc.Layers.Count==files.Length,"Undo import");
        RedoClick(this,new RoutedEventArgs());Expect(doc.Layers.Count==files.Length+1,"Redo import");
        log($"Drag and drop, {files.Length} valid and 1 invalid, undo/redo passed");
        testPicker=null;
    }
}
#endif
