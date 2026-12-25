using System.Windows.Threading;
namespace VinylStudio;
public sealed class App:Application
{
    [STAThread] public static int Main(string[] args)
    {
       if(args.FirstOrDefault()=="--decode-artwork")return ImageDecoder.Run(args);
       if(args.FirstOrDefault()=="--apply-update")return EditorUpdate.RunWorker(args);
       System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
#if QA
       if(UpdateChecks.Run(args) is int qaExit)return qaExit;
       if(args.Length==2&&args[0]=="--smoke"){
           try{Smoke.Run(args[1]);return 0;}
           catch(Exception e){File.WriteAllText(Path.Combine(args[1],"error.log"),e.ToString());return 2;}
       }
#endif
       using var signal=EditorUpdate.StartupSignal(args);
       bool pending=signal!=null;
       void Ready(){
           if(!pending)return;
           signal!.Set();pending=false;
       }
       var app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};
       app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/VinylStudio;component/Theme.xaml",UriKind.Relative)});
       app.DispatcherUnhandledException+=(o,e)=>{
          if(pending){e.Handled=true;app.Shutdown(1);return;}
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
#if QA
              if(pending&&UpdateChecks.FailStartup)throw new IOException("Simulated startup failure");
#endif
              var profile=Installation.Load();
              Studio? store=null;
              string problem="";
              if(profile!=null){
                  Ui.Language=profile.Language;
                  try{
                      var selected=Installation.Check(profile.Game,profile.RunnerPath,profile.Language) with {CheckUpdates=profile.CheckUpdates};
                      store=new Studio(selected);
                      await store.Initialize();
                  }catch(Exception e){problem=e.GetBaseException().Message;store=null;}
              }
              if(store==null){
                  var setup=Dialogs.SetupWindow(null,profile,problem);
                  setup.ContentRendered+=(_,_)=>Ready();
                  if(setup.ShowDialog()!=true||setup.Ready==null){app.Shutdown();return;}
                  store=setup.Ready;
              }
              var window=new MainWindow(store);
              app.MainWindow=window;app.ShutdownMode=ShutdownMode.OnMainWindowClose;
              window.Show();
              await window.Start(args.FirstOrDefault(x=>x.EndsWith(".vinyl",StringComparison.OrdinalIgnoreCase)));
              Ready();
              window.UpdateOnStartup(signal!=null);
          }catch(Exception e){
              // During an update the worker reports the failure after rollback.
              if(!pending)MessageBox.Show(e.GetBaseException().Message,"Vinyl Studio",MessageBoxButton.OK,MessageBoxImage.Warning);
              app.Shutdown(1);
          }
       };
       return app.Run();
    }
}
