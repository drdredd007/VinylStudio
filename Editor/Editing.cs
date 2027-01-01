using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using System.Windows.Threading;
namespace VinylStudio;
public partial class MainWindow
{
    void RenameProject(object sender,TextChangedEventArgs e)
    {
       if(syncing)return;Remember("name");doc.Name=TitleBox.Text;SyncActions();
    }
    void ChangeDescription(object sender,TextChangedEventArgs e)
    {
        if(syncing)return;
        var text=DescriptionBox.Text.ReplaceLineEndings(" ");
        if(text!=DescriptionBox.Text){
            int caret=DescriptionBox.CaretIndex;
            DescriptionBox.Text=text;
            DescriptionBox.CaretIndex=Math.Min(caret,text.Length);
        }
        if(doc.Description==text)return;
        Remember("description");doc.Description=text;
    }
    void LayerRename(object sender,RoutedEventArgs e)
    {
       if(syncing||Current is not Decal d||LayerName.Text==d.Caption)return;
       Remember();d.Name=LayerName.Text.Trim();RefreshLayers();RefreshProperties();
    }
    void ChangeSurface(object sender,SelectionChangedEventArgs e)
    {
       if(syncing||Current is not Decal d||SurfacePicker.SelectedIndex<0||vehicle==null)return;
       Remember();var prior=d.Plane;
       d.Plane=(Plane)SurfacePicker.SelectedIndex;
       d.Height=Math.Clamp(d.Height*vehicle.Aspect(d.Plane)/vehicle.Aspect(prior),.1,500);
       RefreshLayers();RefreshProperties();RequestDraw();
       if(d.Plane==Plane.Atlas)Tell(T("UV-развёртка • Для точной подгонки исходного PNG нажми «Растянуть на весь атлас».","UV atlas • Choose “Fit to UV atlas” to align your original PNG."));
    }
    void ChangeText(object sender,TextChangedEventArgs e)
    {
       if(syncing||Current is not Decal d)return;
       Remember("text");d.Text=Words.Text;LayerName.Text=d.Caption;
       RefreshLayers();RequestDraw();
    }
    void ChangeTypeface(object sender,SelectionChangedEventArgs e)
    {
       if(syncing||Current is not Decal d||Face.SelectedIndex<0)return;
       Remember();d.Font=Face.SelectedIndex;RequestDraw();
    }
    void ToggleProperties(object sender,RoutedEventArgs e)
    {
       if(syncing||Current is not Decal d)return;
       Remember();d.Flip=Flip.IsChecked==true;d.Readable=Readable.IsChecked==true;d.Italic=Slant.IsChecked==true;RequestDraw();
    }
    void CenterClick(object sender,RoutedEventArgs e)
    {
       if(Current is not Decal d)return;
       Remember();d.X=50;d.Y=50;SyncFields();RequestDraw();
    }
    void FitAtlasClick(object sender,RoutedEventArgs e)
    {
       if(Current is not Decal d)return;
       Remember();d.Plane=Plane.Atlas;d.X=d.Y=50;d.Width=d.Height=100;d.Angle=0;d.Flip=false;
       RefreshProperties();RefreshLayers();RequestDraw();
    }
    void BaseChanged(object sender,RoutedEventArgs e)=>ApplyColor(BaseColor,BaseColor.Text,true);
    void LayerColorChanged(object sender,RoutedEventArgs e)=>ApplyColor(LayerColor,LayerColor.Text,false);
    static void SetChip(Button button,string s)
    {
        var c=Design.Parse(s);button.Background=Brush(s);button.Foreground=(c.R*299+c.G*587+c.B*114)>141000?Brushes.Black:Brushes.White;
    }
    void ApplyColor(TextBox field,string s,bool car)
    {
       if(syncing||(!car&&Current==null))return;
       s="#"+s.Trim().TrimStart('#').ToUpperInvariant();
       var previous=car?doc.Base:Current!.Color;
       try{Design.Parse(s);}catch{field.Text=previous;Tell(T("Укажи шесть шестнадцатеричных цифр, например #ED5935.","Enter six hexadecimal digits, e.g. #ED5935."),true);return;}
       field.Text=s;SetChip(car?BaseChip:LayerChip,s);if(s==previous)return;
       Remember();if(car)doc.Base=s;else{Current!.Color=s;RefreshLayers();}RequestDraw();
    }
    void VisibleClick(object sender,RoutedEventArgs e)
    {
       if(sender is not Button {DataContext:Decal d})return;
       Remember();d.Visible=!d.Visible;RefreshLayers();RefreshGlow();UpdateToolHints();RequestDraw();
    }
    void MoveLayer(int delta)
    {
       if(Current==null||selected+delta<0||selected+delta>=doc.Layers.Count)return;
       Remember();int j=selected+delta;(doc.Layers[selected],doc.Layers[j])=(doc.Layers[j],doc.Layers[selected]);selected=j;
       RefreshLayers();RefreshProperties();RequestDraw();
    }
    void RaiseClick(object sender,RoutedEventArgs e)=>MoveLayer(1);
    void LowerClick(object sender,RoutedEventArgs e)=>MoveLayer(-1);
    void DeleteClick(object? sender,RoutedEventArgs e)
    {
       if(Current==null)return;
       Remember();doc.Layers.RemoveAt(selected);selected=Math.Min(selected,doc.Layers.Count-1);doc=doc.Copy();
       RefreshLayers();RefreshProperties();RequestDraw();
    }
    void DuplicateClick(object? sender,RoutedEventArgs e)
    {
       if(Current==null)return;
       if(doc.Layers.Count>=Design.Limit){Tell(T("Максимум 80 слоёв.","Up to 80 layers allowed."),true);return;}
       Remember();var d=Current.Copy();d.X=Math.Min(300,d.X+2);d.Y=Math.Min(300,d.Y+2);
       doc.Layers.Insert(++selected,d);RefreshLayers();RefreshProperties();RequestDraw();
    }
    string[] PickImages()
    {
       var open=new OpenFileDialog{Title=T("Добавить рисунок","Add image"),Multiselect=true,Filter=ImageImport.Filter};
#if QA
       if(testPicker!=null)return testPicker(open);
#endif
       return open.ShowDialog(this)==true?open.FileNames:[];
    }

