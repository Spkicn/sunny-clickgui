using System;

namespace Sunny.ClickGui.Rendering.Transition;

/// <summary>
/// Per-panel layout facts used by the staggered channels: how far each column sits from
/// the bloom origin (0..1) and which way it should scatter.
/// </summary>
public sealed class TransitionPanelContext
{
    public static readonly TransitionPanelContext Empty = new();

    public int Count { get; init; }

    /// <summary>Radial factor: 0 at the bloom origin (island centre), 1 at the farthest panel. Feeds alpha and jitter.</summary>
    public double[] DelayFactor { get; init; } = Array.Empty<double>();

    /// <summary>
    /// Horizontal sweep order: 0 = leftmost panel, 1 = rightmost. Feeds the clip band only, so a
    /// reveal can run left-to-right while alpha/jitter keep their centre-out behaviour. A closing
    /// band reuses it mirrored (rightmost first).
    /// </summary>
    public double[] SweepFactor { get; init; } = Array.Empty<double>();
    public double[] DirX { get; init; } = Array.Empty<double>();
    public double[] DirY { get; init; } = Array.Empty<double>();
}

/// <summary>Pure interpolation of two extreme samples along a channel set.</summary>
public static class TransitionMath
{
    public static TransitionSample Evaluate(
        TransitionSample from,
        TransitionSample to,
        ChannelSet cs,
        TransitionPanelContext? ctx,
        double elapsedMs,
        double userBlurPx)
    {
        ctx ??= TransitionPanelContext.Empty;

        double ResolveBlur(double value) => double.IsNaN(value) ? userBlurPx : value;
        double Lerp(double a, double b, double t) => a + (b - a) * t;

        double blurFrom = ResolveBlur(from.CardBlurPx);
        double blurTo = ResolveBlur(to.CardBlurPx);

        // Per-panel opacity only participates when at least one extreme actually declares it;
        // an empty array means "every panel is at 0" (used by the cascade / bloom closed frames).
        bool perPanelAlpha = from.PanelAlpha != null || to.PanelAlpha != null;
        bool scatter = cs.JitterPx > 0.0001 || from.JitterX != null || to.JitterX != null;
        // A spread or a per-panel extreme means each column reveals on its own schedule.
        bool perPanelClip = cs.ClipSpreadMs > 0 || from.PanelClip != null || to.PanelClip != null;
        double[]? alpha = null;
        double[]? clip = null;
        double[]? jitterX = null;
        double[]? jitterY = null;

        if (ctx.Count > 0 && (perPanelAlpha || scatter || perPanelClip))
        {
            if (perPanelAlpha) alpha = new double[ctx.Count];
            if (perPanelClip) clip = new double[ctx.Count];
            if (scatter)
            {
                jitterX = new double[ctx.Count];
                jitterY = new double[ctx.Count];
            }

            for (int i = 0; i < ctx.Count; i++)
            {
                double factor = i < ctx.DelayFactor.Length ? ctx.DelayFactor[i] : 0.0;
                double sweep = i < ctx.SweepFactor.Length ? ctx.SweepFactor[i] : factor;
                double dirX = i < ctx.DirX.Length ? ctx.DirX[i] : 0.0;
                double dirY = i < ctx.DirY.Length ? ctx.DirY[i] : 0.0;

                var spec = new ChannelSpec(
                    cs.Panel.DurationMs,
                    cs.Panel.Curve,
                    cs.Panel.DelayMs + (int)Math.Round(factor * Math.Max(0, cs.PanelSpreadMs)));

                double a0 = from.PanelAlpha != null
                    ? (i < from.PanelAlpha.Length ? from.PanelAlpha[i] : 0.0)
                    : from.ContentOpacity;
                double a1 = to.PanelAlpha != null
                    ? (i < to.PanelAlpha.Length ? to.PanelAlpha[i] : 0.0)
                    : to.ContentOpacity;

                double u = spec.U(elapsedMs, perPanelAlpha ? a1 - a0 : 0.0);

                if (alpha != null) alpha[i] = Lerp(a0, a1, u);

                if (clip != null)
                {
                    double c0 = from.ClipFor(i);
                    double c1 = to.ClipFor(i);

                    // Closing mirrors the opening wave: the band retreats from the right, so the
                    // column that arrived last leaves first.
                    double clipSweep = c1 < c0 ? 1.0 - sweep : sweep;

                    var clipSpec = new ChannelSpec(
                        cs.Clip.DurationMs,
                        cs.Clip.Curve,
                        cs.Clip.DelayMs + (int)Math.Round(clipSweep * Math.Max(0, cs.ClipSpreadMs)));

                    clip[i] = Lerp(c0, c1, clipSpec.U(elapsedMs, c1 - c0));
                }

                if (jitterX != null && jitterY != null)
                {
                    double amp = cs.JitterPx * (1.0 - u);
                    jitterX[i] = Lerp(from.JitterXFor(i), to.JitterXFor(i), u) + dirX * amp;
                    jitterY[i] = Lerp(from.JitterYFor(i), to.JitterYFor(i), u) + dirY * amp;
                }
            }
        }

        return new TransitionSample
        {
            BackdropOpacity = Lerp(from.BackdropOpacity, to.BackdropOpacity,
                cs.Backdrop.U(elapsedMs, to.BackdropOpacity - from.BackdropOpacity)),
            BackdropBlend = Lerp(from.BackdropBlend, to.BackdropBlend,
                cs.Blend.U(elapsedMs, to.BackdropBlend - from.BackdropBlend)),
            CardBlurPx = Lerp(blurFrom, blurTo,
                cs.CardBlur.U(elapsedMs, Math.Abs(blurFrom - blurTo) / Math.Max(1.0, userBlurPx))),
            ContentOpacity = Lerp(from.ContentOpacity, to.ContentOpacity,
                cs.Content.U(elapsedMs, to.ContentOpacity - from.ContentOpacity)),
            RiseUnits = Lerp(from.RiseUnits, to.RiseUnits,
                cs.Rise.U(elapsedMs, Math.Abs(to.RiseUnits - from.RiseUnits))),
            Scale = Lerp(from.Scale, to.Scale,
                cs.Scale.U(elapsedMs, Math.Abs(to.Scale - from.Scale) * 100.0)),
            ClipProgress = Lerp(from.ClipProgress, to.ClipProgress,
                cs.Clip.U(elapsedMs, to.ClipProgress - from.ClipProgress)),
            PanelAlpha = alpha,
            PanelClip = clip,
            JitterX = jitterX,
            JitterY = jitterY
        };
    }
}

