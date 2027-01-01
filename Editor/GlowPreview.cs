namespace VinylStudio;

internal enum Lighting { Day, Night, GlowOnly }

internal static class GlowPreview
{
    // The paint is premultiplied. Remove coverage before converting the ink
    // colour to approximate linear light and put coverage back exactly once.
    internal static Vector3 Emission(Vector4 paint,float light)
    {
        if(paint.W<7.5f/255||light<=0)return default;
        var source=new Vector3(paint.X,paint.Y,paint.Z)/paint.W;
        float gain=GlowData.Gain[GlowData.Level(light/paint.W)];
        return source*source*(1.19f*gain*paint.W);
    }
    internal static readonly Vector3 Ambient=new(.16f,.19f,.26f);
    internal static uint Darken(uint pixel)
    {
        if(pixel>>24<255)return pixel;
        return 0xff000000|((uint)((pixel>>16&255)*.16f)<<16)|((uint)((pixel>>8&255)*.19f)<<8)|(uint)((pixel&255)*.26f);
    }

    // Optical spill is preview-only. Work at quarter resolution and avoid
    // allocating a full-resolution HDR image on every live mouse movement.
    internal sealed class Bloom(int width,int height)
    {
        readonly int w=(width+3)/4,h=(height+3)/4;
        readonly Vector3[] source=new Vector3[((width+3)/4)*((height+3)/4)];
        internal void Add(int i,Vector3 light)
        {
            source[i/width/4*w+i%width/4]+=Vector3.Min(light,new Vector3(2f))/16f;
        }
        Vector3[] Blur(int r)
        {
            var temp=new Vector3[source.Length];
            var dst=new Vector3[source.Length];
            var weight=1f/(2*r+1);
            for(int y=0;y<h;y++){
                var sum=Vector3.Zero;
                for(int x=-r;x<w;x++){
                    if(x+r<w)sum+=source[y*w+x+r];
                    if(x>r)sum-=source[y*w+x-r-1];
                    if(x>=0)temp[y*w+x]=sum*weight;
                }
            }
            for(int x=0;x<w;x++){
                var sum=Vector3.Zero;
                for(int y=-r;y<h;y++){
                    if(y+r<h)sum+=temp[(y+r)*w+x];
                    if(y>r)sum-=temp[(y-r-1)*w+x];
                    if(y>=0)dst[y*w+x]=sum*weight;
                }
            }
            return dst;
        }
        internal void Apply(uint[] result)
        {
            var a=Blur(1);var b=Blur(Math.Clamp(width/235,3,9));
            for(int i=0;i<a.Length;i++)a[i]=Vector3.Max(Vector3.Zero,a[i]*.09f+b[i]*.03f);
            Parallel.For(0,h,new ParallelOptions{MaxDegreeOfParallelism=6},row=>{
                for(int y=row*4;y<Math.Min(height,row*4+4);y++){
                    float v=Math.Clamp((y-1.5f)*.25f,0,h-1);int j=(int)v*w,k=Math.Min(j+w,(h-1)*w);
                    for(int x=0;x<width;x++){
                        float u=Math.Clamp((x-1.5f)*.25f,0,w-1);int l=(int)u,r=Math.Min(l+1,w-1);
                        var energy=Vector3.Lerp(Vector3.Lerp(a[j+l],a[j+r],u-l),Vector3.Lerp(a[k+l],a[k+r],u-l),v-(int)v);
                        if(energy.LengthSquared()<1e-10f)continue;
                        int pos=y*width+x;
                        uint p=result[pos];
                        var baseColour=new Vector3(p>>16&255,p>>8&255,p&255);
                        var spill=Vector3.SquareRoot(energy)*210;
                        // Bgra32 uses straight alpha. A faint halo must not
                        // turn the transparent background into a black rim.
                        float alpha=(p>>24)/255f;
                        float opacity=Math.Min(1,Math.Max(spill.X,Math.Max(spill.Y,spill.Z))/255);
                        float combined=alpha+(1-alpha)*opacity;
                        var rgb=Vector3.Min(new Vector3(255),(baseColour*alpha+spill)/combined);
                        result[pos]=((uint)(combined*255+.5f)<<24)|((uint)rgb.X<<16)|((uint)rgb.Y<<8)|(uint)rgb.Z;
                    }
                }
            });
        }
    }

    internal static void AtlasView(uint[] pixels,byte[] mask,Lighting mode)
    {
        for(int i=0;i<pixels.Length;i++){
            uint p=pixels[i];
            if(p==0)continue;
            var colour=new Vector3(p>>16&255,p>>8&255,p&255)/255;
            float alpha=(p>>24)/255f;
            var value=colour*MathF.Sqrt(GlowData.Gain[mask[i]]*alpha*1.19f);
            if(mode==Lighting.Night)value+=colour*Ambient*alpha;
            pixels[i]=Scene.Color(value);
        }
    }
}
