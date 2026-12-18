namespace VinylStudio;

// FitPitch is captured only when framing the vehicle. Orbiting never changes
// the lens, distance to the pivot or the position of that pivot on screen.
public readonly record struct Camera(float Yaw=26,float Pitch=15,float Zoom=1,float PanX=0,float PanY=0,
                                     bool Perspective=true,float FitPitch=15)
{
    internal static Camera Flat(float yaw,float pitch)=>new(yaw,pitch,1,Perspective:false,FitPitch:pitch);
    internal Camera Orbit(float dx,float dy)=>this with {
        Yaw=MathF.IEEERemainder(Yaw-dx*.46f,360), Pitch=Math.Clamp(Pitch+dy*.43f,-16,90),Perspective=true
    };
    internal Camera Frame()=>this with {Zoom=1,PanX=0,PanY=0,FitPitch=Pitch};
}

internal sealed class Projection
{
    internal readonly Vector3 Target,Eye,Right,Up;
    internal readonly Vector2 Pivot;
    internal readonly float Scale,InverseDistance;
    internal Projection(Camera view,Vector3 min,Vector3 size,float ground,Surface[] vertices,int w,int h,float inset)
    {
        float yaw=view.Yaw*(MathF.PI/180),pitch=view.Pitch*(MathF.PI/180);
        Eye=new(MathF.Cos(yaw)*MathF.Cos(pitch),MathF.Sin(yaw)*MathF.Cos(pitch),MathF.Sin(pitch));
        Right=new(-MathF.Sin(yaw),MathF.Cos(yaw),0);
        Up=Vector3.Cross(Eye,Right);
        Target=min+size*.5f;
        Pivot=new Vector2(w*(.5f+view.PanX)+inset*.5f,h*(.496f+view.PanY));
        if(view.Perspective){
            float bottom=Math.Min(min.Z,ground),halfHeight=(min.Z+size.Z-bottom)*.5f;
            Target=Target with {Z=bottom+halfHeight};
            // Enclose a full turn, including the bonnet and tail at oblique angles.
            float radius=Math.Max(.05f,new Vector2(size.X,size.Y).Length()*.5f);
            float distance=3.55f*Math.Max(radius,halfHeight);
            InverseDistance=1/distance;
            var (sin,cos)=MathF.SinCos(MathF.Abs(view.FitPitch)*MathF.PI/180);
            float halfWidth=radius/MathF.Sqrt(1-radius*radius/(distance*distance));
            float vertical=radius*sin+halfHeight*cos;
            Scale=view.Zoom*Math.Min(.456f*(w-inset)/halfWidth,.398f*h/Math.Max(.05f,vertical));
        }else{
            // The orthographic presets retain exact parallel axes for alignment.
            float left=0,right=0,top=0,bottom=0;
            foreach(ref readonly var vertex in vertices.AsSpan()){
                var p=vertex.P-Target;
                if(p.LengthSquared()>size.LengthSquared()*.75f)continue;
                var q=ScreenAxes(p);
                left=MathF.Min(left,q.X);right=MathF.Max(right,q.X);
                top=MathF.Min(top,q.Y);bottom=MathF.Max(bottom,q.Y);
            }
            Scale=view.Zoom*Math.Min((w-inset)*.906f/Math.Max(.1f,right-left),h*.81f/Math.Max(.1f,bottom-top));
            Pivot-=new Vector2(left+right,top+bottom)*(.5f*Scale);
        }
    }

    Vector2 ScreenAxes(Vector3 p)=>new(Vector3.Dot(p,Right),-Vector3.Dot(p,Up));
    // Return projected depth z/w. It is linear on the rasterized triangle and
    // remains ordered even where separate panels overlap.
    internal Vector2 Project(Vector3 point,out float depth)
    {
        var p=point-Target;
        float z=Vector3.Dot(p,Eye),w=1-z*InverseDistance;
        if(w<=.01f){depth=float.NegativeInfinity;return default;}
        depth=z/w;
        return Pivot+ScreenAxes(p)*(Scale/w);
    }
    internal Vector3 ToCamera(Vector3 point)=>InverseDistance==0?Eye:
        Vector3.Normalize(Eye-(point-Target)*InverseDistance);
    internal Vector2 Weights(float u,float v,float depth,float depthB,float depthC)
    {
        if(InverseDistance==0)return new(u,v);
        // 1/w = 1 + (z/w)/distance. Interpolate position, UV and normal in
        // object space using the same correction that is used for picking.
        return new Vector2(u*(1+depthB*InverseDistance),v*(1+depthC*InverseDistance))/(1+depth*InverseDistance);
    }
    internal (Vector2 a,Vector2 b) Basis(Vector3 u,Vector3 v,Vector3 anchor,Vector2 delta)
    {
        var p=anchor-Target;
        float factor=1/(1-Vector3.Dot(p,Eye)*InverseDistance);
        var end=ScreenAxes(p)*factor+delta/Scale;
        Vector2 Axis(Vector3 axis)=>(ScreenAxes(axis)+end*(Vector3.Dot(axis,Eye)*InverseDistance))*factor;
        return (Axis(u),Axis(v));
    }
}