/// <summary>
/// Stateful driver for the active profile. Holds the "from" frame so an interrupted
/// transition resumes smoothly instead of snapping back to an extreme.
/// </summary>
public sealed class TransitionRunner
{
    private TransitionProfile _profile = TransitionProfiles.Get(TransitionKind.Classic);
    private TransitionSample _from = TransitionSample.Opaque;
    private TransitionSample _to = TransitionSample.Opaque;
    private TransitionPanelContext _ctx = TransitionPanelContext.Empty;
    private bool _opening = true;
    private long _startMs;
    private bool _active;
    private double _userBlur = 34.0;

    public TransitionKind Kind => _profile.Kind;
    public bool IsActive => _active;
    public TransitionSample Sample { get; private set; } = TransitionSample.Opaque;

    public void Configure(TransitionKind kind, double userBlurPx)
    {
        _profile = TransitionProfiles.Get(kind);
        _userBlur = userBlurPx;
        _active = false;
        Sample = _profile.Open;
        _from = _to = Sample;
    }

    public void SetUserBlur(double userBlurPx) => _userBlur = userBlurPx;

    public void SetPanelContext(TransitionPanelContext? ctx)
        => _ctx = ctx ?? TransitionPanelContext.Empty;

    /// <summary>Starts (or restarts) a transition. <paramref name="from"/> is the frame currently on screen.</summary>
    public void Begin(bool open, long nowMs, TransitionSample? from = null)
    {
        _opening = open;
        _to = open ? _profile.Open : _profile.Closed;
        _from = from ?? (open ? _profile.Closed : _profile.Open);
        _startMs = nowMs;
        _active = true;
        Sample = _from;
    }

    public void Snap(TransitionSample sample)
    {
        Sample = sample;
        _from = _to = sample;
        _active = false;
    }

    /// <summary>Advances the transition; returns true while the frame is still changing.</summary>
    public bool Step(long nowMs)
    {
        if (!_active) return false;

        ChannelSet cs = _opening ? _profile.OpenChannels : _profile.CloseChannels;
        double elapsed = nowMs - _startMs;
        Sample = TransitionMath.Evaluate(_from, _to, cs, _ctx, elapsed, _userBlur);

        if (elapsed >= cs.MaxDurationMs)
        {
            Sample = _to;
            _active = false;
        }

        return true;
    }

    /// <summary>Deterministic single-frame evaluation used by offscreen rendering and tests.</summary>
    public static TransitionSample EvaluateAt(
        TransitionKind kind,
        bool open,
        double elapsedMs,
        double userBlurPx,
        TransitionPanelContext? ctx)
    {
        TransitionProfile profile = TransitionProfiles.Get(kind);
        ChannelSet cs = open ? profile.OpenChannels : profile.CloseChannels;
        TransitionSample from = open ? profile.Closed : profile.Open;
        TransitionSample to = open ? profile.Open : profile.Closed;
        return TransitionMath.Evaluate(from, to, cs, ctx, elapsedMs, userBlurPx);
    }
}
