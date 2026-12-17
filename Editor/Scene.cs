namespace VinylStudio;
public readonly record struct Camera(float Yaw=26,float Pitch=15,float Zoom=1,float PanX=0,float PanY=0);
public sealed class Scene
{
    readonly record struct Pixel(Surface Hit,Vector3 Add,float Key);
    readonly int width,height;
    readonly uint[] fixedPixels;
    readonly Pixel[] body;
    readonly int[] painted;
    public readonly Camera View;
    public readonly float Scale;
    public readonly Vector3 Right,Up;
    public int Width=>width;
    public int Height=>height;
    static float Saturate(float n)=>Math.Clamp(n,0,1);
    static float Smooth(float a,float b,float n){
       float p=Saturate((n-a)/(b-a));return p*p*(3-2*p);
    }
    static uint Color(Vector3 v)
    {
       var bright=Vector3.Max(v-new Vector3(.85f),Vector3.Zero);
       v-=bright*bright/(bright+new Vector3(.155f));
       var rgb=Vector3.Clamp(v,Vector3.Zero,Vector3.One)*255+new Vector3(.5f);
       return 0xFF000000|((uint)rgb.X<<16)|((uint)rgb.Y<<8)|(uint)rgb.Z;
    }
    static readonly Vector3 cool=new(.84f,.926f,1f),warm=new(1f,.96f,.86f);
    public Scene(Vehicle car,int w,int h,Camera view)
    {
       width=w;height=h;View=view;
       float yaw=view.Yaw*(MathF.PI/180),pitch=view.Pitch*(MathF.PI/180);
       var eye=new Vector3(MathF.Cos(yaw)*MathF.Cos(pitch),MathF.Sin(yaw)*MathF.Cos(pitch),MathF.Sin(pitch));
       Right=new(-MathF.Sin(yaw),MathF.Cos(yaw),0);
       Up=Vector3.Cross(eye,Right);
       var center=car.Min+car.Size*.5f;
       center.Z=(car.Min.Z+car.Size.Z+car.Ground)/2;
       int count=car.Vertices.Length;
       var screen=new Vector2[count];var depths=new float[count];float left=0,right=0,top=0,bottom=0;
       for(int i=0;i<count;i++){
          var pos=car.Vertices[i].P-center;
          float x=Vector3.Dot(pos,Right),y=-Vector3.Dot(pos,Up);
          screen[i]=new Vector2(x,y);depths[i]=Vector3.Dot(pos,eye);
          if(pos.LengthSquared()>car.Size.LengthSquared()*.75f)continue;
          left=MathF.Min(left,x);right=MathF.Max(right,x);top=MathF.Min(top,y);bottom=MathF.Max(bottom,y);
       }
       Scale=Math.Min(w*.906f/Math.Max(.1f,right-left),h*.81f/Math.Max(.1f,bottom-top))*view.Zoom;
       var mid=new Vector2(w*(.5f+view.PanX),h*(.496f+view.PanY))-new Vector2(left+right,top+bottom)*(.5f*Scale);
       for(int i=0;i<count;i++)screen[i]=screen[i]*Scale+mid;
       int length=w*h;var z=new float[length];Array.Fill(z,float.NegativeInfinity);
       var indices=new int[length];var weights=new Vector2[length];
       for(int i=0;i<car.Faces.Length;i++){
           var f=car.Faces[i];var t=new Tri(screen[f.A],screen[f.B],screen[f.C],w,h);
           float d=depths[f.A],du=depths[f.B]-d,dv=depths[f.C]-d;
           for(int y=t.Top;y<=t.Bottom;y++)for(int x=t.Left;x<=t.Right;x++){
              if(!t.Inside(x+.5f,y+.5f,out var u,out var v))continue;
              float dep=d+u*du+v*dv;
              int k=x+y*w;if(dep<=z[k])continue;
              z[k]=dep;indices[k]=i+1;weights[k]=new(u,v);
           }
       }
       fixedPixels=new uint[length];
       var offsets=new int[length];int bodySize=0;
       for(int k=0;k<length;k++)if(indices[k]!=0 && car.Faces[indices[k]-1].Kind==1)offsets[k]=++bodySize;
       painted=new int[bodySize];body=new Pixel[bodySize];
       float groundY=mid.Y-(car.Ground-center.Z)*Up.Z*Scale;
       float rangeX=Scale*(right-left)*.54f,rangeY=Scale*Math.Max(.12f,(MathF.Abs(eye.X)*car.Size.X+MathF.Abs(eye.Y)*car.Size.Y)*MathF.Sin(pitch)*.52f+.095f);
       Parallel.For(0,h,new ParallelOptions{MaxDegreeOfParallelism=8},y=>{
          for(int x=0;x<w;x++){
             int k=x+w*y;
             if(indices[k]==0){
                float sx=(x-mid.X)/rangeX,sy=(y-groundY)/rangeY;
                float falloff=sx*sx*1.14f+sy*sy;
                if(falloff<2.8f){
                    float sh=.52f*(1-Smooth(.19f,1.13f,falloff))+.20f*(1-Smooth(.20f,2.20f,falloff));
                    fixedPixels[k]=(uint)(sh*255)<<24;
                }
                continue;
             }
             var f=car.Faces[indices[k]-1];
             var uv=weights[k];var surf=car.Interpolate(f,uv.X,uv.Y);
             var n=surf.N;
             if(Vector3.Dot(n,eye)<0)n=-n;
             float facing=Saturate(Vector3.Dot(n,eye));
             var r=2*facing*n-eye;
             float ground=Saturate((surf.P.Z-car.Ground)/Math.Max(.2f,car.Size.Z));
             float edge=(1-facing)*(1-facing);
             float sky=Smooth(-.3f,.95f,r.Z);
             var light=warm*(.67f*Smooth(.55f,.65f,r.Z)*(1-Smooth(.73f,.80f,r.Z))*(.2f+.8f*Smooth(-.65f,.4f,r.Y)))
                       +cool*(.36f*Smooth(.08f,.095f,r.Z)*(1-Smooth(.102f,.136f,r.Z))*(.5f+.5f*r.X))
                       +cool*(.84f*MathF.Pow(Saturate(Vector3.Dot(r,new Vector3(-.69f,.28f,.662f))),72))
                       +warm*(.64f*MathF.Pow(Saturate(Vector3.Dot(r,new Vector3(.46f,-.79f,.40f))),78));
             float occlusion=Smooth(0,.27f,ground)*.35f+.65f;
             float key=occlusion*(.66f+.18f*n.Z+.07f*n.Y+.07f*n.X+.11f*sky+.07f*Smooth(.01f,.06f,r.Z));
             var gloss=occlusion*(light+cool*(.02f+.13f*edge+.055f*sky));
             if(f.Kind==1){
                int j=offsets[k]-1;painted[j]=k;body[j]=new(surf,gloss,key);
             }else{
                var rgb=f.Kind switch{
                   2=>new Vector3(.026f,.049f,.077f)+cool*(.135f*sky+.12f*edge+.07f*ground)+gloss*.43f,
                   3=>new Vector3(.07f,.08f,.093f)*(.64f+.5f*ground)+gloss*.32f,
                   4=>new Vector3(.065f,.074f,.086f)*(.59f+.6f*ground)+gloss*.16f,
                   5=>cool*(.40f+.33f*n.Z+.1f*n.X)+gloss,
                   6=>new Vector3(.062f,.072f,.083f)+gloss*.15f,
                   _=>new Vector3(.062f,.074f,.085f)*key+gloss*.43f
                };
                if(f.Kind==0&&surf.P.Y>car.Min.Y+car.Size.Y*.87f&&ground is >.39f and <.85f&&Math.Abs(surf.P.X-car.Min.X-car.Size.X*.5f)>car.Size.X*.27f)
                    rgb+=cool*(.29f+.3f*sky+.13f*n.Y)*Smooth(.25f,.75f,n.Y);
                if(f.Kind==0&&surf.P.Y<car.Min.Y+car.Size.Y*.048f&&ground is >.30f and <.58f)
                    rgb+=new Vector3(.38f,.016f,.01f)*Math.Abs(n.Y);
                fixedPixels[k]=Color(rgb);
             }
          }
       });
    }
    public BitmapSource Draw(Artwork art)
    {
       var result=(uint[])fixedPixels.Clone();
       Parallel.For(0,(body.Length+2047)/2048,new ParallelOptions{MaxDegreeOfParallelism=8},band=>{
          for(int i=band*2048;i<Math.Min(body.Length,band*2048+2048);i++){
             ref readonly var b=ref body[i];
             var p=art.Sample(b.Hit);
             var rgb=art.Base*(1-p.W)+new Vector3(p.X,p.Y,p.Z);
             result[painted[i]]=Color(rgb*b.Key+b.Add);
          }
       });
       var img=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,result,width*4);
       img.Freeze();return img;
    }
    public Vector2 Move(Plane plane,Vehicle car,float dx,float dy)
    {
       if(plane==Plane.Atlas)return new(dx/width,dy/height);
       var (u,v)=plane switch {
          Plane.Left=>(-Vector3.UnitY,-Vector3.UnitZ),
          Plane.Top=>(Vector3.UnitX,-Vector3.UnitY),
          Plane.Tail=>(Vector3.UnitX,-Vector3.UnitZ),
          Plane.Hood=>(-Vector3.UnitX,-Vector3.UnitZ),
          _=>(Vector3.UnitY,-Vector3.UnitZ)
       };
       float a=Vector3.Dot(Right,u),b=Vector3.Dot(Right,v),c=-Vector3.Dot(Up,u),d=-Vector3.Dot(Up,v);
       float det=a*d-b*c;
       Vector2 delta=MathF.Abs(det)>.23f
          ?new Vector2(d*dx-b*dy,a*dy-c*dx)/det
          :new Vector2(a*dx+c*dy,b*dx+d*dy);
       return delta/(new Vector2((u*car.Size).Length(),(v*car.Size).Length())*Scale);
    }
}
