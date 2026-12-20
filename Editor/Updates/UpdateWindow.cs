using System.Diagnostics;
using System.Net.Http;
using System.Windows.Controls;

namespace VinylStudio;

public sealed partial class Dialogs
{
    // Only the UI thread touches these fields. A manual check can share a startup request.
    static Task<EditorRelease>? checkingRelease;
    internal static EditorRelease? Available {get;private set;}
    internal static async Task<EditorRelease> Latest()
    {
        if(checkingRelease is not {IsCompleted:false})
            checkingRelease=ReleaseFeed.GitHub.Latest(CancellationToken.None);
        var latest=await checkingRelease;
        Available=latest.IsNewerThan(EditorRelease.Current)?latest:null;
        (Application.Current.MainWindow as MainWindow)?.RefreshUpdateNotice();
        return latest;
    }
    static string UpdateError(Exception e)=>e switch{
        OperationCanceledException=>T("GitHub не ответил вовремя. Повтори попытку.","GitHub timed out. Try again."),
        HttpRequestException=>T("Не удалось связаться с GitHub. Проверь подключение к интернету.","Could not reach GitHub. Check your connection."),
        JsonException or KeyNotFoundException=>T("Не удалось прочитать данные выпуска.","Could not read release information."),
        UnauthorizedAccessException=>T("Для обновления нужна папка редактора с доступом на запись.","The editor folder must be writable."),
        _=>e.Message
    };

