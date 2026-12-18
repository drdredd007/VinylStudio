using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;
using System.ComponentModel;
using System.Windows.Threading;
namespace VinylStudio;
public partial class MainWindow:Window
{
    readonly Studio store;
    Design doc=new();
    Vehicle? vehicle;
    readonly SpriteCache sprites=new();
    int selected=-1;
    Decal? Current=>selected<0||selected>=doc.Layers.Count?null:doc.Layers[selected];
    string? path;
    bool syncing=true,busy,dirty;
    record State(Design Doc,int Index);
    readonly List<State> past=[],future=[];
    string editName="";
    long editTime;
    static readonly string[] Swatches=["#FAFAF2","#BDC3C7","#686E78","#171B20","#183642","#176A66","#416746","#A69A7A","#E84030","#F47322","#FFD33D","#D3FA63","#39D6C1","#4C98FE","#A382FF","#FE81AC"];
    static readonly string[] Paints=["#E7E8DE","#A7ACB2","#30343C","#BE342D","#18574C","#4C6598","#F1AE33"];
    readonly (string title,string key,double min,double max)[] Params=[
       (T("По X","X"),"X",0,100),(T("По Y","Y"),"Y",0,100),(T("Ширина","Width"),"Width",.1,160),(T("Высота","Height"),"Height",.1,180),(T("Угол","Angle"),"Angle",-180,180),(T("Альфа","Opacity"),"Opacity",0,100)];
    readonly List<(Slider bar,TextBox field)> fields=[];
    readonly Dictionary<string,Button> viewButtons=[];
    static SolidColorBrush Brush(string color)=>new(Design.Parse(color));
    Style StyleOf(string key)=>(Style)FindResource(key);
    public MainWindow(Studio store)
    {
       this.store=store;integration=new Integration(store.Location);InitializeComponent();
       Header.SizeChanged+=(_,_)=>BrandLabel.Visibility=Header.ActualWidth<1240?Visibility.Collapsed:Visibility.Visible;
       CreateTools();
       RefreshIntegration();
       Activated+=(_,_)=>{if(!busy){RefreshIntegration();if(vehicle!=null)RefreshCards();}};
       Style=(Style)FindResource(typeof(Window));
       Width=Math.Min(Width,SystemParameters.WorkArea.Width-36);
       Height=Math.Min(Height,SystemParameters.WorkArea.Height-42);
       SurfacePicker.ItemsSource=Decal.Planes;Face.ItemsSource=Sprite.Fonts;
       foreach(var (label,icon,kind) in new (string,string,Shape)[]{
          (T("Текст","Text"),"\uE8D2",Shape.Text),(T("Картинка","Image"),"\uEB9F",Shape.Image),(T("Полоса","Stripe"),"\uE8AB",Shape.Slash),(T("Фигуры","Shapes"),"\uE7C3",Shape.Box)
       }){
          var stack=new StackPanel{Orientation=Orientation.Horizontal};
          stack.Children.Add(new TextBlock{Text=icon,FontFamily=new FontFamily("Segoe MDL2 Assets"),Foreground=Brush("#D3FA63"),Margin=new Thickness(0,0,7,0)});
          stack.Children.Add(new TextBlock{Text=label});
          var button=new Button{Content=stack,Margin=new Thickness(3),Padding=new Thickness(8,7,7,7),HorizontalContentAlignment=HorizontalAlignment.Center};
          button.Click+=(_,_)=>{if(kind==Shape.Box)ShowShapes(button);else AddLayer(kind);};AddButtons.Children.Add(button);
       }
       foreach(var item in Params)ParamRow(item.title,item.key,item.min,item.max);
       foreach(var s in Swatches)Swatch(LayerSwatches,s,false);
       foreach(var s in Paints)Swatch(BaseSwatches,s,true);
       foreach(var s in new[]{"3D","Left","Right","Top","Front","Rear","UV"}){
          var title=s switch{"Left"=>T("Лево","Left"),"Right"=>T("Право","Right"),"Top"=>T("Верх","Top"),"Front"=>T("Перед","Front"),"Rear"=>T("Зад","Rear"),_=>s};
          var button=new Button{Content=title,Style=StyleOf("Ghost"),FontSize=12,Padding=new Thickness(9,4,9,4),MinHeight=29};
          viewButtons.Add(s,button);Views.Children.Add(button);
          button.Click+=(_,_)=>SetView(s);
       }
       SetBusy(true,T("Загрузка каталога","Loading catalogue"),T("Читаю список автомобилей…","Reading vehicle list…"));
    }
    void ShowShapes(Button button)
    {
       var menu=new ContextMenu{PlacementTarget=button,Placement=PlacementMode.Bottom,Background=Brush("#24282C"),Foreground=Brush("#F4F6F5")};
       foreach(var kind in new[]{Shape.Box,Shape.Oval,Shape.Star,Shape.Ring,Shape.Chevron}){
          var item=new MenuItem{Header=Decal.Kinds[(int)kind],Padding=new Thickness(5,6,9,6)};
          item.Click+=(_,_)=>AddLayer(kind);menu.Items.Add(item);
       }
       menu.IsOpen=true;
    }
    void Swatch(Panel panel,string s,bool car)
    {
       var btn=new Button{Style=StyleOf("Ghost"),ToolTip=s,Margin=new Thickness(1.5),Padding=new Thickness(0),Width=car?24:25,Height=car?24:23,MinHeight=22,Background=Brush(s),BorderBrush=Brush("#464D51")};
       btn.Click+=(_,_)=>{if(car)ApplyColor(BaseColor,s,true);else ApplyColor(LayerColor,s,false);};
       panel.Children.Add(btn);
    }
    void ParamRow(string label,string name,double min,double max)
    {
       int index=fields.Count;
       var g=new Grid{Height=30};
       foreach(var w in new GridLength[]{new(53),new(1,GridUnitType.Star),new(66)})g.ColumnDefinitions.Add(new ColumnDefinition{Width=w});
       g.Children.Add(new TextBlock{Text=label,FontSize=12,Foreground=Brush("#D2D8DC")});
       var slider=new Slider{Style=StyleOf("LayerSlider"),Minimum=min,Maximum=max,TickFrequency=.1,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true};
       var unit=name=="Angle"?"°":"%";
       var field=new TextBox{Style=StyleOf("LayerValue"),MaxLength=7,Tag=unit,ToolTip=label+" • "+(name=="Angle"?T("градусы","degrees"):unit)};
       System.Windows.Automation.AutomationProperties.SetName(slider,label);
       System.Windows.Automation.AutomationProperties.SetName(field,label+" "+unit);
       field.GotKeyboardFocus+=(_,_)=>field.SelectAll();
       slider.ValueChanged+=(_,_)=>{if(!syncing&&Current!=null)SetParam(index,slider.Value);};
       slider.PreviewMouseLeftButtonDown+=(_,_)=>EndGroup();
       field.LostFocus+=(_,_)=>{
         if(syncing||Current==null)return;
         if(double.TryParse(field.Text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double v)&&double.IsFinite(v))SetParam(index,v);
         else SyncFields();
       };
       fields.Add((slider,field));Grid.SetColumn(slider,1);Grid.SetColumn(field,2);g.Children.Add(slider);g.Children.Add(field);Sliders.Children.Add(g);
    }
    void SyncFields()
    {
        if(Current is not Decal d)return;
        var guard=syncing;syncing=true;
        double[] values=[d.X,d.Y,d.Width,d.Height,d.Angle,d.Opacity];
        for(int i=0;i<values.Length;i++){
           fields[i].bar.Value=values[i];
           fields[i].field.Text=values[i].ToString("0.#",CultureInfo.InvariantCulture);
        }
        syncing=guard;
    }
    void SetParam(int index,double value)
    {
        if(syncing||Current is not Decal d)return;
        double limit=index switch{0 or 1=>-200,2 or 3=>.1,4=>-360,_=>0};
        double max=index switch{0 or 1=>300,2 or 3=>500,4=>360,_=>100};
        double v=Math.Round(Math.Clamp(value,limit,max),1);
        double prev=index switch{0=>d.X,1=>d.Y,2=>d.Width,3=>d.Height,4=>d.Angle,_=>d.Opacity};
        if(Math.Abs(prev-v)<.00001){SyncFields();return;}
        Remember(Params[index].key);
        switch(index){
          case 0:d.X=v;break;case 1:d.Y=v;break;
          case 2:if(Constrain.IsChecked==true)d.Height=Math.Clamp(d.Height*v/d.Width,.1,500);d.Width=v;break;
          case 3:if(Constrain.IsChecked==true)d.Width=Math.Clamp(d.Width*v/d.Height,.1,500);d.Height=v;break;
          case 4:d.Angle=v;break;case 5:d.Opacity=v;break;
        }
        SyncFields();if(index==5){RefreshLayers();UpdateToolHints();}
        RequestDraw();
    }
    public async Task Start(string? project)
    {
        await store.Initialize();
        ModelCount.Text=store.Cars.Count.ToString(CultureInfo.InvariantCulture);
        await LoadDesign(project==null?Design.Sample():Design.Load(project),project);
    }
    async Task LoadDesign(Design next,string? filename,bool edited=false)
    {
        SetBusy(true,T("Чтение кузова","Loading body"),store.Find(next.Code).Title);
        try{
            store.Choose(next);
            var mesh=(doc.Code==next.Code?vehicle:null)??await store.ReadVehicle(next.Code);
            vehicle=mesh;doc=next;path=filename;dirty=edited;selected=doc.Layers.FindLastIndex(d=>d.Text=="73"&&d.Shape==Shape.Text);if(selected<0)selected=doc.Layers.Count-1;
            scene=null;past.Clear();future.Clear();EndGroup();Refresh();
            SetView("3D");
            Tell(filename==null?T("Готово. Выбери слой или добавь свой рисунок.","Ready. Select a layer or add your own artwork."):T("Открыт проект  ·  ","Project opened  ·  ")+Path.GetFileName(filename));
        } finally{SetBusy(false);}
    }
    void Refresh()
    {
       syncing=true;
       TitleBox.Text=doc.Name;BaseColor.Text=doc.Base;SetChip(BaseChip,doc.Base);
       var car=store.Find(doc.Code);ModelName.Text=car.Title;ModelName.ToolTip=car.Title+"  ·  "+car.Code;
       CarHeading.Text=car.Title;CarCode.Text=car.Code.ToUpperInvariant();
       RefreshLayers();RefreshProperties();RefreshCards();SyncActions();syncing=false;RequestDraw();
    }
    void RefreshLayers()
    {
        bool guard=syncing;syncing=true;
        LayerCount.Text=T($"СЛОИ    {doc.Layers.Count}",$"LAYERS    {doc.Layers.Count}");
        NoLayers.Visibility=doc.Layers.Count==0?Visibility.Visible:Visibility.Collapsed;
        LayerList.ItemsSource=doc.Layers.AsEnumerable().Reverse().ToArray();
        LayerList.SelectedItem=Current;
        if(Current!=null)LayerList.ScrollIntoView(Current);
        syncing=guard;
    }
    void RefreshProperties()
    {
        bool guard=syncing;syncing=true;
        var d=Current;LayerActions.IsEnabled=d!=null;
        UpdateToolHints();
        NoSelection.Visibility=d==null?Visibility.Visible:Visibility.Collapsed;
        Props.Visibility=d==null?Visibility.Collapsed:Visibility.Visible;
        if(d!=null){
           LayerName.Text=d.Caption;
           LayerColor.Text=d.Color;SetChip(LayerChip,d.Color);SurfacePicker.SelectedIndex=(int)d.Plane;
           Words.Text=d.Text;Slant.IsChecked=d.Italic;Face.SelectedIndex=d.Font;
           Flip.IsChecked=d.Flip;Readable.IsChecked=d.Readable;
           Readable.Visibility=d.Plane==Plane.Sides&&d.Shape is Shape.Image or Shape.Text?Visibility.Visible:Visibility.Collapsed;
           ColorPanel.Visibility=d.Shape!=Shape.Image?Visibility.Visible:Visibility.Collapsed;
           TextProps.Visibility=d.Shape==Shape.Text?Visibility.Visible:Visibility.Collapsed;
           FitAtlas.Visibility=d.Shape==Shape.Image?Visibility.Visible:Visibility.Collapsed;
           SyncFields();
        }
        syncing=guard;
    }
    void RefreshCards()
    {
       bool guard=syncing;syncing=true;
       var library=store.Current();var options=store.Available(doc);
       Card.ItemsSource=options;Card.SelectedItem=options.FirstOrDefault(c=>c.Mid==doc.Mid);
       bool exists=library.Works.Any(q=>q.Id==doc.Id);
       Counter.Text=library.Works.Count.ToString();
       if(Card.SelectedItem is Slot s)Card.ToolTip=s.IsNew?
           T("Собственное название. Штатные рисунки останутся в мастерской.","Your title will appear alongside the stock liveries."):
           s.Group+"  /  "+s.Name+"    ·    "+s.Mid;
       bool separate=Card.SelectedItem is Slot {IsNew:true};
       bool needsV2=!link.Expanded&&(separate||library.Works.Any(q=>q.Token!=null&&q.Id!=doc.Id));
       PublishLabel.Text=exists?T("Обновить мод","Update mod"):T("Добавить в игру","Add to game");
       PublishButton.IsEnabled=link.Ready&&!needsV2&&store.CanPublish&&Card.SelectedItem!=null&&(exists||library.Works.Count<16);
       CardInfo.Text=!store.CanPublish?T("Чтобы собрать мод, выбери папку Vodka в настройках.","Select a Vodka folder in Settings to publish a mod."):
           !link.Ready||needsV2?link.Info:
           Card.SelectedItem==null?T("Все карточки модели заняты.","All cards for this model are taken."):
           (library.Works.Count>=16&&!exists)?T("Установлено 16 работ. Освободи одно место в «Мои моды».","16 designs installed. Free up a slot in My mods."):
           separate?T("Изменяемые окраски. Новый пункт с именем проекта, без замены штатного рисунка.","Customizable Liveries. A new entry with your project name. Stock designs are kept."):
           T("Изменяемые окраски. Для этой карточки заменится штатный рисунок.","Customizable Liveries. This replaces the original artwork on the selected card.");
       syncing=guard;
    }
    void SyncActions()
    {
       UndoButton.IsEnabled=past.Count!=0;RedoButton.IsEnabled=future.Count!=0;
       Title=(dirty?"• ":"")+doc.Name+"  —  Vinyl Studio";
    }
    void Tell(string s,bool warning=false){Status.Text=s;Status.ToolTip=s;StateDot.Fill=Brush(warning?"#FF9463":"#D3FA63");}
    void SetBusy(bool value,string name="",string detail="")
    {
       busy=value;Busy.Visibility=value?Visibility.Visible:Visibility.Collapsed;Header.IsEnabled=Workspace.IsEnabled=!value;
       BusyName.Text=name;BusyDetail.Text=detail;
    }
    void Error(Exception e)
    {
       Tell(e.GetBaseException().Message,true);
       MessageBox.Show(this,e.GetBaseException().Message,"Vinyl Studio",MessageBoxButton.OK,MessageBoxImage.Warning);
    }
    void EndGroup(){editName="";editTime=0;}
    void Remember(string group="",Design? before=null)
    {
       if(group==""||group!=editName||Environment.TickCount64-editTime>850){
          past.Add(new(before??doc.Copy(),selected));
          if(past.Count>45)past.RemoveAt(0);
       }
       future.Clear();editName=group;editTime=Environment.TickCount64;dirty=true;SyncActions();
    }
    void History(List<State> from,List<State> to)
    {
        if(from.Count==0)return;
        var item=from[^1];from.RemoveAt(from.Count-1);
        to.Add(new(doc.Copy(),selected));doc=item.Doc;selected=item.Index;
        dirty=true;EndGroup();store.Choose(doc);Refresh();
    }
    void UndoClick(object? sender,RoutedEventArgs e)=>History(past,future);
    void RedoClick(object? sender,RoutedEventArgs e)=>History(future,past);
    void LayerSelect(object sender,SelectionChangedEventArgs e)
    {
        if(syncing)return;
        selected=LayerList.SelectedItem is Decal d?doc.Layers.IndexOf(d):-1;EndGroup();RefreshProperties();
        if(tool!=EditTool.Pointer)RequestDraw();
    }
    void CardChanged(object sender,SelectionChangedEventArgs e)
    {
        if(syncing||Card.SelectedItem is not Slot s||s.Mid==doc.Mid)return;
        Remember();doc.Mid=s.Mid;RefreshCards();
    }
}
