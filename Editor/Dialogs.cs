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
        Dialogs d=new(owner,"Автомобиль",cars.Count+" моделей    ·    При смене кузова все слои останутся в проекте.");
        var filter=new TextBox{Height=36,ToolTip="Фильтр по названию или коду",Margin=new Thickness(0,0,0,10)};
        var list=new ListBox{Height=Math.Clamp(SystemParameters.WorkArea.Height*.48,230,396)};
        var template=new DataTemplate();
        var name=new FrameworkElementFactory(typeof(TextBlock));name.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding("Title"));
        template.VisualTree=name;
        list.ItemTemplate=template;
        d.body.Children.Add(filter);d.body.Children.Add(list);
        var info=new TextBlock{Margin=new Thickness(6,10,0,0),Foreground=ColorOf("#D3FA63")};
        d.body.Children.Add(info);
        void Accept(){if(list.SelectedItem!=null)d.DialogResult=true;}
        d.Add("Отмена");var ok=d.Add("Выбрать",Accept,true);
        void Search(){
           var tokens=filter.Text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
           list.ItemsSource=cars.Where(c=>tokens.All(t=>(c.Code+" "+c.Title).Contains(t,StringComparison.OrdinalIgnoreCase))).ToArray();
           list.SelectedIndex=list.Items.Count>0?0:-1;ok.IsEnabled=list.Items.Count>0;
        }
        list.SelectionChanged+=(_,_)=>info.Text=list.SelectedItem is Car c?$"{c.Code}     ·     Карточек окраски  {c.Slots.Count}":"Совпадений нет";
        filter.TextChanged+=(_,_)=>Search();
        list.MouseDoubleClick+=(_,_)=>Accept();d.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter){Accept();e.Handled=true;}};
        d.Loaded+=(_,_)=>{Search();list.SelectedItem=cars.First(c=>c.Code==code);list.ScrollIntoView(list.SelectedItem);filter.Focus();};
        return d.ShowDialog()==true?list.SelectedItem as Car:null;
    }
    public static bool Confirm(Window owner,Studio store,Design doc,Slot slot)
    {
       var current=store.Current().Works.FirstOrDefault(x=>x.Id==doc.Id);
       var d=new Dialogs(owner,current==null?"Добавить в игру":"Обновить работу",store.Find(doc.Code).Title+"  /  "+doc.Name);
       d.Note("Вайс Винил   /   Внешний вид   /   Изменяемые окраски",true);
       d.Note("В игре выбери «"+slot.Name+"». Сохранятся штатные название, значок, цена и статус покупки.");
       d.Note("Мод подставит твой рисунок в эту карточку во всех мастерских, где она есть. Цвет кузова из предпросмотра в мод не попадёт.");
       if(slot.Count>1)d.Note("В карточке есть и другие опции тюнинга. При выборе они тоже могут примениться.",true);
       if(current!=null&&current.Mid!=slot.Mid)d.Note("Предыдущая карточка «"+current.Label+"» освободится.",true);
       if(store.Disabled)d.Note("В папке мода есть файл disabled. Автозагрузка отключена.",true);
       d.Note("Проверка и упаковка при первом экспорте могут занять несколько минут. Игра не запустится.");
       d.Add("Отмена");d.Add(current==null?"Собрать мод":"Обновить мод",()=>d.DialogResult=true,true);
       return d.ShowDialog()==true;
    }
    public static void Result(Window owner,Studio store,Design doc,Slot s)
    {
       var d=new Dialogs(owner,"Мод собран",doc.Name+"   /   "+store.Find(doc.Code).Title);
       d.Note("Вайс Винил   →   Внешний вид   →   Изменяемые окраски",true);
       d.Note("В списке найди «"+s.Name+"». В библиотеке редактора работа лежит под своим названием.");
       if(store.Disabled)d.Note("Для загрузки мода удали свой файл disabled из папки VinylStudio.",true);
       else d.Note("Набор подключится при следующем запуске Vodka. Если игра уже открыта, перезапусти её.");
       d.Add("Готово",()=>d.DialogResult=true,true);d.ShowDialog();
    }
    public static (string action,Studio.Item? item) Library(Window owner,Studio store)
    {
        var list=store.Current().Works;
        var d=new Dialogs(owner,"Мои моды",$"Подключено  {list.Count} / 16     ·     Вайс Винил    /    Изменяемые окраски",640);
        string action="";
        var rows=new ListBox{Height=Math.Clamp(SystemParameters.WorkArea.Height*.37,190,340)};
        foreach(var item in list){
            var box=new StackPanel();box.Children.Add(new TextBlock{Text=item.Name,FontSize=15,FontWeight=FontWeights.SemiBold});
            box.Children.Add(new TextBlock{Text=item.Subtitle,Foreground=ColorOf("#BFC8CD"),Margin=new Thickness(0,4,0,0)});
            rows.Items.Add(box);
        }
        if(list.Count==0){
           d.Note("Пока нет опубликованных работ. Нажми «Добавить в игру», чтобы подключить первую.");
        }else{rows.SelectedIndex=0;d.body.Children.Add(rows);}
        void Pick(string s){action=s;d.DialogResult=true;}
        rows.MouseDoubleClick+=(_,_)=>{if(rows.SelectedIndex>=0)Pick("edit");};
        d.Note("Управление библиотекой не затрагивает сохранённые отдельно файлы проектов.");
        d.Add("Закрыть");d.Add("Пример",()=>Pick("sample"));
        if(store.HasPrevious)d.Add("Вернуть набор",()=>Pick("rollback"));
        if(list.Count>0){
            d.Add("Убрать из мода",()=>Pick("remove"));
            d.Add("Редактировать",()=>Pick("edit"),true);
        }
        d.ShowDialog();
        return(action,rows.SelectedIndex>=0?list[rows.SelectedIndex]:null);
    }
    public static bool Help(Window owner)
    {
        var d=new Dialogs(owner,"Как работать в Vinyl Studio","Редактор изменяемых окрасок    /    Vodka",584);
        d.Note("01     Машина и слои",true);
        d.Note("Выбери модель слева. Добавь текст, полосу, фигуру или PNG. Для готового атласа выбери «Растянуть на весь атлас». Справа настрой сторону и размер.");
        d.Note("02     Примерка",true);
        d.Note("Левая кнопка перемещает выбранный слой, правая вращает кузов, колесо приближает. Стрелки сдвигают на 0,1%, с Shift — на 1%. Клавиша F вписывает модель. Цвет кузова остаётся в проекте.");
        d.Note("03     Публикация",true);
        d.Note("Ctrl+S сохраняет проект, Ctrl+Shift+S создаёт отдельную копию. Ctrl+E сохраняет прозрачный атлас. «Добавить в игру» собирает мод, который загрузится при следующем запуске.");
        d.Note("В игре найди указанную штатную карточку в «Вайс Винил» → «Изменяемые окраски». Редактор показывает примерную посадку на стандартном кузове. Освещение, колёса и навесные детали могут отличаться.");
        d.Add("Шаблон UV в PNG",()=>d.DialogResult=true);d.Add("Понятно",()=>d.DialogResult=false,true);
        return d.ShowDialog()==true;
    }
}