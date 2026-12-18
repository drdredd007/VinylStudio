namespace VinylStudio;

// In a top or UV view one decal can appear on opposite sides of the car.
// Keep those projections separate so the frame never crosses the roof.
internal sealed class SelectionBuffer(int width,int height,bool bothSides)
{
    readonly byte[] main=new byte[width*height];
    readonly byte[]? opposite=bothSides?new byte[width*height]:null;
    internal void Sample(int pixel,Artwork art,in Surface surf)
    {
        byte a=art.Coverage(surf,out bool left);
        if(a==0)return;
        var target=left&&opposite!=null?opposite:main;
        target[pixel]=Math.Max(target[pixel],a);
    }
    internal LayerMask[] Build(Vector2 axis,Func<Vector2,Vector2>? orient=null)
    {
        var a=LayerMask.Create(main,width,height,axis,orient);
        var b=opposite==null?null:LayerMask.Create(opposite,width,height,axis,orient);
        if(a==null)return b==null?[]:[b];
        return b==null?[a]:[a,b];
    }
}

// An independent preview surface. It never becomes part of a design or atlas.
internal sealed record LayerMask(BitmapSource Tint,Rect Crop,int Width,int Height,
                                 Vector2 Center,Vector2 Size,Vector2 Axis)
{
    internal static LayerMask? Create(byte[] alpha,int width,int height,Vector2 axis,Func<Vector2,Vector2>? orient)
    {
        int first=alpha.AsSpan().IndexOfAnyExcept((byte)0);
        if(first<0)return null;
        int left=width,top=height,right=-1,bottom=-1;
        var low=new Vector2(float.PositiveInfinity);
        var high=new Vector2(float.NegativeInfinity);
        int last=alpha.AsSpan().LastIndexOfAnyExcept((byte)0);
        int cutoff=Math.Max(1,alpha.Max()/10);
        for(int i=first;i<=last;i++){
            if(alpha[i]<cutoff)continue;
            int y=Math.DivRem(i,width,out int x);
            left=Math.Min(x,left);right=Math.Max(x,right);
            top=Math.Min(y,top);bottom=Math.Max(y,bottom);
        }
        if(right<left)return null;
        if(orient!=null)axis=orient(new Vector2((left+right+1)*.5f,(top+bottom+1)*.5f));
        var normal=new Vector2(-axis.Y,axis.X);
        left=Math.Max(0,left-2);top=Math.Max(0,top-2);
        right=Math.Min(width-1,right+2);bottom=Math.Min(height-1,bottom+2);
        int w=right-left+1,h=bottom-top+1;
        var pixels=new uint[w*h];
        // A two-tone contour stays visible over both bright and black paint.
        for(int y=top;y<=bottom;y++)for(int x=left;x<=right;x++){
            int i=y*width+x,k=(y-top)*w+(x-left);
            bool inside=alpha[i]>=cutoff;
            if(inside){
                var pixel=new Vector2(x+.5f,y+.5f);
                var local=new Vector2(Vector2.Dot(pixel,axis),Vector2.Dot(pixel,normal));
                low=Vector2.Min(low,local);high=Vector2.Max(high,local);
            }
            bool edge=(x>0&&alpha[i-1]>=cutoff)!=inside||(x<width-1&&alpha[i+1]>=cutoff)!=inside||
                      (y>0&&alpha[i-width]>=cutoff)!=inside||(y<height-1&&alpha[i+width]>=cutoff)!=inside;
            pixels[k]=inside?(edge?0xF5DCFF78u:0x58B2FA48u):(edge?0xCE172016u:0u);
        }
        var tint=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
        tint.Freeze();
        var center=(low+high)*.5f;
        return new(tint,new Rect(left,top,w,h),width,height,axis*center.X+normal*center.Y,high-low+Vector2.One,axis);
    }
}

public sealed class SelectionOverlay : FrameworkElement
{
    static SolidColorBrush Paint(byte alpha,byte r,byte g,byte b)
    {
        var brush=new SolidColorBrush(Color.FromArgb(alpha,r,g,b));brush.Freeze();return brush;
    }
    static readonly SolidColorBrush lime=Paint(255,211,250,99),dark=Paint(225,19,27,19);
    static readonly Pen frame=new(Paint(220,211,250,99),1),shadow=new(Paint(150,16,24,17),2.5);
    static readonly Pen corner=new(lime,2),line=new(dark,1.3);
    LayerMask[] masks=[];
    bool atlas;
    EditTool tool;
    internal int Count=>masks.Length;
    internal void Show(LayerMask[] next,bool uv,EditTool mode)
    {
        masks=next;atlas=uv;tool=mode;InvalidateVisual();
    }
    internal static Rect Viewport(double width,double height,bool atlas)
    {
        if(!atlas)return new Rect(0,0,width,height);
        double size=Math.Min(width,height);
        return new Rect((width-size)/2,(height-size)/2,size,size);
    }
    static Point Project(LayerMask mask,Rect view)=>new(
        view.X+mask.Center.X*view.Width/mask.Width,view.Y+mask.Center.Y*view.Height/mask.Height);
    internal Point? Pivot(Point from)
    {
        if(masks.Length==0)return null;
        var view=Viewport(ActualWidth,ActualHeight,atlas);
        var a=Project(masks[0],view);
        if(masks.Length==1)return a;
        var b=Project(masks[1],view);
        return (b-from).LengthSquared<(a-from).LengthSquared?b:a;
    }
    protected override void OnRender(DrawingContext dc)
    {
        if(tool==EditTool.Pointer)return;
        var view=Viewport(ActualWidth,ActualHeight,atlas);
        foreach(var mask in masks)DrawMask(dc,mask,view);
    }
    void DrawMask(DrawingContext dc,LayerMask mask,Rect view)
    {
        var center=Project(mask,view);
        double sx=view.Width/mask.Width,sy=view.Height/mask.Height;
        var crop=mask.Crop;
        dc.DrawImage(mask.Tint,new Rect(view.X+crop.X*sx,view.Y+crop.Y*sy,crop.Width*sx,crop.Height*sy));
        dc.PushTransform(new TranslateTransform(center.X,center.Y));
        dc.PushTransform(new RotateTransform(Math.Atan2(mask.Axis.Y*sy,mask.Axis.X*sx)*180/Math.PI));
        double w=Math.Max(10,mask.Size.X*sx*.5+6),h=Math.Max(10,mask.Size.Y*sy*.5+6);
        var box=new Rect(-w,-h,2*w,2*h);
        dc.DrawRectangle(null,shadow,box);
        dc.DrawRectangle(null,frame,box);
        for(int i=-1;i<=1;i+=2)for(int j=-1;j<=1;j+=2){
            var p=new Point(w*i,h*j);
            if(tool==EditTool.Scale)dc.DrawRoundedRectangle(lime,line,new Rect(p.X-3.5,p.Y-3.5,7,7),1.5,1.5);
            else{
               dc.DrawLine(corner,new Point(p.X-i*6,p.Y),p);
               dc.DrawLine(corner,p,new Point(p.X,p.Y-j*6));
            }
        }
        if(tool==EditTool.Rotate){
            var handle=new Point(0,-h-18);
            dc.DrawLine(shadow,new Point(0,-h),handle);
            dc.DrawLine(frame,new Point(0,-h),handle);
            dc.DrawEllipse(lime,line,handle,4.5,4.5);
            dc.DrawEllipse(dark,frame,new Point(),3,3);
        }
        dc.Pop();dc.Pop();
    }
}
