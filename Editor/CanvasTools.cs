using System.Windows.Controls;
using System.Windows.Input;
using Vector=System.Windows.Vector;

namespace VinylStudio;
internal enum EditTool { Pointer,Move,Rotate,Scale }

internal sealed class LayerDrag(EditTool tool,Decal original,Point start,Point pivot,int turn)
{
    readonly Vector ray=start-pivot;
    public void Apply(Decal layer,Point point,Vector2 movement,bool snap)
    {
        switch(tool){
          case EditTool.Move:
            layer.X=Math.Clamp(original.X+100*movement.X,-200,300);
            layer.Y=Math.Clamp(original.Y+100*movement.Y,-200,300);
            break;
          case EditTool.Rotate:
            // Near the pivot a small pointer motion has an unstable angle.
            double delta=ray.Length<8?point.X-start.X:Vector.AngleBetween(ray,point-pivot);
            double angle=original.Angle+turn*delta;
            if(snap)angle=15*Math.Round(angle/15);
            layer.Angle=angle is >360 or <-360?Math.IEEERemainder(angle,360):angle;
            break;
          case EditTool.Scale:
            double ratio=ray.Length<8?Math.Pow(2,(point.X-start.X+start.Y-point.Y)/120):(point-pivot).Length/ray.Length;
            ratio=Math.Clamp(ratio,.1/Math.Min(original.Width,original.Height),500/Math.Max(original.Width,original.Height));
            layer.Width=Math.Clamp(original.Width*ratio,.1,500);
            layer.Height=Math.Clamp(original.Height*ratio,.1,500);
            break;
        }
    }
}

public partial class MainWindow
{
    readonly Dictionary<EditTool,RadioButton> tools=new();
    EditTool tool=EditTool.Move;
    LayerDrag? gesture;
    Design? beforeDrag;
    Point dragStart;
    Vector3 dragAnchor;
    bool cancelDrag;
    Decal? framedLayer;

