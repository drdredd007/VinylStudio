using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using System.Windows.Threading;
namespace VinylStudio;
public partial class MainWindow
{
   async void SettingsClick(object? sender,RoutedEventArgs e)
   {
       if(busy)return;
       var original=Ui.Language;
       var dialog=Dialogs.SetupWindow(this,store.Location);
       var applied=dialog.ShowDialog();
       if(dialog.RequestedRelease is {} release){InstallUpdate(release);return;}
       if(applied!=true||dialog.Ready==null)return;
       MainWindow? next=null;
       try{
           var ready=dialog.Ready;
           next=new MainWindow(ready){WindowStartupLocation=WindowStartupLocation.Manual,Left=Left,Top=Top,Width=Width,Height=Height};
           next.ModelCount.Text=ready.Cars.Count.ToString(CultureInfo.InvariantCulture);
           // Keep the live design, including unsaved edits, across a change of folder or language.
           await next.LoadDesign(doc.Copy(),path!=null&&ready.CanSave(path)?path:null,dirty);
           // Undo/redo must also restore parts that aren't on the current car.
           if(next.partPreview is {} preview)
              foreach(var state in past.Concat(future))await preview.Restore(state.Doc);
           next.selected=selected; next.ChooseTool(tool); next.past.AddRange(past); next.future.AddRange(future);
           next.Refresh();
           next.WindowState=WindowState;
           next.Show();Application.Current.MainWindow=next;
           dirty=false;Close();
       }catch(Exception ex){
           Ui.Language=original;
           if(next!=null){next.dirty=false;next.busy=false;next.Close();}
           store.Location.Save();Error(ex);
       }
   }
   bool AskSave()
   {
       if(!dirty)return true;
       var answer=MessageBox.Show(this,T("Сохранить текущий проект перед продолжением?","Save the current project before continuing?"),"Vinyl Studio",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
       return answer==MessageBoxResult.No||answer==MessageBoxResult.Yes&&Save(false);
   }
   void WindowClosing(object? sender,System.ComponentModel.CancelEventArgs e)
   {
       if(busy){e.Cancel=true;return;}
       if(!AskSave())e.Cancel=true;
   }
   async void CreateClick(object? sender,RoutedEventArgs e)
   {
       if(!AskSave())return;
       try{await LoadDesign(new Design{Code=doc.Code,Base=doc.Base},null);}
       catch(Exception ex){Error(ex);}
   }
   async Task Open(string file)
   {
       if(!AskSave())return;
       try{
           var next=Design.Load(file);
           await LoadDesign(next,store.CanSave(file)?file:null);
       }catch(Exception e){Error(e);}
   }
   async void OpenClick(object? sender,RoutedEventArgs e)
   {
       var choose=new OpenFileDialog{Title=T("Открыть проект","Open project"),InitialDirectory=store.Projects,Filter="Vinyl Studio|*.vinyl"};
       if(choose.ShowDialog(this)==true)await Open(choose.FileName);
   }
   string FileTitle(string suffix="")
   {
       var str=string.Concat(doc.Name.Where(c=>!Path.GetInvalidFileNameChars().Contains(c))).Trim(' ','.');
       return (str.Length==0?"Design":str)+suffix;
   }
   void OutputAllowed(string file)
   {
      if(!store.CanSave(file))throw new IOException(T("Сохраняй работу в обычной папке вне Game и библиотеки установленных модов.","Choose a regular folder outside the game and your installed mod library."));
   }
   bool Save(bool copy)
   {
       if(busy)return false;
       try{
          var next=doc.Copy();next.Validate();
          var filename=copy?null:path;
          if(filename==null){
            var dialog=new SaveFileDialog{Title=copy?T("Сохранить независимую копию","Save independent copy"):T("Сохранить проект","Save project"),Filter=T("Проект Vinyl Studio|*.vinyl","Vinyl Studio project|*.vinyl"),DefaultExt=".vinyl",
                InitialDirectory=store.Projects,FileName=FileTitle(copy?T(" — копия"," — copy"):"")};
            if(dialog.ShowDialog(this)!=true)return false;filename=dialog.FileName;
          }
          OutputAllowed(filename);
          if(copy){
              if(string.Equals(filename,path,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException(T("Для копии выбери другое имя файла.","Choose a different file name for the copy."));
              next.Id=Design.NewId();next.Mid="";store.Choose(next);
              var label=Path.GetFileNameWithoutExtension(filename);next.Name=label[..Math.Min(80,label.Length)];
          }
          next.Save(filename);path=filename;dirty=false;
          if(copy){doc=next;past.Clear();future.Clear();Refresh();}
          SyncActions();Tell(T("Проект сохранён  ·  ","Project saved  ·  ")+filename);return true;
       }catch(Exception ex){Error(ex);return false;}
   }
   void SaveClick(object? sender,RoutedEventArgs e)=>Save(false);
   void SaveCopyClick(object? sender,RoutedEventArgs e)=>Save(true);
   void PngClick(object? sender,RoutedEventArgs e)=>_=ExportPng(false);
   async Task ExportPng(bool template)
   {
       if(vehicle==null||busy)return;
       try{
          if(!template&&partPreview?.Warning(doc) is {} warning)throw new InvalidOperationException(warning);
          if(!template&&partPreview?.MaterialOnly(doc)==true){
              Tell(T("Заливка детали хранится в .vinyl. В PNG кузова сейчас нет рисунка.","The part colour is stored in .vinyl. There is no body artwork to export as PNG."),true);
              return;
          }
          var dlg=new SaveFileDialog{Title=template?T("Сохранить шаблон кузова","Save body template"):T("Сохранить прозрачную развёртку","Save transparent UV atlas"),Filter="PNG|*.png",DefaultExt=".png",
             InitialDirectory=store.Projects,FileName=template?doc.Code+"-UV":FileTitle()};
          if(dlg.ShowDialog(this)!=true)return;
          OutputAllowed(dlg.FileName);SetBusy(true,T("Подготовка PNG","Preparing PNG"),T("Развёртка кузова  ·  2048 × 2048","Body UV atlas  ·  2048 × 2048"));
          var ink=new Artwork(doc,vehicle,sprites);
          byte[] bytes=await Task.Run(()=>Atlas.Png(vehicle,ink,template));
          Design.Atomic(dlg.FileName,s=>s.Write(bytes));
          Tell(!template&&doc.HasGlow
              ?T("PNG содержит дневной рисунок. Свечение хранится в проекте и моде.","PNG saves the daylight artwork. The project and mod keep the glow.")
              :!template&&partPreview?.UsesMaterial(doc)==true
              ?T("PNG кузова сохранён. Отдельная заливка детали хранится в проекте .vinyl.","Body PNG saved. The separate part colour is stored in the .vinyl project.")
              :T("PNG сохранён  ·  ","PNG saved  ·  ")+dlg.FileName);
       }catch(Exception ex){Error(ex);}finally{SetBusy(false);}
   }
   async void PublishClick(object? sender,RoutedEventArgs e)
   {
       if(vehicle==null||busy)return;
       bool publishing=false;
       try{
          RefreshIntegration();
          if(!store.CanPublish||!link.Ready){IntegrationClick(sender,e);return;}
          var title=doc.Name.Trim();
          if(title.Length is 0 or >64||title.Any(c=>char.IsControl(c)||c is '~' or '>' or '<' or '%')){
              TitleBox.Focus();TitleBox.SelectAll();
              Tell(T("Укажи название до 64 знаков без ~, <, > и %.","Enter a name of up to 64 characters without ~, <, > or %."),true);
              return;
          }
          doc.Validate();
          if(partPreview?.Warning(doc) is {} warning)throw new InvalidOperationException(warning);
          if(!Dialogs.Confirm(this,store,doc,PartSummary()))return;
          publishing=true;
          SetBusy(true,T("Сборка мода","Building mod"),T("Переношу рисунок на кузов…","Applying artwork to the body…"));
          var art=new Artwork(doc,vehicle,sprites);
          bool materialOnly=partPreview?.MaterialOnly(doc)==true;
          var (png,glow)=await Task.Run(()=>Atlas.ForMod(vehicle,art,materialOnly));
          await store.Publish(doc,png,s=>BusyDetail.Text=s,glow);
          RefreshCards();
          Tell(LiveryPath+"   ·   "+title+"   ·   "+StyleKeys);
          Dialogs.Result(this,store,doc);
       }catch(Exception ex){Error(ex);}finally{if(publishing)SetBusy(false);}
   }
   async void ModelClick(object sender,RoutedEventArgs e)
   {
      if(busy)return;
      try{
         var chosen=Dialogs.ChooseModel(this,store.Cars,doc.Code);
         if(chosen==null||chosen.Code==doc.Code)return;
         bool clone=store.Current().Works.Any(x=>x.Id==doc.Id)||path!=null;
         var updated=doc.Copy();updated.Code=chosen.Code;updated.Mid="";
         updated.Parts.Clear();
         updated.GlowMap=null;updated.UseGlowMap=null;
         if(clone)updated.Id=Design.NewId();
         await LoadDesign(updated,null,true);
         Tell(T("Кузов изменён. Проверь положение слоёв и размер надписей перед публикацией.","Vehicle changed. Check layer positions and text size before publishing."));
      }catch(Exception ex){Error(ex);}
   }
   async void LibraryClick(object sender,RoutedEventArgs e)
   {
      if(busy)return;
      bool updating=false;
      try{
         RefreshIntegration();
         var (action,entry)=Dialogs.Library(this,store,link.Ready);
         if(action is "connect" or "migrate" or "remove" or "rollback"){
             RefreshIntegration();
             if(action=="connect"||!link.Ready||!store.CanPublish){IntegrationClick(sender,e);return;}
         }
         switch(action){
             case "migrate":
                if(!store.NeedsRebuild(store.Current())){RefreshCards();break;}
                updating=true;
                SetBusy(true,T("Перенос окрасок","Migrating liveries"),T("Готовлю отдельные карточки для мастерской…","Preparing individual shop cards…"));
                await store.Rebuild(s=>BusyDetail.Text=s);
                store.Choose(doc);RefreshCards();
                Tell(T("Работы перенесены. После перезапуска игры открой ","Designs migrated. Restart the game and open ")+LiveryPath);
                break;
             case "edit" when entry!=null:
                if(AskSave())await LoadDesign(store.OpenItem(entry.Id),null);
                break;
             case "remove" when entry!=null:
                if(MessageBox.Show(this,T("Отключить «","Disable “")+entry.Name+T("» и собрать библиотеку без этой работы? Сохранённые файлы .vinyl останутся на месте.","” and rebuild the library without this project? Your saved .vinyl files will remain in place."),T("Убрать из мода","Remove from mod"),MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
                updating=true;
                SetBusy(true,T("Обновление библиотеки","Updating library"),T("Готовлю оставшиеся работы…","Preparing the remaining designs…"));
                await store.Remove(entry.Id,s=>BusyDetail.Text=s);
                store.Choose(doc);RefreshCards();Tell(T("Работа убрана из мода. Изменения вступят в силу при следующем запуске.","Design removed from the mod. Changes will apply on the next launch."));
                break;
             case "rollback":
                store.Rollback();store.Choose(doc);RefreshCards();Tell(T("Восстановлен предыдущий набор. Перезапусти игру, когда будешь готов.","Previous set restored. Restart the game when you are ready."));break;
             case "sample":
                if(AskSave())await LoadDesign(Design.Sample(),null);
                break;
         }
      }catch(Exception ex){Error(ex);}finally{if(updating)SetBusy(false);}
   }
   void HelpClick(object? sender,RoutedEventArgs e)
   {
      if(Dialogs.Help(this))_=ExportPng(true);
   }
   void KeyCommand(object sender,KeyEventArgs e)
   {
       if(busy)return;
       bool ctrl=Keyboard.Modifiers.HasFlag(ModifierKeys.Control),shift=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
       bool typing=e.OriginalSource is TextBox || Keyboard.FocusedElement is TextBox;
       if(samplingGlow&&e.Key==Key.Escape){StopGlowSample();e.Handled=true;return;}
       if(Keyboard.FocusedElement is Slider&&(e.Key is Key.Left or Key.Right or Key.Up or Key.Down))return;
       if(!typing&&PartsVisible&&Keyboard.FocusedElement is not ComboBox { IsDropDownOpen:true }){
          if(e.Key==Key.Escape){
              if(samplingPart)StopSampling();else CloseParts();
              e.Handled=true;return;
          }
          if(e.Key==Key.Delete||ctrl&&e.Key==Key.D){e.Handled=true;return;}
       }
       if(!typing&&(Keyboard.Modifiers==ModifierKeys.None||e.Key==Key.Escape)&&
          Keyboard.FocusedElement is not ComboBox { IsDropDownOpen:true }&&ToolShortcut(e.Key)){
          Stage.Focus();e.Handled=true;return;
       }
       if(drag!=null)return;
       if(typing&&e.Key is Key.Return or Key.Escape){
          if(e.Key==Key.Escape){RefreshProperties();BaseColor.Text=doc.Base;RefreshParts();}
          LayerList.Focus();e.Handled=true;return;
       }
       if(ctrl){
          switch(e.Key){
             case Key.N:CreateClick(null,e);break; case Key.O:OpenClick(null,e);break;
             case Key.S:LayerList.Focus();Save(shift);break;case Key.E:LayerList.Focus();PngClick(null,e);break;
             case Key.D when !typing:DuplicateClick(null,e);break;
             case Key.Z when !typing:if(shift)RedoClick(null,e);else UndoClick(null,e);break;
             case Key.Y when !typing:RedoClick(null,e);break;
             default:return;
          }
       }else if(!typing){
          switch(e.Key){
             case Key.Delete:DeleteClick(null,e);break;
             case Key.F:FrameClick(null,e);break;
             case Key.F1:HelpClick(null,e);break;
             case Key.Left:case Key.Right:case Key.Down:case Key.Up:
                if(Current==null||tool==EditTool.Pointer)return;
                var d=Current;double step=shift?1:.1;
                switch(e.Key){
                   case Key.Left:SetParam(0,d.X-step);break;case Key.Right:SetParam(0,d.X+step);break;
                   case Key.Up:SetParam(1,d.Y-step);break;case Key.Down:SetParam(1,d.Y+step);break;
                }break;
             default:return;
          }
       }else return;
       e.Handled=true;
   }
}
