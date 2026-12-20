using Sunny.ClickGui.Contracts;

namespace Sunny.ClickGui.UI;

public static class ColorMath
{
    public static readonly string[] PresetHexes =
    {
        "#EAECEF", "#8FA8FF", "#68D8AD", "#DFBE82", "#F2829A", "#B598FF", "#62C8E8"
    };

    public static readonly GradientStopValue[][] GradientPresets =
    {
        new[] { new GradientStopValue(0, RgbaColor.FromHex("#8FA8FF", 1)), new GradientStopValue(100, RgbaColor.FromHex("#B598FF", 1)) },
        new[] { new GradientStopValue(0, RgbaColor.FromHex("#68D8AD", 1)), new GradientStopValue(100, RgbaColor.FromHex("#62C8E8", 1)) },
        new[] { new GradientStopValue(0, RgbaColor.FromHex("#8FA8FF", 1)), new GradientStopValue(50, RgbaColor.FromHex("#68D8AD", 1)), new GradientStopValue(100, RgbaColor.FromHex("#DFBE82", 1)) },
        new[] { new GradientStopValue(0, RgbaColor.FromHex("#F2829A", 1)), new GradientStopValue(100, RgbaColor.FromHex("#DFBE82", 1)) },
        new[] { new GradientStopValue(0, RgbaColor.FromHex("#EAECEF", 1)), new GradientStopValue(100, RgbaColor.FromHex("#68738A", 1)) }
    };

    public static readonly string[] ColorFormats = { "HEX", "RGBA", "HSB", "HSL" };

    public static (double H, double S, double V) RgbToHsv(byte r, byte g, byte b)
    {
        double rn = r / 255.0, gn = g / 255.0, bn = b / 255.0;
        double max = Math.Max(rn, Math.Max(gn, bn));
        double min = Math.Min(rn, Math.Min(gn, bn));
        double d = max - min;
        double h = 0;
        if (d > 1e-6)
        {
            if (Math.Abs(max - rn) < 1e-6) h = ((gn - bn) / d) % 6.0;
            else if (Math.Abs(max - gn) < 1e-6) h = (bn - rn) / d + 2.0;
            else h = (rn - gn) / d + 4.0;
            h *= 60.0;
            if (h < 0) h += 360.0;
        }
        double s = max <= 1e-6 ? 0.0 : d / max;
        return (h, s, max);
    }

    public static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        v = Math.Clamp(v, 0.0, 1.0);

        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;
        double r1 = 0, g1 = 0, b1 = 0;

        if (h < 60) (r1, g1, b1) = (c, x, 0);
        else if (h < 120) (r1, g1, b1) = (x, c, 0);
        else if (h < 180) (r1, g1, b1) = (0, c, x);
        else if (h < 240) (r1, g1, b1) = (0, x, c);
        else if (h < 300) (r1, g1, b1) = (x, 0, c);
        else (r1, g1, b1) = (c, 0, x);

