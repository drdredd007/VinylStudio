global using static VinylStudio.Ui;
using System.Windows.Controls;
using Microsoft.Win32;

namespace VinylStudio;

public static class Ui
{
    public static string Language {get;set;} = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="ru" ? "ru":"en";
    public static string T(string ru,string en) => Language=="ru" ? ru : en;
    internal static string WorkshopName=>T("Вайс Авто","Vice Auto Customs");
    internal static string LiveryMenu=>T("Изменяемые окраски","Customizable Liveries");
    internal static string LiverySection=>T("Внешний вид","Appearance")+" → "+LiveryMenu;
    internal static string LiveryPath=>WorkshopName+" → "+LiverySection+" → Vinyl Studio";
    internal static string StyleKeys=>T("Выбирай стиль стрелками ↑ и ↓.","Use ↑ and ↓ to select a style.");
}

public sealed record Installation(string Game,string Vodka,string Language)
{
    public bool CheckUpdates {get;init;}=true;
    internal bool Companion=>Vodka.Length>0&&string.Equals(Path.GetFileName(Vodka),"CometCore",StringComparison.OrdinalIgnoreCase)
        &&File.Exists(Path.Combine(Path.GetDirectoryName(Vodka)??Vodka,"vodka.exe"));
    internal string ModRoot=>Path.Combine(Companion?Path.GetDirectoryName(Vodka)!:Vodka,"mods");
    internal static readonly string[] Required = [
        "levels.rpf", "packs.rpf", "data.rpf", "game_scarlett_master.exe",
        @"data\ttdb\vehicles\ttdb_vehicles_loose_1_1.ttpf"
    ];
    // A private local settings file is opt-in. Distributed packages never include one.
    static string Portable => Path.Combine(AppContext.BaseDirectory, "settings.local.json");
    static string SettingsFile => File.Exists(Portable) ? Portable :
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"VinylStudio","settings.json");
    public static Installation? Load(string? file=null)
    {
        try {
            var path=file??SettingsFile;
            if(!File.Exists(path)||new FileInfo(path).Length>32768)return null;
            var value=JsonSerializer.Deserialize<Installation>(File.ReadAllBytes(path),Design.Json);
            return value is {Language:"ru" or "en",Game:{Length:>0},Vodka:not null}?value:null;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
    public void Save(string? file=null)
    {
        var path=file??SettingsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Design.Atomic(path,s=>JsonSerializer.Serialize(s,this,Design.Json));
    }
    public static string Normalize(string input)
    {
        var s=input.Trim().Trim('"');
        if(s.Length==0)return "";
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(s,AppContext.BaseDirectory));
    }
    public static string GameFolder(string choice)
    {
        var folder=Normalize(choice);
        if(folder.Length>0&&!File.Exists(Path.Combine(folder,"levels.rpf"))&&Directory.Exists(Path.Combine(folder,"Game")))
            return Path.Combine(folder,"Game");
        return folder;
    }
    public static string FindVodka(string folder)
    {
        if(string.IsNullOrEmpty(folder))return "";
        var parent=Path.GetDirectoryName(GameFolder(folder));
        if(parent==null)return "";
        foreach(var p in new[]{Path.Combine(parent,"Vodka"),parent}){
            if(File.Exists(Path.Combine(p,"vodka.exe")))return p;
        }
        return "";
    }
    public static Installation Check(string choice,string launcher,string language)
    {
        var game=GameFolder(choice);
        if(!Directory.Exists(game))throw new DirectoryNotFoundException(T("Выбери папку с игрой.","Choose your game folder."));
        foreach(var file in Required)
            if(!File.Exists(Path.Combine(game,file)))throw new FileNotFoundException(T("В этой папке отсутствует ","The selected folder is missing ")+file);
        var vodka=Normalize(launcher);
        if(vodka.Length!=0){
            if(!File.Exists(Path.Combine(vodka,"vodka.exe")))throw new FileNotFoundException(T("Выбери папку с vodka.exe или оставь поле пустым.","Choose the folder containing vodka.exe or clear this field."));
            if(Inside(game,vodka))throw new IOException(T("Папка модов должна быть за пределами Game.","The mods folder must be outside Game."));
        }
        if(Inside(game,AppContext.BaseDirectory))throw new IOException(T("Перемести Vinyl Studio за пределы папки игры.","Move Vinyl Studio outside the game folder."));
        return new(game,vodka,language=="ru"?"ru":"en");
    }
    public static bool Inside(string folder,string path)
    {
        var p=Path.GetRelativePath(folder,path);
        return !Path.IsPathRooted(p)&&p!=".."&&!p.StartsWith(@"..\",StringComparison.Ordinal);
    }
}

public sealed partial class Dialogs
{
    internal static Dialogs SetupWindow(Window? owner,Installation? previous,string problem="")
    {
        var d=new Dialogs(owner,"Vinyl Studio","",624);
        ((Panel)d.actions.Parent).Children.Remove(d.actions);
        var grid=new StackPanel{Margin=new Thickness(28,24,28,21)};
        var header=new DockPanel();
        var languages=new ComboBox{ItemsSource=new[]{"English","Русский"},MinWidth=124,SelectedIndex=Ui.Language=="ru"?1:0,Height=33};
        DockPanel.SetDock(languages,Dock.Right);header.Children.Add(languages);
        var brand=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        brand.Children.Add(new System.Windows.Shapes.Path{
            Data=Geometry.Parse("M0,1 H10 L16,19 L26,1 H36 L19,31 H11 Z M39,1 H42 L25,31 H22 Z"),
            Fill=ColorOf("#D3FA63"),Stretch=Stretch.Uniform,Height=25,Width=36,Margin=new Thickness(0,0,9,0)});
        brand.Children.Add(new TextBlock{Text="Vinyl Studio",FontWeight=FontWeights.SemiBold,FontSize=21});
        header.Children.Add(brand);grid.Children.Add(header);
        var title=new TextBlock{FontSize=23,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,23,0,5)};
        var hint=new TextBlock{Foreground=ColorOf("#BBC3C9"),LineHeight=19,TextWrapping=TextWrapping.Wrap};
        grid.Children.Add(title);grid.Children.Add(hint);
        (TextBox input,TextBlock caption,Button browse) AddPath(string value)
        {
            var caption=new TextBlock{FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,18,0,6)};
            grid.Children.Add(caption);
            var row=new DockPanel();
            var box=new TextBox{Text=value,Height=37,MaxLength=4096,VerticalContentAlignment=VerticalAlignment.Center};
            var button=new Button{Width=101,Height=37,Margin=new Thickness(8,0,0,0)};
            button.Click+=(_,_)=>{
                var folder=new OpenFolderDialog{Title=caption.Text,Multiselect=false};
                if(Directory.Exists(box.Text))folder.InitialDirectory=box.Text;
                if(folder.ShowDialog(d)==true)box.Text=folder.FolderName;
            };
            DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);row.Children.Add(box);
            grid.Children.Add(row);
            return (box,caption,button);
        }
        var adjacent=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Game"));
        var initial=previous?.Game??(File.Exists(Path.Combine(adjacent,"levels.rpf"))?adjacent:"");
        var game=AddPath(initial);
        string Guess(string s){try{return Installation.FindVodka(s);}catch{return "";}}
        var host=AddPath(previous?.Vodka??Guess(initial));
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0),LineHeight=18,MinHeight=38};
        grid.Children.Add(status);
        var updates=new DockPanel{Margin=new Thickness(0,12,0,2)};
        var check=new Button{MinHeight=32,Padding=new Thickness(11,5,11,5),Visibility=owner==null?Visibility.Collapsed:Visibility.Visible};
        DockPanel.SetDock(check,Dock.Right);updates.Children.Add(check);
        var labels=new StackPanel();
        labels.Children.Add(new TextBlock{Text="Vinyl Studio  "+EditorRelease.Current,Foreground=ColorOf("#BBC3C9"),FontSize=12});
        var automatic=new CheckBox{IsChecked=previous?.CheckUpdates??true,Margin=new Thickness(0,5,0,0)};
        labels.Children.Add(automatic);updates.Children.Add(labels);grid.Children.Add(updates);
        check.Click+=(_,_)=>{
            if(Updates(d) is {} release){d.RequestedRelease=release;d.DialogResult=false;}
        };
        d.actions.Margin=new Thickness(0,16,0,0);grid.Children.Add(d.actions);
        var cancel=d.Add("");var ok=d.Add("",()=>{},true);ok.IsDefault=true;
        void Note(string message,bool error){
            status.Text=message; status.Foreground=ColorOf(error?"#FFAA89":"#B4BDC4");
        }
        string Pick(string ru,string en)=>languages.SelectedIndex==1?ru:en;
        void Refresh(bool first=false){
            title.Text=owner==null?Pick("Подключение игры","Connect your game"):Pick("Настройки","Settings");
            hint.Text=Pick("Выбери Game или папку, в которой она лежит. Модели читаются с этого компьютера. Редактор не запускает игру и не изменяет её файлы.",
                "Select Game or its parent folder. Vinyl Studio reads models locally. It never starts the game or changes the game files.");
            game.caption.Text=Pick("ПАПКА ИГРЫ","GAME FOLDER");
            host.caption.Text=Pick("ПАПКА VODKA  ·  НЕОБЯЗАТЕЛЬНО","VODKA FOLDER  ·  OPTIONAL");
            game.browse.Content=host.browse.Content=Pick("Обзор…","Browse…");
            automatic.Content=Pick("Проверять обновления при запуске","Check for updates at startup");
            check.Content=Pick("Проверить обновления","Check for updates");
            ok.Content=owner==null?Pick("Открыть редактор","Open editor"):Pick("Применить","Apply");
            cancel.Content=Pick("Отмена","Cancel");
            if(first&&problem.Length>0){Note(problem,true);return;}
            Note(string.IsNullOrWhiteSpace(host.input.Text)?
                Pick("Без Vodka доступны примерка, сохранение проектов и экспорт PNG.","Leave Vodka blank to preview, save projects and export PNGs."):
                Pick("Статус загрузчика появится справа сверху. Если потребуется, нажми «Установить» в редакторе.","Check the Vodka status in the top right of the editor. Choose Install there if needed."),false);
        }
        game.input.TextChanged+=(_,_)=>{host.input.Text=Guess(game.input.Text);Refresh();};
        host.input.TextChanged+=(_,_)=>Refresh();
        languages.SelectionChanged+=(_,_)=>Refresh();
        ok.Click+=async (_,_)=>{
            if(d.Checking)return;
            var original=Ui.Language;
            try{
                d.Checking=true; grid.IsEnabled=false;
                Ui.Language=Pick("ru","en");
                Note(T("Проверяю установку…","Checking installation…"),false);
                var location=Installation.Check(game.input.Text,host.input.Text,Ui.Language) with {CheckUpdates=automatic.IsChecked==true};
                var ready=new Studio(location);
                await ready.Initialize();
                location.Save();
                d.Ready=ready;
                d.DialogResult=true;
            }catch(Exception ex){
                Ui.Language=original;
                Note(ex.GetBaseException().Message,true);
            }finally{grid.IsEnabled=true;d.Checking=false;}
        };
        d.Closing+=(_,e)=>{if(d.Checking&&d.Ready==null)e.Cancel=true;};
        d.Content=new Border{Background=d.Background,Child=grid};
        Refresh(true);
        return d;
    }
    bool Checking;
    internal Studio? Ready;
    internal EditorRelease? RequestedRelease;
}
