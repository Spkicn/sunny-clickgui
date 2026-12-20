using System.Drawing;
using Sunny.ClickGui.Contracts;
using Sunny.ClickGui.Platform;
using Sunny.ClickGui.Rendering;
using Sunny.ClickGui.Runtime;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Sunny.ClickGui.UI;

public sealed partial class ClickGuiEngine
{
    private readonly Dictionary<string, long> _liveHudRefreshAtMs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when at least one enabled HUD widget asked to remain visible on the desktop.</summary>
    public bool HasDesktopHud => _registry.HudWidgets.Any(w => w.Enabled && w.HudModule.ShowOnDesktop);

    private float HudStatsPadding => _tokens.Rem(0.5625);
    private float HudStatsHeaderHeight => _tokens.Rem(1.0);
    private float HudStatsRowGap => _tokens.Rem(0.30);
    private float HudStatsRowHeight => _tokens.Rem(1.30);

    private float GetHudStatsHeight(int rowCount)
        => MathF.Ceiling(HudStatsPadding * 2f + HudStatsHeaderHeight + HudStatsRowGap + Math.Max(1, rowCount) * HudStatsRowHeight);

    /// <summary>
    /// Requests a frame only when a visible, enabled, self-refreshing HUD widget is due. Ordinary
    /// ClickGUI usage, the desktop with the widget disabled, and all static HUD widgets do not poll.
    /// </summary>
    private void TickLiveHud(long now)
    {
        bool editorVisible = _isOpen && !_isClosing && IsHudEditorActive;
        bool desktopVisible = !_isOpen && !_isClosing && HasDesktopHud;

        foreach (var widget in _registry.HudWidgets)
        {
            int intervalMs = widget.HudModule.RefreshIntervalMs;
            bool visible = editorVisible || (desktopVisible && widget.HudModule.ShowOnDesktop);
            if (!widget.Enabled || intervalMs <= 0 || !visible)
            {
                // Forget inactive widgets so re-enabling them requests a fresh first frame.
                _liveHudRefreshAtMs.Remove(widget.Id);
                continue;
            }

            if (!_liveHudRefreshAtMs.TryGetValue(widget.Id, out long lastRefresh))
            {
                _liveHudRefreshAtMs[widget.Id] = now;
                MarkDirty();
                continue;
            }
            if (now - lastRefresh >= intervalMs)
            {
                _liveHudRefreshAtMs[widget.Id] = now;
                // Repaint from the resident clean backdrop only. Never hide/re-show the passive
                // window for a scheduled telemetry frame: that makes the whole HUD blink.
                MarkDirty();
            }
        }
    }

    /// <summary>Draws opt-in persistent widgets while the main overlay is completely closed.</summary>
    private void DrawDesktopHud(D2DRenderHost host)
    {
        if (!HasDesktopHud) return;
        int viewportW = host.Width;
        int viewportH = host.Height;
        _lastViewportW = viewportW;
        _lastViewportH = viewportH;
        _registry.EnsureHudWidgetPositions(viewportW, viewportH);
        foreach (var widget in _registry.HudWidgets)
        {
            if (!widget.Enabled || !widget.HudModule.ShowOnDesktop) continue;
            RectangleF rect = GetHudWidgetRect(widget, viewportW);
            DrawHudWidget(host, widget, rect, viewportW, isSelected: false);
        }
    }

    /// <summary>
    /// Borderless live telemetry card: the same frosted backdrop pipeline as Click GUI surfaces,
    /// smoked with PopoverBg for legibility, then a quiet heading and metric rows with capsule meters.
    /// </summary>
    private void DrawHudStatsCard(D2DRenderHost host, RectangleF rect, HudRenderSnapshot snap)
    {
        if (snap.Stats == null || snap.Stats.Count == 0) return;
        var dc = host.Context;
        float radius = _tokens.Rem(0.375);
        float grain = (float)_registry.Appearance.EffectiveGrainOpacity;
        // Reuse the clean desktop capture owned by the renderer, exactly like Click GUI panels.
        // Live metric frames only change their text and meters; they never recapture the desktop.
        host.DrawFrostedSurface(rect, radius, _tokens.PopoverBg, _tokens.Hairline, grain, elevated: false);

        float pad = HudStatsPadding;
        float contentX = rect.X + pad;
        float contentW = Math.Max(24f, rect.Width - pad * 2f);
        float headerH = HudStatsHeaderHeight;
        var headerRect = new RectangleF(contentX, rect.Y + pad, contentW, headerH);
        if (!string.IsNullOrEmpty(snap.PrimaryText))
        {
            DrawText(host, snap.PrimaryText, SansFont, _tokens.Rem(0.656), FontWeight.SemiBold, _tokens.TextPrimary, headerRect, TextAlignment.Leading);
        }
        if (!string.IsNullOrEmpty(snap.SecondaryText))
        {
            DrawText(host, snap.SecondaryText, MonoFont, _tokens.Rem(0.5625), FontWeight.Normal, _tokens.TextMuted, headerRect, TextAlignment.Trailing);
        }

        float y = headerRect.Bottom + HudStatsRowGap;
        float rowH = HudStatsRowHeight;
        float lineH = _tokens.Rem(0.875);
        float barH = MathF.Max(2f, MathF.Round(_tokens.Rem(0.1875)));
        float labelW = Math.Min(contentW * 0.34f, _tokens.Rem(3.6));
        float valueGap = _tokens.Rem(0.3125);
        var labelBrush = host.Brush(_tokens.TextMuted);
        var valueBrush = host.Brush(_tokens.TextPrimary);
        var trackBrush = host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.085f));
        var fillBrush = host.Brush(_tokens.Accent);

        foreach (var row in snap.Stats)
        {
            var labelRect = new RectangleF(contentX, y, labelW, lineH);
            var valueRect = new RectangleF(contentX + labelW + valueGap, y, Math.Max(8f, contentW - labelW - valueGap), lineH);
            DrawText(host, row.Label ?? string.Empty, SansFont, _tokens.Rem(0.59), FontWeight.SemiBold, _tokens.TextMuted, labelRect, TextAlignment.Leading);
            DrawText(host, row.Value ?? string.Empty, MonoFont, _tokens.Rem(0.625), FontWeight.SemiBold, _tokens.TextPrimary, valueRect, TextAlignment.Trailing);

            float barY = y + lineH + _tokens.Rem(0.15);
            var trackRect = new RectangleF(contentX, barY, contentW, barH);
            float barRadius = barH * 0.5f;
            dc.FillRoundedRectangle(new RoundedRectangle(trackRect, barRadius, barRadius), trackBrush);
            if (row.Progress.HasValue && !double.IsNaN(row.Progress.Value) && !double.IsInfinity(row.Progress.Value))
            {
                float fraction = (float)Math.Clamp(row.Progress.Value, 0.0, 1.0);
                float fillW = MathF.Min(contentW, MathF.Max(barH, contentW * fraction));
                var fillRect = new RectangleF(contentX, barY, fillW, barH);
                dc.FillRoundedRectangle(new RoundedRectangle(fillRect, barRadius, barRadius), fillBrush);
            }
            y += rowH;
        }
    }
}
