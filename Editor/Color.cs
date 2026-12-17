using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
namespace VinylStudio;
public sealed partial class Dialogs
{
    static Color FromHsv(double h,double s,double v)
    {
        double f=h/60d;double c=v*s,X=c*(1-Math.Abs(f%2-1)),m=v-c;
        var (r,g,b)=(int)f switch {0=>(c,X,0d),1=>(X,c,0d),2=>(0d,c,X),3=>(0d,X,c),4=>(X,0d,c),_=>(c,0d,X)};
        byte Val(double x)=>(byte)Math.Clamp(Math.Round((x+m)*255),0,255);
        return Color.FromRgb(Val(r),Val(g),Val(b));
    }
    static (double h,double s,double v) ToHsv(Color c)
    {
        double r=c.R/255d,g=c.G/255d,b=c.B/255d;
        double max=Math.Max(r,Math.Max(g,b)),min=Math.Min(r,Math.Min(g,b)),diff=max-min;
        if(diff==0)return(0,0,max);
        var t=max==r?(g-b)/diff:max==g?2+(b-r)/diff:4+(r-g)/diff;
        return((t*60+360)%360,diff/max,max);
    }
    public static string? PickColor(Window owner,string label,string original)
    {
        var dialog=new Dialogs(owner,label,T("Потяни маркер на палитре. Ползунок меняет оттенок.","Drag the marker to choose a colour. The slider changes the hue."),428);
        var (h,s,v)=ToHsv(Design.Parse(original));
        var pad=new Grid{Height=216,ClipToBounds=true,Cursor=Cursors.Cross};
        pad.Children.Add(new Border{Background=new LinearGradientBrush(Colors.White,Color.FromArgb(0,255,255,255),0)});
        pad.Children.Add(new Border{Background=new LinearGradientBrush(Color.FromArgb(0,0,0,0),Colors.Black,90)});
        var canvas=new Canvas{IsHitTestVisible=false};
        var ring=new Ellipse{Width=15,Height=15,Stroke=Brushes.Black,StrokeThickness=3};
        var inner=new Ellipse{Width=13,Height=13,Stroke=Brushes.White,StrokeThickness=2};
        canvas.Children.Add(ring);canvas.Children.Add(inner);pad.Children.Add(canvas);dialog.body.Children.Add(pad);
        var strip=new LinearGradientBrush{StartPoint=new Point(0,.5),EndPoint=new Point(1,.5)};
        for(int i=0;i<=6;i++)strip.GradientStops.Add(new GradientStop(FromHsv(60*i%360,1,1),i/6d));
        var hue=new Slider{Minimum=0,Maximum=359.999,Value=h,IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center};
        var line=new Grid{Height=25,Margin=new Thickness(0,12,0,14)};
        line.Children.Add(new Border{CornerRadius=new CornerRadius(5),Background=strip,Margin=new Thickness(3,1,3,1)});
        line.Children.Add(hue);dialog.body.Children.Add(line);
        var preview=new DockPanel();
        var before=new Border{Width=46,Background=ColorOf(original),CornerRadius=new CornerRadius(5,0,0,5),ToolTip=T("Было","Original")};
        var after=new Border{Width=46,CornerRadius=new CornerRadius(0,5,5,0),ToolTip=T("Новый цвет","New colour")};
        var rgb=new TextBlock{FontFamily=new FontFamily("Consolas"),Margin=new Thickness(16,0,0,0)};
        var hex=new TextBox{Width=98,MaxLength=7,TextAlignment=TextAlignment.Center,FontFamily=new FontFamily("Consolas")};
        DockPanel.SetDock(hex,Dock.Right);
        preview.Children.Add(before);preview.Children.Add(after);preview.Children.Add(hex);preview.Children.Add(rgb);
        dialog.body.Children.Add(preview);
        string current=original;bool changing=false;
        void Sync()
        {
           changing=true;
           pad.Background=new SolidColorBrush(FromHsv(h,1,1));
           double x=pad.ActualWidth*s,y=pad.ActualHeight*(1-v);
           Canvas.SetLeft(ring,x-7.5);Canvas.SetTop(ring,y-7.5);Canvas.SetLeft(inner,x-6.5);Canvas.SetTop(inner,y-6.5);
           var c=FromHsv(h,s,v);
           after.Background=new SolidColorBrush(c);
           rgb.Text=$"R {c.R}  G {c.G}  B {c.B}";
           current=$"#{c.R:X2}{c.G:X2}{c.B:X2}";hex.Text=current;hue.Value=h;
           changing=false;
        }
        void Drag(MouseEventArgs e)
        {
           if(!pad.IsMouseCaptured)return;
           var pt=e.GetPosition(pad);
           s=Math.Clamp(pt.X/pad.ActualWidth,0,1);v=1-Math.Clamp(pt.Y/pad.ActualHeight,0,1);Sync();
        }
        bool CommitHex(){
            try{
                var raw=Design.Parse("#"+hex.Text.Trim().TrimStart('#'));
                (h,s,v)=ToHsv(raw);Sync();return true;
            }catch{hex.Focus();hex.SelectAll();return false;}
        }
        pad.MouseLeftButtonDown+=(_,e)=>{pad.CaptureMouse();Drag(e);};
        pad.MouseMove+=(_,e)=>Drag(e);pad.MouseLeftButtonUp+=(_,e)=>{Drag(e);pad.ReleaseMouseCapture();};
        hue.ValueChanged+=(_,_)=>{if(!changing){h=hue.Value;Sync();}};
        hex.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Enter){CommitHex();e.Handled=true;}};
        dialog.Loaded+=(_,_)=>Sync();
        dialog.Add(T("Отмена","Cancel"));dialog.Add(T("Применить","Apply"),()=>{if(CommitHex())dialog.DialogResult=true;},true);
        return dialog.ShowDialog()==true?current:null;
    }
}
public partial class MainWindow
{
    void ChooseColor(object sender,RoutedEventArgs e)
    {
       bool car=sender==BaseChip;
       if(!car&&Current==null)return;
       var color=Dialogs.PickColor(this,car?T("Цвет кузова в редакторе","Preview body paint"):T("Цвет слоя","Layer colour"),car?doc.Base:Current!.Color);
       if(color!=null)ApplyColor(car?BaseColor:LayerColor,color,car);
    }
}