    async Task ImportImages(string[]? files=null)
    {
       if(vehicle==null||busy)return;
       files??=PickImages();
       if(files.Length==0)return;
       var failures=new List<string>();
       try{
          foreach(var path in files){
             if(doc.Layers.Count>=Design.Limit){failures.Add(T("Максимум 80 слоёв.","Up to 80 layers allowed."));break;}
             SetBusy(true,T("Импорт изображения","Importing image"),Path.GetFileName(path));
             try{
                var image=await ImageImport.Read(path);
                AddLayer(Shape.Image,image);
             }catch(Exception e){failures.Add(Path.GetFileName(path)+" · "+e.GetBaseException().Message);}
          }
       }finally{SetBusy(false);}
       if(failures.Count!=0){
          string message=string.Join("\n",failures.Take(4));
          if(failures.Count>4)message+=T("\nДругие ошибки · ","\nAdditional errors · ")+(failures.Count-4);
#if QA
          if(testPicker!=null){testImportError=message;return;}
#endif
          Error(new InvalidDataException(message));
       }
    }

    void AddLayer(Shape kind,ImageImport? image=null)
    {
       if(vehicle==null||(busy&&image==null))return;
       CloseParts();
       if(doc.Layers.Count>=Design.Limit){Tell(T("Максимум 80 слоёв.","Up to 80 layers allowed."),true);return;}
       try{
          Plane side=orientation switch{"Top"=>Plane.Top,"Front"=>Plane.Hood,"Rear"=>Plane.Tail,"UV"=>Plane.Atlas,_=>Plane.Sides};
          var d=new Decal{Shape=kind,Plane=side,Y=side==Plane.Sides?64:50,Color="#FF5929"};
          byte[]? asset=image?.Bytes;
          double aspect=1;
          if(kind==Shape.Text){d.Text="RACING";d.Color="#FFFFFF";aspect=4;d.Width=24;}
          if(image!=null){
             aspect=(double)image.Width/image.Height;d.Width=26;d.Asset=Design.NewId();d.Color="#EFF2F6";d.Name=image.Name;
             if(d.Name.Length>72)d.Name=d.Name[..72];
          }
          if(kind==Shape.Slash){d.Width=8;d.Height=115;d.Angle=-24;}
          else{
             if(kind==Shape.Box)aspect=2;
             d.Height=d.Width*vehicle.Aspect(d.Plane)/aspect;
             if(d.Height>65){d.Width*=65/d.Height;d.Height=65;}
             d.Width=Math.Max(.1,d.Width);d.Height=Math.Max(.1,d.Height);
          }
          if(d.Plane==Plane.Atlas&&asset!=null){d.Width=d.Height=100;}
          if(asset!=null&&doc.Assets.Values.Sum(v=>(long)v.Length)+asset.Length>(48L<<20))
              throw new InvalidOperationException(T("Суммарный размер изображений проекта ограничен 48 МБ.","Total image size is limited to 48 MB per project."));
          Remember();
          if(asset!=null)doc.Assets.Add(d.Asset,asset);
          selected=doc.Layers.Count;doc.Layers.Add(d);
          RefreshLayers();RefreshProperties();RequestDraw();
          if(kind==Shape.Text){Words.Focus();Words.SelectAll();}
       }catch(Exception e) when(image==null){Error(e);}
    }
    async void HandleDrop(object sender,DragEventArgs e)
    {
       if(busy||!e.Data.GetDataPresent(DataFormats.FileDrop))return;
       e.Handled=true;
       await DropFiles(e.Data);
    }
    async Task DropFiles(IDataObject data)
    {
       if(data.GetData(DataFormats.FileDrop) is not string[] paths||paths.Length==0)return;
       if(paths.Length==1&&paths[0].EndsWith(".vinyl",StringComparison.OrdinalIgnoreCase)){await Open(paths[0]);return;}
       await ImportImages(paths);
    }

