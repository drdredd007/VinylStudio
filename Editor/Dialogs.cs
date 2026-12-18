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
        list.SelectionChanged+=(_,_)=>info.Text=list.SelectedItem is Car c?T($"{c.Code}     ·     Карточек окраски  {c.Slots.Count}",$"{c.Code}     ·     Livery cards  {c.Slots.Count}"):T("Совпадений нет","No matches");
        filter.TextChanged+=(_,_)=>Search();
        list.MouseDoubleClick+=(_,_)=>Accept();d.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter){Accept();e.Handled=true;}};
        d.Loaded+=(_,_)=>{Search();list.SelectedItem=cars.First(c=>c.Code==code);list.ScrollIntoView(list.SelectedItem);filter.Focus();};
        return d.ShowDialog()==true?list.SelectedItem as Car:null;
    }
    public static bool Confirm(Window owner,Studio store,Design doc,Slot slot)
    {
       var current=store.Current().Works.FirstOrDefault(x=>x.Id==doc.Id);
       var d=new Dialogs(owner,current==null?T("Добавить в игру","Add to game"):T("Обновить работу","Update design"),store.Find(doc.Code).Title+"  /  "+doc.Name);
       d.Note(T("Вайс Винил   /   Внешний вид   /   Изменяемые окраски","Vice Vinyl   /   Appearance   /   Customizable Liveries"),true);
       if(slot.IsNew){
           d.Note(T($"Редактор добавит карточку «{doc.Name}» со своим номером. Цену и значок возьмёт с карточки-образца.",
             $"A separate “{doc.Name}” entry uses its own title and ID. The price and icon come from a stock template."));
           d.Note(T("Цвет кузова из предпросмотра в мод не попадёт. Твои штатные окраски остаются в списке.",
             "Preview paint stays in your project. Stock liveries remain in the list."));
           d.Note(T("Бета. Отображение и покупка в игре ещё не проверены. Перед покупкой проверь предпросмотр.",
             "Beta. The in-game listing and purchase are unverified. Check the preview before buying."),true);
       }else{
           d.Note(T("В игре выбери «","In the game, choose “")+slot.Name+T("». Сохранятся штатные название, значок, цена и статус покупки.","”. The original title, icon, price and ownership status will be kept."));
           d.Note(T("Мод подставит твой рисунок в эту карточку во всех мастерских, где она есть. Цвет кузова из предпросмотра в мод не попадёт.","Your artwork will appear on this card in every shop that offers it. Preview paint stays in your project."));
           if(slot.Count>1)d.Note(T("В карточке есть и другие опции тюнинга. При выборе они тоже могут примениться.","This is a bundle. Other tuning options on the card may also apply."),true);
       }
       if(current!=null&&current.Mid!=slot.Mid)d.Note(T("Публикация изменит выбранную карточку. Уже потраченные в игре деньги не возвращаются.","This changes the selected card. Existing purchases will not be refunded."),true);
       if(store.Disabled)d.Note(T("В папке мода есть файл disabled. Автозагрузка отключена.","The mod folder contains a disabled file. Automatic loading is off."),true);
       d.Note(T("Проверка и упаковка при первом экспорте могут занять несколько минут. Игра не запустится.","The first verification and export may take a few minutes. The game will stay closed."));
       d.Add(T("Отмена","Cancel"));d.Add(current==null?T("Собрать мод","Build mod"):T("Обновить мод","Update mod"),()=>d.DialogResult=true,true);
       return d.ShowDialog()==true;
    }
    public static void Result(Window owner,Studio store,Design doc,Slot s)
    {
       var d=new Dialogs(owner,T("Мод собран","Mod ready"),doc.Name+"   /   "+store.Find(doc.Code).Title);
       d.Note(T("Вайс Винил   →   Внешний вид   →   Изменяемые окраски","Vice Vinyl   →   Appearance   →   Customizable Liveries"),true);
       if(s.IsNew)d.Note(T($"Найди «{doc.Name}» в списке. Штатные варианты сохранены. Если карточка не видна, проверь индикатор загрузчика.","Look for “"+doc.Name+"” in the list. If the card is missing, check the integration indicator."));
       else d.Note(T("В списке найди «","Find “")+s.Name+T("». В библиотеке редактора работа лежит под своим названием.","” in the list. The editor keeps the design under your project name."));
       if(store.Disabled)d.Note(T("Для загрузки мода удали свой файл disabled из папки VinylStudio.","Remove your disabled file from the VinylStudio mod folder to enable loading."),true);
       else d.Note(T("Набор подключится при следующем запуске Vodka. Если игра уже открыта, перезапусти её.","The new set will load the next time you start Vodka. Restart the game if it is already open."));
       d.Add(T("Готово","Done"),()=>d.DialogResult=true,true);d.ShowDialog();
    }
    public static (string action,Studio.Item? item) Library(Window owner,Studio store)
    {
        var list=store.Current().Works;
        var d=new Dialogs(owner,T("Мои моды","My mods"),T($"Подключено  {list.Count} / 16     ·     Вайс Винил    /    Изменяемые окраски",$"Active  {list.Count} / 16     ·     Vice Vinyl    /    Customizable Liveries"),640);
        string action="";
        var rows=new ListBox{Height=Math.Clamp(SystemParameters.WorkArea.Height*.37,190,340)};
        foreach(var item in list){
            var box=new StackPanel();box.Children.Add(new TextBlock{Text=item.Name,FontSize=15,FontWeight=FontWeights.SemiBold});
            box.Children.Add(new TextBlock{Text=item.Subtitle,Foreground=ColorOf("#BFC8CD"),Margin=new Thickness(0,4,0,0)});
            rows.Items.Add(box);
        }
        if(list.Count==0){
           d.Note(T("Пока нет опубликованных работ. Нажми «Добавить в игру», чтобы подключить первую.","No published designs yet. Choose “Add to game” to publish your first one."));
        }else{rows.SelectedIndex=0;d.body.Children.Add(rows);}
        void Pick(string s){action=s;d.DialogResult=true;}
        rows.MouseDoubleClick+=(_,_)=>{if(rows.SelectedIndex>=0)Pick("edit");};
        d.Note(T("Управление библиотекой не затрагивает сохранённые отдельно файлы проектов.","Library changes leave separately saved project files intact."));
        d.Add(T("Закрыть","Close"));d.Add(T("Пример","Sample"),()=>Pick("sample"));
        if(store.HasPrevious)d.Add(T("Вернуть набор","Restore set"),()=>Pick("rollback"));
        if(list.Count>0){
            d.Add(T("Убрать из мода","Remove from mod"),()=>Pick("remove"));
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
        d.Note(T("В «Вайс Винил» → «Изменяемые окраски» найди имя проекта или выбранную штатную карточку. Редактор показывает примерную посадку на стандартном кузове. Освещение, колёса и навесные детали могут отличаться.","Find your project name or a chosen stock card under Vice Vinyl → Customizable Liveries. The preview shows the standard body. Lighting, wheels and optional parts may differ in the game."));
        d.Add(T("Шаблон UV в PNG","UV template PNG"),()=>d.DialogResult=true);d.Add(T("Понятно","Got it"),()=>d.DialogResult=false,true);
        return d.ShowDialog()==true;
    }
}