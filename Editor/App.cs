using System.Windows.Threading;
namespace VinylStudio;
public sealed class App:Application
{
    [STAThread] public static int Main(string[] args)
    {
       System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
#if QA
       if(args.Length==2&&args[0]=="--smoke"){
           try{Smoke.Run(args[1]);return 0;}
           catch(Exception e){File.WriteAllText(Path.Combine(args[1],"error.log"),e.ToString());return 2;}
       }
#endif
       var app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};
       app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/VinylStudio;component/Theme.xaml",UriKind.Relative)});
       app.DispatcherUnhandledException+=(o,e)=>{
          MessageBox.Show(e.Exception.GetBaseException().Message,"Vinyl Studio",MessageBoxButton.OK,MessageBoxImage.Warning);
          e.Handled=true;
       };
       app.Startup+=async (_,_)=>{
#if QA
          if(args.Length>=3&&args[0]=="--offline"){
             try{await SelfTest.Run(args);app.Shutdown(0);}
             catch(Exception e){File.WriteAllText(Path.Combine(args[2],"error.log"),e.ToString());app.Shutdown(2);}
             return;
          }
#endif
          try{
              var profile=Installation.Load();
              Studio? store=null;
              string problem="";
              if(profile!=null){
                  Ui.Language=profile.Language;
                  try{
                      var selected=Installation.Check(profile.Game,profile.Vodka,profile.Language);
                      store=new Studio(selected);
                      await store.Initialize();
                  }catch(Exception e){problem=e.GetBaseException().Message;store=null;}
              }
              if(store==null){
                  var setup=Dialogs.SetupWindow(null,profile,problem);
                  if(setup.ShowDialog()!=true||setup.Ready==null){app.Shutdown();return;}
                  store=setup.Ready;
              }
              var window=new MainWindow(store);
              app.MainWindow=window;app.ShutdownMode=ShutdownMode.OnMainWindowClose;
              window.Show();
              await window.Start(args.FirstOrDefault(x=>x.EndsWith(".vinyl",StringComparison.OrdinalIgnoreCase)));
          }catch(Exception e){
              MessageBox.Show(e.GetBaseException().Message,"Vinyl Studio",MessageBoxButton.OK,MessageBoxImage.Warning);
              app.Shutdown(1);
          }
       };
       return app.Run();
    }
}