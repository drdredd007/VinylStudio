#if QA
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace VinylStudio;
public partial class MainWindow
{
    // Hidden windows and isolated files only. Exercise the same handlers as the canvas
    // without injecting desktop input, moving the pointer, or changing the user's focus.
    async Task ToolChecks(string root,Action<string> log)
    {
        void Press(UIElement source,Key key)
        {
            var e=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(source),0,key){
                RoutedEvent=Keyboard.PreviewKeyDownEvent
            };
            source.RaiseEvent(e);
        }
        Point Center()=>Highlight.Pivot(new Point())??throw new InvalidOperationException("Missing selection in "+orientation);
        Point FindLayer(int index)
        {
            var art=new Artwork(doc,vehicle!,sprites);
            var view=scene!;
            for(int y=1;y<view.Height;y+=3)for(int x=1;x<view.Width;x+=3)
                if(view.Pick(art,x,y)==index)
                    return new Point((x+.5)*Stage.ActualWidth/view.Width,(y+.5)*Stage.ActualHeight/view.Height);
            throw new InvalidOperationException("Missing layer "+index);
        }
        void Drag(Point start,Point end,bool snap=false,bool cancel=false)
        {
            Expect(BeginLayerDrag(start),"Drag failed "+tool);
            drag=MouseButton.Left;
            DragLayer(start+(end-start)*.35,snap);
            DragLayer(end,snap);
            if(cancel)Press(Stage,Key.Escape);
            Stage.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.LostMouseCaptureEvent});
            Expect(gesture==null&&drag==null,"Drag did not finish");
        }

        Expect(tool==EditTool.Move&&tools.Count==4&&Highlight.Pivot(new Point())!=null,"Default mode");
        Expect(fields.Count==6&&fields.All(f=>f.bar.Template.FindName("PART_Track",f.bar) is Track t&&t.Thumb.ActualWidth>=16),"Slider track");
        Snap(Page,Path.Combine(root,"properties.png"),(int)Inspector.ActualWidth,(int)Inspector.ActualHeight,Inspector.TranslatePoint(new Point(),Page));
        var original=JsonSerializer.Serialize(doc);
        var probe=doc.Copy();probe.Layers.Clear();
        var id=Design.NewId();
        var sample=Enumerable.Repeat(0xFFFFFFFFu,64).ToArray();
        for(int i=0;i<64;i++)if(i%8<4)sample[i]=0;
        probe.Assets[id]=Atlas.Encode(8,8,sample);
        probe.Layers.Add(new Decal{Shape=Shape.Box,Width=100,Height=100,Plane=Plane.Atlas});
        probe.Layers.Add(new Decal{Shape=Shape.Image,Asset=id,Width=100,Height=100,Plane=Plane.Atlas});
        var overlay=new Artwork(probe,vehicle!,sprites,1);
        var clear=new Surface(Vector3.Zero,Vector3.UnitX,new(.25f,.5f));
        var solid=clear with{Uv=new(.75f,.5f)};
        Expect(overlay.Pick(clear)==0&&overlay.Coverage(clear,out _)==0,"Transparent PNG");
        Expect(overlay.Pick(solid)==1&&overlay.Coverage(solid,out _)==255,"Solid PNG");
        probe.Layers[1].Visible=false;
        Expect(new Artwork(probe,vehicle!,sprites).Pick(solid)==0,"Hidden PNG");
        log("PNG opacity, holes and hidden image hit tests passed");
        int target=selected;
        Point ink=FindLayer(target),plate=FindLayer(target-1);
        Press(Words,Key.Q);Press(fields[1].field,Key.T);
        Expect(tool==EditTool.Move,"Text input changed tools");
        Press(Stage,Key.Q);await Settle();
        Expect(tool==EditTool.Pointer&&tools[EditTool.Pointer].IsChecked==true&&Highlight.Count==0&&!BeginLayerDrag(ink),"Pointer mode");
        PickLayer(plate);Expect(selected==target-1,"Pick through transparent pixels");
        PickLayer(ink);Expect(selected==target,"Pick foreground");
        Press(Stage,Key.Left);
        Expect(JsonSerializer.Serialize(doc)==original&&!dirty,"Picking changed project");
        await Shot(root,"pointer");
        log("Tool hotkeys, text focus, pointer, layered hit testing and preview-only selection passed");

        Press(Stage,Key.W);await Settle();
        var c=Center();
        Drag(c,c);
        Expect(!dirty&&past.Count==0,"Click created history");
        Drag(c,new Point(c.X+20,c.Y-8));
        Expect(past.Count==1&&Current!.X>55,"Move and grouped undo");
        UndoClick(this,new RoutedEventArgs());await Settle();
        Expect(JsonSerializer.Serialize(doc)==original&&future.Count==1,"Undo");
        Drag(c,new Point(c.X-15,c.Y+8),cancel:true);await Settle();
        Expect(JsonSerializer.Serialize(doc)==original&&future.Count==1,"Cancel must preserve redo");
        RedoClick(this,new RoutedEventArgs());Expect(Current!.X>55,"Redo");
        UndoClick(this,new RoutedEventArgs());
        SetView("Right");await Settle();
        Press(Stage,Key.R);await Settle();
        Expect(tool==EditTool.Rotate,"Rotate hotkey");
        c=Center();
        Drag(new Point(c.X,c.Y-55),new Point(c.X+25,c.Y-42),true);
        Expect(Current!.Angle==30&&past.Count==1,"Rotation snap");
        await Shot(root,"rotate");
        UndoClick(this,new RoutedEventArgs());
        SetView("Left");await Settle();c=Center();
        Drag(new Point(c.X,c.Y-60),new Point(c.X+60,c.Y));
        Expect(Math.Abs(Current!.Angle+90)<.00001,"Left side rotation direction");
        UndoClick(this,new RoutedEventArgs());
        SetView("3D");await Settle();
        Press(Stage,Key.T);await Settle();c=Center();
        double ratio=Current!.Width/Current.Height;
        Drag(new Point(c.X+40,c.Y+40),new Point(c.X+48,c.Y+48));
        Expect(tool==EditTool.Scale&&Math.Abs(Current.Width-8.28)<.001&&Math.Abs(Current.Width/Current.Height-ratio)<1e-8,"Scale");
        await Shot(root,"scale");
        UndoClick(this,new RoutedEventArgs());await Settle();
        Expect(JsonSerializer.Serialize(doc)==original,"Transform roundtrip");
        log("Move, cancel, undo/redo, snapped rotation, opposite view direction and uniform scale passed");

        tools[EditTool.Move].IsChecked=true;
        Expect(tool==EditTool.Move,"Tool button");
        fields[5].bar.Value=0;await Settle();
        Expect(Current!.Opacity==0&&Highlight.Pivot(new Point())==null,"Invisible layer had a frame");
        fields[5].bar.Value=100;await Settle();Center();
        Current.Visible=false;RequestDraw();await Settle();
        Expect(Highlight.Pivot(new Point())==null,"Hidden layer had a frame");
        Current.Visible=true;
        Constrain.IsChecked=true;
        fields[2].field.Text="13,8";fields[2].field.RaiseEvent(new RoutedEventArgs(LostFocusEvent));
        Expect(Math.Abs(Current.Height-37.8)<.001,"Decimal input and constrained resize");
        Constrain.IsChecked=false;
        SetView("Right");Zoom(1.75f);
        await Shot(root,"detail");
        SetView("3D");
        await Shot(root,"narrow",1100,650);
        Expect(FlipRow.ActualHeight<30&&StageHints.DesiredSize.Width<=StageHints.ActualWidth+1,"Narrow panel");
        log("Visibility, field edits, slider, ratio lock and minimum window passed");

        SetView("UV");await Settle();
        Expect(Highlight.Count==2,"Opposite sides must have independent frames");
        await Shot(root,"mirrors",1280,790);
        doc.Layers.Add(new Decal{Shape=Shape.Box,Plane=Plane.Atlas,Width=100,Height=100});
        selected=doc.Layers.Count-1;Refresh();await Settle();
        var pos=Center();var view=SelectionOverlay.Viewport(Stage.ActualWidth,Stage.ActualHeight,true);
        Drag(pos,new Point(pos.X+view.Width/10,pos.Y));
        Expect(Math.Abs(Current!.X-60)<.001,"UV motion including margins");
        UndoClick(this,new RoutedEventArgs());
        Press(Stage,Key.Q);await Settle();
        LayerList.SelectedItem=doc.Layers[0];
        PickLayer(new Point(view.X+view.Width*.2,view.Y+view.Height*.5));
        Expect(selected==doc.Layers.Count-1,"UV pick");
        Press(Stage,Key.T);await Settle();Center();
        var plain=new Artwork(doc,vehicle!,sprites);
        var highlighted=new Artwork(doc,vehicle!,sprites,selected);
        var coverage=new SelectionBuffer(128,128,false);
        var pixels=Atlas.Bake(vehicle!,highlighted,128,false,coverage);
        Expect(coverage.Build(Vector2.UnitX).Length==1&&pixels.SequenceEqual(Atlas.Bake(vehicle!,plain,128)),"Atlas contamination");
        log("UV transform, UV picking and export isolation passed");
    }

    async Task ModelChecks(string root,Action<string> log)
    {
        void Capture(string name)=>Snap(Page,Path.Combine(root,name+".png"),(int)Stage.ActualWidth,
            (int)Stage.ActualHeight,Stage.TranslatePoint(new Point(),Page));
        ChooseTool(EditTool.Pointer);
        Expect(doc.Code=="cometretro","Expected the Comet Retro sample");
        doc.Layers.RemoveAll(l=>l.Shape==Shape.Text&&l.Text=="73");
        doc.Base="#E8ECEB";
        camera=new(138,35,1.73f,.22f,-.08f);HighlightView();
        RequestDraw();await Settle();Capture("fender");
        doc.Layers.Add(new Decal{Shape=Shape.Box,Plane=Plane.Top,X=12.1,Y=30,Width=4,Height=46,Color="#F24D25"});
        RequestDraw();await Settle();Capture("stripe");
        var mesh=vehicle!;
        var ink=new Artwork(doc,mesh,sprites);
        // Probe well inside the small secondary material on the left front wing.
        var uv=new Vector2(.2899f,.79455f);
        var px=await Task.Run(()=>Atlas.Bake(mesh,ink));
        uint center=px[(int)(uv.Y*Atlas.Dimension)*Atlas.Dimension+(int)(uv.X*Atlas.Dimension)];
        log($"Comet Retro fender, stripe pixel {center:X8}");
        int docLayer=doc.Layers.Count-1;
        var car=Design.Sample();car.Code="infernus2";
        await LoadDesign(car,null);
        camera=new(46,-13,1);HighlightView();
        RequestDraw();await Settle();Capture("infernus-low");
        var low=scene!.Lens;
        var tires=vehicle!.Wheels.Where(p=>p.X>0).OrderBy(p=>p.Y).ToArray();
        float Diameter(Vector3 hub)=>Vector2.Distance(low.Project(hub+.3f*Vector3.UnitZ,out _),
            low.Project(hub-.3f*Vector3.UnitZ,out _));
        Expect(tires.Length==2&&Diameter(tires[1])>Diameter(tires[0]),"Near wheel must appear larger");
        log(FormattableString.Invariant($"Infernus, front/rear apparent size ratio {Diameter(tires[1])/Diameter(tires[0]):F3}"));
        camera=camera.Orbit(0,29/.43f);
        RequestDraw();await Settle();Capture("infernus");
        Expect(scene!.Lens.Pivot==low.Pivot&&scene.Lens.Scale==low.Scale,"Orbital zoom drift");
        var lens=scene.Lens;
        var anchor=tires[1];var goal=anchor+new Vector3(0,-.35f,.2f);
        var delta=lens.Project(goal,out _)-lens.Project(anchor,out _);
        var move=scene.Move(Plane.Right,vehicle,anchor,delta.X,delta.Y);
        Expect(Vector2.Distance(move,new(-.35f/vehicle.Size.Y,-.2f/vehicle.Size.Z))<.0001f,"3D decal drag drift");
        ChooseTool(EditTool.Move);await Settle();
        Expect(Highlight.Count==1,"Lost selection after camera rotation");
        var number=selected;
        var art=new Artwork(doc,vehicle,sprites);
        bool picked=false;
        for(int y=1;y<scene.Height&&!picked;y+=3)for(int x=1;x<scene.Width;x+=3){
            if(scene.Pick(art,x,y)!=number)continue;
            var point=new Point((x+.5)*Stage.ActualWidth/scene.Width,(y+.5)*Stage.ActualHeight/scene.Height);
            LayerList.SelectedItem=doc.Layers[0];
            ChooseTool(EditTool.Pointer);PickLayer(point);
            picked=selected==number;break;
        }
        Expect(picked,"Perspective pick after orbit");
        log("Perspective, fixed orbit, layer motion, selection and picking passed");
        Expect(center==0xfff24d25&&Atlas.Pick(mesh,ink,uv)==docLayer,"Missing fender in export or pick");
    }
}
#endif
