using System.Windows.Controls;
using System.Windows.Input;
namespace VinylStudio;

public partial class MainWindow
{
    PartPreview? partPreview;
    bool samplingPart,updatingParts;
    string partGroup="spoiler";
    bool PartsVisible=>PartPanel?.Visibility==Visibility.Visible;
    PartPaint? CurrentPart=>doc.Parts.FirstOrDefault(p=>p.Group==partGroup);
    sealed record Choice(string Key,string Label)
    {
        public override string ToString()=>Label;
    }
    static string GroupName(string group)=>group switch {
        "spoiler"=>T("Спойлер","Spoiler"),
        "splitter"=>T("Сплиттер","Splitter"),
        "diffuser"=>T("Диффузор","Diffuser"),
        "skirt"=>T("Пороги","Side skirts"),
        "roof"=>T("Крыша","Roof"),
        "roof_scoop"=>T("Воздухозаборник на крыше","Roof scoop"),
        "mirror"=>T("Зеркала","Mirrors"),
        _=>CultureInfo.InvariantCulture.TextInfo.ToTitleCase(group.Replace('_',' '))
    };
    string VariantName(BodyPart item)
    {
        if(doc.Code=="cometretro"&&item.Id=="spoiler_02"&&item.Group=="spoiler")
            return T("02  ·  Широкий с решёткой","02  ·  Wide vented spoiler");
        string prefix=item.Group+"_";
        if(item.Id.StartsWith(prefix+"histr_",StringComparison.Ordinal))
            return T("Вариант ","Variant ")+item.Id[(prefix.Length+6)..];
        return item.Id.StartsWith(prefix,StringComparison.Ordinal)&&item.Id[prefix.Length..].All(char.IsAsciiDigit)
            ?GroupName(item.Group)+" "+item.Id[prefix.Length..]:item.Name;
    }
    string? PartSummary()
    {
        var finishes=doc.Parts.Where(p=>p.Finish!=PartFinish.Stock).Select(p=>{
            string label=partPreview?.Find(p) is {} a?VariantName(a):p.Id;
            string finish=p.Finish==PartFinish.Solid?p.Color:T("рисунок","livery");
            return label+"  ·  "+finish;
        }).ToArray();
        return finishes.Length==0?null:string.Join("\n",finishes);
    }
    void SyncPartMesh()
    {
        if(partPreview==null)return;
        var next=partPreview.Compose(doc);
        if(ReferenceEquals(vehicle,next))return;
        vehicle=next;
        scene=null;
    }
    async void ShowParts(object sender,RoutedEventArgs e)
    {
        if(PartsVisible){CloseParts();return;}
        try{await OpenParts();}catch(Exception ex){Error(ex);}
    }
    async Task OpenParts()
    {
        StopGlowSample();
        if(busy||partPreview==null)return;
        if(partPreview.Items==null){
            SetBusy(true,T("Детали кузова","Body parts"),store.Find(doc.Code).Title);
            try{
                await partPreview.Discover();
                if(doc.Parts.Count==0&&partPreview.Items?.FirstOrDefault(p=>p.CanExport) is {} first)
                    partGroup=first.Group;
            }finally{SetBusy(false);}
        }
        ChooseTool(EditTool.Pointer);
        LayerPanel.Visibility=Visibility.Collapsed;
        PartPanel.Visibility=Visibility.Visible;
        if(atlasView)SetView("3D");
        RefreshParts();UpdateToolHints();
    }
    void FinishParts(object sender,RoutedEventArgs e)=>CloseParts();
    void CloseParts()
    {
        if(!PartsVisible)return;
        StopSampling();
        PartPanel.Visibility=Visibility.Collapsed;
        LayerPanel.Visibility=Visibility.Visible;
        UpdateToolHints();
        PartsButton.ClearValue(BorderBrushProperty);
        PartsButton.ClearValue(BackgroundProperty);
        EndGroup();
    }
    void RefreshParts()
    {
        PartCount.Text=doc.Parts.Count==0?"＋":doc.Parts.Count.ToString(CultureInfo.InvariantCulture);
        if(!PartsVisible||partPreview?.Items is not {} items)return;
        updatingParts=true;
        try{
            PartsButton.BorderBrush=Brush("#809C46");PartsButton.Background=Brush("#2E3824");
            var supported=items.Where(a=>a.CanExport).Select(a=>a.Group).ToHashSet();
            var groups=items.Select(a=>a.Group).Concat(doc.Parts.Select(p=>p.Group)).Distinct()
                .OrderByDescending(supported.Contains).ThenBy(x=>x!="spoiler").ThenBy(GroupName)
                .Select(k=>new Choice(k,GroupName(k))).ToArray();
            if(!groups.Any(c=>c.Key==partGroup))partGroup=groups.FirstOrDefault()?.Key??"";
            PartGroups.ItemsSource=groups;
            PartGroups.SelectedItem=groups.FirstOrDefault(c=>c.Key==partGroup);
            var variants=items.Where(a=>a.Group==partGroup).OrderByDescending(a=>a.CanExport).ThenBy(a=>a.Id,StringComparer.OrdinalIgnoreCase)
                .Select(p=>new Choice(p.Id,VariantName(p)+(p.CanExport?"":T("  ·  просмотр","  ·  preview")))).ToList();
            var active=CurrentPart;
            if(active!=null&&!variants.Any(c=>c.Key==active.Id))
                variants.Add(new Choice(active.Id,active.Id+T(" · недоступно"," · unavailable")));
            variants.Insert(0,new Choice("",T("Без детали","None")));
            PartModels.ItemsSource=variants;
            PartModels.SelectedItem=variants.FirstOrDefault(c=>c.Key==(active?.Id??""));
            PartModels.ToolTip=active?.Id;
            PartModels.IsEnabled=PartGroups.IsEnabled=groups.Length!=0;
            PartOptions.Visibility=active==null?Visibility.Collapsed:Visibility.Visible;
            PartNotice.Foreground=Brush("#A5ADB3");
            PartNotice.Text=items.Length==0?T("Для этой машины пока нет доступных деталей.","No supported parts found for this vehicle."):
               !supported.Contains(partGroup)?T("В этой группе доступен только предпросмотр.","This group is available for preview only."):
               T("Выбери вариант, установленный на машине. В игре обвес покупается отдельно.","Match the part fitted to your car. Install it separately in the workshop.");
            SelectedParts.Children.Clear();
            if(doc.Parts.Count>0){
                SelectedParts.Children.Add(new TextBlock{Text=T("НА МОДЕЛИ","ON VEHICLE"),Style=StyleOf("Cap"),Margin=new Thickness(0,4,0,6)});
                foreach(var p in doc.Parts){
                    var row=new DockPanel();
                    var chip=new Border{Background=Brush(p.Finish==PartFinish.Solid?p.Color:doc.Base),
                        Width=15,Height=15,CornerRadius=new CornerRadius(4),Margin=new Thickness(0,0,7,0),
                        BorderBrush=Brush("#788087"),BorderThickness=new Thickness(1)};
                    if(p.Finish==PartFinish.Livery)chip.Background=new LinearGradientBrush(Brush("#D3FA63").Color,Brush("#39443B").Color,45);
                    row.Children.Add(chip);
                    var info=partPreview.Find(p);
                    row.Children.Add(new TextBlock{Text=info==null?p.Id:VariantName(info),TextTrimming=TextTrimming.CharacterEllipsis,
                        Foreground=Brush(p.Group==partGroup?"#D3FA63":"#F1F4F7")});
                    var pick=new Button{Content=row,Style=StyleOf("Ghost"),HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=p.Id,
                        Padding=new Thickness(5,6,5,6)};
                    pick.Click+=(_,_)=>{StopSampling();partGroup=p.Group;RefreshParts();FocusOnPart();};
                    SelectedParts.Children.Add(pick);
                }
            }
            if(active==null)return;
            var a=partPreview.Find(active);
            bool paint=a!=null&&a.Painted+a.Livery>0&&partPreview.Available(active);
            PartSolid.IsEnabled=PartLivery.IsEnabled=paint;
            PartLivery.ToolTip=a?.PaintMethod=="material"?PartPreview.ProjectionWarning:null;
            if(!paint||a?.CanExport!=true){
                PartNotice.Foreground=Brush("#FFD188");
                PartNotice.Text=!paint?T("Нет доступной окрашиваемой поверхности.","No paintable surface available."):
                    T("Только предпросмотр. Экспорт окраски этой детали пока недоступен.","Preview only. Paint for this part cannot be exported yet.");
            }else if(a.PaintMethod=="material"){
                if(active.Finish==PartFinish.Livery){
                    PartNotice.Foreground=Brush("#FFD188");
                    PartNotice.Text=PartPreview.ProjectionWarning;
                }else{
                    PartNotice.Text=T("Экспортируется только заливка. Установи этот вариант детали в мастерской.",
                        "Only solid colour can be exported. Fit this part in the workshop.");
                }
            }
            foreach(var b in new[]{PartStock,PartSolid,PartLivery}){
                bool chosen=(string)b.Tag==active.Finish.ToString();
                b.Background=Brush(chosen?"#374729":"#25292D");
                b.BorderBrush=Brush(chosen?"#819C48":"#383D42");
                b.Foreground=Brush(chosen?"#D3FA63":"#F4F6F5");
            }
            FinishNotice.Text=active.Finish switch {
                PartFinish.Solid=>T("Заливка поверх базовой краски. Решётки и окантовки сохраняются.","Solid colour over the base paint. Grilles and trim keep their finish."),
                PartFinish.Livery=>T("Продолжает на детали рисунок с кузова. Чтобы изменить его, отредактируй слои.","Continues the body artwork onto the part. Edit the layers to change the pattern."),
                _=>T("Сохраняет штатный вид детали.","Keep the original part finish.")
            };
            PartPalette.Visibility=active.Finish==PartFinish.Solid&&paint?Visibility.Visible:Visibility.Collapsed;
            PartHex.Text=active.Color;SetChip(PartChip,active.Color);
            PartSwatches.Children.Clear();
            var palette=doc.Layers.Where(d=>d.Visible&&d.Shape!=Shape.Image).Select(d=>d.Color)
                .Concat(doc.Parts.Where(p=>p.Finish==PartFinish.Solid).Select(p=>p.Color)).Append(doc.Base)
                .Concat(Swatches).Distinct(StringComparer.OrdinalIgnoreCase).Take(16);
            foreach(string color in palette){
                var swatch=new Button{Background=Brush(color),Style=StyleOf("Ghost"),Margin=new Thickness(2),
                    Padding=new Thickness(0),MinHeight=22,Height=24,BorderBrush=Brush(color==active.Color?"#D3FA63":"#62686D"),
                    BorderThickness=new Thickness(color==active.Color?2:1),ToolTip=color};
                swatch.Click+=(_,_)=>PaintPart(color);
                PartSwatches.Children.Add(swatch);
            }
        }finally{updatingParts=false;}
    }
    void PartGroupChanged(object sender,SelectionChangedEventArgs e)
    {
        if(updatingParts||busy||PartGroups.SelectedItem is not Choice choice)return;
        StopSampling();partGroup=choice.Key;RefreshParts();
    }
    async void PartVariantChanged(object sender,SelectionChangedEventArgs e)
    {
        if(updatingParts||busy||PartModels.SelectedItem is not Choice chosen)return;
        try{await SelectVariant(chosen.Key);}catch(Exception ex){RefreshParts();Error(ex);}
    }
    async Task SelectVariant(string id)
    {
        if(partPreview?.Items is not {} items||id==(CurrentPart?.Id??""))return;
        if(id==""){SetPart(null);return;}
        var part=items.Single(a=>a.Group==partGroup&&a.Id==id);
        SetBusy(true,T("Чтение детали","Loading part"),VariantName(part));
        try{
            await partPreview.Load(part);
            SetPart(new PartPaint(part.Id,part.Group,PartFinish.Stock,CurrentPart?.Color??doc.Base));
            if(part.Group=="spoiler"&&camera.Yaw>0)SetPartView(-56,20,1.12f);
        }finally{SetBusy(false);}
    }
    void SetPart(PartPaint? paint)
    {
        StopSampling();
        var old=CurrentPart;
        if(old==paint)return;
        var next=doc.Copy();
        if(old!=null&&paint!=null)next.Parts[next.Parts.IndexOf(old)]=paint;
        else if(old!=null)next.Parts.Remove(old);
        else if(paint!=null)next.Parts.Add(paint);
        PartPaint.Validate(next.Parts);
        var mesh=partPreview!.Compose(next);
        Remember();
        doc.Parts=next.Parts;
        if(mesh!=vehicle){vehicle=mesh;scene=null;}
        RefreshParts();RefreshCards();RequestDraw();
        Tell(partPreview.Warning(doc)??T("Детали кузова обновлены.","Body parts updated."),partPreview.Warning(doc)!=null);
    }
    void RemovePart(object sender,RoutedEventArgs e)=>SetPart(null);
    void FinishSelected(object sender,RoutedEventArgs e)
    {
        if(CurrentPart is not {} active||sender is not Button {Tag:string tag})return;
        SetPart(active with{Finish=Enum.Parse<PartFinish>(tag)});
    }
    void PaintPart(string color)
    {
        if(CurrentPart is not {} active)return;
        var value="#"+color.Trim().TrimStart('#').ToUpperInvariant();
        try{Design.Parse(value);}
        catch(InvalidDataException){PartHex.Text=active.Color;Tell(T("Укажи цвет в формате #RRGGBB.","Enter a colour in #RRGGBB format."),true);return;}
        PartHex.Text=value;
        SetPart(active with{Color=value,Finish=PartFinish.Solid});
    }
    void PartColorPicker(object sender,RoutedEventArgs e)
    {
        if(CurrentPart is {} p&&Dialogs.PickColor(this,T("Цвет детали","Part colour"),p.Color) is {} color)PaintPart(color);
    }
    void PartHexEdited(object sender,RoutedEventArgs e)
    {
        if(!updatingParts&&!busy&&PartsVisible&&CurrentPart?.Finish==PartFinish.Solid)PaintPart(PartHex.Text);
    }
    void SamplePart(object sender,RoutedEventArgs e)
    {
        if(samplingPart){StopSampling();return;}
        if(atlasView)SetView("3D");
        samplingPart=true;SamplePartColor.BorderBrush=Brush("#D3FA63");Stage.Focus();UpdateToolHints();
        RefreshLighting();RequestDraw();
        Tell(T("Нажми на окрашенную область. Блики и тени не попадут в цвет.","Click a painted surface to pick its colour without lighting or reflections."));
    }
    void StopSampling()
    {
        if(!samplingPart)return;
        samplingPart=false;SamplePartColor.ClearValue(BorderBrushProperty);UpdateToolHints();
        RefreshLighting();RequestDraw();
    }
    Surface? HitPart(Point point)
    {
        if(atlasView||vehicle==null||scene==null||Stage.ActualWidth<1||Stage.ActualHeight<1)return null;
        return scene.SurfaceAt((int)(point.X*scene.Width/Stage.ActualWidth),(int)(point.Y*scene.Height/Stage.ActualHeight));
    }
    bool SelectPartAt(Point point)
    {
        if(HitPart(point) is not {Part:>0} hit||hit.Part>doc.Parts.Count)return false;
        partGroup=doc.Parts[hit.Part-1].Group;
        RefreshParts();return true;
    }
    void SampleAt(Point point)
    {
        if(vehicle==null||HitPart(point) is not {} hit){
            Tell(T("Выбери окрашиваемую поверхность кузова.","Pick a paintable body surface."),true);return;
        }
        var art=new Artwork(doc,vehicle,sprites);
        var paint=art.Sample(hit);
        var rgb=art.Base*(1-paint.W)+new Vector3(paint.X,paint.Y,paint.Z);
        static byte Channel(float x)=>(byte)Math.Clamp((int)MathF.Round(x*255),0,255);
        var color=$"#{Channel(rgb.X):X2}{Channel(rgb.Y):X2}{Channel(rgb.Z):X2}";
        StopSampling();PaintPart(color);
        Tell(T("Выбран цвет  ·  ","Sampled  ·  ")+color);
    }
    void FramePart(object sender,RoutedEventArgs e)=>FocusOnPart();
    void FocusOnPart()=>SetPartView(partGroup=="splitter"?56:-56,22,1.85f);
    void SetPartView(float yaw,float pitch,float zoom)
    {
        if(vehicle==null||CurrentPart is not {} active)return;
        SetView("3D");
        camera=new Camera(yaw,pitch,zoom,FitPitch:pitch);
        int part=doc.Parts.IndexOf(active)+1;
        var min=new Vector3(float.MaxValue);var max=new Vector3(float.MinValue);
        foreach(var f in vehicle.Faces){
            if(f.Part!=part)continue;
            var a=vehicle.Vertices[f.A].P;
            min=Vector3.Min(min,a);max=Vector3.Max(max,a);
        }
        if(min.X<=max.X&&Stage.ActualWidth>ToolInset&&Stage.ActualHeight>1){
            int w=(int)Stage.ActualWidth,h=(int)Stage.ActualHeight;
            var lens=new Projection(camera,vehicle.Min,vehicle.Size,vehicle.Ground,vehicle.Vertices,w,h,ToolInset);
            var p=lens.Project((min+max)*.5f,out _)-lens.Pivot;
            var k=zoom>1.3f?.92f:.23f;
            camera=camera with{PanX=-p.X/w*k,PanY=-p.Y/h*k};
        }
        HighlightView();RequestDraw();
    }
}
