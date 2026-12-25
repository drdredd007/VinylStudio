using System.Windows.Controls;
using System.Text.RegularExpressions;
namespace VinylStudio;

public sealed partial class Dialogs
{
    internal enum IntegrationResult{Close, Settings, Install, Remove, Recheck}
    internal static IntegrationResult IntegrationWindow(Window owner,Installation profile,LinkStatus status){
        var result=IntegrationResult.Close;
        var d=new Dialogs(owner,T("Нативные моды Larp","Native Larp mods"),status.Info,574);
        void Row(string caption,string value){
            var grid=new StackPanel{Margin=new Thickness(0,4,0,9)};
            grid.Children.Add(new TextBlock{Text=caption,Foreground=ColorOf("#AAB4BC"),FontSize=11,FontWeight=FontWeights.SemiBold});
            grid.Children.Add(new TextBlock{Text=value,FontSize=13,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)});
            d.body.Children.Add(grid);
        }
        var card=new Border{Background=ColorOf("#242A2D"),CornerRadius=new CornerRadius(7),Padding=new Thickness(14,11,14,10),Margin=new Thickness(0,1,0,10)};
        var box=new StackPanel();card.Child=box;
        var heading=new DockPanel();
        var label=new TextBlock{Text=profile.Companion?"SAMURAI":status.Title,Foreground=ColorOf(status.Expanded?"#D3FA63":"#FFC681"),FontWeight=FontWeights.SemiBold};
        DockPanel.SetDock(label,Dock.Right);heading.Children.Add(label);
        heading.Children.Add(new TextBlock{Text=status.Build.Length==0?"Larp":profile.RunnerName+"   ·   "+status.Build,TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold,MaxWidth=320,HorizontalAlignment=HorizontalAlignment.Left});
        box.Children.Add(heading);
        box.Children.Add(new TextBlock{Text=profile.HostFolder.Length==0?T("Ядро не выбрано","No runner selected"):profile.RunnerPath,FontSize=12,Foreground=ColorOf("#B9C1C9"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,0)});
        d.body.Children.Add(card);
        Row(T("ИГРА","GAME"),profile.Game);
        if(status.CanInstall||status.Managed)
            Row(T("НАТИВНЫЙ МОД","NATIVE MOD"),Path.Combine(profile.ModRoot,"VinylStudio.asi"));
        if(status.Migration){
            d.Note(T("Редактор сохранит прежние проекты и отключит старый набор. При следующем экспорте работы будут пересобраны для ASI.",
                     "The editor will keep the source projects and disable the old set. Your next export rebuilds the designs for the ASI."));
            d.Note(T("Если лаунчер использует VinylHost, редактор сохранит копию настроек и вернёт путь к vodka.exe. Резервные копии останутся в mods\\VinylStudio.",
                     "If the launcher uses VinylHost, the editor will back up its settings and restore the path to vodka.exe. Backups stay in mods\\VinylStudio."),true);
        }else if(status.CanInstall){
            d.Note(T("Ядро Larp загрузит мод из папки mods. Настройки лаунчера и файлы игры останутся без изменений.",
                     "The Larp runner loads the plugin from its mods folder. Launcher settings and game files stay unchanged."));
        }else if(status.Ready){
            d.Note(T("Индикатор подтверждает установку. Наличие карточек в мастерской проверяется в игре.",
                     "The indicator verifies installation. Check the workshop in game to confirm the new cards appear."));
        }
        if(profile.Companion||File.Exists(Path.Combine(profile.HostFolder,"CometCore","vodka.exe")))
            d.Note(T("Профиль CometCore сохранён для SAMURAI. Прежний рисунок «Ретрогонщик» находится в «Уникальных окрасках».",
                     "CometCore keeps the legacy SAMURAI mod. Find Retro Racer under Unique Liveries."));
        void Pick(IntegrationResult item){result=item;d.DialogResult=true;}
        d.Add(T("Закрыть","Close"));
        if(status.Mode!=LinkMode.None)d.Add(T("Сменить папку","Change folder"),()=>Pick(IntegrationResult.Settings));
        if(status.Managed)d.Add(T("Отключить","Disconnect"),()=>Pick(IntegrationResult.Remove));
        if(status.CanInstall){
            d.Add(status.Migration?T("Перейти на ASI","Switch to ASI"):status.Managed?T("Обновить","Update"):T("Установить","Install"),()=>Pick(IntegrationResult.Install),true);
        }else if(status.Mode==LinkMode.None){
            d.Add(T("Выбрать ядро","Choose runner"),()=>Pick(IntegrationResult.Settings),true);
        }else d.Add(T("Проверить","Recheck"),()=>Pick(IntegrationResult.Recheck),true);
        d.ShowDialog();return result;
    }
}

