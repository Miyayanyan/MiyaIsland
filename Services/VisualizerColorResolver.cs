using MiyaIsland.Models;

namespace MiyaIsland.Services;

/// <summary>
/// Resolves refined Lucent-compatible visualizer palettes from GlassPalette, album artwork pixels, or custom tint.
/// Clamps saturation and luminance to avoid harsh RGB neon and maintain legibility on both light and dark glass.
/// </summary>
public static class VisualizerColorResolver
{
    public static VisualizerPalette Resolve(
        VisualizerColorMode mode,
        GlassPalette glass,
        VisualizerRgb? albumPrimary,
        VisualizerRgb? albumSecondary,
        string? customHex)
    {
        if (mode == VisualizerColorMode.AlbumCover && albumPrimary is { } coverMain)
            return BuildPalette(coverMain, albumSecondary, glass.Light);

        if (mode == VisualizerColorMode.Custom && VisualizerCatalog.TryParseHexColor(customHex, out var custom))
            return BuildPalette(custom, null, glass.Light);

        return ResolveThemePalette(glass);
    }

    public static VisualizerPalette ResolveThemePalette(GlassPalette glass)
    {
        var basePrimary = glass.Name switch
        {
            "Milk" => new VisualizerRgb(126, 114, 196),
            "Rose" => new VisualizerRgb(204, 112, 152),
            "Lavender" => new VisualizerRgb(132, 108, 212),
            "Clear Glass" => new VisualizerRgb(166, 198, 245),
            "Midnight" => new VisualizerRgb(144, 152, 246),
            _ => new VisualizerRgb(158, 134, 244) // Smoke
        };

        // If the user chose a custom glass tint, derive a tasteful harmonic accent from it.
        if (!glass.Clear && glass.Name == "Midnight" && (glass.R != 16 || glass.G != 15 || glass.B != 22)
            || !glass.Clear && glass.Name == "Smoke" && (glass.R != 36 || glass.G != 24 || glass.B != 48))
        {
            basePrimary = new VisualizerRgb(glass.R, glass.G, glass.B);
        }

        return BuildPalette(basePrimary, null, glass.Light);
    }

    /// <summary>
    /// Extracts a tasteful dominant primary and harmonious secondary accent from BGRA32 album cover pixels.
    /// Returns null if pixels are missing or completely neutral/empty.
    /// </summary>
    public static (VisualizerRgb Primary, VisualizerRgb Secondary)? ExtractFromBgra32(byte[] pixels, int width, int height)
    {
        if (pixels is null || width <= 0 || height <= 0 || pixels.Length < width * height * 4)
            return null;

        const int hueBuckets = 18;
        var bucketWeight = new double[hueBuckets];
        var bucketR = new double[hueBuckets];
        var bucketG = new double[hueBuckets];
        var bucketB = new double[hueBuckets];

        double neutralWeight = 0;
        double neutralR = 0, neutralG = 0, neutralB = 0;

        int strideX = Math.Max(1, width / 32);
        int strideY = Math.Max(1, height / 32);

        for (int y = 0; y < height; y += strideY)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x += strideX)
            {
                int i = row + x * 4;
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];
                byte a = pixels[i + 3];
                if (a < 128) continue;

                RgbToHsl(r, g, b, out double h, out double s, out double l);
                // Ignore near-black and blown-out white backgrounds.
                if (l < 0.08 || l > 0.94) continue;

                // Favor mid-luminance, clean chromatic pixels without chasing neon outliers.
                double lumWeight = 1.0 - Math.Abs(l - 0.52) * 1.35;
                if (lumWeight <= 0.05) continue;

                if (s < 0.14)
                {
                    neutralWeight += lumWeight;
                    neutralR += r * lumWeight;
                    neutralG += g * lumWeight;
                    neutralB += b * lumWeight;
                    continue;
                }

