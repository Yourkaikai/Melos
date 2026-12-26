using System.Globalization;
using System.Windows.Media;

namespace AFMediaBar.Classes.Settings;

/// <summary>Independent, persisted controls for each of the two GradFlow materials.</summary>
public readonly record struct GradFlowMaterialSettings
{
    public GradFlowMaterialSettings() { }
    public double Speed { get; init; } = .5;
    public double Scale { get; init; } = 1.2;
    public double Noise { get; init; } = .10;
    public bool FollowPointer { get; init; } = true;
    public bool Paused { get; init; }
    public bool FollowArtwork { get; init; } = true;
    public string Color1 { get; init; } = "#3CDCC8";
    public string Color2 { get; init; } = "#04081E";
    public string Color3 { get; init; } = "#466EFF";
    public static GradFlowMaterialSettings Aurora { get; } = new();
    public static GradFlowMaterialSettings Caustics { get; } = new()
    { Speed=.5,Scale=1,Noise=.08,Color1="#1496BE",Color2="#042850",Color3="#BEFFF5" };
    public GradFlowMaterialSettings Normalize() => Normalize(Aurora);
    internal GradFlowMaterialSettings Normalize(GradFlowMaterialSettings fallback) => this with
    {
        Speed=Finite(Speed,0,2,.5,2), Scale=Finite(Scale,.5,3,fallback.Scale,2), Noise=Finite(Noise,0,.5,fallback.Noise,2),
        Color1=NormalizeHex(Color1,fallback.Color1),Color2=NormalizeHex(Color2,fallback.Color2),Color3=NormalizeHex(Color3,fallback.Color3)
    };
    private static double Finite(double x,double low,double high,double fallback,int precision) =>
        double.IsFinite(x)?Math.Round(Math.Clamp(x,low,high),precision):fallback;
    public static string NormalizeHex(string? text,string fallback)
    {
        string s=(text??"").Trim().TrimStart('#');
        return s.Length==6 && uint.TryParse(s,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out _) ? "#"+s.ToUpperInvariant() : fallback;
    }
    public static Color ParseColor(string hex) => (Color)ColorConverter.ConvertFromString(NormalizeHex(hex,"#808080"));
}

/// <summary>GradFlow 材质的命名配色和动效预设。 / Named palette and motion preset for a GradFlow material.</summary>
public readonly record struct GradFlowPreset(string Name,string Color1,string Color2,string Color3,double Speed,double Scale,double Noise)
{
    public override string ToString()=>Name;
    public GradFlowMaterialSettings Apply(GradFlowMaterialSettings current)=>current with
    {FollowArtwork=false,Color1=Color1,Color2=Color2,Color3=Color3,Speed=Speed,Scale=Scale,Noise=Noise};
}
