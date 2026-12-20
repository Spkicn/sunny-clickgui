using System;
using System.Collections.Generic;

namespace Sunny.ClickGui.Rendering.Transition;

public enum TransitionKind
{
    /// <summary>Legacy single-scalar path, kept as the pixel-identical regression baseline.</summary>
    Classic = 0,

    /// <summary>Split channel timing fused with a per-column tether reveal. The active default.</summary>
    SplitTether
}

/// <summary>One animated channel: duration, easing and optional start delay in milliseconds.</summary>
public readonly struct ChannelSpec
{
    public static readonly ChannelSpec Instant = new(1, CubicBezier.EaseOut);

    public readonly int DurationMs;
    public readonly CubicBezier Curve;
    public readonly int DelayMs;

    public ChannelSpec(int durationMs, CubicBezier curve, int delayMs = 0)
    {
        DurationMs = Math.Max(1, durationMs);
        Curve = curve;
        DelayMs = Math.Max(0, delayMs);
    }

    public int TotalMs => DelayMs + DurationMs;

    /// <summary>
    /// Normalised progress of this channel at <paramref name="elapsedMs"/>. The duration is
    /// scaled by the travelled distance so a partially-resumed transition does not restart
    /// its full length (same rule as <c>ScalarAnim.AnimateTo</c>).
    /// </summary>
    public double U(double elapsedMs, double delta)
    {
        double dur = DurationMs * Math.Clamp(Math.Abs(delta), 0.25, 1.0);
        if (dur < 1.0) dur = 1.0;
        double t = (elapsedMs - DelayMs) / dur;
        return Curve.Eval(Math.Clamp(t, 0.0, 1.0));
    }
}

/// <summary>Channel timing set for one direction (opening or closing).</summary>
public sealed class ChannelSet
{
    public ChannelSpec Content { get; init; } = ChannelSpec.Instant;
    public ChannelSpec Rise { get; init; } = ChannelSpec.Instant;
    public ChannelSpec Scale { get; init; } = ChannelSpec.Instant;
    public ChannelSpec Backdrop { get; init; } = ChannelSpec.Instant;
    public ChannelSpec Blend { get; init; } = ChannelSpec.Instant;
    public ChannelSpec CardBlur { get; init; } = ChannelSpec.Instant;
    public ChannelSpec Clip { get; init; } = ChannelSpec.Instant;
    public ChannelSpec Panel { get; init; } = ChannelSpec.Instant;

    /// <summary>Extra per-panel delay span in milliseconds, multiplied by each panel's 0..1 distance factor.</summary>
    public int PanelSpreadMs { get; init; }

    /// <summary>Extra per-panel delay span for the reveal band, scaled by each panel's 0..1 distance factor.</summary>
    public int ClipSpreadMs { get; init; }

    /// <summary>Radial scatter distance in pixels, applied along each panel's origin direction.</summary>
    public double JitterPx { get; init; }

    public int MaxDurationMs
    {
        get
        {
            int max = 1;
            max = Math.Max(max, Content.TotalMs);
            max = Math.Max(max, Rise.TotalMs);
            max = Math.Max(max, Scale.TotalMs);
            max = Math.Max(max, Backdrop.TotalMs);
            max = Math.Max(max, Blend.TotalMs);
            max = Math.Max(max, CardBlur.TotalMs);
            max = Math.Max(max, Clip.TotalMs + Math.Max(0, ClipSpreadMs));
            max = Math.Max(max, Panel.TotalMs + Math.Max(0, PanelSpreadMs));
            return max;
        }
    }
}

/// <summary>Declarative description of one open/close animation profile.</summary>
public sealed class TransitionProfile
{
    public TransitionKind Kind { get; init; }
    public string Label { get; init; } = string.Empty;

    /// <summary>Fully open resting frame.</summary>
    public TransitionSample Open { get; init; } = TransitionSample.Opaque;

    /// <summary>Fully closed (invisible) frame.</summary>
    public TransitionSample Closed { get; init; } = new();

    public ChannelSet OpenChannels { get; init; } = new();
    public ChannelSet CloseChannels { get; init; } = new();

