using Sunny.ClickGui.Contracts;

namespace Sunny.ClickGui.Runtime;

public sealed class AppearanceConfig
{
    public const string DefaultStyleHex = "#EAECEF";
    public const double DefaultStyleAlpha = 1.0;
    public const double DefaultUiScale = 1.20;
    public const double DefaultPanelBlur = 34.0;
    public const bool DefaultGlassGrain = true;
    public const double DefaultGrainOpacity = 0.04;
    public const string DefaultGuiKeybind = "RShift";

    public RgbaColor StyleColor { get; set; } = RgbaColor.FromHex(DefaultStyleHex, DefaultStyleAlpha);
    public double UiScale { get; set; } = DefaultUiScale;
    public double PanelBlur { get; set; } = DefaultPanelBlur;
    public bool GlassGrain { get; set; } = DefaultGlassGrain;
    public double GrainOpacity { get; set; } = DefaultGrainOpacity;
    public string? GuiKeybind { get; set; } = DefaultGuiKeybind;
    public string ColorFormat { get; set; } = "HEX";

    public double EffectiveGrainOpacity => GlassGrain ? Math.Clamp(GrainOpacity, 0.0, 0.12) : 0.0;

    public void ResetDefaults()
    {
        StyleColor = RgbaColor.FromHex(DefaultStyleHex, DefaultStyleAlpha);
        UiScale = DefaultUiScale;
        PanelBlur = DefaultPanelBlur;
        GlassGrain = DefaultGlassGrain;
        GrainOpacity = DefaultGrainOpacity;
        GuiKeybind = DefaultGuiKeybind;
    }
}