                double chromaWeight = (0.35 + Math.Min(s, 0.85) * 1.45) * lumWeight;
                int bucket = DesktopCompat.Clamp((int)Math.Floor(h / 360.0 * hueBuckets) % hueBuckets, 0, hueBuckets - 1);
                bucketWeight[bucket] += chromaWeight;
                bucketR[bucket] += r * chromaWeight;
                bucketG[bucket] += g * chromaWeight;
                bucketB[bucket] += b * chromaWeight;
            }
        }

        int best = -1;
        double bestWeight = 0;
        for (int i = 0; i < hueBuckets; i++)
        {
            if (bucketWeight[i] > bestWeight)
            {
                bestWeight = bucketWeight[i];
                best = i;
            }
        }

        if (best < 0 || bestWeight < 0.25)
        {
            if (neutralWeight < 0.25) return null;
            var fallback = new VisualizerRgb(
                ClampByte(neutralR / neutralWeight),
                ClampByte(neutralG / neutralWeight),
                ClampByte(neutralB / neutralWeight));
            return (fallback, ShiftHue(fallback, 24, 0.04));
        }

        var primary = new VisualizerRgb(
            ClampByte(bucketR[best] / bestWeight),
            ClampByte(bucketG[best] / bestWeight),
            ClampByte(bucketB[best] / bestWeight));

        // Pick a harmonious second bucket separated by 2..6 hue bins (~40..120 degrees) if strong enough.
        int second = -1;
        double secondWeight = 0;
        for (int i = 0; i < hueBuckets; i++)
        {
            int dist = Math.Min(Math.Abs(i - best), hueBuckets - Math.Abs(i - best));
            if (dist < 2 || dist > 6) continue;
            if (bucketWeight[i] > secondWeight)
            {
                secondWeight = bucketWeight[i];
                second = i;
            }
        }

        var secondary = second >= 0 && secondWeight >= bestWeight * 0.22
            ? new VisualizerRgb(
                ClampByte(bucketR[second] / secondWeight),
                ClampByte(bucketG[second] / secondWeight),
                ClampByte(bucketB[second] / secondWeight))
            : ShiftHue(primary, 32, 0.05);

        return (primary, secondary);
    }

    public static VisualizerPalette BuildPalette(VisualizerRgb rawPrimary, VisualizerRgb? rawSecondary, bool isLightSurface)
    {
        var primary = HarmonizeForGlass(rawPrimary, isLightSurface, targetSatCap: 0.68);
        var secondaryBase = rawSecondary ?? ShiftHue(rawPrimary, 34, 0.04);
        var secondary = HarmonizeForGlass(secondaryBase, isLightSurface, targetSatCap: 0.62);
        var glow = isLightSurface
            ? Lerp(primary, new VisualizerRgb(255, 255, 255), 0.35)
            : Lerp(primary, new VisualizerRgb(245, 248, 255), 0.58);

        return new VisualizerPalette(primary, secondary, glow, isLightSurface);
    }

    /// <summary>
    /// Refines an arbitrary RGB color into Lucent liquid glass aesthetics:
    /// soft pearlescent luminance, restrained saturation (never garish neon), readable on light or dark glass.
    /// </summary>
    public static VisualizerRgb HarmonizeForGlass(VisualizerRgb rgb, bool isLightSurface, double targetSatCap = 0.68)
    {
        RgbToHsl(rgb.R, rgb.G, rgb.B, out double h, out double s, out double l);

        // Keep muted colors softly tinted, cap overly saturated neon colors.
        s = s < 0.08 ? Math.Max(s, 0.14) : DesktopCompat.Clamp(s, 0.24, targetSatCap);

        // Dark glass wants luminous frosted pastels (0.58..0.76); light glass wants rich translucent pigments (0.40..0.58).
        l = isLightSurface
            ? DesktopCompat.Clamp(l, 0.40, 0.58)
            : DesktopCompat.Clamp(l, 0.58, 0.76);

        return HslToRgb(h, s, l);
    }

    public static VisualizerRgb ShiftHue(VisualizerRgb rgb, double deltaDegrees, double deltaLightness = 0)
    {
        RgbToHsl(rgb.R, rgb.G, rgb.B, out double h, out double s, out double l);
        h = (h + deltaDegrees) % 360.0;
        if (h < 0) h += 360.0;
        l = DesktopCompat.Clamp(l + deltaLightness, 0.15, 0.88);
        return HslToRgb(h, s, l);
    }

    public static VisualizerRgb Lerp(VisualizerRgb a, VisualizerRgb b, double t)
    {
        t = DesktopCompat.Clamp(t, 0, 1);
        return new(
            ClampByte(a.R + (b.R - a.R) * t),
            ClampByte(a.G + (b.G - a.G) * t),
            ClampByte(a.B + (b.B - a.B) * t));
    }

    public static VisualizerPalette LerpPalette(VisualizerPalette a, VisualizerPalette b, double t) => new(
        Lerp(a.Primary, b.Primary, t),
        Lerp(a.Secondary, b.Secondary, t),
        Lerp(a.Glow, b.Glow, t),
        b.IsLightSurface);

    public static void RgbToHsl(byte r, byte g, byte b, out double h, out double s, out double l)
    {
        double rf = r / 255.0;
        double gf = g / 255.0;
        double bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf));
        double min = Math.Min(rf, Math.Min(gf, bf));
        double delta = max - min;

        l = (max + min) * 0.5;
        if (delta < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = delta / (1.0 - Math.Abs(2.0 * l - 1.0));
        if (max == rf) h = 60.0 * (((gf - bf) / delta) % 6.0);
        else if (max == gf) h = 60.0 * (((bf - rf) / delta) + 2.0);
        else h = 60.0 * (((rf - gf) / delta) + 4.0);
        if (h < 0) h += 360.0;
    }

    public static VisualizerRgb HslToRgb(double h, double s, double l)
    {
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        double m = l - c * 0.5;
        double r, g, b;
        if (h < 60) { r = c; g = x; b = 0; }
        else if (h < 120) { r = x; g = c; b = 0; }
        else if (h < 180) { r = 0; g = c; b = x; }
        else if (h < 240) { r = 0; g = x; b = c; }
        else if (h < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }

        return new(ClampByte((r + m) * 255.0), ClampByte((g + m) * 255.0), ClampByte((b + m) * 255.0));
    }

    private static byte ClampByte(double value) => (byte)DesktopCompat.Clamp((int)Math.Round(value), 0, 255);
}