        return (
            (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255));
    }

    public static (double H, double S, double L) RgbToHsl(byte r, byte g, byte b)
    {
        double rn = r / 255.0, gn = g / 255.0, bn = b / 255.0;
        double max = Math.Max(rn, Math.Max(gn, bn));
        double min = Math.Min(rn, Math.Min(gn, bn));
        double l = (max + min) * 0.5;
        double d = max - min;
        double h = 0, s = 0;
        if (d > 1e-6)
        {
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            if (Math.Abs(max - rn) < 1e-6) h = ((gn - bn) / d) + (gn < bn ? 6.0 : 0.0);
            else if (Math.Abs(max - gn) < 1e-6) h = (bn - rn) / d + 2.0;
            else h = (rn - gn) / d + 4.0;
            h *= 60.0;
        }
        return (h, s, l);
    }

    public static (byte R, byte G, byte B) HslToRgb(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        s = Math.Clamp(s, 0.0, 1.0);
        l = Math.Clamp(l, 0.0, 1.0);
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c * 0.5;
        double r1 = 0, g1 = 0, b1 = 0;
        if (h < 60) (r1, g1, b1) = (c, x, 0);
        else if (h < 120) (r1, g1, b1) = (x, c, 0);
        else if (h < 180) (r1, g1, b1) = (0, c, x);
        else if (h < 240) (r1, g1, b1) = (0, x, c);
        else if (h < 300) (r1, g1, b1) = (x, 0, c);
        else (r1, g1, b1) = (c, 0, x);
        return (
            (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255));
    }

    public static string FormatSummary(RgbaColor color, string format)
    {
        return format switch
        {
            "RGBA" => $"{color.R}, {color.G}, {color.B}, {Math.Round(color.ClampedAlpha * 100)}%",
            "HSB" => FormatHsb(color),
            "HSL" => FormatHsl(color),
            _ => color.Hex
        };
    }

    private static string FormatHsb(RgbaColor c)
    {
        var (h, s, v) = RgbToHsv(c.R, c.G, c.B);
        return $"{Math.Round(h)}° {Math.Round(s * 100)}% {Math.Round(v * 100)}%";
    }

    private static string FormatHsl(RgbaColor c)
    {
        var (h, s, l) = RgbToHsl(c.R, c.G, c.B);
        return $"{Math.Round(h)}° {Math.Round(s * 100)}% {Math.Round(l * 100)}%";
    }

    public static RgbaColor SampleGradient(IReadOnlyList<GradientStopValue> stops, double pos)
    {
        if (stops.Count == 0) return RgbaColor.FromHex("#8FA8FF", 1.0);
        var sorted = stops.OrderBy(s => s.Position).ToList();
        if (pos <= sorted[0].Position) return sorted[0].Color;
        if (pos >= sorted[^1].Position) return sorted[^1].Color;

        for (int i = 0; i < sorted.Count - 1; i++)
        {
            var a = sorted[i];
            var b = sorted[i + 1];
            if (pos >= a.Position && pos <= b.Position)
            {
                double span = Math.Max(0.0001, b.Position - a.Position);
                double t = (pos - a.Position) / span;
                return new RgbaColor(
                    (byte)Math.Round(a.Color.R + (b.Color.R - a.Color.R) * t),
                    (byte)Math.Round(a.Color.G + (b.Color.G - a.Color.G) * t),
                    (byte)Math.Round(a.Color.B + (b.Color.B - a.Color.B) * t),
                    a.Color.ClampedAlpha + (b.Color.ClampedAlpha - a.Color.ClampedAlpha) * t);
            }
        }
        return sorted[^1].Color;
    }

    public static GradientStopValue CreateInterpolatedStop(IReadOnlyList<GradientStopValue> stops)
    {
        var sorted = stops.OrderBy(s => s.Position).ToList();
        double bestPos = 50.0;
        double bestGap = -1.0;
        for (int i = 0; i < sorted.Count - 1; i++)
        {
            double gap = sorted[i + 1].Position - sorted[i].Position;
            if (gap > bestGap)
            {
                bestGap = gap;
                bestPos = (sorted[i].Position + sorted[i + 1].Position) * 0.5;
            }
        }
        bestPos = Math.Round(Math.Clamp(bestPos, 0.0, 100.0));
        return new GradientStopValue(bestPos, SampleGradient(sorted, bestPos));
    }

    public static string FormatMiddlePath(string path, int maxLen = 24)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= maxLen) return path ?? string.Empty;
        char sep = path.Contains('\\') ? '\\' : '/';
        var parts = path.Split(sep, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 2) return "…" + path[^(maxLen - 1)..];
        string leaf = parts[^1];
        string parent = parts[^2];
        string tail = $"{parent}{sep}{leaf}";
        if (tail.Length + 4 <= maxLen) return $"{parts[0]}{sep}…{sep}{tail}";
        if (leaf.Length + 3 <= maxLen) return $"…{sep}{leaf}";
        return "…" + leaf[^(maxLen - 1)..];
    }
}
