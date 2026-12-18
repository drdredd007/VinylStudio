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
      AddLayer(Shape.Image,source);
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
       InvokeClose("confirm",T("Отмена","Cancel"));bool ok=Dialogs.Confirm(this,store,doc,(Slot)Card.SelectedItem);
       Expect(error==""&&!ok,"Confirm "+error);
       InvokeClose("help",T("Понятно","Got it"));Dialogs.Help(this);Expect(error=="","Help "+error);
       InvokeClose("library",T("Закрыть","Close"));Dialogs.Library(this,store);Expect(error=="","Library "+error);
       await Settle();
       InvokeClose("connection",T("Закрыть","Close"));Dialogs.IntegrationWindow(this,store.Location,link);Expect(error=="","Integration "+error);
       var real=link;
       if(real.Build.EndsWith("-vinyl",StringComparison.Ordinal))Expect(real.Ready,"Local reader recognition "+real.Mode);
       log("Selected runner "+real.Build+" · "+real.Mode);
       var stock=new LinkStatus(LinkMode.Available,"v0.7.7",T("В этой сборке загрузчик Vinyl Studio не подключён.","Vinyl Studio is not connected to this build."),false,true,true);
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
       if(mode=="setup"){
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
          }
          Ui.Language=lang;
          Log("Setup EN / RU passed");
       }
       await Start(null);
       Log("cars="+store.Cars.Count+" slots="+store.Cars.Sum(c=>c.Slots.Count));
       await Shot(root,"editor");
       Expect(vehicle!=null,"No car");
       if(mode=="models"){await ModelChecks(root,Log);dirty=false;Log("PASS");return;}
       if(mode=="tools"){await ToolChecks(root,Log);dirty=false;Log("PASS");return;}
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
       AddLayer(Shape.Image,Path.Combine(root,"baked.png"));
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
       if(mode=="full")await CheckPublish(root,fresh,Log);
       if(mode=="cars")await AllCars(root,Log);
       if(mode=="ui")await DialogChecks(root,Log);
       await SampleSamurai(root);
       dirty=false; Log("PASS");
   }
   async Task CheckPublish(string root,byte[] png,Action<string> log)
   {
      Expect(doc.Mid==Slot.Separate,"New design should default to a separate card");
      doc.Mid=store.Find(doc.Code).Slots[0].Mid;
      await store.Publish(doc,png,log);
      var first=store.Current();
      Expect(first.Works.Count==1,"install");
      var copy=store.OpenItem(doc.Id);
      copy.Id=Design.NewId();
      bool blocked=false;
      try{await store.Publish(copy,png,log);}catch(InvalidOperationException){blocked=true;}
      Expect(blocked&&store.Current().Generation==first.Generation,"duplicate");
      store.Choose(copy);Expect(copy.Mid!=doc.Mid,"allocate slot");
      copy.Name="Second";
      await store.Publish(copy,png,log);
      var two=store.Current();Expect(two.Works.Count==2,"2nd design");
      Expect(two.Works[0].Token==null&&two.Works[1].Token==0,"Mixed compatibility and independent card");
      copy.Name="Edited";await store.Publish(copy,png,log);
      Expect(store.Current().Works.Count==2&&store.OpenItem(copy.Id).Name=="Edited"&&store.Current().Works[1].Token==0,"update existing");
      var before=store.Current().Generation;
      try{await store.Publish(copy,new byte[100],log);throw new Exception("Invalid PNG was accepted");}catch(InvalidOperationException){ }
      Expect(store.Current().Generation==before,"atomic publish failed");
      await store.Remove(copy.Id,log);
      Expect(store.Current().Works.Single().Id==doc.Id,"remove");
      store.Rollback();Expect(store.Current().Works.Count==2,"rollback");
      store.Rollback();await store.Remove(doc.Id,log);
      Expect(store.Current().Works.Count==0,"empty library");
      store.Rollback();Expect(store.Current().Works.Count==1,"restore from empty");
      log("publish, collision, mixed cards, stable ID, invalid export, removal, rollback and restore passed");
   }
}
#endif