public partial class MainWindow
{
    readonly Integration integration;
    LinkStatus link=new(LinkMode.None,"","");
    void RefreshIntegration(){
        ApplyIntegration(integration.Check());
    }
    void ApplyIntegration(LinkStatus status){
        link=status;
        var version=Regex.Match(status.Build,@"\d+\.\d+\.\d+");
        LinkProduct.Text=version.Success&&store.Location.IsVodka?"Larp · "+version.Value:"Larp";
        LinkSign.Text=store.Location.Companion?"SAMURAI":status.Title;
        LinkLamp.Fill=Brush(status.Expanded?"#D3FA63":status.Mode==LinkMode.None?"#94A1AD":status.Mode==LinkMode.Invalid?"#FF8D70":"#FFC56F");
        LinkButton.ToolTip=status.Info+(store.Location.RunnerPath.Length==0?"":"\n"+store.Location.RunnerPath);
        ConnectButton.Visibility=status.CanInstall||status.Mode==LinkMode.None?Visibility.Visible:Visibility.Collapsed;
        ConnectButton.Content=status.Mode switch{
            LinkMode.None=>T("Выбрать","Connect"),
            LinkMode.Repair=>T("Обновить","Update"),
            LinkMode.Available when status.Migration=>T("Перейти на ASI","Switch to ASI"),
            _=>T("Установить","Install")
        };
    }
    async void IntegrationClick(object? sender,RoutedEventArgs e)
    {
        if(busy)return;
        try{
            RefreshIntegration();
            if(link.Mode==LinkMode.None){SettingsClick(sender,e);return;}
            var choice=Dialogs.IntegrationWindow(this,store.Location,link);
            if(choice==Dialogs.IntegrationResult.Settings){SettingsClick(sender,e);return;}
            if(choice==Dialogs.IntegrationResult.Close)return;
            if(choice!=Dialogs.IntegrationResult.Recheck){
                bool remove=choice==Dialogs.IntegrationResult.Remove;
                if(remove&&MessageBox.Show(this,T("Удалить VinylStudio.asi? Работы сохранятся. Прежний загрузчик останется отключённым.",
                    "Remove VinylStudio.asi? Your work is kept. The previous loader will stay disabled."),"Vinyl Studio",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                SetBusy(true,T("Подключение Larp","Larp integration"),store.Location.RunnerPath);
                await Task.Run(()=>integration.Change(remove));
                Tell(remove?T("Мод ASI отключён. Библиотека сохранена.","ASI disconnected. Your library is kept."):
                          link.Migration?T("ASI подключён. Открой «Мои моды» и нажми «Перенести работы».","ASI connected. Open My mods and choose Migrate designs."):
                          T("ASI подключён. Запускай игру через обычный лаунчер.","ASI connected. Start the game from your usual launcher."));
            }
            RefreshIntegration();
            if(choice==Dialogs.IntegrationResult.Recheck)Tell(link.Info,!link.Ready);
        }catch(Exception ex){Error(ex);}
        finally{
            SetBusy(false);
            if(IsVisible){RefreshIntegration();RefreshCards();}
        }
    }
}
