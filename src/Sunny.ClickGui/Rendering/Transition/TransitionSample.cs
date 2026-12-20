using System;

namespace Sunny.ClickGui.Rendering.Transition;

/// <summary>
/// One resolved frame of the open/close transition. Every visual channel the overlay
/// can animate lives here, so a profile is pure data and the renderer only reads values.
/// </summary>
public sealed class TransitionSample
{
    /// <summary>Opacity of the fullscreen blurred backdrop layer (0 = desktop untouched).</summary>
    public double BackdropOpacity { get; init; }

    /// <summary>Cross-fade between the untouched capture (0) and the blurred backdrop (1).</summary>
    public double BackdropBlend { get; init; } = 1.0;

    /// <summary>Backdrop blur radius in device pixels; <see cref="double.NaN"/> means "use Appearance.PanelBlur".</summary>
    public double CardBlurPx { get; init; } = double.NaN;

    /// <summary>Opacity of the whole card layer.</summary>
    public double ContentOpacity { get; init; }

    /// <summary>Vertical offset expressed in multiples of <c>Rem(0.5)</c> (negative lifts the layer).</summary>
    public double RiseUnits { get; init; }

    /// <summary>Uniform scale about the viewport centre.</summary>
    public double Scale { get; init; } = 1.0;

    /// <summary>0 = panels fully hidden behind the island edge, 1 = no clipping (tether reveal).</summary>
    public double ClipProgress { get; init; } = 1.0;

    /// <summary>Per-panel reveal progress, <c>null</c> when every column shares <see cref="ClipProgress"/>.</summary>
    public double[]? PanelClip { get; init; }

    /// <summary>Per-panel opacity, <c>null</c> when the layer opacity alone drives the fade.</summary>
    public double[]? PanelAlpha { get; init; }

    /// <summary>Per-panel horizontal offset in pixels (origin-bloom scatter).</summary>
    public double[]? JitterX { get; init; }

    /// <summary>Per-panel vertical offset in pixels (origin-bloom scatter).</summary>
    public double[]? JitterY { get; init; }

    public static TransitionSample Opaque { get; } = new() { BackdropOpacity = 1.0, ContentOpacity = 1.0 };

    public double AlphaFor(int panelIndex)
    {
        if (PanelAlpha is { Length: > 0 } arr && panelIndex >= 0 && panelIndex < arr.Length) return arr[panelIndex];
        return ContentOpacity;
    }

    public double JitterXFor(int panelIndex)
        => JitterX is { Length: > 0 } arr && panelIndex >= 0 && panelIndex < arr.Length ? arr[panelIndex] : 0.0;

    public double JitterYFor(int panelIndex)
        => JitterY is { Length: > 0 } arr && panelIndex >= 0 && panelIndex < arr.Length ? arr[panelIndex] : 0.0;

    public bool HasPanelAlpha => PanelAlpha is { Length: > 0 };

    /// <summary>Reveal progress of one column, falling back to the shared value.</summary>
    public double ClipFor(int panelIndex)
        => PanelClip is { Length: > 0 } arr && panelIndex >= 0 && panelIndex < arr.Length ? arr[panelIndex] : ClipProgress;

    /// <summary>True when nothing at all would be painted, so the frame can be skipped.</summary>
    public bool IsInvisible
    {
        get
        {
            if (BackdropOpacity > 0.001 || ContentOpacity > 0.001) return false;
            if (PanelAlpha is { Length: > 0 } arr)
            {
                foreach (double a in arr)
                {
                    if (a > 0.001) return false;
                }
            }
            return true;
        }
    }
}
