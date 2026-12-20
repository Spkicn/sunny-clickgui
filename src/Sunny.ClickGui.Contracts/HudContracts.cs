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
    bool MirrorAlignmentOnLeft = false);

/// <summary>
/// Implemented by any built-in or external plugin module that renders a draggable HUD widget.
/// Sunny.ClickGui discovers IHudWidgetModule implementations automatically without hardcoding widget IDs.
/// </summary>
public interface IHudWidgetModule : IClickGuiModule
{
    HudWidgetLayout DefaultHudLayout { get; }
    HudRenderSnapshot GetHudSnapshot(IModuleContext context);
}

/// <summary>
/// Convenience base class for HUD widget modules.
/// </summary>
public abstract class HudModuleBase : ModuleBase, IHudWidgetModule
{
    public abstract HudWidgetLayout DefaultHudLayout { get; }
    public abstract HudRenderSnapshot GetHudSnapshot(IModuleContext context);
}
