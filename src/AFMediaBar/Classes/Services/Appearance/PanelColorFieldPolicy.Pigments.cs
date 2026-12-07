using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Classes.Services;

public static partial class PanelColorFieldPolicy
{
    private readonly record struct Pigment(Color Color, double Hue, Point Center, double Weight, double Coverage);

    private static Pigment[] ExtractPigments(byte[] pixels, int width, int height, int visible)
    {
        const int binCount = 36;
        const double minChroma = 0.020;
        var tones = new OklchColor[width * height];
        for (int i = 0; i < tones.Length; i++)
        {
            int p = i * 4;
            if (pixels[p + 3] < 128) continue;
            var tone = OklchColor.FromColor(Color.FromRgb(pixels[p + 2], pixels[p + 1], pixels[p]));
            if (tone is { C: >= minChroma, L: >= 0.11 and <= 0.98 })
                tones[i] = tone;
        }

        // Printing dots, JPEG speckles and isolated lettering pixels should not
        // supply an entire light. Keep samples with a neighboring similar color.
        var bins = new PigmentBin[binCount];
        bool Matches(int index, OklchColor tone) => tones[index].C >= minChroma
            && OklchColor.HueDistance(tones[index].H, tone.H) <= 32;
        for (int i = 0; i < tones.Length; i++)
        {
            var tone = tones[i];
            if (tone.C < minChroma) continue;
            int x = i % width, y = i / width;
            if (!(x > 0 && Matches(i - 1, tone) || x + 1 < width && Matches(i + 1, tone)
                  || y > 0 && Matches(i - width, tone) || y + 1 < height && Matches(i + width, tone)))
                continue;

            int p = i * 4;
            double chromaWeight = 0.28 + 0.72 * Math.Min(1, tone.C / 0.12);
            // Gently attenuate extreme shadow/highlight JPEG tint noise while keeping midtones
            // and luminous chromatic accents (such as warm lamps or sunset glints) authoritative.
            double lightnessQuality = tone.L < 0.18
                ? 0.55 + 0.45 * Math.Clamp((tone.L - 0.11) / 0.07, 0, 1)
                : tone.L > 0.90
                    ? (tone.C >= 0.055 ? 0.68 : 0.55) + (tone.C >= 0.055 ? 0.32 : 0.45) * Math.Clamp((0.98 - tone.L) / 0.08, 0, 1)
                    : 1.0;

            // Favor the right seam gently so the adjacent color field flows naturally from the sleeve
            // without letting a smaller accent overpower a broad muted backdrop.
            double nx = (x + 0.5) / width;
            double ny = (y + 0.5) / height;
            bool isRightEdge = nx >= 0.72;
            bool isPerimeter = isRightEdge || nx < 0.18 || ny < 0.18 || ny >= 0.82;
            double spatialWeight = isRightEdge ? 1.10 : 1.0;

            // Softly de-bias central warm skin tones so portraits echo their backdrop/wardrobe when present,
            // while pure warm portraits still resolve cleanly to their genuine amber/terracotta tone.
            bool isCentralSkin = !isPerimeter &&
                tone.H is >= 32.0 and <= 64.0 &&
                tone.C is >= 0.032 and <= 0.145 &&
                tone.L is >= 0.40 and <= 0.82;
            double skinFactor = isCentralSkin ? 0.70 : 1.0;

            double weight = chromaWeight * lightnessQuality * spatialWeight * skinFactor * (pixels[p + 3] / 255.0);
            ref var bin = ref bins[(int)(tone.H / 10) % binCount];
            bin.Count += 1.0;
            bin.Weight += weight;
            bin.R += pixels[p + 2] * weight;
            bin.G += pixels[p + 1] * weight;
            bin.B += pixels[p] * weight;
            bin.X += nx * weight;
            bin.Y += ny * weight;
        }

        // Join neighboring bins across the hue circle with matching neighbor attenuation so a
        // boundary between bins neither halves coverage nor double-counts pixels beyond 100%.
        // Keep the broad area gate for dominant backdrop selection while allowing coherent,
        // neighbor-verified chromatic highlights (e.g. a glowing lamp or window slit) into
        // the secondary accent pool.
        var dominantCandidates = new List<Pigment>();
        var accentCandidates = new List<Pigment>();
        double minMainArea = Math.Max(3.0, Math.Ceiling(visible * 0.018));
        double minAccentArea = Math.Max(3.0, Math.Ceiling(visible * 0.008));
        for (int i = 0; i < bins.Length; i++)
        {
            var region = bins[i];
            if (region.Count <= 0 || region.Weight <= 0) continue;
            region.Include(bins[(i + binCount - 1) % binCount]);
            region.Include(bins[(i + 1) % binCount]);
            if (region.Count < minAccentArea) continue;
            var color = Color.FromRgb((byte)Math.Round(region.R / region.Weight),
                (byte)Math.Round(region.G / region.Weight), (byte)Math.Round(region.B / region.Weight));
            var tone = OklchColor.FromColor(color);
            var pigment = new Pigment(color, tone.H,
                new Point(region.X / region.Weight, region.Y / region.Weight), region.Weight,
                Math.Min(1.0, region.Count / visible));
            if (region.Count >= minMainArea)
            {
                dominantCandidates.Add(pigment);
                accentCandidates.Add(pigment);
            }
            else if (tone.C >= 0.048)
            {
                accentCandidates.Add(pigment);
            }
        }

        if (dominantCandidates.Count == 0) return [];

        // A coherent region gets a base vote for every pixel it covers. Keep the
        // chroma-weighted vote so a vivid color can still win between similar areas.
        var main = dominantCandidates.MaxBy(candidate => candidate.Coverage * visible + candidate.Weight);
        var palette = new List<Pigment>(4) { main };
        while (palette.Count < 4)
        {
            double bestScore = 0;
            Pigment best = default;
            foreach (var candidate in accentCandidates)
            {
                double separation = 180;
                foreach (var selected in palette)
                {
                    double distance = OklchColor.HueDistance(candidate.Hue, selected.Hue);
                    // Two adjacent hues may describe distinct regions of the photo.
                    // Within one region they are normally shades of the same pigment.
                    if (distance < 19 || (distance < 32 && (candidate.Center - selected.Center).Length < 0.27))
                    {
                        separation = 0;
                        break;
                    }
                    separation = Math.Min(separation, distance);
                }
                if (separation <= 0) continue;
                var candidateTone = OklchColor.FromColor(candidate.Color);
                double luminousAccentBoost = 1.0 + 0.35 *
                    Math.Clamp((candidateTone.L - 0.52) / 0.32, 0.0, 1.0) *
                    Math.Clamp((candidateTone.C - 0.05) / 0.08, 0.0, 1.0);
                double score = Math.Pow(candidate.Weight, 0.78) * Math.Pow(Math.Min(1, separation / 85), 1.65) * luminousAccentBoost;
                if (score <= bestScore) continue;
                best = candidate;
                bestScore = score;
            }
            if (bestScore == 0) break;
            palette.Add(best);
        }

        return [main, .. palette.Skip(1).OrderByDescending(pigment => pigment.Weight)];
    }

    private struct PigmentBin
    {
        public double Count;
        public double Weight, R, G, B, X, Y;

        public void Include(PigmentBin adjacent)
        {
            const double fraction = 0.65;
            Count += adjacent.Count;
            Weight += adjacent.Weight * fraction;
            R += adjacent.R * fraction;
            G += adjacent.G * fraction;
            B += adjacent.B * fraction;
            X += adjacent.X * fraction;
            Y += adjacent.Y * fraction;
        }
    }
}