    void CreateTools()
    {
        void Add(EditTool id,string key,string title,string geometry)
        {
            var button=new RadioButton{
                Style=StyleOf("CanvasTool"),Content=Geometry.Parse(geometry),Tag=key,
                GroupName="EditorTools",ToolTip=title+"  ·  "+key
            };
            System.Windows.Automation.AutomationProperties.SetName(button,title);
            System.Windows.Automation.AutomationProperties.SetAcceleratorKey(button,key);
            button.Checked+=(_,_)=>ChooseTool(id);
            tools.Add(id,button);ToolsPanel.Children.Add(button);
        }
        Add(EditTool.Pointer,"Q",T("Курсор · выбрать слой без правки","Pointer · pick a layer without editing"),
            "M5,3 L20,13 L13,14 L10,21 Z");
        ToolsPanel.Children.Add(new Border{Background=(Brush)FindResource("Line"),Height=1,Margin=new Thickness(5,3,5,3)});
        Add(EditTool.Move,"W",T("Перемещение","Move"),
            "M12,3 V21 M3,12 H21 M9,6 L12,3 15,6 M9,18 L12,21 15,18 M6,9 L3,12 6,15 M18,9 L21,12 18,15");
        Add(EditTool.Rotate,"R",T("Вращение · Shift с шагом 15°","Rotate · Shift to snap to 15°"),
            "M20,12 A8,8 0 1 1 16,5.1 L19,8 M19,3 V8 H14 M13.5,12 A1.5,1.5 0 1 1 10.5,12 A1.5,1.5 0 1 1 13.5,12");
        Add(EditTool.Scale,"T",T("Пропорциональное масштабирование","Scale proportionally"),
            "M9,5 H4 V20 H19 V15 M10,14 L20,4 M13,4 H20 V11");
        tools[tool].IsChecked=true;
    }
    void ChooseTool(EditTool next)
    {
        StopGlowSample();
        if(next!=EditTool.Pointer&&lighting==Lighting.GlowOnly)SetLighting(Lighting.Night);
        if(next!=EditTool.Pointer&&PartsVisible)CloseParts();
        if(drag!=null)Stage.ReleaseMouseCapture();
        if(tools[next].IsChecked!=true){tools[next].IsChecked=true;return;}
        tool=next;
        EndGroup();UpdateToolHints();
        if(next==EditTool.Pointer)Highlight.Show([],atlasView,next);
        RequestDraw();
    }
    bool ToolShortcut(Key key)
    {
        if(key==Key.Escape&&gesture!=null){
           cancelDrag=true;Stage.ReleaseMouseCapture();return true;
        }
        EditTool? next=key switch{
            Key.Q=>EditTool.Pointer,Key.W=>EditTool.Move,Key.R=>EditTool.Rotate,Key.T=>EditTool.Scale,_=>null
        };
        if(!next.HasValue)return false;
        if(tool!=next.Value||samplingGlow)ChooseTool(next.Value);
        return true;
    }
    void UpdateToolHints()
    {
        if(samplingGlow){
            StageHints.Text=T("ЛКМ · взять цвет со слоя     Esc · отмена","Left · sample layer colour     Esc · cancel");
            if(drag==null)Stage.Cursor=Cursors.Cross;
            return;
        }
        if(samplingPart){
            StageHints.Text=T("ЛКМ · взять цвет с кузова     Esc · отмена","Left · sample body colour     Esc · cancel");
            if(drag==null)Stage.Cursor=Cursors.Cross;
            return;
        }
        var action=tool switch {
            EditTool.Pointer when PartsVisible=>T("ЛКМ · выбрать деталь","Left · pick part"),
            EditTool.Pointer=>T("ЛКМ · выбрать слой","Left · pick layer"),
            EditTool.Rotate=>T("ЛКМ · вращать слой     Shift · шаг 15°","Left · rotate layer     Shift · snap 15°"),
            EditTool.Scale=>T("ЛКМ · изменить размер","Left · scale layer"),
            _=>T("ЛКМ · переместить слой","Left · move layer")
        };
        StageHints.Text=atlasView
            ?(tool!=EditTool.Pointer&&Current?.Plane!=Plane.Atlas
                ?T("Для правки этого слоя выбери вид кузова","Choose a vehicle view to edit this layer"):action)
                +"      ·      UV  2048 × 2048"
            :action+T("     ПКМ · обзор     Колесо · зум     СКМ · сдвиг","     Right · orbit     Wheel · zoom     Middle · pan");
        if(drag==null)Stage.Cursor=tool switch{
            _ when Current==null||!Current.Visible||Current.Opacity<=0||atlasView&&Current.Plane!=Plane.Atlas=>Cursors.Arrow,
            EditTool.Move=>Cursors.SizeAll,EditTool.Rotate=>Cursors.Cross,
            EditTool.Scale=>Cursors.SizeNWSE,_=>Cursors.Arrow
        };
    }
    void PickLayer(Point point)
    {
        if(vehicle==null)return;
        var view=SelectionOverlay.Viewport(Stage.ActualWidth,Stage.ActualHeight,atlasView);
        if(!view.Contains(point))return;
        var art=new Artwork(doc,vehicle,sprites);
        double x=(point.X-view.X)/view.Width,y=(point.Y-view.Y)/view.Height;
        int layer=atlasView?Atlas.Pick(vehicle,art,new Vector2((float)x,(float)y))
            :scene?.Pick(art,(int)(x*scene.Width),(int)(y*scene.Height))??-1;
        if(layer<0)return;
        var item=doc.Layers[layer];
        LayerList.SelectedItem=item;LayerList.ScrollIntoView(item);
        Tell(T("Выбран слой  ·  ","Selected layer  ·  ")+item.Caption);
    }
    bool BeginLayerDrag(Point start)
    {
        if(tool==EditTool.Pointer||vehicle==null||Current is not Decal d||!d.Visible||d.Opacity<=0)return false;
        if(atlasView&&d.Plane!=Plane.Atlas){
           Tell(T("На развёртке можно менять только слои UV.","Only UV layers can be edited in the atlas view."));return false;
        }
        if(!atlasView&&scene==null)return false;
        var pivot=ReferenceEquals(framedLayer,d)?Highlight.Pivot(start):null;
        if(tool!=EditTool.Move&&pivot==null){
            Tell(T("Поверни кузов, чтобы увидеть выбранный слой.","Turn the car to bring the selected layer into view."));return false;
        }
        dragStart=start;
        var center=pivot??start;
        if(!atlasView)dragAnchor=scene!.Anchor(new((float)(center.X*scene.Width/Stage.ActualWidth),(float)(center.Y*scene.Height/Stage.ActualHeight)));
        int turn=atlasView?1:scene!.Direction(d.Plane,d.Angle,dragAnchor).turn;
        gesture=new LayerDrag(tool,d.Copy(),start,pivot??start,turn);
        beforeDrag=null;cancelDrag=false;
        return true;
    }
    void DragLayer(Point point,bool snap)
    {
        if(gesture==null||vehicle==null||Current==null)return;
        var delta=point-dragStart;
        if(beforeDrag==null&&delta.Length<1)return;
        beforeDrag??=doc.Copy();
        double w=Stage.ActualWidth,h=Stage.ActualHeight;
        Vector2 movement=atlasView?new Vector2((float)delta.X,(float)delta.Y)/(float)Math.Min(w,h)
            :scene!.Move(Current.Plane,vehicle,dragAnchor,(float)(delta.X*scene.Width/w),(float)(delta.Y*scene.Height/h));
        gesture.Apply(Current,point,movement,snap);
        SyncFields();RequestDraw(true);
    }
    void EndLayerDrag()
    {
        gesture=null;
        if(beforeDrag==null)return;
        if(cancelDrag){doc=beforeDrag;RefreshLayers();RefreshProperties();}
        else if(Current is Decal d){
            var old=beforeDrag.Layers[selected];
            if((d.X,d.Y,d.Width,d.Height,d.Angle)!=(old.X,old.Y,old.Width,old.Height,old.Angle))
                Remember(before:beforeDrag);
        }
        beforeDrag=null;
    }
}
