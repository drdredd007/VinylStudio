using System.Windows.Controls;
using System.Windows.Input;
namespace VinylStudio;
public sealed partial class Dialogs:Window
{
    static SolidColorBrush ColorOf(string hex)=>new(Design.Parse(hex));
    readonly StackPanel body=new(), actions=new(){Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
    Dialogs(Window? owner,string title,string hint,int width=530)
    {
       Style=(Style)Application.Current.FindResource(typeof(Window));if(owner!=null)Owner=owner;Title="Vinyl Studio";Width=width;SizeToContent=SizeToContent.Height;
       ResizeMode=ResizeMode.NoResize;WindowStartupLocation=owner==null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner;ShowInTaskbar=owner==null;
       Background=ColorOf("#1C2023");
       var all=new StackPanel{Margin=new Thickness(23,21,23,20)};Content=all;
       all.Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,FontSize=22,Foreground=ColorOf("#F2F4F6")});
       all.Children.Add(new TextBlock{Text=hint,Foreground=ColorOf("#B6BFC5"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,15)});
       all.Children.Add(body);actions.Margin=new Thickness(0,20,0,0);all.Children.Add(actions);
       PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){DialogResult=false;e.Handled=true;}};
    }
    void Note(string s,bool accent=false)
    {
        body.Children.Add(new TextBlock{Text=s,Foreground=ColorOf(accent?"#D3FA63":"#D7DEE3"),TextWrapping=TextWrapping.Wrap,FontSize=13,
          Margin=new Thickness(0,5,0,5),LineHeight=19,FontWeight=accent?FontWeights.SemiBold:FontWeights.Normal});
    }
    Button Add(string label,Action? click=null,bool primary=false)
    {
       var b=new Button{Content=label,Margin=new Thickness(7,0,0,0),Style=(Style)FindResource(primary?"Strong":"Ghost"),MinHeight=36};
       actions.Children.Add(b);
       b.Click+=(_,_)=>{if(click==null){DialogResult=false;return;}click();};
       return b;
    }
    public static Car? ChooseModel(Window owner,List<Car> cars,string code)
    {
        Dialogs d=new(owner,T("Автомобиль","Vehicle"),cars.Count+T(" моделей    ·    При смене кузова все слои останутся в проекте."," models    ·    All layers are kept when switching vehicles."));
        var filter=new TextBox{Height=36,ToolTip=T("Фильтр по названию или коду","Filter by name or model code"),Margin=new Thickness(0,0,0,10)};
        var list=new ListBox{Height=Math.Clamp(SystemParameters.WorkArea.Height*.48,230,396)};
        var template=new DataTemplate();
        var name=new FrameworkElementFactory(typeof(TextBlock));name.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Title"));
        template.VisualTree=name;
        list.ItemTemplate=template;
        d.body.Children.Add(filter);d.body.Children.Add(list);
        var info=new TextBlock{Margin=new Thickness(6,10,0,0),Foreground=ColorOf("#D3FA63")};
        d.body.Children.Add(info);
        void Accept(){if(list.SelectedItem!=null)d.DialogResult=true;}
        d.Add(T("Отмена","Cancel"));var ok=d.Add(T("Выбрать","Select"),Accept,true);
        void Search(){
           var tokens=filter.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
           list.ItemsSource=cars.Where(c=>tokens.All(t=>(c.Code+" "+c.Title).Contains(t,StringComparison.OrdinalIgnoreCase))).ToArray();
           list.SelectedIndex=list.Items.Count>0?0:-1;ok.IsEnabled=list.Items.Count>0;
        }
        list.SelectionChanged+=(_,_)=>info.Text=list.SelectedItem is Car c?c.Code+"    ·    "+WorkshopName:T("Совпадений нет","No matches");
        filter.TextChanged+=(_,_)=>Search();
        list.MouseDoubleClick+=(_,_)=>Accept();d.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter){Accept();e.Handled=true;}};
        d.Loaded+=(_,_)=>{Search();list.SelectedItem=cars.First(c=>c.Code==code);list.ScrollIntoView(list.SelectedItem);filter.Focus();};
        return d.ShowDialog()==true?list.SelectedItem as Car:null;
    }
    public static bool Confirm(Window owner,Studio store,Design doc,string? partSummary=null)
    {
       var library=store.Current();
       bool update=library.Works.Any(x=>x.Id==doc.Id),migrate=store.NeedsRebuild(library);
       var d=new Dialogs(owner,update?T("Обновить работу","Update design"):T("Добавить в игру","Add to game"),store.Find(doc.Code).Title+"  /  "+doc.Name,590);
       if(!string.IsNullOrWhiteSpace(doc.Description))d.Note(doc.Description);
       d.Note(LiveryPath,true);
       d.Note(!update||migrate?
           T("Окраска появится отдельной карточкой по стандартной цене. Цвет кузова выбирается в игре.",
             "Your design gets its own card at the standard price. Choose the body paint in the game."):
           T("Изменения появятся в той же карточке. Цвет кузова выбирается в игре.",
             "The changes will appear on the same card. Choose the body paint in the game."));
       if(partSummary!=null){
           d.Note(partSummary,true);
           d.Note(T("Чтобы увидеть покрытие, установи тот же вариант детали в мастерской.",
                    "Fit the same part in the workshop to see the finish."));
       }
       if(migrate)
           d.Note(T("Заодно перенесём все прошлые работы в новый формат. Исходные проекты сохранятся.",
                    "Your existing designs will also be migrated. The original projects will be kept."));
       d.Add(T("Отмена","Cancel"));d.Add(update?T("Обновить мод","Update mod"):T("Собрать мод","Build mod"),()=>d.DialogResult=true,true);
       return d.ShowDialog()==true;
    }
    public static void Result(Window owner,Studio store,Design doc)
    {
       var d=new Dialogs(owner,T("Мод собран","Mod ready"),doc.Name+"   /   "+store.Find(doc.Code).Title,590);
       d.Note(LiveryPath,true);
       d.Note(StyleKeys+" "+T("Цена стандартная.","The standard price applies."));
       if(store.Disabled)d.Note(T("Автозагрузка отключена. Проверь подключение Vodka на верхней панели.","Automatic loading is off. Check the Vodka connection in the toolbar."),true);
       else d.Note(T("Окраска загрузится при следующем запуске Vodka. Если игра уже открыта, перезапусти её.","Your design will load on the next Vodka launch. Restart the game if it is already open."));
       d.Add(T("Готово","Done"),()=>d.DialogResult=true,true);d.ShowDialog();
    }
    public static (string action,Studio.Item? item) Library(Window owner,Studio store,bool connected=false)
    {
        var library=store.Current();
        var list=library.Works;
        bool migrate=store.NeedsRebuild(library),ready=connected&&store.CanPublish;
        var d=new Dialogs(owner,T("Мои моды","My mods")+"    "+list.Count+" / 16",LiveryPath,676);
        string action="";
        void Pick(string s){action=s;d.DialogResult=true;}
        if(!ready||migrate){
            var notice=new DockPanel{Margin=new Thickness(0,0,0,12)};
            var button=new Button{
                Content=ready?T("Перенести работы","Migrate designs"):T("Подключить Vodka","Connect Vodka"),
                Foreground=ColorOf("#D3FA63"),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,0,0)
            };
            button.Click+=(_,_)=>Pick(ready?"migrate":"connect");
            DockPanel.SetDock(button,Dock.Right);notice.Children.Add(button);
            string note=ready?T("Перенеси все работы в отдельные карточки. Исходные проекты сохранятся.",
                                "Migrate all designs to individual cards. Your original projects will be kept."):
                    migrate?T("Можно редактировать прошлые работы. Для переноса подключи Vodka.",
                              "You can edit existing designs. Connect Vodka to migrate them."):
                            T("Подключи Vodka, чтобы добавить окраски в мастерскую.",
                              "Connect Vodka to add liveries to the shop.");
            notice.Children.Add(new TextBlock{Text=note,Foreground=ColorOf("#D7DEE3"),TextWrapping=TextWrapping.Wrap,LineHeight=18});
            d.body.Children.Add(notice);
        }
        var rows=new ListBox{Height=Math.Clamp(SystemParameters.WorkArea.Height*.36,175,320)};
        foreach(var item in list){
            var box=new StackPanel();
            box.Children.Add(new TextBlock{Text=item.Name,ToolTip=item.Name,FontSize=15,FontWeight=FontWeights.SemiBold});
            if(!string.IsNullOrWhiteSpace(item.Description))
                box.Children.Add(new TextBlock{Text=item.Description.ReplaceLineEndings(" "),ToolTip=item.Description,
                    Foreground=ColorOf("#D7DEE3"),TextWrapping=TextWrapping.Wrap,LineHeight=18,MaxHeight=36,Margin=new Thickness(0,3,0,0)});
            box.Children.Add(new TextBlock{Text=item.Car,Foreground=ColorOf("#AAB4BC"),FontSize=12,Margin=new Thickness(0,3,0,0)});
            rows.Items.Add(box);
        }
        if(list.Count==0)
            d.Note(T("Пока нет работ. Выбери «Добавить в игру», чтобы подключить первую окраску.","No designs yet. Choose “Add to game” to publish your first livery."));
        else{
            rows.SelectedIndex=0;
            rows.MouseDoubleClick+=(_,e)=>{
                if(e.OriginalSource is DependencyObject node&&ItemsControl.ContainerFromElement(rows,node) is ListBoxItem row){
                    row.IsSelected=true;Pick("edit");
                }
            };
            d.body.Children.Add(rows);
        }
        bool previous=ready&&store.HasPrevious;
        if(previous&&store.Current(true).Generation=="off")
            d.Note(T("«Вернуть набор» отключит библиотеку. Тем же действием можно вернуть её обратно.","“Restore set” will disable the library. Use it again to bring the library back."));
        else if(list.Count!=0&&ready&&!migrate)d.Note(StyleKeys);
        d.Add(T("Закрыть","Close"));d.Add(T("Пример","Sample"),()=>Pick("sample"));
        if(previous)d.Add(T("Вернуть набор","Restore set"),()=>Pick("rollback"));
        if(list.Count>0){
            if(ready)d.Add(T("Убрать из мода","Remove from mod"),()=>Pick("remove"));
            d.Add(T("Редактировать","Edit"),()=>Pick("edit"),true);
        }
        d.ShowDialog();
        return(action,rows.SelectedIndex>=0?list[rows.SelectedIndex]:null);
    }
    public static bool Help(Window owner)
    {
        var d=new Dialogs(owner,T("Как работать в Vinyl Studio","Using Vinyl Studio"),T("Редактор изменяемых окрасок    /    Vodka","Customizable liveries    /    Vodka"),584);
        d.Note(T("01     Машина и слои","01     Vehicle and layers"),true);
        d.Note(T("Выбери модель слева. Добавь текст, полосу, фигуру или PNG. Для готового атласа выбери «Растянуть на весь атлас». Справа настрой сторону и размер.","Choose a model on the left. Add text, a stripe, a shape or a PNG. Choose “Fit to UV atlas” for a finished atlas. Set the surface and size on the right."));
        d.Note(T("02     Примерка","02     Preview"),true);
        d.Note(T("Q убирает выделение и позволяет выбрать слой на кузове. W перемещает слой, R вращает, T меняет размер пропорционально. Тяни левой кнопкой. Shift при вращении задаёт шаг 15°. Esc отменяет перетаскивание.","Q hides the overlay and lets you pick a layer on the car. Drag with the left button to move (W), rotate (R) or scale proportionally (T). Hold Shift to snap rotation to 15°. Esc cancels the drag."));
        d.Note(T("ПКМ вращает камеру в 3D. Колесо меняет масштаб, F вписывает машину. Для разметки есть плоские виды. Стрелки сдвигают слой на 0,1%, с Shift на 1%. Рамка и цвет кузова в PNG не попадают.","Right-drag to orbit in 3D, scroll to zoom and press F to fit. Use flat views for alignment. Arrows move by 0.1%, or 1% with Shift. PNG exports omit selection marks and body paint."));
        d.Note(T("03     Публикация","03     Publish"),true);
        d.Note(T("Ctrl+S сохраняет проект, Ctrl+Shift+S создаёт отдельную копию. Ctrl+E сохраняет прозрачный атлас. «Добавить в игру» собирает мод, который загрузится при следующем запуске.","Ctrl+S saves your project. Ctrl+Shift+S makes an independent copy. Ctrl+E exports a transparent atlas. “Add to game” builds a mod for your next launch."));
        d.Note(LiveryPath,true);
        d.Note(StyleKeys+" "+T("У каждой работы своя карточка по стандартной цене. Описание видно в разделе «Мои моды».","Each design has its own card at the standard price. The description appears in My mods."));
        d.Add(T("Шаблон UV в PNG","UV template PNG"),()=>d.DialogResult=true);d.Add(T("Понятно","Got it"),()=>d.DialogResult=false,true);
        return d.ShowDialog()==true;
    }
}