    /// <summary>Classic keeps the legacy single-scalar path and never touches the runner.</summary>
    public bool UsesLegacyScalar { get; init; }
}

public static class TransitionProfiles
{
    public static readonly TransitionProfile[] All =
    {
        Classic(),
        SplitTether()
    };

    public static TransitionProfile Get(TransitionKind kind)
    {
        int index = (int)kind;
        if (index < 0 || index >= All.Length) index = 0;
        return All[index];
    }

    private static readonly Dictionary<string, TransitionKind> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["classic"] = TransitionKind.Classic,
        ["legacy"] = TransitionKind.Classic,
        ["split-tether"] = TransitionKind.SplitTether,
        ["splittether"] = TransitionKind.SplitTether,
        // Old names of the two profiles this one replaced, so existing scripts keep working.
        ["split"] = TransitionKind.SplitTether,
        ["tether"] = TransitionKind.SplitTether
    };

    public static bool TryParse(string? text, out TransitionKind kind)
    {
        if (!string.IsNullOrWhiteSpace(text) && Aliases.TryGetValue(text.Trim(), out kind)) return true;
        kind = TransitionKind.Classic;
        return false;
    }

    public static string CliName(TransitionKind kind) => kind switch
    {
        TransitionKind.SplitTether => "split-tether",
        _ => kind.ToString().ToLowerInvariant()
    };

    private static TransitionSample Resting() => new()
    {
        BackdropOpacity = 1.0,
        BackdropBlend = 1.0,
        ContentOpacity = 1.0,
        RiseUnits = 0.0,
        Scale = 1.0,
        ClipProgress = 1.0
    };

    private static TransitionProfile Classic() => new()
    {
        Kind = TransitionKind.Classic,
        Label = "Classic (legacy single scalar)",
        Open = Resting(),
        Closed = new TransitionSample(),
        UsesLegacyScalar = true
    };

    /// <summary>
    /// Split's channel separation fused with tether's reveal. Opening lands the backdrop first,
    /// unrolls the columns one after another (per-column clip band), then lets the content settle
    /// in with a short rise and a hair of scale. Closing runs the other way round: content leaves
    /// on the first frame, the columns roll back up, the backdrop dissolves last.
    /// </summary>
    private static TransitionProfile SplitTether() => new()
    {
        Kind = TransitionKind.SplitTether,
        Label = "Split + tether (channels split, columns unroll)",
        Open = Resting(),
        Closed = new TransitionSample
        {
            BackdropOpacity = 0.0,
            BackdropBlend = 0.0,
            ContentOpacity = 0.0,
            RiseUnits = 1.5,
            Scale = 0.988,
            ClipProgress = 0.0
        },
        OpenChannels = new ChannelSet
        {
            Backdrop = new ChannelSpec(200, CubicBezier.EaseOut),
            Blend = new ChannelSpec(280, CubicBezier.EaseOut),
            // Each column reveals on its own delay, 30 ms apart from the left; the band finishes
            // after the last column instead of all six arriving together.
            Clip = new ChannelSpec(260, CubicBezier.EaseOut, 40),
            ClipSpreadMs = 150,
            Content = new ChannelSpec(180, CubicBezier.EaseOut, 50),
            Rise = new ChannelSpec(300, CubicBezier.EaseOut, 30),
            Scale = new ChannelSpec(240, CubicBezier.EaseOut, 70)
        },
        CloseChannels = new ChannelSet
        {
            // The reveal band rolls up first and carries the content away with it; the fade only
            // finishes the leftovers, so the close reads as an unroll instead of a dissolve.
            // Same left-to-right wave on the way out, 22 ms per column.
            Clip = new ChannelSpec(170, CubicBezier.EaseOut),
            ClipSpreadMs = 110,
            Content = new ChannelSpec(240, CubicBezier.EaseOut, 80),
            Rise = new ChannelSpec(240, CubicBezier.EaseOut, 50),
            Scale = new ChannelSpec(220, CubicBezier.EaseOut, 50),
            Backdrop = new ChannelSpec(240, CubicBezier.EaseExit, 110),
            Blend = new ChannelSpec(240, CubicBezier.EaseOut, 60)
        }
    };
}
