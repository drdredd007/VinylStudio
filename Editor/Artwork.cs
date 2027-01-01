namespace VinylStudio;

public sealed class Sprite
{
    public static readonly string[] Fonts=["Segoe UI Black","Arial Black","Bahnschrift","Impact","Georgia"];
    public readonly int W,H;
    readonly uint[] pixels;
    public Sprite(BitmapSource image)
    {
        if(image.Format!=PixelFormats.Pbgra32)image=new FormatConvertedBitmap(image,PixelFormats.Pbgra32,null,0);
        W=image.PixelWidth;H=image.PixelHeight;
        pixels=new uint[W*H];image.CopyPixels(pixels,W*4,0);
    }
    public static (int width,int height) ValidateImage(byte[] b)
    {
        using var s=new MemoryStream(b,false);
        var decoder=BitmapDecoder.Create(s,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand);
        // Projects only embed portable assets, regardless of the source image type.
        if(decoder is not PngBitmapDecoder && decoder is not JpegBitmapDecoder)
            throw new InvalidDataException(T("Некорректное изображение в проекте.","Invalid embedded project image."));
        var f=decoder.Frames[0];
        if(!ImageImport.ValidSize(f.PixelWidth,f.PixelHeight))
            throw new InvalidDataException(T("Максимум 26 Мп и 8192 пикселя по одной стороне.","Images can be up to 26 MP and 8192 pixels per side."));
        return(f.PixelWidth,f.PixelHeight);
    }
    public static Sprite FromImage(byte[] b)
    {
        var(w,h)=ValidateImage(b);
        using var s=new MemoryStream(b,false);
        var img=new BitmapImage();img.BeginInit();
        img.StreamSource=s;img.CacheOption=BitmapCacheOption.OnLoad;
        img.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
        if(Math.Max(w,h)>ImageImport.MaxSide){if(w>=h)img.DecodePixelWidth=ImageImport.MaxSide;else img.DecodePixelHeight=ImageImport.MaxSide;}
        img.EndInit();img.Freeze();return new(img);
    }
    public static Sprite FromText(Decal d)
    {
        var family=new FontFamily(Fonts[d.Font]+", Segoe UI");
        var typeface=new Typeface(family,d.Italic?FontStyles.Italic:FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
        var text=new FormattedText(string.IsNullOrWhiteSpace(d.Text)?" ":d.Text,CultureInfo.GetCultureInfo("ru-RU"),FlowDirection.LeftToRight,typeface,110,Brushes.White,1);
        var geom=text.BuildGeometry(new Point(0,0));var box=geom.Bounds;
        if(box.IsEmpty||box.Width<.01||box.Height<.01)return new Sprite(BitmapSource.Create(1,1,96,96,PixelFormats.Pbgra32,null,new byte[4],4));
        double scale=Math.Min(1800/box.Width,520/box.Height);
        int w=(int)Math.Max(2,Math.Ceiling(box.Width*scale)),h=(int)Math.Max(2,Math.Ceiling(box.Height*scale));
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()){
            dc.PushTransform(new MatrixTransform(scale,0,0,scale,-box.X*scale,-box.Y*scale));
            dc.DrawGeometry(Brushes.White,null,geom);dc.Pop();
        }
        var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bmp.Render(visual);bmp.Freeze();var glyphs=new Sprite(bmp);
        if(!glyphs.pixels.Any(p=>p>>24>0))throw new InvalidOperationException(T("Не удалось отрисовать надпись. Проверь выбранный шрифт.","Could not render the text. Check the selected font."));
        return glyphs;
    }
    Vector4 At(int pos)
    {
        uint p=pixels[pos];return new Vector4(p>>16&255,p>>8&255,p&255,p>>24)*(1f/255);
    }
    public Vector4 Sample(float u,float v)
    {
        float x=Math.Clamp(u*W-.5f,0,W-1),y=Math.Clamp(v*H-.5f,0,H-1);
        int i=(int)x,j=(int)y,a=i+j*W,b=a+(i+1<W?1:0),c=j+1<H?W:0;
        return Vector4.Lerp(Vector4.Lerp(At(a),At(b),x-i),Vector4.Lerp(At(a+c),At(b+c),x-i),y-j);
    }
}
public sealed class SpriteCache
{
    readonly Dictionary<string,Sprite> sprites=new();
    public Sprite? For(Decal d,Design doc)
    {
        if(d.Shape is not (Shape.Image or Shape.Text))return null;
        string key=d.Shape==Shape.Image?"p"+d.Asset:$"t{d.Font}|{d.Italic}|{d.Text}";
        if(sprites.TryGetValue(key,out var s))return s;
        if(sprites.Values.Sum(x=>(long)x.W*x.H)>24000000)sprites.Clear();
        return sprites[key]=d.Shape==Shape.Image?Sprite.FromImage(doc.Assets[d.Asset]):Sprite.FromText(d);
    }
}
public readonly record struct Surface(Vector3 P, Vector3 N, Vector2 Uv,byte Part=0);
public sealed class Artwork
{
    readonly Ink[] layers;
    readonly Ink? selected;
    readonly Vector4?[] finishes;
    internal bool HasSelection=>selected!=null;
    internal readonly byte[]? FixedGlow;
    internal bool HasGlow {get;}
    readonly Vector3 origin,invSize;
    public Vector3 Base { get; }
    public static Vector3 Rgb(string value){var c=Design.Parse(value);return new Vector3(c.R,c.G,c.B)/255f;}
    public Artwork(Design doc,Vehicle mesh,SpriteCache cache,int selection=-1)
    {
        origin=mesh.Min;invSize=Vector3.One/mesh.Size;Base=Rgb(doc.Base);
        FixedGlow=doc.UseGlowMap==true?doc.GlowMap:null;
        HasGlow=doc.HasGlow;
        finishes=new Vector4?[doc.Parts.Count+1];
        for(int i=0;i<doc.Parts.Count;i++){
            var part=doc.Parts[i];
            finishes[i+1]=part.Finish switch{
                PartFinish.Solid=>new Vector4(Rgb(part.Color),1),
                PartFinish.Stock=>Vector4.Zero,
                _=>null
            };
        }
        var visible=new List<Ink>(doc.Layers.Count);
        for(int i=0;i<doc.Layers.Count;i++){
            var d=doc.Layers[i];
            if(!d.Visible||d.Opacity<=0)continue;
            var ink=new Ink(d,mesh.Aspect(d.Plane),cache.For(d,doc),i);
            visible.Add(ink);
            if(i==selection)selected=ink;
        }
        layers=visible.ToArray();
    }
    // Editing uses the same projection, face tests and image alpha as the paint.
    // Sample the selected layer on its own so overlaps do not hide the selection.
    internal byte Coverage(in Surface surf,out bool left)
    {
        var p=(surf.P-origin)*invSize;
        left=p.X<.5f;
        if(finishes[surf.Part]!=null)return 0;
        float a=selected?.Sample(p,surf.N,surf.Uv).W??0;
        return (byte)Math.Clamp(a*255+.5f,0,255);
    }
    internal int Pick(in Surface surf)
    {
        if(finishes[surf.Part]!=null)return -1;
        var p=(surf.P-origin)*invSize;
        for(int i=layers.Length-1;i>=0;i--)
            if(layers[i].Sample(p,surf.N,surf.Uv).W>.005f)return layers[i].Index;
        return -1;
    }
    public Vector4 Sample(in Surface surf)
    {
        if(finishes[surf.Part] is {} finish)return finish;
        var p=(surf.P-origin)*invSize;
        Vector4 acc=Vector4.Zero;
        // Front-to-back compositing of premultiplied layers, including image alpha.
        for(int i=layers.Length-1;i>=0 && acc.W<0.99999f;i--){
            Vector4 px=layers[i].Sample(p,surf.N,surf.Uv);
            acc+=px*(1-acc.W);
        }
        return acc;
    }
    // Both the eyedropper and the mask use unlit source colours. A matching
    // texel on a lower layer contributes only through the ink above it.
    internal Vector3? SelectedColour(in Surface surf)
    {
        if(selected==null||finishes[surf.Part]!=null)return null;
        var p=(surf.P-origin)*invSize;
        float remaining=1;
        for(int i=layers.Length-1;i>=0&&remaining>.001f;i--){
            var px=layers[i].Sample(p,surf.N,surf.Uv);
            if(layers[i]==selected)return px.W*remaining>.005f?new Vector3(px.X,px.Y,px.Z)/px.W:null;
            remaining*=1-px.W;
        }
        return null;
    }
    internal Vector4 SampleLit(in Surface surf,out float light,bool includeFixed=true)
    {
        light=0;
        if(finishes[surf.Part] is {} finish)return finish;
        var p=(surf.P-origin)*invSize;
        Vector4 acc=Vector4.Zero;
        for(int i=layers.Length-1;i>=0&&acc.W<.99999f;i--){
            var px=layers[i].Sample(p,surf.N,surf.Uv);
            if(px.W==0)continue;
            float remaining=1-acc.W;
            light+=remaining*px.W*layers[i].Light(px);
            acc+=px*remaining;
        }
        if(includeFixed&&FixedGlow!=null&&acc.W>0)light=Math.Max(light,acc.W*GlowData.At(FixedGlow,surf.Uv));
        return acc;
    }
    sealed class Ink
    {
        readonly Shape kind;
        readonly Plane plane;
        readonly Sprite? sprite;
        readonly float x,y,asp,w,h,cos,sin,alpha;
        readonly bool flip,readable;
        readonly Vector4 rgb;
        readonly float gain,tolerance;
        readonly Vector3? filter;
        public readonly int Index;
        public Ink(Decal d,float aspect,Sprite? s,int index)
        {
           Index=index;kind=d.Shape;plane=d.Plane;asp=aspect;
           x=(float)d.X/100;y=(float)d.Y/100;
           w=100f/((float)d.Width*aspect);h=100f/(float)d.Height;
           (sin,cos)=MathF.SinCos((float)d.Angle*MathF.PI/180);
           flip=d.Flip;readable=d.Readable;
           alpha=(float)d.Opacity/100;rgb=new(Rgb(d.Color),1);
           sprite=s;
           if(d.Glow is {Enabled:true} glow){
               gain=GlowData.Gain[glow.Level];
               if(glow.Colour!=null){
                   filter=Rgb(glow.Colour);
                   tolerance=glow.Tolerance*.01f;
               }
           }
        }
        public float Light(Vector4 ink)
        {
            if(filter is not {} colour)return gain;
            var diff=Vector3.Abs(new Vector3(ink.X,ink.Y,ink.Z)/ink.W-colour);
            float distance=Math.Max(diff.X,Math.Max(diff.Y,diff.Z));
            // Tolerance is the largest permitted RGB channel difference.
            // Half a byte allows the picked colour to match its own sample.
            return distance<=tolerance+.5f/255?gain:0;
        }
        public Vector4 Sample(Vector3 p,Vector3 n,Vector2 uv)
        {
           float u,v,dot=1;bool mirror=false;
           switch(plane){
              case Plane.Sides: u=p.Y;v=1-p.Z;dot=Math.Abs(n.X);mirror=p.X<.5f&&readable&&kind is Shape.Text or Shape.Image;break;
              case Plane.Right:u=p.Y;v=1-p.Z;dot=n.X;break;
              case Plane.Left: u=1-p.Y;v=1-p.Z;dot=-n.X;break;
              case Plane.Top: u=p.X;v=1-p.Y;dot=n.Z;break;
              case Plane.Hood: u=1-p.X;v=1-p.Z;dot=n.Y;break;
              case Plane.Tail: u=p.X;v=1-p.Z;dot=-n.Y;break;
              case Plane.Wrap: u=p.Y;v=1-p.Z;break;
              default:u=uv.X;v=uv.Y;break;
           }
           if(dot<.095f)return default;
           float dx=(u-x)*asp,dy=v-y;
           float a=(dx*cos+dy*sin)*w,b=(dy*cos-dx*sin)*h;
           if(flip^mirror)a=-a;
           if(Math.Abs(a)>.5f||Math.Abs(b)>.5f)return default;
           var ink=rgb;
           switch(kind){
               case Shape.Oval: if(a*a+b*b>.25f)return default;break;
               case Shape.Ring: if(a*a+b*b is >.25f or <.161f)return default;break;
               case Shape.Star:
                   float angle=MathF.Atan2(a,-b);
                   float sect=MathF.Abs(MathF.IEEERemainder(angle,MathF.Tau/5f));
                   if(MathF.Sqrt(a*a+b*b)*MathF.Cos(sect-1.256637f)>.1545085f)return default;
                   break;
               case Shape.Chevron: if(Math.Abs(a+Math.Abs(b)*1.24f-.31f)>.185f)return default;break;
               case Shape.Image:ink=sprite!.Sample(a+.5f,b+.5f);break;
               case Shape.Text:ink*=sprite!.Sample(a+.5f,b+.5f).W;break;
           }
           return ink*(alpha*Math.Min(1,(dot-.095f)*7f));
        }
    }
}
