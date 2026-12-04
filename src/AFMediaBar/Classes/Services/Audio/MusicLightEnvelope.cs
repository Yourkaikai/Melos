// Pure audio envelope for the record lighting. No clocks, UI or capture ownership.
namespace AFMediaBar.Classes.Services;

/// <summary>Follows musical energy and bass attacks with a soft, frame-rate independent release.</summary>
public sealed class MusicLightEnvelope
{
    private double _reference = 0.06;
    private double _bassAverage;
    public double Energy { get; private set; }
    public double Pulse { get; private set; }
    public double BassAccent { get; private set; }

    public void Advance(double rms, double bass, double seconds)
    {
        double dt = double.IsFinite(seconds) ? Math.Clamp(seconds, 0, 0.1) : 0;
        rms = Clean(rms);
        bass = Clean(bass);
        _reference = Math.Max(0.012, Math.Max(rms, _reference * Math.Exp(-dt / 2.4)));
        // Keep silence dark, including after a loud passage. Never amplify the noise floor.
        double energy = rms < 0.0008 ? 0 : Math.Clamp(Math.Sqrt(rms / _reference) * 0.82, 0, 1);
        double bassLevel = rms < 0.0008 ? 0 : Math.Clamp(bass / _reference, 0, 1);
        double rise = Math.Max(0, bassLevel - _bassAverage);
        double onset = Math.Clamp(rise * 3.8, 0, 1);
        // Keep the size of the bass transient for the wire, even when Pulse saturates.
        BassAccent = Math.Min(1, 1.60 * rise * (0.3 + 0.7 * bassLevel));
        _bassAverage = Follow(_bassAverage, bassLevel, dt, 0.32);
        Energy = Follow(Energy, energy, dt, energy > Energy ? 0.075 : 0.55);
        Pulse = Math.Max(onset, Pulse * Math.Exp(-dt / 0.28));
    }

    public void Reset()
    {
        _reference = 0.06;
        _bassAverage = Energy = Pulse = BassAccent = 0;
    }

    private static double Clean(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    private static double Follow(double from, double to, double dt, double time) =>
        from + (to - from) * (1 - Math.Exp(-dt / time));
}
