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
       if(dialog.ShowDialog()!=true||dialog.Ready==null)return;
       MainWindow? next=null;
       try{
           var ready=dialog.Ready;
           next=new MainWindow(ready){WindowStartupLocation=WindowStartupLocation.Manual,Left=Left,Top=Top,Width=Width,Height=Height};
           next.ModelCount.Text=ready.Cars.Count.ToString(CultureInfo.InvariantCulture);
           // Keep the live design, including unsaved edits, across a change of folder or language.
           await next.LoadDesign(doc.Copy(),path!=null&&ready.CanSave(path)?path:null,dirty);
           next.selected=selected; next.past.AddRange(past); next.future.AddRange(future);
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
       var answer=MessageBox.Show(this,"Сохранить текущий проект перед продолжением?","Vinyl Studio",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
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
       var choose=new OpenFileDialog{Title="Открыть проект",InitialDirectory=store.Projects,Filter="Vinyl Studio|*.vinyl"};
       if(choose.ShowDialog(this)==true)await Open(choose.FileName);
   }
   string FileTitle(string suffix="")
   {
       var str=string.Concat(doc.Name.Where(c=>!Path.GetInvalidFileNameChars().Contains(c))).Trim(' ','.');
       return (str.Length==0?"Design":str)+suffix;
   }
   void OutputAllowed(string file)
   {
      if(!store.CanSave(file))throw new IOException("Сохраняй работу в обычной папке вне Game и библиотеки установленных модов.");
   }
   bool Save(bool copy)
   {
       if(busy)return false;
       try{
          var next=doc.Copy();next.Validate();
          var filename=copy?null:path;
          if(filename==null){
            var dialog=new SaveFileDialog{Title=copy?"Сохранить независимую копию":"Сохранить проект",Filter="Проект Vinyl Studio|*.vinyl",DefaultExt=".vinyl",
                InitialDirectory=store.Projects,FileName=FileTitle(copy?" — копия":"")};
            if(dialog.ShowDialog(this)!=true)return false;filename=dialog.FileName;
          }
          OutputAllowed(filename);
          if(copy){
              if(string.Equals(filename,path,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Для копии выбери другое имя файла.");
              next.Id=Design.NewId();next.Mid="";store.Choose(next);
              var label=Path.GetFileNameWithoutExtension(filename);next.Name=label[..Math.Min(80,label.Length)];
          }
          next.Save(filename);path=filename;dirty=false;
          if(copy){doc=next;past.Clear();future.Clear();Refresh();}
          SyncActions();Tell("Проект сохранён  ·  "+filename);return true;
       }catch(Exception ex){Error(ex);return false;}
   }
   void SaveClick(object? sender,RoutedEventArgs e)=>Save(false);
   void SaveCopyClick(object? sender,RoutedEventArgs e)=>Save(true);
   void PngClick(object? sender,RoutedEventArgs e)=>_=ExportPng(false);
   async Task ExportPng(bool template)
   {
       if(vehicle==null||busy)return;
       try{
          var dlg=new SaveFileDialog{Title=template?"Сохранить шаблон кузова":"Сохранить прозрачную развёртку",Filter="PNG|*.png",DefaultExt=".png",
             InitialDirectory=store.Projects,FileName=template?doc.Code+"-UV":FileTitle()};
          if(dlg.ShowDialog(this)!=true)return;
          OutputAllowed(dlg.FileName);SetBusy(true,"Подготовка PNG","Развёртка кузова  ·  2048 × 2048");
          var ink=new Artwork(doc,vehicle,sprites);
          byte[] bytes=await Task.Run(()=>Atlas.Png(vehicle,ink,template));
          Design.Atomic(dlg.FileName,s=>s.Write(bytes));Tell("PNG сохранён  ·  "+dlg.FileName);
       }catch(Exception ex){Error(ex);}finally{SetBusy(false);}
   }
   async void PublishClick(object? sender,RoutedEventArgs e)
   {
       if(vehicle==null||busy||Card.SelectedItem is not Slot slot)return;
       try{
          doc.Validate();
          if(!Dialogs.Confirm(this,store,doc,slot))return;
          SetBusy(true,"Сборка мода","Переношу рисунок на кузов…");
          var art=new Artwork(doc,vehicle,sprites);
          byte[] png=await Task.Run(()=>Atlas.Png(vehicle,art));
          await store.Publish(doc,png,s=>BusyDetail.Text=s);
          RefreshCards();
          Tell("Вайс Винил   /   Изменяемые окраски   /   "+slot.Name+"     ·     После следующего запуска Vodka");
          Dialogs.Result(this,store,doc,slot);
       }catch(Exception ex){Error(ex);}finally{SetBusy(false);}
   }
   async void ModelClick(object sender,RoutedEventArgs e)
   {
      if(busy)return;
      try{
         var chosen=Dialogs.ChooseModel(this,store.Cars,doc.Code);
         if(chosen==null||chosen.Code==doc.Code)return;
         bool clone=store.Current().Works.Any(x=>x.Id==doc.Id)||path!=null;
         var updated=doc.Copy();updated.Code=chosen.Code;updated.Mid="";
         if(clone)updated.Id=Design.NewId();
         await LoadDesign(updated,null,true);
         Tell("Кузов изменён. Проверь положение слоёв и размер надписей перед публикацией.");
      }catch(Exception ex){Error(ex);}
   }
   async void LibraryClick(object sender,RoutedEventArgs e)
   {
      if(busy)return;
      try{
         var (action,entry)=Dialogs.Library(this,store);
         switch(action){
             case "edit" when entry!=null:
                if(AskSave())await LoadDesign(store.OpenItem(entry.Id),null);
                break;
             case "remove" when entry!=null:
                if(MessageBox.Show(this,"Отключить «"+entry.Name+"» и собрать библиотеку без этой работы? Сохранённые файлы .vinyl останутся на месте.","Убрать из мода",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
                SetBusy(true,"Обновление библиотеки","Готовлю оставшиеся работы…");
                await store.Remove(entry.Id,s=>BusyDetail.Text=s);
                store.Choose(doc);RefreshCards();Tell("Работа убрана из мода. Изменения вступят в силу при следующем запуске.");
                break;
             case "rollback":
                store.Rollback();store.Choose(doc);RefreshCards();Tell("Восстановлен предыдущий набор. Перезапусти игру, когда будешь готов.");break;
             case "sample":
                if(AskSave())await LoadDesign(Design.Sample(),null);
                break;
         }
      }catch(Exception ex){Error(ex);}finally{SetBusy(false);}
   }
   void HelpClick(object? sender,RoutedEventArgs e)
   {
      if(Dialogs.Help(this))_=ExportPng(true);
   }
   void KeyCommand(object sender,KeyEventArgs e)
   {
       if(busy)return;
       bool ctrl=Keyboard.Modifiers.HasFlag(ModifierKeys.Control),shift=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
       bool typing=Keyboard.FocusedElement is TextBox;
       if(typing&&e.Key is Key.Return or Key.Escape){
          if(e.Key==Key.Escape){RefreshProperties();BaseColor.Text=doc.Base;}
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
                if(Current==null)return;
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