    Camera camera=new(26,15,1);
    Scene? scene;
    string orientation="3D";
    bool rendering,pending,preview;
    int renderTicket;
    MouseButton? drag;
    Point previous;
    const int ToolInset=48;
    bool atlasView;
    void SetView(string name)
    {
        if(name=="UV"&&samplingPart)StopSampling();
        orientation=name;atlasView=name=="UV";
        Stage.Margin=new Thickness(atlasView?ToolInset:0,0,0,0);
        HeadOverlay.Visibility=atlasView||name=="Top"?Visibility.Collapsed:Visibility.Visible;
        ZoomOverlay.Visibility=atlasView||name=="Top"?Visibility.Collapsed:Visibility.Visible;
        UpdateToolHints();
        camera=name switch{
           "Left"=>Camera.Flat(180,0),"Right"=>Camera.Flat(0,0),"Top"=>Camera.Flat(-90,90),
           "Front"=>Camera.Flat(90,0),"Rear"=>Camera.Flat(-90,0),_=>new(26,15,1)
        };
        HighlightView();RequestDraw();
    }
    void HighlightView()
    {
       foreach(var (name,button) in viewButtons){
           button.Background=Brush(name==orientation?"#424A49":"#1B2024");
           button.Foreground=Brush(name==orientation?"#D3FA63":"#C0C7CA");
       }
       ZoomLabel.Text=(camera.Zoom*100).ToString("0")+"%";
    }
    void StageResize(object sender,SizeChangedEventArgs e)=>RequestDraw();
    void RequestDraw(bool quick=false)
    {
        if(vehicle==null)return;
        pending=true;preview=quick;renderTicket++;
        if(!rendering){
           rendering=true;Dispatcher.InvokeAsync(Render,DispatcherPriority.Render);
        }
    }
    async void Render()
    {
       try{
           while(pending&&vehicle!=null){
              pending=false;
              if(Stage.ActualWidth<8||Stage.ActualHeight<8)break;
              int current=renderTicket;
              double scale=preview?.86:1.75;
              scale=Math.Min(scale,1950/Math.Max(Stage.ActualWidth,Stage.ActualHeight));
              int w=(int)Math.Max(2,Math.Round(Stage.ActualWidth*scale)),h=(int)Math.Max(2,Math.Round(Stage.ActualHeight*scale));
              var mesh=vehicle;var view=camera;var mode=tool;var layer=Current;
              var lighting=PreviewLighting;
              var art=new Artwork(doc,mesh,sprites,mode==EditTool.Pointer||samplingGlow||lighting==Lighting.GlowOnly?-1:selected);
              bool atlas=atlasView;
              var plane=layer?.Plane??Plane.Sides;double angle=layer?.Angle??0;
              var before=scene;
              int size=preview?384:896;
              var frame=await Task.Run(()=>{
                  if(atlas){
                     var alpha=art.HasSelection?new SelectionBuffer(size,size,plane==Plane.Sides):null;
                     var light=lighting==Lighting.Day?null:new byte[size*size];
                     var px=Atlas.Bake(mesh,art,size,false,alpha,light);
                     if(light!=null)GlowPreview.AtlasView(px,light,lighting);
                     if(lighting!=Lighting.GlowOnly){
                         var template=Atlas.Bake(mesh,art,size,true);
                         for(int i=0;i<px.Length;i++){
                            if((px[i]>>24)>0)continue;
                            px[i]=template[i]==0?0u:lighting==Lighting.Night?0x50162535u:0x705D7285u;
                         }
                     }
                     var result=BitmapSource.Create(size,size,96,96,PixelFormats.Bgra32,null,px,size*4);
                     result.Freeze();
                     var radians=plane==Plane.Atlas?(float)angle*MathF.PI/180:0;
                     var axis=new Vector2(MathF.Cos(radians),MathF.Sin(radians));
                     return (image:result,masks:alpha?.Build(axis)??Array.Empty<LayerMask>());
                  }
                  if(before==null||before.View!=view||before.Width!=w||before.Height!=h)
                      before=new Scene(mesh,w,h,view,(float)(ToolInset*scale));
                  var coverage=art.HasSelection?new SelectionBuffer(w,h,plane==Plane.Sides):null;
                  var bitmap=before.Draw(art,coverage,lighting);
                  return (image:bitmap,masks:coverage?.Build(Vector2.UnitX,p=>before.Direction(plane,angle,before.Anchor(p)).axis)??Array.Empty<LayerMask>());
              });
              if(mesh==vehicle&&atlas==atlasView&&mode==tool&&lighting==PreviewLighting&&ReferenceEquals(layer,Current)&&
                 (current==renderTicket||preview||drag!=null)){
                 scene=before;framedLayer=layer;
                 CarImage.Stretch=atlas?Stretch.Uniform:Stretch.Fill;CarImage.Source=frame.image;
                 Highlight.Show(frame.masks,atlas,atlas&&plane!=Plane.Atlas&&mode!=EditTool.Pointer?EditTool.Move:mode);
              }
              if(pending)await Dispatcher.Yield(DispatcherPriority.Background);
           }
       }catch(Exception e){Tell(e.Message,true);}
       finally{rendering=false;if(pending)RequestDraw();}
    }
    void StageDown(object sender,MouseButtonEventArgs e)
    {
       if(busy||drag!=null||vehicle==null)return;
       if(e.ChangedButton is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle))return;
       if(atlasView&&e.ChangedButton!=MouseButton.Left)return;
       Stage.Focus();previous=e.GetPosition(Stage);e.Handled=true;
       if(e.ChangedButton==MouseButton.Left){
           if(samplingGlow){SampleGlowAt(previous);return;}
           if(samplingPart){SampleAt(previous);return;}
           if(PartsVisible&&!atlasView){SelectPartAt(previous);return;}
           if(tool==EditTool.Pointer){PickLayer(previous);return;}
           if(!BeginLayerDrag(previous))return;
       }
       if(!Stage.CaptureMouse()){EndLayerDrag();return;}
       drag=e.ChangedButton;
       if(drag!=MouseButton.Left)Stage.Cursor=Cursors.Hand;
    }
    void StageMove(object sender,MouseEventArgs e)
    {
       if(drag==null||vehicle==null)return;
       Point now=e.GetPosition(Stage);
       float dx=(float)(now.X-previous.X),dy=(float)(now.Y-previous.Y);
       if(dx==0&&dy==0)return;
       previous=now;
       if(drag==MouseButton.Right){
          camera=camera.Orbit(dx,dy);
          orientation="3D";HeadOverlay.Visibility=ZoomOverlay.Visibility=Visibility.Visible;HighlightView();
       }else if(drag==MouseButton.Middle){
          camera=camera with{PanX=camera.PanX+dx/(float)Stage.ActualWidth,PanY=camera.PanY+dy/(float)Stage.ActualHeight};
       }else{
          DragLayer(now,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));return;
       }
       RequestDraw(true);
    }
    void StageUp(object sender,MouseButtonEventArgs e){if(drag==e.ChangedButton)Stage.ReleaseMouseCapture();}
    void StageLost(object sender,MouseEventArgs e)
    {
       if(drag==null||e.OriginalSource!=Stage)return;
       drag=null;EndLayerDrag();UpdateToolHints();EndGroup();RequestDraw();
    }
    void Zoom(float step)
    {
       if(atlasView)return;
       camera=camera with{Zoom=Math.Clamp(camera.Zoom*step,.45f,5f)};HighlightView();RequestDraw();
    }
    void ZoomIn(object sender,RoutedEventArgs e)=>Zoom(1.15f);
    void ZoomOut(object sender,RoutedEventArgs e)=>Zoom(1/1.15f);
    void FrameClick(object? sender,RoutedEventArgs e){camera=camera.Frame();HighlightView();RequestDraw();}
    void StageZoom(object sender,MouseWheelEventArgs e){if(gesture!=null){e.Handled=true;return;}Zoom(MathF.Pow(1.12f,e.Delta/120f));e.Handled=true;}
}
