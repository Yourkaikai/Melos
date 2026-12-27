// Formula reference / static fallback for the MIT GradFlow shader adaptations. See Resources/Shaders/GradFlow-LICENSE.txt.
using System.Buffers;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

internal static class GradFlowReferenceRenderer
{
    internal static (int Width, int Height) FitSize(int width, int height)
    {
        var scale = Math.Max(1d, Math.Max(width / 1600d, height / 1000d));
        return (Math.Max(1, (int)Math.Round(width / scale)), Math.Max(1, (int)Math.Round(height / scale)));
    }

    internal static BitmapSource Render(PlayerVisualTheme theme, GradFlowEffect shader, int width, int height, double time)
    {
        (width, height) = FitSize(width, height);
        int stride = width * 4;
        int byteCount = stride * height;
        var bytes = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            static Vector3 Vec(Point3D p) => new((float)p.X,(float)p.Y,(float)p.Z);
            var c1=Vec(shader.Color1); var c2=Vec(shader.Color2); var c3=Vec(shader.Color3);
            bool capsule=shader.Layout.Z>.5;
            float aspect=(float)shader.Layout.X, scale=(float)shader.Layout.Y, strength=(float)shader.Strength;
            float t=(float)time,noise=(float)shader.Noise;
            var pointer=new Vector2((float)shader.Pointer.X,(float)shader.Pointer.Y); float lensStrength=(float)shader.Pointer.Z;
            Parallel.For(0,height,y =>
            {
                for(int x=0;x<width;x++)
                {
                    var input=new Vector2((x+.5f)/width,(y+.5f)/height);
                    var uv=new Vector2(input.X,1-input.Y);
                    if(lensStrength>.001f) {
                        var d=uv-pointer; d.X*=aspect;
                        float lens=MathF.Exp(-Vector2.Dot(d,d)*7)*lensStrength;
                        uv-=(uv-pointer)*lens*.4f;
                    }
                    if(capsule) uv.Y=.34f+uv.Y*.36f;
                    Vector3 light=theme==PlayerVisualTheme.Caustics
                        ? Caustics(uv,t,capsule?Math.Min(aspect,3.1f):aspect,scale,c1,c2,c3)
                        : Aurora(uv,t,scale,c1,c2,c3);
                    light = ExposeSurface(input, light, c2, strength, capsule);
                    if(noise>.001f) {
                        float n=MathF.Sin(Vector2.Dot(new Vector2(input.X,1-input.Y)*200+new Vector2(t*.1f),new Vector2(12.9898f,78.233f)))*43758.5453f;
                        float grain=n-MathF.Floor(n); light*=1-noise*.4f+noise*grain*.4f;
                    }
                    int offset=(y*width+x)*4;
                    bytes[offset]=(byte)Math.Clamp((int)MathF.Round(light.Z*255),0,255);
                    bytes[offset+1]=(byte)Math.Clamp((int)MathF.Round(light.Y*255),0,255);
                    bytes[offset+2]=(byte)Math.Clamp((int)MathF.Round(light.X*255),0,255);
                    bytes[offset+3]=255;
                }
            });
            var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Pbgra32,null,bytes,stride);
            bitmap.Freeze(); return bitmap;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
        }
    }

    private static Vector3 ExposeSurface(Vector2 input, Vector3 light, Vector3 ground, float strength, bool capsule)
    {
        float reading = S(.19f, .35f, input.X), footer = S(.70f, .83f, input.Y);
        float gain = capsule ? .25f : Lerp(.62f, .32f, reading) * Lerp(1, .72f, footer);
        var exposed = Vector3.Lerp(ground, light, gain * (.75f + .25f * Sat(strength)));
        float limit = capsule ? .235f : Math.Min(Lerp(.46f, .23f, reading), Lerp(.46f, .235f, footer));
        return Vector3.Min(exposed, new Vector3(limit));
    }

    // Sample the part beside the album sleeve using the same light and exposure as the player.
    // A fixed phase keeps settings steady when only the animation advances.
    internal static Color SamplePlayerSurface(PlayerVisualTheme theme, Point3D primary, Point3D ground, Point3D crest, double scale)
    {
        static Vector3 Vec(Point3D p) => new((float)p.X, (float)p.Y, (float)p.Z);
        var first = Vec(primary);
        var baseColor = Vec(ground);
        var third = Vec(crest);
        var sum = Vector3.Zero;
        const int columns = 8, rows = 5;
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            var input = new Vector2(0.35f + 0.65f * (x + 0.5f) / columns, (y + 0.5f) / rows);
            var uv = new Vector2(input.X, 1 - input.Y);
            var light = theme == PlayerVisualTheme.Caustics
                ? Caustics(uv, 1.5f, 2.85f, (float)scale, first, baseColor, third)
                : Aurora(uv, 1.5f, (float)scale, first, baseColor, third);
            sum += ExposeSurface(input, light, baseColor, 1, capsule: false);
        }
        var average = Vector3.Clamp(sum / (columns * rows), Vector3.Zero, Vector3.One);
        return Color.FromRgb((byte)MathF.Round(average.X * 255), (byte)MathF.Round(average.Y * 255),
            (byte)MathF.Round(average.Z * 255));
    }
    private static float Sat(float x)=>Math.Clamp(x,0,1);
    private static float Lerp(float a,float b,float x)=>a+(b-a)*x;
    private static float S(float a,float b,float x) { float t=Sat((x-a)/(b-a)); return t*t*(3-2*t); }
    private static Vector2 Frac(Vector2 p)=>new(p.X-MathF.Floor(p.X),p.Y-MathF.Floor(p.Y));
    private static Vector2 Hash(Vector2 p)
    {
        var q=new Vector2(Vector2.Dot(p,new(2127.1f,81.17f)),Vector2.Dot(p,new(1269.5f,283.37f)));
        return Frac(new Vector2(MathF.Sin(q.X),MathF.Sin(q.Y))*43758.5453f);
    }
    private static float Noise(Vector2 p)
    {
        var i=new Vector2(MathF.Floor(p.X),MathF.Floor(p.Y)); var f=Frac(p); var u=f*f*(new Vector2(3)-2*f);
        float Dot(Vector2 d)=>Vector2.Dot(-Vector2.One+2*Hash(i+d),f-d);
        return .5f+.5f*Lerp(Lerp(Dot(Vector2.Zero),Dot(new(1,0)),u.X),
            Lerp(Dot(new(0,1)),Dot(Vector2.One),u.X),u.Y);
    }
    private static float Fbm(Vector2 p)
    {
        float value=0,amplitude=.5f;
        for(int n=0;n<4;n++) { value+=amplitude*Noise(p); p*=2; amplitude*=.5f; }
        return value;
    }
    private static Vector3 Aurora(Vector2 uv,float time,float scale,Vector3 c1,Vector3 c2,Vector3 c3)
    {
        float t=time*.4f;
        float curve=Fbm(new(uv.X*2*scale+t*.5f,t*.3f))-.5f;
        float y=uv.Y+curve*.5f;
        float band=S(.15f,.55f,y)*S(1.05f,.6f,y);
        float shimmer=Fbm(new(uv.X*5*scale-t*.8f,y*3+t*.5f));
        float intensity=band*(.5f+.9f*shimmer);
        var sky=Vector3.Lerp(c2,c2*.35f,uv.Y);
        var curtain=Vector3.Lerp(c1,c3,Sat(y+(shimmer-.5f)*.6f));
        return Vector3.Clamp(sky+curtain*intensity,Vector3.Zero,Vector3.One);
    }
    private static Vector3 Caustics(Vector2 uv,float time,float aspect,float scale,Vector3 c1,Vector3 c2,Vector3 c3)
    {
        var p=(uv-new Vector2(.5f))*new Vector2(aspect,1)*(6.28318530718f*.55f*scale)-new Vector2(250);
        var i=p; float t=time*.6f,c=1;
        for(int n=0;n<5;n++)
        {
            float tt=t*(1-3.5f/(n+1));
            i=p+new Vector2(MathF.Cos(tt-i.X)+MathF.Sin(tt+i.Y),MathF.Sin(tt-i.Y)+MathF.Cos(tt+i.X));
            var divisor=Vector2.Abs(new Vector2(MathF.Sin(i.X+tt),MathF.Cos(i.Y+tt)));
            var v=p*.005f/Vector2.Max(divisor,new Vector2(.00001f));
            c+=1/Math.Max(v.Length(),.00001f);
        }
        c=1.17f-MathF.Pow(c/5,1.4f); float light=MathF.Pow(MathF.Abs(c),8);
        var color=Vector3.Lerp(c2,c1,Sat(light*1.4f+uv.Y*.3f));
        return Vector3.Clamp(Vector3.Lerp(color,c3,Sat(light*light*1.3f)),Vector3.Zero,Vector3.One);
    }
}
