using System.Buffers;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Classes.Services;

public static partial class PanelColorFieldPolicy
{
    private readonly record struct Pigment(Color Color, double Hue, Point Center, double Weight, double Coverage);

    [InlineArray(36)]
    private struct PigmentBuffer36
    {
        private Pigment _element0;
    }

    [InlineArray(4)]
    private struct PigmentBuffer4
    {
        private Pigment _element0;
    }

    private static Pigment[] ExtractPigments(ReadOnlySpan<byte> pixels, int width, int height, int visible)
    {
        const int binCount = 36;
        const double minChroma = 0.020;
        int pixelCount = width * height;
        var rentedTones = ArrayPool<OklchColor>.Shared.Rent(pixelCount);
        Array.Clear(rentedTones, 0, pixelCount);
        try
        {
            var tones = rentedTones.AsSpan(0, pixelCount);
            for (int i = 0; i < pixelCount; i++)
            {
                int p = i * 4;
                if (pixels[p + 3] < 128) continue;
                var tone = OklchColor.FromColor(Color.FromRgb(pixels[p + 2], pixels[p + 1], pixels[p]));
                if (tone is { C: >= minChroma, L: >= 0.11 and <= 0.98 })
                    tones[i] = tone;
            }

            // Printing dots, JPEG speckles and isolated lettering pixels should not
            // supply an entire light. Keep samples with a neighboring similar color.
            Span<PigmentBin> bins = stackalloc PigmentBin[binCount];
            for (int i = 0; i < pixelCount; i++)
            {
                var tone = tones[i];
                if (tone.C < minChroma) continue;
                int x = i % width, y = i / width;
                if (!(x > 0 && MatchesNeighbor(tones, i - 1, tone, minChroma)
                      || x + 1 < width && MatchesNeighbor(tones, i + 1, tone, minChroma)
                      || y > 0 && MatchesNeighbor(tones, i - width, tone, minChroma)
                      || y + 1 < height && MatchesNeighbor(tones, i + width, tone, minChroma)))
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
            var accentCandidates = new PigmentBuffer36();
            Span<OklchColor> accentTones = stackalloc OklchColor[binCount];
            int accentCount = 0;
            bool hasMain = false;
            Pigment main = default;
            double bestMainVote = double.NegativeInfinity;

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
                    // A coherent region gets a base vote for every pixel it covers. Keep the
                    // chroma-weighted vote so a vivid color can still win between similar areas.
                    double vote = pigment.Coverage * visible + pigment.Weight;
                    if (!hasMain || vote > bestMainVote)
                    {
                        hasMain = true;
                        bestMainVote = vote;
                        main = pigment;
                    }
                    accentCandidates[accentCount] = pigment;
                    accentTones[accentCount] = tone;
                    accentCount++;
                }
                else if (tone.C >= 0.048)
                {
                    accentCandidates[accentCount] = pigment;
                    accentTones[accentCount] = tone;
                    accentCount++;
                }
            }

            if (!hasMain) return [];

            var palette = new PigmentBuffer4();
            palette[0] = main;
            int paletteCount = 1;
            while (paletteCount < 4)
            {
                double bestScore = 0;
                Pigment best = default;
                for (int cIdx = 0; cIdx < accentCount; cIdx++)
                {
                    var candidate = accentCandidates[cIdx];
                    double separation = 180;
                    for (int sIdx = 0; sIdx < paletteCount; sIdx++)
                    {
                        var selected = palette[sIdx];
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
                    var candidateTone = accentTones[cIdx];
                    double luminousAccentBoost = 1.0 + 0.35 *
                        Math.Clamp((candidateTone.L - 0.52) / 0.32, 0.0, 1.0) *
                        Math.Clamp((candidateTone.C - 0.05) / 0.08, 0.0, 1.0);
                    double score = Math.Pow(candidate.Weight, 0.78) * Math.Pow(Math.Min(1, separation / 85), 1.65) * luminousAccentBoost;
                    if (score <= bestScore) continue;
                    best = candidate;
                    bestScore = score;
                }
                if (bestScore == 0) break;
                palette[paletteCount++] = best;
            }

            // Sort secondary pigments (indices 1..paletteCount-1) descending by Weight (stable insertion sort for <= 3 elements).
            for (int i = 2; i < paletteCount; i++)
            {
                var item = palette[i];
                int j = i - 1;
                while (j >= 1 && item.Weight > palette[j].Weight)
                {
                    palette[j + 1] = palette[j];
                    j--;
                }
                palette[j + 1] = item;
            }

            var output = new Pigment[paletteCount];
            for (int i = 0; i < paletteCount; i++)
                output[i] = palette[i];
            return output;
        }
        finally
        {
            ArrayPool<OklchColor>.Shared.Return(rentedTones);
        }
    }

    private static bool MatchesNeighbor(ReadOnlySpan<OklchColor> tones, int index, OklchColor tone, double minChroma) =>
        tones[index].C >= minChroma && OklchColor.HueDistance(tones[index].H, tone.H) <= 32;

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
