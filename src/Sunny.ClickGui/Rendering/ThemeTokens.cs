using Sunny.ClickGui.Contracts;
using Sunny.ClickGui.Runtime;
using Vortice.Mathematics;

namespace Sunny.ClickGui.Rendering;

public sealed class ThemeTokens
{
    private readonly AppearanceConfig _appearance;

    public ThemeTokens(AppearanceConfig appearance)
    {
        _appearance = appearance;
    }

    public float Scale => (float)Math.Clamp(_appearance.UiScale, 0.90, 1.50);
    public float Rem(double rem) => (float)(rem * 16.0 * Scale);

    // Geometry (exact parity with prototype-gemini/styles.css)
    public float PanelWidth => Rem(10.75);
    public float PanelHeaderHeight => Rem(2.25);
    public float ModuleRowHeight => Rem(1.75);
    public float PanelRadius => Rem(0.625);
    public float PopoverRadius => Rem(0.5);
    public float ControlRadius => Rem(0.25);
    public float IslandHeight => Rem(1.75);
    public float IslandTop => Rem(0.875);

    // Surfaces (borderless flat matte smoked glass — zero inset bevels)
    public Color4 PanelBg => Rgba(20, 22, 28, 0.34f);
    public Color4 WellBg => Rgba(8, 10, 15, 0.14f);
    public Color4 PopoverBg => Rgba(32, 36, 46, 0.48f);
    public Color4 StripBg => Rgba(20, 22, 28, 0.38f);
    public Color4 Hairline => Rgba(255, 255, 255, 0f);
    public Color4 HairlineStrong => Rgba(255, 255, 255, 0f);
    public Color4 ControlBg => Rgba(255, 255, 255, 0.055f);
    public Color4 ControlHoverBg => Rgba(255, 255, 255, 0.095f);
    public Color4 RowHoverBg => Rgba(255, 255, 255, 0.028f);

    // Typography
    public Color4 TextPrimary => Rgba(248, 250, 255, 0.96f);
    public Color4 TextSecondary => Rgba(232, 237, 246, 0.78f);
    public Color4 TextMuted => Rgba(196, 204, 220, 0.54f);
    public Color4 TextDisabled => Rgba(188, 196, 212, 0.34f);

    // Dynamic Accent + Auto-Contrast Ink
    public Color4 Accent => FromRgba(_appearance.StyleColor);
    public Color4 AccentInk => FromRgba(_appearance.StyleColor.ContrastInk());
    public Color4 AccentSoft(float alpha)
    {
        var c = _appearance.StyleColor;
        return Rgba(c.R, c.G, c.B, alpha);
    }

    public static Color4 Rgba(byte r, byte g, byte b, float a)
        => new(r / 255f, g / 255f, b / 255f, Math.Clamp(a, 0f, 1f));

    public static Color4 FromRgba(RgbaColor c)
        => new(c.R / 255f, c.G / 255f, c.B / 255f, (float)c.ClampedAlpha);

    public static Color4 Lerp(Color4 a, Color4 b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new Color4(
            a.R + (b.R - a.R) * t,
            a.G + (b.G - a.G) * t,
            a.B + (b.B - a.B) * t,
            a.A + (b.A - a.A) * t);
    }
}
