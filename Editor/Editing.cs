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
       Remember();d.Visible=!d.Visible;RefreshLayers();RequestDraw();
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
    void AddLayer(Shape kind,string? filename=null)
    {
       if(vehicle==null||busy)return;
       if(doc.Layers.Count>=Design.Limit){Tell(T("Максимум 80 слоёв.","Up to 80 layers allowed."),true);return;}
       try{
          Plane side=orientation switch{"Top"=>Plane.Top,"Front"=>Plane.Hood,"Rear"=>Plane.Tail,"UV"=>Plane.Atlas,_=>Plane.Sides};
          var d=new Decal{Shape=kind,Plane=side,Y=side==Plane.Sides?64:50,Color="#FF5929"};
          byte[]? asset=null;
          double aspect=1;
          if(kind==Shape.Text){d.Text="RACING";d.Color="#FFFFFF";aspect=4;d.Width=24;}
          if(kind==Shape.Image){
             if(filename==null){
                var open=new OpenFileDialog{Title=T("Добавить рисунок","Add image"),Filter=T("Изображения|*.png;*.jpg;*.jpeg","Images|*.png;*.jpg;*.jpeg")};
                if(open.ShowDialog(this)!=true)return;
                filename=open.FileName;
             }
             asset=Design.ReadAsset(filename);var(w,h)=Sprite.ValidateImage(asset);
             aspect=(double)w/h;d.Width=26;d.Asset=Design.NewId();d.Color="#EFF2F6";d.Name=Path.GetFileNameWithoutExtension(filename);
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
       }catch(Exception e){Error(e);}
    }
    void HandleDrop(object sender,DragEventArgs e)
    {
       if(busy||e.Data.GetData(DataFormats.FileDrop) is not string[] paths||paths.Length==0)return;
       if(paths.Length==1&&paths[0].EndsWith(".vinyl",StringComparison.OrdinalIgnoreCase)){_=Open(paths[0]);return;}
       foreach(string p in paths.Where(p=>new[]{".jpg",".jpeg",".png"}.Contains(Path.GetExtension(p).ToLowerInvariant())))AddLayer(Shape.Image,p);
    }

    Camera camera=new(26,15,1);
    Scene? scene;
    string orientation="3D";
    bool rendering,pending,preview;
    int renderTicket;
    MouseButton? drag;
    Point previous;
    bool moved;
    bool atlasView;
    void SetView(string name)
    {
        orientation=name;atlasView=name=="UV";
        HeadOverlay.Visibility=atlasView||name=="Top"?Visibility.Collapsed:Visibility.Visible;
        ZoomOverlay.Visibility=atlasView||name=="Top"?Visibility.Collapsed:Visibility.Visible;
        StageHints.Text=atlasView?T("Развёртка  ·  2048 × 2048       Ctrl+E  ·  прозрачный PNG       F1  ·  шаблон","UV atlas  ·  2048 × 2048       Ctrl+E  ·  transparent PNG       F1  ·  template"):T("ЛКМ  ·  слой       ПКМ  ·  вращение       Колесо  ·  масштаб       СКМ  ·  сдвиг","Left  ·  move layer       Right  ·  orbit       Wheel  ·  zoom       Middle  ·  pan");
        camera=name switch{
           "Left"=>new(180,0,1),"Right"=>new(0,0,1),"Top"=>new(-90,90,1),
           "Front"=>new(90,0,1),"Rear"=>new(-90,0,1),_=>new(26,15,1)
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
              var mesh=vehicle;var view=camera;var art=new Artwork(doc,mesh,sprites);
              BitmapSource bmp;bool atlas=atlasView;
              if(atlas){
                 int size=preview?384:896;
                 bmp=await Task.Run(()=>{
                    var px=Atlas.Bake(mesh,art,size);
                    var template=Atlas.Bake(mesh,art,size,true);
                    for(int i=0;i<px.Length;i++){
                       if((px[i]>>24)>0)continue;
                       px[i]=template[i]==0?0u:0x705D7285u;
                    }
                    var result=BitmapSource.Create(size,size,96,96,PixelFormats.Bgra32,null,px,size*4);
                    result.Freeze();return result;
                 });
              }else{
                  var before=scene;
                  if(before==null||before.View!=view||before.Width!=w||before.Height!=h)
                      before=await Task.Run(()=>new Scene(mesh,w,h,view));
                  if(mesh!=vehicle)continue;
                  scene=before;
                  bmp=await Task.Run(()=>before.Draw(art));
              }
              if(mesh==vehicle&&atlas==atlasView&&(current==renderTicket||preview||drag!=null)){
                 CarImage.Stretch=atlas?Stretch.Uniform:Stretch.Fill;CarImage.Source=bmp;
              }
              if(pending)await Dispatcher.Yield(DispatcherPriority.Background);
           }
       }catch(Exception e){Tell(e.Message,true);}
       finally{rendering=false;if(pending)RequestDraw();}
    }
    void StageDown(object sender,MouseButtonEventArgs e)
    {
       if(busy||drag!=null||vehicle==null)return;
       if(e.ChangedButton==MouseButton.Left&&Current==null)return;
       if(e.ChangedButton is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle))return;
       if(atlasView&&e.ChangedButton!=MouseButton.Left)return;
       Keyboard.ClearFocus();moved=false;drag=e.ChangedButton;previous=e.GetPosition(Stage);
       Stage.CaptureMouse();Stage.Cursor=drag==MouseButton.Left?Cursors.SizeAll:Cursors.Hand;e.Handled=true;
    }
    void StageMove(object sender,MouseEventArgs e)
    {
       if(drag==null||vehicle==null)return;
       Point now=e.GetPosition(Stage);
       float dx=(float)(now.X-previous.X),dy=(float)(now.Y-previous.Y);
       if(dx==0&&dy==0)return;
       previous=now;
       if(drag==MouseButton.Right){
          camera=camera with{Yaw=camera.Yaw-dx*.46f,Pitch=Math.Clamp(camera.Pitch+dy*.43f,-16,90)};
          orientation="3D";HeadOverlay.Visibility=ZoomOverlay.Visibility=Visibility.Visible;HighlightView();
       }else if(drag==MouseButton.Middle){
          camera=camera with{PanX=camera.PanX+dx/(float)Stage.ActualWidth,PanY=camera.PanY+dy/(float)Stage.ActualHeight};
       }else if(Current is Decal d){
          if(atlasView&&d.Plane!=Plane.Atlas){Tell(T("На развёртке можно двигать только слои UV.","Only UV layers can be moved in the atlas view."));return;}
          if(!moved)Remember();moved=true;
          Vector2 delta;
          if(atlasView){

             delta=new Vector2(dx,dy)/(float)Math.Min(Stage.ActualWidth,Stage.ActualHeight);
          }else if(scene!=null)delta=scene.Move(d.Plane,vehicle,dx*scene.Width/(float)Stage.ActualWidth,dy*scene.Height/(float)Stage.ActualHeight);
          else return;
          d.X=Math.Clamp(d.X+100*delta.X,-200,300);d.Y=Math.Clamp(d.Y+100*delta.Y,-200,300);
          SyncFields();
       }
       RequestDraw(true);
    }
    void StageUp(object sender,MouseButtonEventArgs e){if(drag==e.ChangedButton)Stage.ReleaseMouseCapture();}
    void StageLost(object sender,MouseEventArgs e){drag=null;Stage.Cursor=Cursors.Arrow;EndGroup();RequestDraw();}
    void Zoom(float step)
    {
       if(atlasView)return;
       camera=camera with{Zoom=Math.Clamp(camera.Zoom*step,.45f,5f)};HighlightView();RequestDraw();
    }
    void ZoomIn(object sender,RoutedEventArgs e)=>Zoom(1.15f);
    void ZoomOut(object sender,RoutedEventArgs e)=>Zoom(1/1.15f);
    void FrameClick(object? sender,RoutedEventArgs e){camera=camera with{Zoom=1,PanX=0,PanY=0};HighlightView();RequestDraw();}
    void StageZoom(object sender,MouseWheelEventArgs e){Zoom(MathF.Pow(1.12f,e.Delta/120f));e.Handled=true;}
}
