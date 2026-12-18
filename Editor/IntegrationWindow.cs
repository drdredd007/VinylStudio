using System.Diagnostics;
using System.Windows.Controls;
using System.Text.RegularExpressions;
namespace VinylStudio;

public sealed partial class Dialogs
{
    internal enum IntegrationResult{Close, Settings, Install, Remove, Recheck}
    internal static IntegrationResult IntegrationWindow(Window owner,Installation profile,LinkStatus status){
        var result=IntegrationResult.Close;
        var d=new Dialogs(owner,T("Интеграция с Vodka","Vodka integration"),status.Info,574);
        void Row(string caption,string value){
            var grid=new StackPanel{Margin=new Thickness(0,4,0,9)};
            grid.Children.Add(new TextBlock{Text=caption,Foreground=ColorOf("#AAB4BC"),FontSize=11,FontWeight=FontWeights.SemiBold});
            grid.Children.Add(new TextBlock{Text=value,FontSize=13,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)});
            d.body.Children.Add(grid);
        }
        var card=new Border{Background=ColorOf("#242A2D"),CornerRadius=new CornerRadius(7),Padding=new Thickness(14,11,14,10),Margin=new Thickness(0,1,0,10)};
        var box=new StackPanel();card.Child=box;
        var heading=new DockPanel();
        var label=new TextBlock{Text=status.Title,Foreground=ColorOf(status.Expanded?"#D3FA63":"#FFC681"),FontWeight=FontWeights.SemiBold};
        DockPanel.SetDock(label,Dock.Right);heading.Children.Add(label);
        heading.Children.Add(new TextBlock{Text=status.Build.Length==0?"Vodka":"Vodka   ·   "+status.Build,FontWeight=FontWeights.SemiBold,MaxWidth=320,HorizontalAlignment=HorizontalAlignment.Left});
        box.Children.Add(heading);
        box.Children.Add(new TextBlock{Text=profile.Vodka.Length==0?T("Папка не выбрана","No folder selected"):profile.Vodka,FontSize=12,Foreground=ColorOf("#B9C1C9"),TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,0)});
        d.body.Children.Add(card);
        Row(T("ИГРА","GAME"),profile.Game);
        if(status.CanInstall||status.NeedsDriver){
            d.Note(T("Редактор поставит VinylHost.exe рядом с vodka.exe, сохранит резервную копию настроек и изменит только путь к ядру в лаунчере.",
              "The editor places VinylHost.exe beside vodka.exe, backs up the settings and changes only the launcher's core path."));
            if(status.Native)d.Note(T("Для этой сборки есть отдельное ядро с поддержкой новых карточек. Сохранятся прежние настройки и моды. Драйвер Dokan не нужен.",
              "A matching local core supports new cards and your existing mods. No Dokan driver is needed."));
            else d.Note(T("При запуске через Vodka загрузчик откроет виртуальную папку только для чтения и передаст её прежнему ядру. Архивы игры останутся на месте.",
              "When you start the game through Vodka, the runner opens a temporary read-only view for your existing core. Game archives stay in place."));
        }
        if(status.Expanded&&profile.Companion)d.Note(T("Это дополнительный профиль SAMURAI. Библиотека общая с основным профилем.","This is the SAMURAI profile. It shares the main profile’s library."));
        if(status.NeedsDriver){
            d.Note(T("Сначала установи Dokan 2 x64. На странице разработчика выбери Dokan_x64.msi. Windows может запросить права администратора. Затем нажми «Проверить».",
              "Install Dokan 2 x64 first. Choose Dokan_x64.msi on the developer’s release page. Windows may ask for administrator permission. Then select Recheck."),true);
        }else if(status.Managed){
            d.Note(T("При отключении редактор вернёт исходный путь к vodka.exe. Сохранённые работы и остальные настройки останутся на месте.",
                     "Disconnecting restores the original vodka.exe path. Your designs and other settings are kept."));
        }else if(status.Mode==LinkMode.BuiltIn&&!status.CanInstall){
            d.Note(T("Работы хранятся в mods\\VinylStudio и подключаются при следующем запуске. Зелёный индикатор подтверждает наличие загрузчика. Отображение в мастерской проверяется в игре.",
                     "Designs live in mods\\VinylStudio and load on the next launch. The green indicator confirms the reader was detected. It cannot verify the in-game shop."));
        }
        void Pick(IntegrationResult item){result=item;d.DialogResult=true;}
        d.Add(T("Закрыть","Close"));
        if(status.Mode!=LinkMode.None&&!(status.Managed&&status.NeedsDriver))d.Add(T("Сменить папку","Change folder"),()=>Pick(IntegrationResult.Settings));
        if(status.Managed)d.Add(T("Отключить","Disconnect"),()=>Pick(IntegrationResult.Remove));
        if(status.NeedsDriver){
            d.Add(T("Проверить","Recheck"),()=>Pick(IntegrationResult.Recheck));
            d.Add("Dokan 2 ↗",()=>{Process.Start(new ProcessStartInfo(Integration.DriverUrl){UseShellExecute=true});},true);
        }else if(status.CanInstall){
            d.Add(status.Managed?T("Обновить","Update"):T("Установить","Install"),()=>Pick(IntegrationResult.Install),true);
        }else if(status.Mode==LinkMode.None){
            d.Add(T("Выбрать Vodka","Choose Vodka"),()=>Pick(IntegrationResult.Settings),true);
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
        LinkProduct.Text=version.Success?"Vodka "+version.Value:"Vodka";
        LinkSign.Text=status.Title;
        LinkLamp.Fill=Brush(status.Expanded?"#D3FA63":status.Mode==LinkMode.None?"#94A1AD":status.Mode==LinkMode.Invalid?"#FF8D70":"#FFC56F");
        LinkButton.ToolTip=status.Info+(store.Location.Vodka.Length==0?"":"\n"+store.Location.Vodka);
        ConnectButton.Visibility=status.CanInstall||status.Mode is LinkMode.None or LinkMode.Driver?Visibility.Visible:Visibility.Collapsed;
        ConnectButton.Content=status.Mode switch{
            LinkMode.None=>T("Выбрать","Connect"),
            LinkMode.Repair=>T("Обновить","Update"),
            LinkMode.Driver=>T("Настроить","Set up"),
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
                if(remove&&MessageBox.Show(this,T("Вернуть исходное ядро Vodka и убрать VinylHost? Библиотека сохранится.",
                    "Restore the original Vodka core and remove VinylHost? Your library will be kept."),"Vinyl Studio",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                SetBusy(true,T("Подключение Vodka","Vodka integration"),store.Location.Vodka);
                await Task.Run(()=>integration.Change(remove));
                Tell(remove?T("Восстановлен исходный путь к ядру Vodka.","Original Vodka core path restored."):
                          T("Загрузчик подключён. Запускай игру через обычный лаунчер Vodka.","Connected. Start the game from your usual Vodka launcher."));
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
