using System;
using System.Drawing;
using Sunny.ClickGui.Rendering;
using Sunny.ClickGui.Rendering.Transition;

namespace Sunny.ClickGui.UI;

public sealed partial class ClickGuiEngine
{
    private TransitionKind _transitionKind = TransitionKind.SplitTether;
    private readonly TransitionRunner _transition = new();
    private TransitionSample _transitionSample = TransitionSample.Opaque;

    public TransitionKind ActiveTransition => _transitionKind;

    /// <summary>Switches the active open/close profile (runtime and offscreen renders share it).</summary>
    public void SetTransitionKind(TransitionKind kind)
    {
        _transitionKind = kind;
        if (kind != TransitionKind.Classic)
        {
            _transition.Configure(kind, _registry.Appearance.PanelBlur);
            _transition.SetPanelContext(BuildPanelContext());
        }
        RefreshTransitionSample();
        MarkDirty();
    }

    /// <summary>Deterministic single-frame evaluation for offscreen capture (frame strips, tests).</summary>
    public void SetTransitionFrame(TransitionKind kind, bool open, double elapsedMs)
    {
        _transitionKind = kind;
        if (kind != TransitionKind.Classic)
        {
            _transition.Configure(kind, _registry.Appearance.PanelBlur);
            TransitionPanelContext ctx = BuildPanelContext();
            _transition.SetPanelContext(ctx);
            _transition.Snap(TransitionRunner.EvaluateAt(kind, open, Math.Max(0.0, elapsedMs), _registry.Appearance.PanelBlur, ctx));
        }
        RefreshTransitionSample();
        MarkDirty();
    }

    internal void RefreshTransitionSample() => _transitionSample = CurrentTransitionSample();

    /// <summary>The frame the renderer and the hit-test map should both use.</summary>
    public TransitionSample CurrentTransitionSample()
        => _transitionKind == TransitionKind.Classic ? BuildClassicSample(_guiFade.Value) : _transition.Sample;

    /// <summary>
    /// Legacy path folded into the shared sample model. Keeping the historic
    /// <c>min(1, fade * 1.15)</c> remap and the <c>Rem(0.5)</c> rise here means the classic
    /// profile still renders byte-identical frames.
    /// </summary>
    private TransitionSample BuildClassicSample(double fade) => new()
    {
        BackdropOpacity = Math.Clamp(fade, 0.0, 1.0),
        BackdropBlend = 1.0,
        CardBlurPx = double.NaN,
        ContentOpacity = Math.Min(1.0, fade * 1.15),
        RiseUnits = 1.0 - fade,
        Scale = 1.0,
        ClipProgress = 1.0
    };