    internal static EditorRelease? Updates(Window owner,EditorRelease? known=null)
    {
        var d=new Dialogs(owner,T("Обновления Vinyl Studio","Vinyl Studio updates"),
            T("Установлена версия ","Installed version ")+EditorRelease.Current+"    ·    GitHub Releases",550);
        EditorRelease? choice=null,latest=null;
        var state=new TextBlock{FontSize=15,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
        var detail=new TextBlock{Style=(Style)d.FindResource("Note"),LineHeight=18,Margin=new Thickness(0,7,0,3)};
        d.body.Children.Add(state);d.body.Children.Add(detail);
        var notes=d.Add(T("Что нового","What's new"),()=>{
            try{if(latest!=null)Process.Start(new ProcessStartInfo(latest.Notes){UseShellExecute=true});}
            catch(Exception e){detail.Text=e.Message;}
        });
        d.Add(T("Закрыть","Close"));
        var retry=d.Add(T("Повторить","Retry"),()=>{},true);
        var install=d.Add(T("Обновить и перезапустить","Update and restart"),()=>{
            if(latest==null)return;
            choice=latest;d.DialogResult=true;
        },true);
        async Task Load(EditorRelease? cached)
        {
            retry.Visibility=notes.Visibility=install.Visibility=Visibility.Collapsed;
            state.Foreground=ColorOf("#D7DEE3");state.Text=T("Проверяю обновления…","Checking for updates…");
            detail.Text=T("Только стабильные выпуски Windows x64.","Stable Windows x64 releases only.");
            try{
                latest=cached??await Latest();
                bool newer=latest.IsNewerThan(EditorRelease.Current);
                state.Foreground=ColorOf("#D3FA63");
                state.Text=newer?T("Доступна версия ","Version ")+latest.Version+T(""," is available")+
                    $"    ·    {latest.Bytes/(1024d*1024):0.0} "+T("МБ","MiB"):
                    T("Новых стабильных версий нет","No newer stable version");
                detail.Text=newer?
                    T("Сохраним резервную копию редактора. Проекты, настройки и мод в Vodka останутся на месте.",
                      "A backup of the editor will be kept. Projects, settings and the installed Vodka mod stay in place."):
                    T("Последний стабильный выпуск на GitHub — ","Latest stable release on GitHub is ")+latest.Tag+".";
                notes.Visibility=Visibility.Visible;
                install.Visibility=newer?Visibility.Visible:Visibility.Collapsed;
            }catch(Exception e){
                retry.Visibility=Visibility.Visible;state.Foreground=ColorOf("#FFAA89");
                state.Text=T("Проверка не удалась","Update check failed");detail.Text=UpdateError(e);
            }
        }
        retry.Click+=async (_,_)=>await Load(null);
        d.Loaded+=async (_,_)=>await Load(known);
        d.ShowDialog();return choice;
    }

    internal static bool DownloadUpdate(Window owner,EditorRelease release,string? project)
    {
        using var cancel=new CancellationTokenSource();
        var job=new EditorUpdate(AppContext.BaseDirectory);
        var d=new Dialogs(owner,T("Обновление до ","Updating to ")+release.Tag,release.Archive);
        var progress=new ProgressBar{Minimum=0,Maximum=100,Height=5,Foreground=ColorOf("#D3FA63")};
        var line=new TextBlock{Margin=new Thickness(0,12,0,4),TextWrapping=TextWrapping.Wrap};
        d.body.Children.Add(progress);d.body.Children.Add(line);
        bool inFlight=true,started=false,created=false;
        var stop=d.Add(T("Отмена","Cancel"),()=>{
            if(inFlight)cancel.Cancel();else d.DialogResult=false;
        });
        d.Closing+=(_,e)=>{if(inFlight){e.Cancel=true;if(stop.IsEnabled)cancel.Cancel();}};
        d.Loaded+=async (_,_)=>{
            try{
                job.Create();created=true;
                line.Text=T("Загрузка…","Downloading…");
                var percent=new Progress<int>(value=>{
                    if(!progress.IsIndeterminate){
                        progress.Value=value;line.Text=T("Загрузка","Downloading")+"    "+value+"%";
                    }
                });
                await ReleaseFeed.GitHub.Download(release,job.Archive,percent,cancel.Token);
                line.Text=T("Проверка файлов и резервная копия…","Verifying files and backing up the editor…");
                progress.IsIndeterminate=true;
                var hashes=await Task.Run(()=>job.Prepare(release,cancel.Token));
                cancel.Token.ThrowIfCancellationRequested();
                stop.IsEnabled=false;
                line.Text=T("Перезапуск редактора…","Restarting the editor…");
                await Task.Run(()=>job.HandOff(hashes,project));
                started=true;
            }catch(Exception e){
                if(!cancel.IsCancellationRequested){
                    progress.Visibility=Visibility.Collapsed;line.Foreground=ColorOf("#FFAA89");
                    line.Text=UpdateError(e)+"\n"+T("Текущая версия сохранена.","The current version was kept.");
                    stop.IsEnabled=true;stop.Content=T("Закрыть","Close");
                }
            }finally{
                if(created&&!started)await Task.Run(()=>job.Cleanup(false));
                inFlight=false;
                if(started||cancel.IsCancellationRequested)d.DialogResult=started;
            }
        };
        return d.ShowDialog()==true&&started;
    }
}

public partial class MainWindow
{
    internal async void UpdateOnStartup(bool updated)
    {
        if(updated)Tell(T("Редактор обновлён до версии ","Editor updated to ")+EditorRelease.Current);
        if(!store.Location.CheckUpdates)return;
        try{await Dialogs.Latest();}
        catch(Exception){/* Offline startup stays quiet. Settings shows the reason on a manual check. */}
    }
    internal void RefreshUpdateNotice()
    {
        var next=Dialogs.Available;
        ReleaseNotice.Visibility=next==null?Visibility.Collapsed:Visibility.Visible;
        if(next!=null)ReleaseNotice.Content=T("Доступна версия ","Update available  ")+next.Version;
    }
    void ReleaseClick(object sender,RoutedEventArgs e)
    {
        if(!busy&&Dialogs.Updates(this,Dialogs.Available) is {} release)InstallUpdate(release);
    }
    void InstallUpdate(EditorRelease release)
    {
        if(busy||!AskSave())return;
        if(!Dialogs.DownloadUpdate(this,release,path))return;
        dirty=false;
        Application.Current.Shutdown();
    }
}
