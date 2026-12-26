using System.Buffers;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Views.Windows;

// One frozen texture per cover. Pigments come from the adjacent area of the
// print. The grooves are radial, but the two soft light sources stay in place.
internal sealed record SleevePress(BitmapSource Vinyl, Color Collar, Color Deep, Color Bloom)
{
    private const int Side = 64, Rays = 360, Diameter = 512;
    private static float Light(Vector3 v) => .23f * v.X + .66f * v.Y + .11f * v.Z;
    private static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }
    private static float Bell(float x) => MathF.Exp(-x*x);
    private static byte Channel(float x) => (byte)Math.Clamp(x + .5f, 0, 255);
    private static Color Rgb(Vector3 v) => Color.FromRgb(Channel(v.X), Channel(v.Y), Channel(v.Z));

    internal static SleevePress Make(BitmapSource image, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Crop in the same coordinate system as the circular album label.
        int w = image.PixelWidth, h = image.PixelHeight, d = Math.Min(w,h);
        BitmapSource crop = w == h ? image : new CroppedBitmap(image, new Int32Rect((w-d)/2, (h-d)/2, d, d));
        var small = new TransformedBitmap(crop, new ScaleTransform((double)Side/d, (double)Side/d));
        var source = new FormatConvertedBitmap(small, PixelFormats.Pbgra32, null, 0);
        var bytes = new byte[Side * Side * 4];
        source.CopyPixels(bytes, Side*4, 0);
        var pixels = new Vector3[Side*Side];
        var bins = new int[256];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new(bytes[4*i+2], bytes[4*i+1], bytes[4*i]);
            bins[Channel(Light(pixels[i]))]++;
        }
        int Quantile(float q)
        {
            int total = 0;
            for (int i = 0; i < bins.Length; i++)
                if ((total += bins[i]) >= pixels.Length*q) return i;
            return 255;
        }
        int low = Quantile(.32f), high = Quantile(.86f);
        Vector3 deep = default, bloom = default;
        float shadows = 0, lights = 0;
        foreach (var sample in pixels)
        {
            float a = 1-Smooth(low-7, low+4, Light(sample)), b = Smooth(high-7, high+15, Light(sample));
            deep += sample*a;
            bloom += sample*b;
            shadows += a;
            lights += b;
        }
        deep /= Math.Max(.001f, shadows);
        bloom /= Math.Max(.001f, lights);
        var dark = Vector3.Min(new(55), new Vector3(5) + deep * Math.Min(.66f,16/(Light(deep)+.1f)));
        var chroma = bloom - new Vector3(Light(bloom));
        var collar = Vector3.Clamp(new Vector3(3) + bloom*.205f + chroma*.27f, new(12), new(88));

        Vector3 Sample(float nx, float ny, float radius)
        {
            float u = 32+nx*radius*32, v = 32+ny*radius*32;
            Vector3 ink = default;
            float total = 0;
            for (int y = Math.Max(0,(int)v-10); y < Math.Min(Side,v+10); y++)
            for (int x = Math.Max(0,(int)u-10); x < Math.Min(Side,u+10); x++)
            {
                float dx = x+.5f-u, dy = y+.5f-v;
                float weight = Math.Max(0,1-(dx*dx+dy*dy)/112);
                weight *= weight*weight;
                ink += pixels[x+Side*y]*weight;
                total += weight;
            }
            return ink / Math.Max(.001f,total);
        }

        var inner = new Vector3[Rays+1];
        var outer = new Vector3[Rays+1];
        var sheen = new float[Rays+1];
        for (int i = 0; i <= Rays; i++)
        {
            token.ThrowIfCancellationRequested();
            float theta = i*MathF.Tau/Rays, x = MathF.Sin(theta), y = -MathF.Cos(theta);
            var hue = Sample(x,y,.686f);
            float sky = Math.Max(0,-y);
            float wing = (y+.206f)*(x < 0 ? 2.32f : 2.76f);
            wing = Bell(wing*wing*wing);
            float edge = Bell((y-.01f)*4.45f);
            float strength = 35*wing+14*edge+6*sky+(x < 0 ? 9*wing+8*edge : 0);
            float warm = Smooth(.19f,.82f,sky)*Smooth(36,145,Light(hue));
            var reflected = dark*new Vector3(.47f,.435f,.4f) + warm*(new Vector3(14)+chroma*.24f)
                + strength*new Vector3(.96f,1.06f,.96f) + new Vector3(2.6f)
                + (x < 0 ? Bell((y+.41f)*4.45f)*new Vector3(32,20,15) : Bell((sky-.71f)*9)*new Vector3(9,9,1));
            inner[i] = reflected + hue*.375f;
            outer[i] = reflected + Sample(x,y,.946f)*.32f + warm*.018f*bloom - new Vector3(sky*3.1f);
            sheen[i] = .89f+wing*.34f;
        }
        const int steps = 1600;
        var profile = new (float mix, float edge, float grain, float bevel)[steps+1];
        ReadOnlySpan<float> bands = [.752f,.783f,.821f,.864f,.908f,.934f,.971f];
        var rng = new Random(391);
        for (int i = 0; i <= steps; i++)
        {
            float r = (float)i/steps, v = 500*r, mix = Smooth(.69f,1.015f,r);
            float grain = 2.15f*MathF.Sin(v*1.71f+MathF.Sin(v*.54f)*.82f+MathF.Sin(v*.1f)*.93f)
                +1.56f*MathF.Sin(v*.89f+MathF.Sin(v*.13f)*1.8f)+2.2f*(rng.NextSingle()-.5f)+1.6f*MathF.Sin(v*.29f)
                +3.6f*MathF.Cos(r*86)*(.32f+mix)+4*MathF.Cos(r*118+.9f)*mix;
            foreach (float band in bands)
            {
                float gap = (r-band)*400;
                if (Math.Abs(gap)<4) grain += 9.8f*Bell(gap*.8f)-5.1f*Bell((gap-1.4f)*.88f);
            }
            profile[i] = (mix,(1-.47f*Smooth(.95f,1,r))*(1-.08f*(1-Smooth(.705f,.751f,r))),
                grain,5.5f*Bell((r-.979f)*245)-6.4f*Bell((r-.989f)*276));
        }
        var bgra = ArrayPool<byte>.Shared.Rent(Diameter*Diameter*4);
        try
        {
            // The label and the exterior are transparent and do not get overwritten in the loop.
            bgra.AsSpan(0, Diameter*Diameter*4).Clear();
            for (int y = 0; y < Diameter; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < Diameter; x++)
                {
                    float dx = (2*x+1f)/Diameter-1, dy = (2*y+1f)/Diameter-1, rr = dx*dx+dy*dy;
                    if (rr < .44f || rr > 1) continue;
                    float angle = (MathF.Atan2(dx,-dy)/MathF.Tau+1)%1*Rays;
                    int a = (int)angle;
                    float f = angle-a;
                    var (mix,edge,grain,bevel) = profile[(int)(MathF.Sqrt(rr)*steps+.5f)];
                    var ink = Vector3.Lerp(Vector3.Lerp(inner[a],inner[a+1],f),Vector3.Lerp(outer[a],outer[a+1],f),mix);
                    var color = (ink + new Vector3(grain*(sheen[a]+f*(sheen[a+1]-sheen[a]))+bevel))*edge;
                    int p = 4*(y*Diameter+x);
                    bgra[p] = Channel(color.Z);
                    bgra[p+1] = Channel(color.Y);
                    bgra[p+2] = Channel(color.X);
                    bgra[p+3] = 255;
                }
            }
            var texture = BitmapSource.Create(Diameter,Diameter,96,96,PixelFormats.Pbgra32,null,bgra,Diameter*4);
            texture.Freeze();
            return new(texture,Rgb(collar),Rgb(dark),Rgb(bloom));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bgra);
        }
    }
}
