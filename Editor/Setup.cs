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

// Retain the original on-disk key so v1.3.x profiles and rollbacks keep their folder.
public sealed record Installation(string Game,[property:System.Text.Json.Serialization.JsonPropertyName("vodka")]string HostFolder,string Language)
{
    public bool CheckUpdates {get;init;}=true;
    public string RunnerName {get;init;}="vodka.exe";
    internal string RunnerPath=>HostFolder.Length==0?"":Path.Combine(HostFolder,RunnerName);
    internal bool IsVodka=>RunnerName.Equals("vodka.exe",StringComparison.OrdinalIgnoreCase);
    internal bool IsTequila=>RunnerName.Equals("tequila.exe",StringComparison.OrdinalIgnoreCase);
    internal bool Companion=>HostFolder.Length>0&&string.Equals(Path.GetFileName(HostFolder),"CometCore",StringComparison.OrdinalIgnoreCase)
        &&File.Exists(Path.Combine(Path.GetDirectoryName(HostFolder)??HostFolder,"vodka.exe"));
    internal string ModRoot=>Path.Combine(Companion?Path.GetDirectoryName(HostFolder)!:HostFolder,"mods");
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
            return value is {Language:"ru" or "en",Game:{Length:>0},HostFolder:not null}&&RunnerFile(value.RunnerName)?value:null;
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
    static bool RunnerFile(string? name)=>!string.IsNullOrWhiteSpace(name)
        &&name.IndexOfAny(Path.GetInvalidFileNameChars())<0&&name.Length>4
        &&name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)
        &&!new[]{"vodka-launcher.exe","larp-launcher.exe","tequila-launcher.exe","tequila-native.exe","tequila-modtool.exe",
            "VinylStudio.exe","VinylBridge.exe","VinylHost.exe","game_scarlett_master.exe"}
            .Contains(name,StringComparer.OrdinalIgnoreCase);
    // Only suggest established runner names. An unknown fork is an explicit file choice.
    static string[] Cores(string folder)=>new[]{"vodka.exe","larp.exe","tequila.exe"}
        .Select(name=>Path.Combine(folder,name)).Where(File.Exists).ToArray();
    internal static string FindRunner(string folder)
    {
        if(string.IsNullOrEmpty(folder))return "";
        var parent=Path.GetDirectoryName(GameFolder(folder));
        if(parent==null)return "";
        var matches=new[]{Path.Combine(parent,"Vodka"),Path.Combine(parent,"Larp"),Path.Combine(parent,"Tequila"),parent}
            .SelectMany(Cores).ToArray();
        return matches.Length==1?matches[0]:"";
    }
    public static Installation Check(string choice,string launcher,string language)
    {
        var game=GameFolder(choice);
        if(!Directory.Exists(game))throw new DirectoryNotFoundException(T("Выбери папку с игрой.","Choose your game folder."));
        foreach(var file in Required)
            if(!File.Exists(Path.Combine(game,file)))throw new FileNotFoundException(T("В этой папке отсутствует ","The selected folder is missing ")+file);
        var runner=Normalize(launcher);
        string home="",name="vodka.exe";
        if(runner.Length!=0){
            if(Directory.Exists(runner)){
                var cores=Cores(runner);
                if(cores.Length!=1)throw new FileNotFoundException(T(
                    "Нажми EXE и выбери файл ядра Larp в этой папке.","Click EXE and select the Larp runner in this folder."));
                runner=cores[0];
            }
            name=Path.GetFileName(runner);
            if(!RunnerFile(name)||!File.Exists(runner))throw new FileNotFoundException(T(
                "Выбери ядро Larp (larp.exe, vodka.exe или tequila.exe) либо очисти поле.",
                "Choose a Larp runner such as larp.exe, vodka.exe or tequila.exe, or clear this field."));
            home=Path.GetDirectoryName(runner)!;
            if(name.Equals("tequila.exe",StringComparison.OrdinalIgnoreCase)&&
               Path.GetFileName(home).Equals("native",StringComparison.OrdinalIgnoreCase)&&
               File.Exists(Path.Combine(home,"tequila_native.dll")))
                throw new IOException(T("Выбери tequila.exe из основной папки Tequila на уровень выше.",
                    "Choose tequila.exe in the main Tequila folder one level up."));
            if(Inside(game,home))throw new IOException(T("Папка модов должна быть за пределами Game.","The mods folder must be outside Game."));
        }
        if(Inside(game,AppContext.BaseDirectory))throw new IOException(T("Перемести Vinyl Studio за пределы папки игры.","Move Vinyl Studio outside the game folder."));
        return new(game,home,language=="ru"?"ru":"en"){RunnerName=name};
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
        (TextBox input,TextBlock caption,Button browse) AddPath(string value,bool runner=false)
        {
            var caption=new TextBlock{FontSize=12,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,18,0,6)};
            grid.Children.Add(caption);
            var row=new DockPanel();
            var box=new TextBox{Text=value,Height=37,MaxLength=4096,VerticalContentAlignment=VerticalAlignment.Center};
            var button=new Button{Width=101,Height=37,Margin=new Thickness(8,0,0,0)};
            button.Click+=(_,_)=>{
                var folder=new OpenFolderDialog{Title=caption.Text,Multiselect=false};
                if(Directory.Exists(box.Text))folder.InitialDirectory=box.Text;
                else if(File.Exists(box.Text))folder.InitialDirectory=Path.GetDirectoryName(box.Text);
                if(folder.ShowDialog(d)==true)box.Text=folder.FolderName;
            };
            if(runner){
                var exe=new Button{Content="EXE…",Width=68,Height=37,Margin=new Thickness(8,0,0,0)};
                exe.Click+=(_,_)=>{
                    var picker=new OpenFileDialog{Title=caption.Text,Filter="Larp (*.exe)|*.exe",CheckFileExists=true};
                    if(Directory.Exists(box.Text))picker.InitialDirectory=box.Text;
                    else if(File.Exists(box.Text))picker.InitialDirectory=Path.GetDirectoryName(box.Text);
                    if(picker.ShowDialog(d)==true)box.Text=picker.FileName;
                };
                DockPanel.SetDock(exe,Dock.Right);row.Children.Add(exe);
            }
            DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);row.Children.Add(box);
            grid.Children.Add(row);
            return (box,caption,button);
        }
        var adjacent=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","Game"));
        var initial=previous?.Game??(File.Exists(Path.Combine(adjacent,"levels.rpf"))?adjacent:"");
        var game=AddPath(initial);
        string Guess(string s){try{return Installation.FindRunner(s);}catch{return "";}}
        var host=AddPath(previous?.RunnerPath??Guess(initial),true);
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
            host.caption.Text=Pick("ЯДРО LARP  ·  ПАПКА ИЛИ EXE  ·  НЕОБЯЗАТЕЛЬНО","LARP RUNNER  ·  FOLDER OR EXE  ·  OPTIONAL");
            game.browse.Content=host.browse.Content=Pick("Обзор…","Browse…");
            automatic.Content=Pick("Проверять обновления при запуске","Check for updates at startup");
            check.Content=Pick("Проверить обновления","Check for updates");
            ok.Content=owner==null?Pick("Открыть редактор","Open editor"):Pick("Применить","Apply");
            cancel.Content=Pick("Отмена","Cancel");
            if(first&&problem.Length>0){Note(problem,true);return;}
            Note(string.IsNullOrWhiteSpace(host.input.Text)?
                Pick("Для игры выбери папку Tequila, Vodka, Larp или EXE другого ядра с нативными модами Larp. Для проектов и PNG поле можно оставить пустым.","Choose the Tequila, Vodka or Larp folder, or the EXE of a fork with native Larp mods. Leave blank for projects and PNG export."):
                Pick("Выбери tequila.exe из основной папки Tequila, vodka.exe или другое ядро с нативными модами Larp. Проверь индикатор Larp справа вверху.","Select tequila.exe from the main Tequila folder, vodka.exe or another native Larp runner. Check the Larp indicator in the top right."),false);
        }
        var suggested=previous==null?Guess(initial):"";
        game.input.TextChanged+=(_,_)=>{
            if(host.input.Text==suggested)host.input.Text=suggested=Guess(game.input.Text);
            Refresh();
        };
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
