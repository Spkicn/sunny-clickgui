using System.Globalization;

namespace Sunny.ClickGui.Contracts;

public enum ModuleKind
{
    Toggle,
    Trigger,
    /// <summary>
    /// A mutually exclusive selection within its category. Radio selections use the
    /// same visual/lifecycle path as Toggle but do not expand parameters or count
    /// toward the enabled-module list used by HUD lists.
    /// </summary>
    Radio
}

public enum ParamKind
{
    Float,
    Bool,
    Enum,
    Multi,
    Color,
    Gradient,
    Input,
    Group
}

public enum InputMode
{
    Text,
    File,
    Folder,
    Process
}

public readonly record struct RgbaColor(byte R, byte G, byte B, double Alpha = 1.0)
{
    public double ClampedAlpha => Math.Clamp(Alpha, 0.0, 1.0);

    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    public static RgbaColor FromHex(string? hex, double alpha = 1.0)
    {
        if (string.IsNullOrWhiteSpace(hex)) return new RgbaColor(234, 236, 239, Math.Clamp(alpha, 0.0, 1.0));
        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 3)
        {
            clean = $"{clean[0]}{clean[0]}{clean[1]}{clean[1]}{clean[2]}{clean[2]}";
        }
        if (clean.Length < 6) clean = clean.PadRight(6, '0');
        if (byte.TryParse(clean.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r) &&
            byte.TryParse(clean.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g) &&
            byte.TryParse(clean.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return new RgbaColor(r, g, b, Math.Clamp(alpha, 0.0, 1.0));
        }
        return new RgbaColor(234, 236, 239, Math.Clamp(alpha, 0.0, 1.0));
    }

    public double EffectiveLuminance()
    {
        double lum = (0.299 * R + 0.587 * G + 0.114 * B) / 255.0;
        double a = ClampedAlpha;
        return lum * a + 0.1 * (1.0 - a);
    }

    public RgbaColor ContrastInk()
        => EffectiveLuminance() < 0.52
            ? new RgbaColor(244, 246, 250, 1.0)
            : new RgbaColor(11, 13, 19, 1.0);
}

public sealed class GradientStopValue
{
    public double Position { get; set; }
    public RgbaColor Color { get; set; }

    public GradientStopValue() { }

    public GradientStopValue(double position, RgbaColor color)
    {
        Position = Math.Clamp(position, 0.0, 100.0);
        Color = color;
    }

    public GradientStopValue Clone() => new(Position, Color);
}

public sealed class GradientValue
{
    public int Angle { get; set; } = 90;
    public List<GradientStopValue> Stops { get; set; } = new();

    public GradientValue() { }

    public GradientValue(int angle, IEnumerable<GradientStopValue> stops)
    {
        Angle = angle;
        Stops = stops.Select(s => s.Clone()).ToList();
    }

    public GradientValue Clone() => new(Angle, Stops);
}
