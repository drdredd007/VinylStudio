namespace VinylStudio;
public readonly record struct Face(int A,int B,int C,byte Kind,byte Part=0);
public sealed class Vehicle
{
    public readonly Surface[] Vertices;
    public readonly Face[] Faces;
    public readonly Vector3 Min,Size;
    public readonly Vector3[] Wheels;
    public readonly float Ground;
    public float Aspect(Plane plane)=>plane switch {
       Plane.Top=>Size.X/Size.Y,Plane.Tail or Plane.Hood=>Size.X/Size.Z,Plane.Atlas=>1,_=>Size.Y/Size.Z
    };
    public Vehicle(byte[] data,bool attachment=false)
    {
        using var s=new MemoryStream(data,false);
        using var b=new BinaryReader(s);
        if(b.ReadInt32()!=0x33484556)throw new InvalidDataException(T("Не удалось прочитать модель.","Could not read the vehicle model."));
        Vector3 V()=>new(b.ReadSingle(),b.ReadSingle(),b.ReadSingle());
        int Count(int max){int n=b.ReadInt32();if(n<0||n>max)throw new InvalidDataException(T("Геометрия повреждена.","Damaged geometry."));return n;}
        Wheels=new Vector3[Count(32)];
        for(int i=0;i<Wheels.Length;i++)Wheels[i]=V();
        int nv=Count(1200000),nt=Count(1800000);
        List<Surface> verts=new(nv+Wheels.Length*2000);
        List<Face> faces=new(nt+Wheels.Length*3000);
        var min=new Vector3(10000);var max=-min;
        while(verts.Count<nv){
           int first=verts.Count,m=Count(nv-first),f=Count(nt-faces.Count);
           if(m==0)throw new InvalidDataException(T("Нет вершин.","No vertices."));
           for(int i=0;i<m;i++){
              var p=V();var n=V();var uv=new Vector2(b.ReadSingle(),b.ReadSingle());
              b.ReadByte();
              verts.Add(new(p,n,uv));
           }
           for(int i=0;i<f;i++){
              int a=first+Count(m-1),q=first+Count(m-1),c=first+Count(m-1);
              byte k=b.ReadByte();faces.Add(new(a,q,c,k));
              if(k==1||attachment){
                 var p1=verts[a].P;var p2=verts[q].P;var p3=verts[c].P;
                 min=Vector3.Min(min,Vector3.Min(p1,Vector3.Min(p2,p3)));
                 max=Vector3.Max(max,Vector3.Max(p1,Vector3.Max(p2,p3)));
              }
           }
        }
        if(faces.Count!=nt||s.Position!=s.Length||min.X>max.X||min.Y>max.Y||min.Z>max.Z||
           (!attachment&&(min.X==max.X||min.Y==max.Y||min.Z==max.Z))||attachment&&Wheels.Length!=0)
            throw new InvalidDataException(T("Нет окрашиваемых деталей.","No paintable parts."));
        Min=min;Size=Vector3.Max(max-min,new(.02f));
        float r=Math.Clamp(Size.X*.18f,.255f,.485f);
        if(Wheels.Length==2)r=.312f;
        Ground=Wheels.Length==0?Min.Z-.04f:Wheels.Min(w=>w.Z)-r;
        // Wheels are separate tuning parts. These guides are preview-only.
        foreach(var center in Wheels){
           float sign=center.X<0?-1:1;
           float depth=Wheels.Length==2?.077f:Math.Clamp(Size.X*.064f,.085f,.155f);
           Vector3 Ax(float a)=>new(0,MathF.Cos(a),MathF.Sin(a));
           Vector3 Point(float u,float v,float a)=>center+new Vector3(u*depth*sign,0,0)+Ax(a)*(v*r);
           void Quad(Vector3 a,Vector3 q,Vector3 c,Vector3 d,Vector3 n1,Vector3 n2,byte tag){
              int i=verts.Count;
              verts.Add(new(a,n1,default));verts.Add(new(q,n2,default));verts.Add(new(c,n2,default));verts.Add(new(d,n1,default));
              faces.Add(new(i,i+1,i+2,tag));faces.Add(new(i,i+2,i+3,tag));
           }
           Vector3 axis=Vector3.UnitX*sign;
           const int steps=64;
           for(int i=0;i<steps;i++){
              float a=i*MathF.Tau/steps,e=(i+1)*MathF.Tau/steps;
              void Ring(float x1,float y1,float x2,float y2,byte kind){
                  var n1=Vector3.Normalize(Ax(a)*((x2-x1)*depth)+axis*((y1-y2)*r));
                  var n2=Vector3.Normalize(Ax(e)*((x2-x1)*depth)+axis*((y1-y2)*r));
                  Quad(Point(x1,y1,a),Point(x1,y1,e),Point(x2,y2,e),Point(x2,y2,a),n1,n2,kind);
              }
              Ring(-1,.001f,-1,.91f,4); Ring(-1,.91f,-.79f,1,4);Ring(-.79f,1,.75f,1,4);
              Ring(.75f,1,.95f,.97f,4);Ring(.95f,.97f,1,.89f,4);Ring(1,.89f,1,.716f,4);
              Ring(1,.716f,1.02f,.68f,5);Ring(1.02f,.68f,.84f,.648f,5);Ring(.84f,.648f,.6f,.63f,6);
              Ring(.6f,.63f,.6f,.01f,6);Ring(1,.225f,1.06f,.15f,5);Ring(1.06f,.15f,1.06f,0,4);
           }
           for(int j=0;j<7;j++){
               float a=j*MathF.Tau/7;
               Quad(Point(.97f,.18f,a-.29f),Point(.97f,.18f,a+.29f),Point(.86f,.672f,a+.09f),Point(.86f,.672f,a-.08f),
                 Vector3.Normalize(axis+Ax(a-1)*.52f),Vector3.Normalize(axis+Ax(a+1)*.5f),5);
           }
        }
        Vertices=verts.ToArray();Faces=faces.ToArray();
    }
    // Keep projection bounds anchored to the body when tuning parts extend it.
    // Kind 7 is painted in the viewport without ever occupying body UV space.
    internal Vehicle(Vehicle body,(Vehicle? Mesh,bool Atlas)[] parts)
    {
        Min=body.Min;Size=body.Size;Wheels=body.Wheels;Ground=body.Ground;
        int nv=body.Vertices.Length+parts.Sum(p=>p.Mesh?.Vertices.Length??0);
        int nf=body.Faces.Length+parts.Sum(p=>p.Mesh?.Faces.Length??0);
        if(nv>2400000||nf>3600000||parts.Length>24)
            throw new InvalidDataException(T("Слишком много деталей для предпросмотра.","Too many parts to preview."));
        Vertices=new Surface[nv];Faces=new Face[nf];
        body.Vertices.CopyTo(Vertices,0);body.Faces.CopyTo(Faces,0);
        int start=body.Vertices.Length,cursor=body.Faces.Length;
        for(int i=0;i<parts.Length;i++){
            if(parts[i].Mesh is not {} mesh)continue;
            mesh.Vertices.CopyTo(Vertices,start);
            foreach(var f in mesh.Faces){
                bool maps=parts[i].Atlas&&f.Kind==1;
                byte kind=f.Kind is 1 or 7?(byte)(maps?1:7):f.Kind;
                Faces[cursor++]=new(f.A+start,f.B+start,f.C+start,kind,(byte)(i+1));
            }
            start+=mesh.Vertices.Length;
        }
    }
    public Surface Interpolate(Face face,float u,float v)
    {
        ref readonly var a=ref Vertices[face.A];ref readonly var b=ref Vertices[face.B];ref readonly var c=ref Vertices[face.C];
        float w=1-u-v;
        Vector3 n=w*a.N+u*b.N+v*c.N;
        if(n.LengthSquared()>0.00001f)n=Vector3.Normalize(n);
        return new(w*a.P+u*b.P+v*c.P,n,w*a.Uv+u*b.Uv+v*c.Uv,face.Part);
    }
}
public readonly struct Tri
{
    public readonly int Left,Right,Top,Bottom;
    readonly float ox,oy,ux,uy,vx,vy;
    public Tri(Vector2 a,Vector2 b,Vector2 c,int w,int h)
    {
        Vector2 min=Vector2.Min(a,Vector2.Min(b,c)),max=Vector2.Max(a,Vector2.Max(b,c));
        Left=Math.Max((int)MathF.Floor(min.X),0);Top=Math.Max((int)MathF.Floor(min.Y),0);
        Right=Math.Min((int)MathF.Ceiling(max.X),w-1);Bottom=Math.Min((int)MathF.Ceiling(max.Y),h-1);
        b-=a;c-=a;float det=b.X*c.Y-c.X*b.Y;
        if(Math.Abs(det)<.00001f){Right=-1;return;}
        ox=a.X;oy=a.Y;ux=c.Y/det;uy=-c.X/det;vx=-b.Y/det;vy=b.X/det;
    }
    public bool Inside(float x,float y,out float u,out float v)
    {
        x-=ox;y-=oy;u=x*ux+y*uy;v=x*vx+y*vy;return u>=-.00001f&&v>=-.00001f&&u+v<=1.00001f;
    }
}
public static class Atlas
{
   public const int Dimension=2048;
   public static byte[] Encode(int w,int h,uint[] pixels)
   {
       var bm=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);
       bm.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bm));
       using MemoryStream data=new();encoder.Save(data);return data.ToArray();
   }
   static uint Pack(Vector4 v){
       if(v.W<.0019f)return 0;
       var rgb=Vector4.Clamp(v/v.W,Vector4.Zero,Vector4.One)*255+new Vector4(.5f);
       return ((uint)Math.Clamp((int)(v.W*255+.5f),0,255)<<24)|((uint)rgb.X<<16)|((uint)rgb.Y<<8)|(uint)rgb.Z;
   }
   internal static int Pick(Vehicle car,Artwork art,Vector2 uv)=>
       SurfaceAt(car,uv) is {} surf?art.Pick(surf):-1;
   internal static Surface? SurfaceAt(Vehicle car,Vector2 uv)
   {
       if(uv.X<0||uv.X>=1||uv.Y<0||uv.Y>=1)return null;
       foreach(var f in car.Faces){
           if(f.Kind!=1)continue;
           var t=new Tri(car.Vertices[f.A].Uv*Dimension,car.Vertices[f.B].Uv*Dimension,car.Vertices[f.C].Uv*Dimension,Dimension,Dimension);
           if(t.Right>=t.Left&&t.Bottom>=t.Top&&t.Inside(uv.X*Dimension,uv.Y*Dimension,out var u,out var v))
               return car.Interpolate(f,u,v);
       }
       return null;
   }
   public static uint[] Bake(Vehicle car,Artwork art,int n=Dimension,bool template=false)=>Bake(car,art,n,template,null);
   internal static uint[] Bake(Vehicle car,Artwork art,int n,bool template,SelectionBuffer? coverage,byte[]? glow=null)
   {
       var pixels=new uint[n*n];var used=new byte[n*n];
       const int ss=2;
       // Disjoint horizontal tiles avoid races even where multiple UV shells meet.
       int bands=24;
       var faces=new List<(Face f,Tri t)>[bands];
       for(int i=0;i<bands;i++)faces[i]=[];
       foreach(var f in car.Faces){
           if(f.Kind!=1)continue;
           var t=new Tri(car.Vertices[f.A].Uv*n,car.Vertices[f.B].Uv*n,car.Vertices[f.C].Uv*n,n,n);
           if(t.Right<t.Left||t.Bottom<t.Top)continue;
           for(int i=t.Top*bands/n;i<=Math.Min(bands-1,t.Bottom*bands/n);i++)faces[i].Add((f,t));
       }
       Parallel.For(0,bands,new ParallelOptions {MaxDegreeOfParallelism=Math.Min(Environment.ProcessorCount,8)},i=>{
          int start=(i*n+bands-1)/bands,end=((i+1)*n+bands-1)/bands;
          var acc=new Vector4[(end-start)*n];
           var energy=glow==null?null:new float[acc.Length];
          foreach(var (f,t) in faces[i]){
             for(int y=Math.Max(t.Top,start);y<=Math.Min(t.Bottom,end-1);y++)for(int x=t.Left;x<=t.Right;x++){
                int k=y*n+x;
                if(used[k]==15)continue;
                for(int j=0;j<ss*ss;j++){
                    int bit=1<<j;if((used[k]&bit)!=0)continue;
                    if(!t.Inside(x+.25f+.5f*(j%2),y+.25f+.5f*(j/2),out var u,out var v))continue;
                    used[k]|=(byte)bit;
                    var surf=car.Interpolate(f,u,v);
                    coverage?.Sample(k,art,surf);
                    int at=k-start*n;
                    if(energy!=null){
                        // Merge an exact-resolution fixed mask once, after UV padding.
                        acc[at]+=art.SampleLit(surf,out var light,n!=Dimension);
                        energy[at]+=light;
                    }else acc[at]+=template?new Vector4((surf.N+Vector3.One)*.39f+.1f*Vector3.One,1):art.Sample(surf);
                }
             }
          }
          for(int k=start*n;k<end*n;k++)if(used[k]!=0){
              var sum=acc[k-start*n];
              pixels[k]=Pack(sum/BitOperations.PopCount((uint)used[k]));
              if(glow!=null&&sum.W>0)glow[k]=GlowData.Level(energy![k-start*n]/sum.W);
          }
       });
       if(template)return pixels;
       var frontier=new List<int>();
       for(int j=n;j<n*(n-1);j++)if(used[j]!=0&&(used[j-1]==0||used[j+1]==0||used[j-n]==0||used[j+n]==0))frontier.Add(j);
       // Edge padding goes outside charts only; no paint is added inside a clear panel.
       for(int round=0;round<n/180;round++){
          List<int> next=[];
          foreach(var k in frontier){
            void Try(int j){
              if(j<0||j>=n*n||Math.Abs(k%n-j%n)>1||used[j]!=0)return;
              pixels[j]=pixels[k];if(glow!=null)glow[j]=glow[k];used[j]=1;next.Add(j);
            }
            Try(k-1);Try(k+1);Try(k-n);Try(k+n);
          }
          frontier=next;
       }
       pixels[0]=pixels[n-1]=pixels[n*(n-1)]=pixels[n*n-1]=0;
       if(glow!=null){
           for(int i=0;i<pixels.Length;i++){
                if(pixels[i]>>24<8)glow[i]=0;
               else if(n==Dimension&&art.FixedGlow!=null)glow[i]=Math.Max(glow[i],art.FixedGlow[i]);
           }
       }
       return pixels;
   }
   internal static (byte[] Png,byte[]? Glow) ForMod(Vehicle car,Artwork art,bool materialOnly=false)
   {
       if(!art.HasGlow)return (Png(car,art,materialOnly:materialOnly),null);
       var mask=new byte[GlowData.Size];
       var px=Bake(car,art,Dimension,false,null,mask);
       if(!mask.AsSpan().ContainsAnyExcept((byte)0))
           throw new InvalidOperationException(T("Свечение не попало на видимый рисунок. Проверь слой и допуск цвета или выключи свечение.","Glow missed the visible artwork. Check the layer and colour tolerance or turn glow off."));
       return (Encode(Dimension,Dimension,px),mask);
   }
   public static byte[] Png(Vehicle car,Artwork art,bool template=false,bool materialOnly=false){
       var px=Bake(car,art,Dimension,template);
       if(!materialOnly&&!px.Any(x=>x>>24>8))throw new InvalidOperationException(T("На кузове нет видимого рисунка. Проверь сторону и положение слоёв.","No visible artwork on the body. Check layer position and projection."));
       return Encode(Dimension,Dimension,px);
   }
}
