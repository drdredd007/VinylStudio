using System.Windows.Controls;
using System.Windows.Input;

namespace VinylStudio;

public partial class MainWindow
{
    readonly Dictionary<Lighting,Button> lightingButtons=[];
    Lighting lighting;
    bool samplingGlow;
    Lighting PreviewLighting=>samplingGlow||samplingPart?Lighting.Day:lighting;
    Brush daylight=null!;
    static readonly Brush night=new RadialGradientBrush(Color.FromRgb(32,40,58),Color.FromRgb(7,9,16));

    void CreateLighting()
    {
        daylight=ViewportPanel.Background;
        foreach(var (mode,label) in new[]{
            (Lighting.Day,T("День","Day")),(Lighting.Night,T("Ночь","Night")),
            (Lighting.GlowOnly,T("Только свечение","Glow only"))}){
            var button=new Button{Content=label,Style=StyleOf("Ghost"),FontSize=12,Padding=new Thickness(9,4,9,4),MinHeight=29};
            button.Click+=(_,_)=>{StopGlowSample();StopSampling();SetLighting(mode);};
            LightingBar.Children.Add(button);
            lightingButtons.Add(mode,button);
        }
        GlowLevel.PreviewMouseLeftButtonDown+=(_,_)=>EndGroup();
        GlowRange.PreviewMouseLeftButtonDown+=(_,_)=>EndGroup();
        RefreshGlow();
    }
    void SetLighting(Lighting next)
    {
        lighting=next;
        if(lighting==Lighting.GlowOnly)ChooseTool(EditTool.Pointer);
        RefreshLighting();
        RequestDraw();
    }
    void RefreshLighting()
    {
        var mode=PreviewLighting;
        ViewportPanel.Background=mode switch{Lighting.Day=>daylight,Lighting.Night=>night,_=>Brushes.Black};
        foreach(var (id,btn) in lightingButtons){
            btn.Background=Brush(id==mode?"#424A49":"#1B2024");
            btn.Foreground=Brush(id==mode?"#D3FA63":"#C0C7CA");
        }
        EmptyGlow.Visibility=mode==Lighting.GlowOnly&&!doc.HasGlow?Visibility.Visible:Visibility.Collapsed;
    }
    void RefreshGlow()
    {
        if(Current is not {Visible:true,Opacity:>0,Glow.Enabled:true})StopGlowSample();
        var guard=syncing;syncing=true;
        var settings=Current?.Glow??new GlowSettings(false);
        bool show=settings.Enabled;
        FixedGlowToggle.Visibility=doc.UseGlowMap!=null?Visibility.Visible:Visibility.Collapsed;
        FixedGlowToggle.IsChecked=doc.UseGlowMap==true;
        GlowToggle.IsChecked=show;
        GlowControls.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        GlowLevel.Value=settings.Level;GlowRange.Value=settings.Tolerance;
        GlowStrength.Text=show?$"{settings.Level} / {GlowData.Levels}":"";
        GlowFilter.Visibility=Current?.Shape==Shape.Image?Visibility.Visible:Visibility.Collapsed;
        GlowPicker.IsEnabled=Current is {Visible:true,Opacity:>0};
        GlowRangeText.Text=settings.Tolerance+"%";
        GlowRangeRow.Visibility=GlowChip.Visibility=ClearGlowColour.Visibility=settings.Colour==null?Visibility.Collapsed:Visibility.Visible;
        if(settings.Colour!=null)GlowChip.Background=Brush(settings.Colour);
        GlowPickerLabel.Text=samplingGlow?T("Отмена","Cancel"):settings.Colour??T("Взять цвет со слоя","Sample layer colour");
        GlowPanel.BorderBrush=Brush(show?"#516044":"#343B41");
        syncing=guard;
        RefreshLighting();
    }
    void SetLayerGlow(GlowSettings value,string group="")
    {
        if(syncing||Current is not {} layer||layer.Glow==value)return;
        Remember(group);
        bool enabled=!layer.Glowing&&value.Enabled;
        layer.Glow=value==new GlowSettings(false)?null:value;
        if(enabled&&lighting==Lighting.Day)lighting=Lighting.Night;
        if(group=="")RefreshLayers();
        RefreshGlow();RequestDraw();
    }
    void ToggleGlow(object sender,RoutedEventArgs e)
    {
        if(Current==null)return;
        var current=Current.Glow??new GlowSettings();
        SetLayerGlow(current with{Enabled=GlowToggle.IsChecked==true});
    }
    void ToggleFixedGlow(object sender,RoutedEventArgs e)
    {
        if(syncing||doc.GlowMap==null)return;
        Remember();doc.UseGlowMap=FixedGlowToggle.IsChecked==true;
        RefreshGlow();RequestDraw();
    }
    void ChangeGlow(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(syncing||Current?.Glow is not {Enabled:true} value)return;
        if(sender==GlowLevel)SetLayerGlow(value with{Level=(int)e.NewValue},"glowLevel");
        else SetLayerGlow(value with{Tolerance=(int)e.NewValue},"glowRange");
    }
    void ClearGlowFilter(object sender,RoutedEventArgs e)
    {
        StopGlowSample();
        if(Current?.Glow is {} value)SetLayerGlow(value with{Colour=null});
    }
    void StopGlowSample()
    {
        if(!samplingGlow)return;
        samplingGlow=false;GlowPicker.ClearValue(BorderBrushProperty);
        RefreshGlow();UpdateToolHints();RequestDraw();
        Tell(T("Выбор цвета завершён.","Colour picking ended."));
    }
    void StartGlowSample(object sender,RoutedEventArgs e)
    {
        if(samplingGlow){StopGlowSample();return;}
        if(vehicle==null||Current is not {Visible:true,Opacity:>0,Shape:Shape.Image,Glow.Enabled:true})return;
        ChooseTool(EditTool.Pointer);
        samplingGlow=true;Stage.Focus();GlowPicker.BorderBrush=Brush("#D3FA63");
        RefreshGlow();UpdateToolHints();RequestDraw();
        Tell(T("Нажми на нужный цвет выбранной картинки. Блики и тени не учитываются.","Click a colour on the selected image. Reflections and shadows are ignored."));
    }
    void SampleGlowAt(Point point)
    {
        if(vehicle==null||Current?.Glow is not {} value)return;
        var bounds=SelectionOverlay.Viewport(Stage.ActualWidth,Stage.ActualHeight,atlasView);
        if(!bounds.Contains(point))return;
        var hit=atlasView?Atlas.SurfaceAt(vehicle,new Vector2((float)((point.X-bounds.X)/bounds.Width),(float)((point.Y-bounds.Y)/bounds.Height))):HitPart(point);
        var art=new Artwork(doc,vehicle,sprites,selected);
        if(hit==null||art.SelectedColour(hit.Value) is not {} colour){
            Tell(T("Выбери видимый фрагмент выбранного слоя.","Click a visible part of the selected layer."),true);
            return;
        }
        static int Byte(float f)=>Math.Clamp((int)(255*f+.5f),0,255);
        string code=$"#{Byte(colour.X):X2}{Byte(colour.Y):X2}{Byte(colour.Z):X2}";
        StopGlowSample();
        if(lighting==Lighting.Day)SetLighting(Lighting.Night);
        SetLayerGlow(value with{Colour=code});
        Tell(T("Цвет свечения  ·  ","Sampled colour  ·  ")+code);
    }
}
