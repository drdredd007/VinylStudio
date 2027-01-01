#if QA
using System.Windows.Threading;
namespace VinylStudio;
static class SelfTest
{
   public static async Task Run(string[] args)
   {
       Ui.Language=Environment.GetEnvironmentVariable("VINYL_TEST_LANGUAGE")=="en"?"en":"ru";
       var studio=new Studio(args[1],args[2]);
       var win=new MainWindow(studio);
       try{await win.Offline(args[2],args.Skip(3).FirstOrDefault()??"quick");}finally{win.EndOffline();}
   }
}
public partial class MainWindow
{
   public void EndOffline(){dirty=false;busy=false;}
   static void Expect(bool yes,string msg){if(!yes)throw new Exception(msg);}
   static void Snap(FrameworkElement el,string p,int w,int h,Point origin=default)
   {
       var b=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
       el.UpdateLayout();
       var canvas=new DrawingVisual();
       using(var dc=canvas.RenderOpen()){
          dc.DrawRectangle(Brush("#1C2023"),null,new Rect(0,0,w,h));
          dc.DrawRectangle(new VisualBrush(el){Stretch=Stretch.Fill,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(origin,new Size(w,h))},null,new Rect(0,0,w,h));
       }
       b.Render(canvas);
       var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(b));
       using var outFile=File.Create(p);enc.Save(outFile);
   }
   async Task Settle()
   {
       for(int i=0;i<800;i++){
          Page.UpdateLayout();
          await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
          if(!pending&&!rendering)break;
          await Task.Delay(20);
       }
       Expect(CarImage.Source!=null,"No preview "+Status.Text);
   }
   async Task Shot(string root,string name,int w=1472,int h=856)
   {
       Width=w;Height=h;Page.Width=w;Page.Height=h;Page.Measure(new Size(w,h));Page.Arrange(new Rect(0,0,w,h));Page.UpdateLayout();
       await Settle();
       File.AppendAllText(Path.Combine(root,"report.txt"),$"view {name} visible={Page.IsVisible} size={Page.ActualWidth},{Page.ActualHeight} preview={CarImage.Source?.Width} status={Status.Text}\n");
       if(name=="editor"&&CarImage.Source is BitmapSource shot){var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(shot));using var fs=File.Create(Path.Combine(root,"car.png"));enc.Save(fs);}
       Snap(Page,Path.Combine(root,name+".png"),w,h);
   }
   static void MakeIcon(string root)
   {
       int[] sizes=[16,24,32,48,64,128,256];
       var blobs=new List<byte[]>();
       foreach(var px in sizes){
           var v=new DrawingVisual();
           using(var dc=v.RenderOpen()){
              dc.PushTransform(new ScaleTransform(px/256.0,px/256.0));
              dc.DrawRoundedRectangle(Brush("#D3FA63"),null,new Rect(2,2,252,252),49,49);
              dc.DrawGeometry(Brush("#1C2023"),null,Geometry.Parse("M22 58 L73 58 L99 147 L151 58 L198 58 L111 204 L72 204 Z M215 58 L233 58 L146 204 L128 204 Z"));
              dc.Pop();
           }
           var bmp=new RenderTargetBitmap(px,px,96,96,PixelFormats.Pbgra32);
           bmp.Render(v);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
           using var m=new MemoryStream();enc.Save(m);blobs.Add(m.ToArray());
       }
       using var output=new BinaryWriter(File.Create(Path.Combine(root,"VinylStudio.ico")));
       output.Write((ushort)0);output.Write((ushort)1);output.Write((ushort)sizes.Length);
       int offset=6+16*sizes.Length;
       for(int i=0;i<sizes.Length;i++){
           output.Write((byte)sizes[i]);output.Write((byte)sizes[i]);output.Write((ushort)0);output.Write((ushort)1);output.Write((ushort)32);
           output.Write(blobs[i].Length);output.Write(offset);offset+=blobs[i].Length;
       }
       foreach(var blob in blobs)output.Write(blob);
   }
   async Task CheckFleet(string root,Action<string> log)
   {
       // The test output owns a separate library. Prepare fifteen old-format
       // projects, then add a sixteenth with the same path used by the editor.
       string[] codes=["cometretro","cometretro","buccaneer","infernus2","avarus","zombieb",
           "manchez","nightblade2","banshee","coquette2","carbonizzare","jugular",
           "windsor2","gauntlet5","montagnepu","neon"];
       string legacy=Design.NewId();
       string source=Path.Combine(store.Folder,"sets",legacy);
       Expect(Path.GetFullPath(store.Folder)==Path.GetFullPath(Path.Combine(root,"Library"))&&
           !Path.Exists(store.Folder),"Fleet check requires a fresh, isolated folder");
       Directory.CreateDirectory(Path.Combine(source,"projects"));
       Directory.CreateDirectory(Path.Combine(source,"images"));
       var designs=new List<Design>();
       var images=new List<byte[]>();
       for(int i=0;i<codes.Length;i++){
           var d=Design.Sample();
           d.Code=codes[i];
           d.Name=i%2==0?$"Волна {i+1:D2}":$"Sprint {i+1:D2}";
           d.Description=$"Test {i+1} / {d.Code}";
           d.Layers[1].Color=i%2==0?"#1669FB":"#EB4721";
           d.Layers[7].Text=$"{i+1:D2}";
           d.Mid=store.Find(d.Code).Slots[i==1?1:0].Mid;
           d.Primary=true;
           var car=await store.ReadVehicle(d.Code);
           var artwork=new Artwork(d,car,sprites);
           var png=await Task.Run(()=>Atlas.Png(car,artwork));
           designs.Add(d);images.Add(png);
           if(i<codes.Length-1){
               d.Save(Path.Combine(source,"projects",d.Id+".vinyl"));
               File.WriteAllBytes(Path.Combine(source,"images",d.Id+".png"),png);
           }
           log($"Baked {i+1} / {codes.Length}   {d.Code}   {png.Length} B");
       }
       var works=designs.Take(codes.Length-1).Select(d=>new{d.Id,d.Name,d.Code,d.Mid,d.Primary});
       File.WriteAllText(Path.Combine(source,"manifest.json"),JsonSerializer.Serialize(new{generation=legacy,works},Design.Json));
       File.WriteAllText(Path.Combine(source,"ready"),"VINYL1");
       File.WriteAllText(Path.Combine(store.Folder,"legacy-active.txt"),legacy);
       File.WriteAllText(Path.Combine(store.Folder,"active.txt"),"off");
       await store.Publish(designs[^1],images[^1],log);
       var active=store.Current();
       var dir=Path.Combine(store.Folder,"sets",active.Generation);
       Expect(active.Works.Count==codes.Length&&!store.NeedsRebuild(active)&&!Directory.Exists(Path.Combine(dir,"images")),
           "Incomplete mixed vehicle library");
       for(int i=0;i<codes.Length;i++){
           var row=active.Works[i];
           var d=store.OpenItem(row.Id);
           Expect(row.Id==designs[i].Id&&row.Token==i&&row.Code==codes[i]&&row.Name==designs[i].Name&&
               row.Mid==Slot.Separate&&!row.Primary&&d.Description==designs[i].Description&&
               Design.ReadAtlas(Path.Combine(dir,"projects",row.Id+".vinyl")).SequenceEqual(images[i]),
               $"Unexpected mixed library record {i} / {row.Code}");
       }
       var extra=designs[^1].Copy();
       extra.Id=Design.NewId();
       bool rejected=false;
       try{await store.Publish(extra,images[^1],log);}catch(InvalidOperationException){rejected=true;}
       Expect(rejected&&active.Generation==store.Current().Generation,"A seventeenth item changed the set");
       log($"Verified {codes.Length} projects for {codes.Distinct().Count()} vehicles. The previous files and the active set are separate.");
   }
   async Task AllCars(string root,Action<string> log)
   {
       int ok=0;
       using(var f=new StreamWriter(Path.Combine(root,"cars.tsv"))){
          foreach(var car in store.Cars){
             try{
                var m=await store.ReadVehicle(car.Code);
                var ink=new Artwork(doc,m,sprites);
                var uv=await Task.Run(()=>Atlas.Bake(m,ink,320));
                var scene=new Scene(m,510,290,new Camera(26,15,1));
                var pic=scene.Draw(ink);
                int filled=uv.Count(c=>c>>24>8);
                if(filled==0)throw new Exception("No painted texels");
                f.WriteLine($"{car.Code}\t{filled}\t{m.Size.X:F2}\t{m.Size.Y:F2}\t{m.Size.Z:F2}\t{m.Wheels.Length}");
                if(car.Code is "buccaneer" or "italirsx" or "sultan" or "carbonizzare" or "banshee" or "bison" or "bati" or "bmx" or "thrax" or "brawler" or "caracara4x4" or "infernus2"||m.Wheels.Length==2){
                   var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(pic));
                   using var fs=File.Create(Path.Combine(root,car.Code+".png"));enc.Save(fs);
                }
                ok++;
             }catch(Exception e){log("ERROR "+car.Code+" "+e.Message);}
             if(ok%25==0){log("Read, rendered and baked "+ok);f.Flush();}
          }
       }
       log($"Read/render/bake: {ok} of {store.Cars.Count}");Expect(ok==store.Cars.Count,"Car verification failed");
   }
   async Task SampleSamurai(string root)
   {
      string source=Path.Combine(root,"art.png");
      if(!File.Exists(source))return;
      await LoadDesign(new Design{Name="SAMURAI",Code="cometretro",Base="#A8B1B6"},null);
      await ImportImages([source]);
      FitAtlasClick(this,new RoutedEventArgs());doc.Layers[^1].Name="SAMURAI  ·  Comet Retro";Refresh();
      doc.Save(Path.Combine(root,"SAMURAI.vinyl"));
      await Shot(root,"samurai",1472,856);
      camera=new(138,19,1);RequestDraw();await Shot(root,"samurai_left",1360,820);
   }
   async Task DialogChecks(string root,Action<string> log)
   {
       var error="";
       void InvokeClose(string file,string button,int index=-1)
       {
           Dispatcher.InvokeAsync(()=>{
             var dlg=Application.Current.Windows.OfType<Dialogs>().FirstOrDefault(w=>w.IsVisible);
             if(dlg==null){error="Missing dialog "+file;return;}
             try {
                dlg.UpdateLayout();
                Snap((FrameworkElement)dlg.Content,Path.Combine(root,file+".png"),(int)dlg.ActualWidth,(int)dlg.ActualHeight);
                IEnumerable<DependencyObject> Nodes(DependencyObject node){
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){
                       var child=VisualTreeHelper.GetChild(node,i);yield return child;
                       foreach(var sub in Nodes(child))yield return sub;
                    }
                }
                if(index>=0)Nodes(dlg).OfType<System.Windows.Controls.ListBox>().First().SelectedIndex=index;
                var b=Nodes(dlg).OfType<System.Windows.Controls.Button>().First(x=>Equals(x.Content,button));
                b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
             } catch(Exception e){error=e.ToString();dlg.Close();}
           },DispatcherPriority.ApplicationIdle);
       }
       InvokeClose("colors",T("Применить","Apply"));
       var col=Dialogs.PickColor(this,T("Цвет слоя","Layer colour"),"#3191AC");
       Expect(error==""&&col=="#3191AC","Colour "+error);
       InvokeClose("chooser",T("Выбрать","Select"),2);var chosen=Dialogs.ChooseModel(this,store.Cars,doc.Code);
       Expect(error==""&&chosen?.Code==store.Cars[2].Code,"Picker "+error);
       InvokeClose("confirm",T("Отмена","Cancel"));bool ok=Dialogs.Confirm(this,store,doc);
       Expect(error==""&&!ok,"Confirm "+error);
       InvokeClose("help",T("Понятно","Got it"));Dialogs.Help(this);Expect(error=="","Help "+error);
       InvokeClose("library",T("Закрыть","Close"));Dialogs.Library(this,store);Expect(error=="","Library "+error);
       await Settle();
       InvokeClose("connection",T("Закрыть","Close"));Dialogs.IntegrationWindow(this,store.Location,link);Expect(error=="","Integration "+error);
       var real=link;
       if(real.Ready)Expect(real.Native&&real.Managed&&real.Expanded,"Native ASI recognition "+real.Mode);
       log("Selected runner "+real.Build+" · "+real.Mode);
       var stock=new LinkStatus(LinkMode.Available,"0.8.1",T("В папке модов нет VinylStudio.asi.","VinylStudio.asi is not installed in the mods folder."),CanInstall:true,Native:true);
       ApplyIntegration(stock);RefreshCards();
       await Shot(root,"stock",1100,650);
       Expect(ConnectButton.IsVisible&&!PublishButton.IsEnabled&&TitleBox.ActualWidth>120,"Unlinked header layout");
       InvokeClose("install",T("Закрыть","Close"));Dialogs.IntegrationWindow(this,store.Location,stock);Expect(error=="","Installer "+error);
       ApplyIntegration(real);RefreshCards();
       var sample=doc.Copy();double before=Current!.Width;
       SetParam(2,31.5);Expect(Math.Abs(Current!.Width-31.5)<.01,"Size change");UndoClick(this,new RoutedEventArgs());Expect(Current!.Width==before,"Undo size");
       AddLayer(Shape.Star);var layer=Current!;SetParam(4,-63);Expect(layer.Angle==-63,"Angle");
       layer.Color="#4A5385";DuplicateClick(this,new RoutedEventArgs());Expect(doc.Layers.Count==sample.Layers.Count+2,"Duplicate");
       LowerClick(this,new RoutedEventArgs());RaiseClick(this,new RoutedEventArgs());DeleteClick(this,new RoutedEventArgs());
       Expect(doc.Layers.Count==sample.Layers.Count+1,"Delete");await LoadDesign(sample,null);
       await Shot(root,"minimum",1088,620);await Shot(root,"wide",1920,920);
       log("Model picker, colour, confirm, help, library, sizing, undo, clone and delete passed");
   }
   public async Task Offline(string root,string mode)
   {
       void Log(string text)=>File.AppendAllText(Path.Combine(root,"report.txt"),text+Environment.NewLine);
       WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.NoResize; WindowStartupLocation=WindowStartupLocation.Manual; ShowInTaskbar=false; ShowActivated=false; Left=-24000;Top=-16000;Opacity=0; Show();
       if(mode is "setup" or "updates"){
          string lang=Ui.Language;
          foreach(var locale in new[]{"en","ru"}){
              Ui.Language=locale;
              var picker=Dialogs.SetupWindow(null,null);
              picker.WindowStartupLocation=WindowStartupLocation.Manual;picker.Top=-12000;picker.Left=-16000;
              picker.ShowInTaskbar=false;picker.ShowActivated=false;picker.Opacity=0;
              picker.Show();
              await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
              var panel=(FrameworkElement)picker.Content;panel.UpdateLayout();
              Snap(panel,Path.Combine(root,"setup-"+locale+".png"),(int)panel.ActualWidth,(int)panel.ActualHeight);
              picker.Close();
              if(mode=="updates"){
                  var preferences=Dialogs.SetupWindow(this,null);
                  preferences.Opacity=0;preferences.ShowActivated=false;preferences.Show();
                  await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                  var content=(FrameworkElement)preferences.Content;content.UpdateLayout();
                  Snap(content,Path.Combine(root,"settings-"+locale+".png"),(int)content.ActualWidth,(int)content.ActualHeight);
                  preferences.Close();
                  bool seen=false;
                  _=Dispatcher.InvokeAsync(()=>{
                      var window=Application.Current.Windows.OfType<Dialogs>().First(w=>w.IsVisible);
                      var notice=(FrameworkElement)window.Content;
                      notice.UpdateLayout();
                      Snap(notice,Path.Combine(root,"available-"+locale+".png"),(int)window.ActualWidth,(int)window.ActualHeight);
                      seen=true;window.Close();
                  },DispatcherPriority.ApplicationIdle);
                  var sampleRelease=new EditorRelease(new Version(50,1,2),64<<20,null);
                  Expect(Dialogs.Updates(this,sampleRelease)==null&&seen,"Close update prompt");
              }
          }
          Ui.Language=lang;
          Log("Setup EN / RU passed");
          if(mode=="updates"){Log("Update dialogs EN / RU passed");return;}
       }
       await Start(null);
       Log("cars="+store.Cars.Count+" slots="+store.Cars.Sum(c=>c.Slots.Count));
       await Shot(root,"editor");
       Expect(vehicle!=null,"No car");
       if(mode=="fleet"){await CheckFleet(root,Log);dirty=false;Log("PASS");return;}
       if(mode is "parts" or "parts-build"){await CheckParts(root,Log,mode=="parts-build");dirty=false;Log("PASS");return;}
       if(mode=="parts-upgrade"){await CheckPartUpgrade(root,Log);dirty=false;Log("PASS");return;}
       if(mode=="models"){await ModelChecks(root,Log);dirty=false;Log("PASS");return;}
       if(mode=="tools"){await ToolChecks(root,Log);dirty=false;Log("PASS");return;}
       if(mode=="images"){await ImageLayerChecks(root,Log);dirty=false;Log("PASS");return;}
       if(mode is "glow" or "glow-build"){await GlowEditorChecks(root,Log,mode=="glow-build");dirty=false;Log("PASS");return;}
       var mesh=vehicle!;
       var ink=new Artwork(doc,mesh,sprites);
       var fresh=await Task.Run(()=>Atlas.Png(mesh,ink));
       File.WriteAllBytes(Path.Combine(root,"baked.png"),fresh);
       Log($"baked={fresh.Length} model={doc.Code} mid={doc.Mid}");
       var old=doc.Copy();doc.Base="#101820";
       var second=new Artwork(doc,mesh,sprites);
       var png=await Task.Run(()=>Atlas.Png(mesh,second));
       Expect(fresh.SequenceEqual(png),"Base colour leaked into texture!");
       doc=old;Refresh();
       Log("base RGB independence passed");
       SetView("Right");await Shot(root,"side",1220,740);
       SetView("Top");await Shot(root,"top",1280,760);
       SetView("UV");await Shot(root,"uv",1300,800);
       SetView("3D");
       var path=Path.Combine(root,"Apex 73.vinyl");
       doc.Save(path);
       var reloaded=Design.Load(path);
       Expect(reloaded.Layers.Count==doc.Layers.Count,"Project load");
       Expect(JsonSerializer.Serialize(doc)==JsonSerializer.Serialize(reloaded),"Roundtrip");
       Log("editable project roundtrip passed");
       await ImportImages([Path.Combine(root,"baked.png")]);
       FitAtlasClick(this,new RoutedEventArgs());
       var multiPath=Path.Combine(root,"image.vinyl");doc.Save(multiPath);
       var imageDesign=Design.Load(multiPath);
       Expect(imageDesign.Assets.Count==1&&imageDesign.Assets.Values.First().SequenceEqual(fresh),"Asset roundtrip");
       UndoClick(this,new RoutedEventArgs());UndoClick(this,new RoutedEventArgs());
       Expect(doc.Layers.Count==reloaded.Layers.Count,"Undo");
       RedoClick(this,new RoutedEventArgs());Expect(doc.Layers.Count==reloaded.Layers.Count+1,"Redo");
       await LoadDesign(reloaded,path);
       Log("image roundtrip, undo and redo passed");
       MakeIcon(root);
       if(mode=="full")await CheckPublish(store,doc,root,fresh,Log);
       if(mode=="cars")await AllCars(root,Log);
       if(mode=="ui")await DialogChecks(root,Log);
       await SampleSamurai(root);
       dirty=false; Log("PASS");
   }
   internal static async Task CheckPublish(Studio store,Design sample,string root,byte[] png,Action<string> log)
   {
      Expect(Installation.Inside(root,store.Folder),"Expected an isolated library");
      var doc=sample.Copy();
      Expect(doc.Mid==Slot.Separate&&!doc.Primary&&store.Available(doc) is [{IsNew:true}],"Expected only a new card");
      doc.Description=new string('x',Design.DescriptionLimit+1);
      try{doc.Validate();throw new Exception("Long description accepted");}catch(InvalidDataException){}
      doc.Description="Проверка  ·  Gráfico";
      await store.Publish(doc,png,log);
      var first=store.Current();
      Expect(first.NativeVersion==1&&!store.NeedsRebuild(first)&&first.Works is [{Token:0,Primary:false,Mid:Slot.Separate}],"Independent install");
      var dir=Path.Combine(store.Folder,"sets",first.Generation);
      var project=Path.Combine(dir,"projects",doc.Id+".vinyl");
      Expect(!Directory.Exists(Path.Combine(dir,"images"))&&Design.ReadAtlas(project).SequenceEqual(png),"Single-file project");
      var copy=store.OpenItem(doc.Id);
      Expect(copy.Description==doc.Description&&first.Works[0].Description==doc.Description&&copy.Layers.Count==doc.Layers.Count,"Editable metadata");
      copy.Id=Design.NewId();copy.Mid=store.Find(copy.Code).Slots.First().Mid;copy.Primary=true;
      Expect(store.Available(copy) is [{IsNew:true}],"Offered a stock replacement");
      copy.Name="Second";
      await store.Publish(copy,png,log);
      var two=store.Current();
      Expect(two.Works is [{Token:0},{Token:1,Primary:false,Mid:Slot.Separate}]&&!store.OpenItem(copy.Id).Primary,"Stock slot used");
      store.Choose(copy);
      Expect(copy.Mid==Slot.Separate&&!copy.Primary,"Stock selection was not normalized");
      copy.Name="Edited";await store.Publish(copy,png,log);
      Expect(store.Current().Works.Count==2&&store.OpenItem(copy.Id).Name=="Edited"&&store.Current().Works[1].Token==1,"Update existing");
      var before=store.Current().Generation;
      var sets=Path.Combine(store.Folder,"sets");
      var count=Directory.EnumerateDirectories(sets).Count();
      try{await store.Publish(copy,new byte[100],log);throw new Exception("Invalid PNG was accepted");}catch(InvalidDataException){}
      Expect(store.Current().Generation==before&&Directory.EnumerateDirectories(sets).Count()==count,"Failed export left temporary files");
      await store.Remove(copy.Id,log);
      Expect(store.Current().Works.Single().Id==doc.Id,"Remove");
      store.Rollback();Expect(store.Current().Works.Count==2,"Rollback");
      store.Rollback();await store.Remove(doc.Id,log);
      Expect(store.Current().Works.Count==0,"Empty library");
      store.Rollback();Expect(store.Current().Works.Single().Token==0,"Restore from empty");
      log("Independent cards, editable ZIP, stable ID, failed export, removal, rollback and restore passed");

      // Simulate the layout left by the checked legacy installer. This is
      // always a disposable directory inside this test's output folder.
      var migrated=new Studio(store.Location,Path.Combine(root,"legacy-"+Design.NewId()));
      migrated.Cars.AddRange(store.Cars);
      var legacy=Design.NewId();
      var set=Path.Combine(migrated.Folder,"sets",legacy);
      Directory.CreateDirectory(Path.Combine(set,"projects"));
      Directory.CreateDirectory(Path.Combine(set,"images"));
      var original=sample.Copy();
      original.Name="Legacy %";original.Mid=store.Find(original.Code).Slots.First().Mid;original.Primary=true;
      var oldPath=Path.Combine(set,"projects",original.Id+".vinyl");
      original.Save(oldPath);
      var originalBytes=File.ReadAllBytes(oldPath);
      var image=Path.Combine(set,"images",original.Id+".png");
      File.WriteAllBytes(image,png);
      File.WriteAllText(Path.Combine(set,"manifest.json"),JsonSerializer.Serialize(new{generation=legacy,
          works=new[]{new{original.Id,original.Name,original.Code,original.Mid,original.Primary}}},Design.Json));
      File.WriteAllText(Path.Combine(set,"ready"),"VINYL1");
      File.WriteAllText(Path.Combine(migrated.Folder,"legacy-active.txt"),legacy);
      File.WriteAllText(Path.Combine(migrated.Folder,"active.txt"),"off");
      Expect(migrated.NeedsRebuild(migrated.Current())&&migrated.OpenItem(original.Id).Mid==Slot.Separate,"Missing legacy designs");
      await migrated.Rebuild(log);
      var upgraded=migrated.Current();
      Expect(upgraded.NativeVersion==1&&upgraded.Generation!=legacy&&!migrated.NeedsRebuild(upgraded)&&
          upgraded.Works is [{Token:0,Mid:Slot.Separate,Primary:false}],"Legacy stock migration");
      Expect(migrated.Current(true).Generation=="off","Legacy set offered for rollback");
      migrated.Rollback();
      Expect(migrated.Current().Works.Count==0,"Explicit off reactivated legacy data");
      migrated.Rollback();
      Expect(migrated.Current().Generation==upgraded.Generation&&File.ReadAllBytes(oldPath).SequenceEqual(originalBytes)&&
          File.ReadAllBytes(image).SequenceEqual(png),"Legacy source was altered");
      log("Legacy project migration, embedded atlas, explicit off and source preservation passed");
   }
}
#endif
