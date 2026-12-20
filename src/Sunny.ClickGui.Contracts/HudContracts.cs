namespace Sunny.ClickGui.Contracts;

/// <summary>
/// Default viewport position and nominal bounding box for a HUD widget.
/// Coordinates are logical pixels relative to the top-left of the screen.
/// Negative X or Y values indicate offsets from the right or bottom edge respectively.
/// </summary>
public sealed record HudWidgetLayout(
    double DefaultX,
    double DefaultY,
    double DefaultWidth = 140.0,
    double DefaultHeight = 28.0);

/// <summary>
/// Pure, UI-framework-agnostic data snapshot describing how a HUD widget should be rendered
/// in both live overlay and HUD Editor WYSIWYG canvas.
/// </summary>
public sealed record HudRenderSnapshot(
    string PrimaryText,
    string? SecondaryText = null,
    IReadOnlyList<string>? Lines = null,
    double? BarProgress = null,
    string? AvatarBadge = null,
    bool HasCardSurface = false,
    bool MirrorAlignmentOnLeft = false,
    IReadOnlyList<HudStatRow>? Stats = null);

/// <summary>
/// One label / value measurement in a HUD statistics card.
/// Progress is a normalized meter value in the range 0..1; null omits the meter.
/// </summary>
public sealed record HudStatRow(string Label, string Value, double? Progress = null);

/// <summary>
/// Implemented by any built-in or external plugin module that renders a draggable HUD widget.
/// Sunny.ClickGui discovers IHudWidgetModule implementations automatically without hardcoding widget IDs.
/// </summary>
public interface IHudWidgetModule : IClickGuiModule
{
    HudWidgetLayout DefaultHudLayout { get; }
    HudRenderSnapshot GetHudSnapshot(IModuleContext context);

    /// <summary>
    /// Minimum interval between live snapshot refreshes, in milliseconds. Zero (the default)
    /// keeps the widget static; live widgets request a repaint only while visible.
    /// </summary>
    int RefreshIntervalMs => 0;

    /// <summary>
    /// When true the widget stays on screen as a click-through overlay after ClickGUI closes.
    /// Desktop widgets should render with opaque text and plain translucent fills rather than
    /// backdrop blur, because the desktop snapshot is not live.
    /// </summary>
    bool ShowOnDesktop => false;
}

/// <summary>
/// Convenience base class for HUD widget modules.
/// </summary>
public abstract class HudModuleBase : ModuleBase, IHudWidgetModule
{
    public abstract HudWidgetLayout DefaultHudLayout { get; }
    public abstract HudRenderSnapshot GetHudSnapshot(IModuleContext context);
    public virtual int RefreshIntervalMs => 0;
    public virtual bool ShowOnDesktop => false;
}