    /// <summary>
    /// Two different stagger orders, deliberately kept apart:
    /// <list type="bullet">
    /// <item><c>DelayFactor</c> is radial — 0 at the bloom origin (island centre), 1 at the farthest
    /// panel — and feeds per-panel alpha and jitter.</item>
    /// <item><c>SweepFactor</c> is horizontal — 0 for the leftmost column, 1 for the rightmost — and
    /// feeds the clip band only, so the reveal unrolls left-to-right.</item>
    /// </list>
    /// </summary>
    private TransitionPanelContext BuildPanelContext()
    {
        int count = _panelLayouts.Count;
        if (count == 0) return TransitionPanelContext.Empty;

        var delay = new double[count];
        var dirX = new double[count];
        var dirY = new double[count];
        var dist = new double[count];
        var rawX = new double[count];
        var rawY = new double[count];
        var centerX = new double[count];
        var centerY = new double[count];

        double originX = _lastViewportW * 0.5;
        double islandBottom = _islandLayout.Bounds.Height > 0f ? _islandLayout.Bounds.Bottom : _lastViewportH * 0.18;
        double maxDist = 1.0;

        for (int i = 0; i < count; i++)
        {
            RectangleF b = _panelLayouts[i].Bounds;
            double cx = b.X + b.Width * 0.5;
            double cy = b.Y + b.Height * 0.5;
            centerX[i] = cx;
            centerY[i] = cy;
            double vx = cx - originX;
            double vy = cy - islandBottom;
            double len = Math.Sqrt(vx * vx + vy * vy);
            dist[i] = len;
            rawX[i] = len <= 0.0001 ? 0.0 : vx / len;
            rawY[i] = len <= 0.0001 ? 1.0 : vy / len;
            if (len > maxDist) maxDist = len;
        }

        for (int i = 0; i < count; i++)
        {
            delay[i] = Math.Clamp(dist[i] / maxDist, 0.0, 1.0);
            dirX[i] = rawX[i];
            dirY[i] = rawY[i];
        }

        // Left-to-right rank by screen X (ties broken by Y) — the order a reader's eye follows.
        var order = new int[count];
        for (int i = 0; i < count; i++) order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            int byX = centerX[a].CompareTo(centerX[b]);
            return byX != 0 ? byX : centerY[a].CompareTo(centerY[b]);
        });

        var sweep = new double[count];
        for (int rank = 0; rank < count; rank++)
        {
            sweep[order[rank]] = count > 1 ? rank / (count - 1.0) : 0.0;
        }

        return new TransitionPanelContext
        {
            Count = count,
            DelayFactor = delay,
            SweepFactor = sweep,
            DirX = dirX,
            DirY = dirY
        };
    }

    /// <summary>
    /// Panel rect after the reveal band (unchanged at full progress). The band starts one corner
    /// radius <em>above</em> the card instead of at the island bottom: the old hard cut crossed the
    /// rounded top corners, which read as a roller shutter slicing them off.
    /// </summary>
    internal RectangleF GetPanelVisibleRect(PanelLayout pl)
    {
        RectangleF b = pl.Bounds;
        int index = _panelLayouts.IndexOf(pl);
        double progress = _transitionSample.ClipFor(index);
        if (progress >= 0.999) return b;

        float pad = (float)_tokens.Rem(0.625) + 1f;
        float top = b.Top - pad;
        float bottom = top + (float)(progress * Math.Max(0f, b.Bottom - top));
        if (bottom <= top) return new RectangleF(b.X, top, b.Width, 0f);
        return new RectangleF(b.X, top, b.Width, bottom - top);
    }

    /// <summary>Panel hit rect, including the jitter offset and the tether clip band.</summary>
    internal RectangleF GetPanelHitRect(PanelLayout pl) => OffsetByPanelJitter(pl, GetPanelVisibleRect(pl));

    /// <summary>Body hit rect (scroll / wheel / double-click), clipped by both the body and the transition.</summary>
    internal RectangleF GetPanelBodyHitRect(PanelLayout pl)
    {
        RectangleF visible = GetPanelVisibleRect(pl);
        RectangleF body = pl.BodyClipRect;

        float x = Math.Max(visible.X, body.X);
        float y = Math.Max(visible.Y, body.Y);
        float right = Math.Min(visible.Right, body.Right);
        float bottom = Math.Min(visible.Bottom, body.Bottom);
        if (right <= x || bottom <= y) return new RectangleF(x, y, 0f, 0f);

        return OffsetByPanelJitter(pl, new RectangleF(x, y, right - x, bottom - y));
    }

    /// <summary>Headers move with the panel, so drag hit-testing must follow the same offset.</summary>
    internal RectangleF OffsetPanelAnchor(PanelLayout pl, RectangleF rect) => OffsetByPanelJitter(pl, rect);

    private RectangleF OffsetByPanelJitter(PanelLayout pl, RectangleF rect)
    {
        if (!_transitionSample.HasPanelAlpha) return rect;
        int index = _panelLayouts.IndexOf(pl);
        if (index < 0) return rect;

        float jx = (float)_transitionSample.JitterXFor(index);
        float jy = (float)_transitionSample.JitterYFor(index);
        if (Math.Abs(jx) < 0.01f && Math.Abs(jy) < 0.01f) return rect;

        rect.X += jx;
        rect.Y += jy;
        return rect;
    }
}
