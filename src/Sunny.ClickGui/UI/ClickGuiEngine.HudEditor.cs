using System.Drawing;
using System.Numerics;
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
    // Active top-bar view: 0 = Click GUI, 1 = HUD Editor
    private int _activeView;
    private readonly ScalarAnim _tabIndicatorAnim = new(0.0);

    // HUD Editor interaction state
    private string? _hudSelectedId;
    private bool _hudSnapEnabled = true;
    private HudWidgetState? _hudDragWidget;
    private float _hudDragStartMouseX, _hudDragStartMouseY;
    private double _hudDragOrigX, _hudDragOrigY;
    private float? _hudGuideV;
    private float? _hudGuideH;

    // Bottom 3-button dock layout
    private RectangleF _hudDockBounds;
    private RectangleF _hudDockWidgetsBtn;
    private RectangleF _hudDockSnapBtn;
    private RectangleF _hudDockResetBtn;

    // Reusable native Multi-select descriptor for the Widgets picker popup
    private ParamDescriptor? _hudWidgetsMultiParam;

    public bool IsHudEditorActive => _activeView == 1;

    public void SetActiveView(int view)
    {
        int next = view == 1 ? 1 : 0;
        if (_activeView == next) return;
        _activeView = next;
        _tabIndicatorAnim.AnimateTo(next, 240, CubicBezier.EaseOut, _clock.ElapsedMilliseconds);
        CloseOverlay();
        CloseConfigPopover();
        _searchFocused = false;
        _profileSearchFocused = false;
        _profileRenamingId = null;
        _hudSelectedId = null;
        _hudDragWidget = null;
        _hudGuideV = null;
        _hudGuideH = null;
        if (next == 1)
        {
            _registry.EnsureHudWidgetPositions(_lastViewportW, _lastViewportH);
        }
        MarkDirty();
    }

    private void BuildHudEditorDockLayout(int viewportW, int viewportH)
    {
        float anchorB = _notiAnchorBottom > 0 ? Math.Min(_notiAnchorBottom, viewportH) : viewportH;
        float dockH = MathF.Round(_tokens.Rem(2.125));
        float btnH = MathF.Round(_tokens.Rem(1.625));
        float padX = _tokens.Rem(0.3125);
        float gap = _tokens.Rem(0.1875);
        float sepW = _tokens.Rem(0.35);

        float wBtnW = MathF.Round(_tokens.Rem(5.65));
        float sBtnW = MathF.Round(_tokens.Rem(3.1));
        float rBtnW = MathF.Round(_tokens.Rem(3.25));
        float totalW = padX * 2f + wBtnW + sepW + sBtnW + gap + rBtnW;

        float left = MathF.Round((viewportW - totalW) * 0.5f);
        float top = MathF.Round(anchorB - _tokens.Rem(3.625) - dockH);
        float btnY = MathF.Round(top + (dockH - btnH) * 0.5f);

        _hudDockBounds = new RectangleF(left, top, MathF.Round(totalW), dockH);
        float x = left + padX;
        _hudDockWidgetsBtn = new RectangleF(MathF.Round(x), btnY, wBtnW, btnH);
        x += wBtnW + sepW;
        _hudDockSnapBtn = new RectangleF(MathF.Round(x), btnY, sBtnW, btnH);
        x += sBtnW + gap;
        _hudDockResetBtn = new RectangleF(MathF.Round(x), btnY, rBtnW, btnH);
    }

    private RectangleF GetHudWidgetRect(HudWidgetState w, int viewportW)
    {
        var snap = w.HudModule.GetHudSnapshot(_registry.Context);
        float width = (float)w.Width;
        float height = (float)w.Height;
        if (snap.Lines != null && snap.Lines.Count > 0)
        {
            float lineH = MathF.Round(_tokens.Rem(1.15));
            height = Math.Max(lineH, snap.Lines.Count * lineH + _tokens.Rem(0.25));
            width = Math.Max(_tokens.Rem(6.5), (float)w.Width);
        }
        w.Width = width;
        w.Height = height;
        float x = MathF.Round((float)Math.Clamp(w.X, 8, Math.Max(8, viewportW - width - 8)));
        float y = MathF.Round((float)Math.Clamp(w.Y, 8, Math.Max(8, _lastViewportH - height - 8)));
        return new RectangleF(x, y, MathF.Round(width), MathF.Round(height));
    }

    private void DrawHudEditorView(D2DRenderHost host)
    {
        var dc = host.Context;
        int vw = host.Width;
        int vh = host.Height;
        _registry.EnsureHudWidgetPositions(vw, vh);
        BuildHudEditorDockLayout(vw, vh);

        // 1. Subtle dot grid background
        float step = 20f;
        var dotBrush = host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.055f));
        for (float gx = 10f; gx < vw; gx += step)
        {
            for (float gy = 10f; gy < vh; gy += step)
            {
                dc.FillRectangle(new RectangleF(gx, gy, 1f, 1f), dotBrush);
            }
        }

        // 2. Subtle center crosshair reference
        float cx = MathF.Round(vw * 0.5f) + 0.5f;
        float cy = MathF.Round(vh * 0.5f) + 0.5f;
        var crossBrush = host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.22f));
        dc.DrawLine(new Vector2(cx - 7f, cy), new Vector2(cx + 7f, cy), crossBrush, 1f);
        dc.DrawLine(new Vector2(cx, cy - 7f), new Vector2(cx, cy + 7f), crossBrush, 1f);

        // 3. Subtle 9-slot bottom hotbar safe-zone reference
        float anchorB = _notiAnchorBottom > 0 ? Math.Min(_notiAnchorBottom, vh) : vh;
        float slotSz = MathF.Round(_tokens.Rem(1.85));
        float slotGap = 2f;
        float hbW = slotSz * 9f + slotGap * 8f + 8f;
        float hbH = slotSz + 8f;
        var hbRect = new RectangleF(MathF.Round((vw - hbW) * 0.5f), MathF.Round(anchorB - hbH - _tokens.Rem(0.75)), hbW, hbH);
        dc.FillRoundedRectangle(new RoundedRectangle(hbRect, 4f, 4f), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.03f)));
        var slotBrush = host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.045f));
        for (int i = 0; i < 9; i++)
        {
            var sr = new RectangleF(hbRect.X + 4f + i * (slotSz + slotGap), hbRect.Y + 4f, slotSz, slotSz);
            dc.DrawRectangle(sr, slotBrush, 1f);
        }

        // 4. Magnetic alignment guides while dragging
        if (_hudGuideV.HasValue)
        {
            float gx = MathF.Round(_hudGuideV.Value) + 0.5f;
            dc.DrawLine(new Vector2(gx, 0), new Vector2(gx, vh), host.Brush(_tokens.AccentSoft(0.55f)), 1f);
        }
        if (_hudGuideH.HasValue)
        {
            float gy = MathF.Round(_hudGuideH.Value) + 0.5f;
            dc.DrawLine(new Vector2(0, gy), new Vector2(vw, gy), host.Brush(_tokens.AccentSoft(0.55f)), 1f);
        }

        // 5. WYSIWYG Enabled HUD Widgets (zero wrapper background; sharp 1px dashed outline ONLY when selected/dragging)
        foreach (var w in _registry.HudWidgets)
        {
            if (!w.Enabled) continue;
            var rect = GetHudWidgetRect(w, vw);
            bool isSelected = string.Equals(w.Id, _hudSelectedId, StringComparison.OrdinalIgnoreCase) || _hudDragWidget == w;
            DrawHudWidget(host, w, rect, vw, isSelected);
        }

        // 6. Compact 3-button bottom dock (fades to 0.14 while dragging)
        bool dragging = _hudDragWidget != null;
        if (dragging)
        {
            dc.PushLayer(new LayerParameters1
            {
                ContentBounds = _hudDockBounds,
                MaskTransform = Matrix3x2.Identity,
                Opacity = 0.14f
            }, null!);
        }

        float grain = (float)_registry.Appearance.EffectiveGrainOpacity;
        host.DrawFrostedSurface(_hudDockBounds, _tokens.Rem(0.4375), _tokens.StripBg, _tokens.Hairline, grain, elevated: true);

        int enabledCount = _registry.HudWidgets.Count(w => w.Enabled);
        int totalCount = _registry.HudWidgets.Count;
        bool pickerOpen = _overlay != null && !_overlayClosing && _overlay.IsHudWidgetsPicker;

        DrawHudDockChip(host, _hudDockWidgetsBtn, $"Widgets {enabledCount}/{totalCount}", pickerOpen);

        float sepX = MathF.Round(_hudDockWidgetsBtn.Right + (_hudDockSnapBtn.Left - _hudDockWidgetsBtn.Right) * 0.5f) + 0.5f;
        dc.DrawLine(
            new Vector2(sepX, _hudDockBounds.Y + _tokens.Rem(0.625)),
            new Vector2(sepX, _hudDockBounds.Bottom - _tokens.Rem(0.625)),
            host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.09f)),
            1f);

        DrawHudDockChip(host, _hudDockSnapBtn, "Snap", _hudSnapEnabled);
        DrawHudDockChip(host, _hudDockResetBtn, "Reset", false);

        if (dragging)
        {
            dc.PopLayer();
        }
    }

    private void DrawHudDockChip(D2DRenderHost host, RectangleF rect, string label, bool isOn)
    {
        var dc = host.Context;
        bool hov = rect.Contains(_mouseX, _mouseY);
        var bg = isOn
            ? _tokens.Accent
            : (hov ? ThemeTokens.Rgba(255, 255, 255, 0.09f) : ThemeTokens.Rgba(255, 255, 255, 0.045f));
        var fg = isOn ? _tokens.AccentInk : (hov ? _tokens.TextPrimary : _tokens.TextMuted);
        dc.FillRoundedRectangle(new RoundedRectangle(rect, _tokens.Rem(0.25), _tokens.Rem(0.25)), host.Brush(bg));
        DrawText(host, label, SansFont, _tokens.Rem(0.656), FontWeight.Medium, fg, rect, TextAlignment.Center);
    }

    private void DrawHudWidget(D2DRenderHost host, HudWidgetState w, RectangleF rect, int viewportW, bool isSelected)
    {
        var dc = host.Context;
        var snap = w.HudModule.GetHudSnapshot(_registry.Context);
        float grain = (float)_registry.Appearance.EffectiveGrainOpacity;

        if (snap.HasCardSurface)
        {
            // Target HUD-style card widget
            host.DrawFrostedSurface(rect, _tokens.Rem(0.375), ThemeTokens.Rgba(20, 22, 28, 0.44f), _tokens.Hairline, grain, elevated: false);

            float pad = _tokens.Rem(0.56);
            float avSz = MathF.Round(rect.Height - pad * 1.6f);
            float contentX = rect.X + pad;
            if (!string.IsNullOrEmpty(snap.AvatarBadge))
            {
                var avRect = new RectangleF(contentX, MathF.Round(rect.Y + (rect.Height - avSz) * 0.5f), avSz, avSz);
                dc.FillRoundedRectangle(new RoundedRectangle(avRect, _tokens.Rem(0.25), _tokens.Rem(0.25)), host.Brush(_tokens.AccentSoft(0.16f)));
                DrawText(host, snap.AvatarBadge, MonoFont, _tokens.Rem(0.75), FontWeight.SemiBold, _tokens.Accent, avRect, TextAlignment.Center);
                contentX = avRect.Right + _tokens.Rem(0.55);
            }

            float infoW = Math.Max(20f, rect.Right - pad - contentX);
            var headR = new RectangleF(contentX, rect.Y + pad * 0.65f, infoW, _tokens.Rem(1.0));
            DrawText(host, snap.PrimaryText, SansFont, _tokens.Rem(0.72), FontWeight.SemiBold, _tokens.TextPrimary, headR, TextAlignment.Leading);
            if (!string.IsNullOrEmpty(snap.SecondaryText))
            {
                DrawText(host, snap.SecondaryText, MonoFont, _tokens.Rem(0.59), FontWeight.Normal, _tokens.TextMuted, headR, TextAlignment.Trailing);
            }

            if (snap.BarProgress.HasValue)
            {
                float barH = MathF.Round(_tokens.Rem(0.25));
                var barBg = new RectangleF(contentX, rect.Bottom - pad * 0.95f - barH, infoW, barH);
                dc.FillRoundedRectangle(new RoundedRectangle(barBg, barH * 0.5f, barH * 0.5f), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.08f)));
                float fillW = Math.Max(barH, infoW * (float)Math.Clamp(snap.BarProgress.Value, 0.0, 1.0));
                var barFg = new RectangleF(barBg.X, barBg.Y, fillW, barH);
                dc.FillRoundedRectangle(new RoundedRectangle(barFg, barH * 0.5f, barH * 0.5f), host.Brush(_tokens.Accent));
            }
        }
        else if (snap.Lines != null && snap.Lines.Count > 0)
        {
            // Array List-style borderless stacked lines with auto-mirrored accent bar
            bool onLeft = snap.MirrorAlignmentOnLeft && (rect.X + rect.Width * 0.5f < viewportW * 0.5f);
            float lineH = MathF.Round(_tokens.Rem(1.15));
            float y = rect.Y + _tokens.Rem(0.125);
            foreach (var line in snap.Lines)
            {
                var lr = new RectangleF(rect.X + _tokens.Rem(0.5), y, Math.Max(20f, rect.Width - _tokens.Rem(1.0)), lineH);
                DrawText(host, line, SansFont, _tokens.Rem(0.6875), FontWeight.Medium, _tokens.TextPrimary, lr, onLeft ? TextAlignment.Leading : TextAlignment.Trailing);
                float barX = onLeft ? rect.X : rect.Right - 2f;
                dc.FillRectangle(new RectangleF(barX, y + 1f, 2f, lineH - 2f), host.Brush(_tokens.Accent));
                y += lineH;
            }
        }
        else
        {
            // Watermark / Coords / BPS / Ping pure borderless text
            var padR = new RectangleF(rect.X + _tokens.Rem(0.35), rect.Y, Math.Max(20f, rect.Width - _tokens.Rem(0.7)), rect.Height);
            bool isBrand = string.Equals(w.Id, "hud.watermark", StringComparison.OrdinalIgnoreCase);
            float primW = MeasureTextWidth(host, snap.PrimaryText, isBrand ? SansFont : MonoFont, _tokens.Rem(isBrand ? 0.78 : 0.59), FontWeight.SemiBold);
            var primR = new RectangleF(padR.X, padR.Y, primW + 4f, padR.Height);
            DrawText(host, snap.PrimaryText, isBrand ? SansFont : MonoFont, _tokens.Rem(isBrand ? 0.78 : 0.59), FontWeight.SemiBold, isBrand ? _tokens.Accent : _tokens.TextMuted, primR, TextAlignment.Leading);
            if (!string.IsNullOrEmpty(snap.SecondaryText))
            {
                var secR = new RectangleF(primR.Right + _tokens.Rem(0.35), padR.Y, Math.Max(10f, padR.Right - primR.Right - _tokens.Rem(0.35)), padR.Height);
                DrawText(host, snap.SecondaryText, MonoFont, _tokens.Rem(0.64), FontWeight.Normal, isBrand ? _tokens.TextSecondary : _tokens.TextPrimary, secR, TextAlignment.Leading);
            }
        }

        // Sharp square-corner 1px dashed outline + coordinate tag ONLY when clicked/selected or dragging
        if (isSelected)
        {
            using var dashStyle = host.Factory.CreateStrokeStyle(new StrokeStyleProperties
            {
                DashStyle = DashStyle.Dash,
                DashCap = CapStyle.Flat,
                StartCap = CapStyle.Flat,
                EndCap = CapStyle.Flat
            });
            var outR = new RectangleF(rect.X - 0.5f, rect.Y - 0.5f, rect.Width + 1f, rect.Height + 1f);
            dc.DrawRectangle(outR, host.Brush(_tokens.AccentSoft(0.75f)), 1f, dashStyle);

            string tag = $"{w.Label} · {(int)Math.Round(w.X)}, {(int)Math.Round(w.Y)}";
            float tagW = MeasureTextWidth(host, tag, MonoFont, _tokens.Rem(0.5625), FontWeight.Normal) + _tokens.Rem(0.75);
            float tagH = MathF.Round(_tokens.Rem(1.05));
            var tagR = new RectangleF(rect.X, Math.Max(4f, rect.Y - tagH - 4f), MathF.Round(tagW), tagH);
            dc.FillRoundedRectangle(new RoundedRectangle(tagR, _tokens.Rem(0.25), _tokens.Rem(0.25)), host.Brush(ThemeTokens.Rgba(16, 18, 25, 0.78f)));
            DrawText(host, tag, MonoFont, _tokens.Rem(0.5625), FontWeight.Normal, _tokens.TextSecondary, tagR, TextAlignment.Center);
        }
    }

    private void OpenHudWidgetsMultiOverlay()
    {
        if (_overlay != null && !_overlayClosing && _overlay.IsHudWidgetsPicker)
        {
            CloseOverlay();
            return;
        }

        var options = _registry.HudWidgets.Select(w => w.Label).ToArray();
        var selected = _registry.HudWidgets.Where(w => w.Enabled).Select(w => w.Label).ToArray();

        var tmpParams = new List<ParamDescriptor>();
        var tmpSettings = new Dictionary<string, ISettingRef>(StringComparer.OrdinalIgnoreCase);
        var builder = new ModuleSchemaBuilder(tmpParams, tmpSettings);
        builder.Multi("hud-editor-widgets", "Widgets", options, selected)
            .OnChange(selList =>
            {
                var selSet = new HashSet<string>(selList, StringComparer.OrdinalIgnoreCase);
                foreach (var w in _registry.HudWidgets)
                {
                    bool nextOn = selSet.Contains(w.Label);
                    if (w.Enabled != nextOn)
                    {
                        w.Instance.SetEnabled(nextOn, _registry.Context, notify: true);
                        w.Instance.RippleProgress = w.Instance.Enabled ? 1.0 : 0.0;
                        GetModRippleAnim(w.Instance).Snap(w.Instance.RippleProgress);
                        if (nextOn) _hudSelectedId = w.Id;
                    }
                }
                SaveSoon();
                MarkDirty();
            });
        var desc = tmpParams[0];
        _hudWidgetsMultiParam = desc;

        _overlay = new OverlayPopupState
        {
            Kind = OverlayKind.Dropdown,
            Param = desc,
            AnchorRect = _hudDockWidgetsBtn,
            AlwaysSearch = true,
            AlignLeft = true,
            IsHudWidgetsPicker = true,
            CustomMinWidth = _tokens.Rem(12.5),
            SearchPlaceholder = "Filter HUD…"
        };
        _overlayClosing = false;
        _overlayFade.Snap(0.0);
        _overlayFade.AnimateTo(1.0, 200, CubicBezier.EaseOut, _clock.ElapsedMilliseconds);
        MarkDirty();
    }

    private bool HandleHudEditorPointerDown(float x, float y, MouseButton button, int viewportW, int viewportH)
    {
        if (button != MouseButton.Left) return true;
        _registry.EnsureHudWidgetPositions(viewportW, viewportH);
        BuildHudEditorDockLayout(viewportW, viewportH);

        // 1. Bottom dock buttons (silent, zero notifications)
        if (_hudDockBounds.Contains(x, y))
        {
            if (_hudDockWidgetsBtn.Contains(x, y))
            {
                OpenHudWidgetsMultiOverlay();
            }
            else if (_hudDockSnapBtn.Contains(x, y))
            {
                _hudSnapEnabled = !_hudSnapEnabled;
                MarkDirty();
            }
            else if (_hudDockResetBtn.Contains(x, y))
            {
                CloseOverlay();
                _registry.ResetHudWidgetPositions(viewportW, viewportH);
                SaveSoon();
                MarkDirty();
            }
            return true;
        }

        // 2. Hit-test enabled HUD widgets (top-most first)
        for (int i = _registry.HudWidgets.Count - 1; i >= 0; i--)
        {
            var w = _registry.HudWidgets[i];
            if (!w.Enabled) continue;
            var rect = GetHudWidgetRect(w, viewportW);
            if (!rect.Contains(x, y)) continue;

            _hudSelectedId = w.Id;
            _hudDragWidget = w;
            _hudDragStartMouseX = x;
            _hudDragStartMouseY = y;
            _hudDragOrigX = w.X;
            _hudDragOrigY = w.Y;
            MarkDirty();
            return true;
        }

        // 3. Click empty canvas clears selection border
        if (_hudSelectedId != null)
        {
            _hudSelectedId = null;
            MarkDirty();
        }
        return true;
    }

    private bool HandleHudEditorPointerMove(float x, float y, int viewportW, int viewportH)
    {
        if (_hudDragWidget == null) return false;
        var w = _hudDragWidget;
        double ww = w.Width;
        double wh = w.Height;
        double nx = Math.Clamp(_hudDragOrigX + (x - _hudDragStartMouseX), 8, Math.Max(8, viewportW - ww - 8));
        double ny = Math.Clamp(_hudDragOrigY + (y - _hudDragStartMouseY), 8, Math.Max(8, viewportH - wh - 8));

        float? showV = null;
        float? showH = null;

        if (_hudSnapEnabled)
        {
            const double snapTol = 8.0;
            const double safeMargin = 16.0;
            double cx = viewportW * 0.5;
            double cy = viewportH * 0.5;

            double bestDx = snapTol + 1.0;
            double bestNx = nx;
            void TrySnapX(double candNx, double guideX)
            {
                double d = Math.Abs(candNx - nx);
                if (d <= snapTol && d < bestDx)
                {
                    bestDx = d;
                    bestNx = candNx;
                    showV = (float)guideX;
                }
            }

            double bestDy = snapTol + 1.0;
            double bestNy = ny;
            void TrySnapY(double candNy, double guideY)
            {
                double d = Math.Abs(candNy - ny);
                if (d <= snapTol && d < bestDy)
                {
                    bestDy = d;
                    bestNy = candNy;
                    showH = (float)guideY;
                }
            }

            // Viewport center & safe margins
            TrySnapX(cx - ww * 0.5, cx);
            TrySnapX(safeMargin, safeMargin);
            TrySnapX(viewportW - safeMargin - ww, viewportW - safeMargin);

            TrySnapY(cy - wh * 0.5, cy);
            TrySnapY(safeMargin, safeMargin);
            TrySnapY(viewportH - safeMargin - wh, viewportH - safeMargin);

            // Widget-to-widget horizontal/vertical centers & left/right/top/bottom edges
            foreach (var other in _registry.HudWidgets)
            {
                if (other == w || !other.Enabled) continue;
                double ocx = other.X + other.Width * 0.5;
                double ocy = other.Y + other.Height * 0.5;
                TrySnapX(ocx - ww * 0.5, ocx);
                TrySnapX(other.X, other.X);
                TrySnapX(other.X + other.Width - ww, other.X + other.Width);

                TrySnapY(ocy - wh * 0.5, ocy);
                TrySnapY(other.Y, other.Y);
                TrySnapY(other.Y + other.Height - wh, other.Y + other.Height);
            }

            nx = bestNx;
            ny = bestNy;
        }

        w.X = nx;
        w.Y = ny;
        w.HasExplicitPosition = true;
        _hudGuideV = showV;
        _hudGuideH = showH;
        MarkDirty();
        return true;
    }

    private void HandleHudEditorPointerUp()
    {
        if (_hudDragWidget == null) return;
        _hudDragWidget = null;
        _hudGuideV = null;
        _hudGuideH = null;
        SaveSoon();
        MarkDirty();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    private bool HandleHudEditorKeyDown(int vk)
    {
        if (_hudSelectedId == null) return false;
        var w = _registry.FindHudWidget(_hudSelectedId);
        if (w == null || !w.Enabled) return false;

        bool shiftHeld = (GetKeyState(0x10) & 0x8000) != 0;
        double step = shiftHeld ? 10.0 : 1.0;
        switch (vk)
        {
            case 0x25: w.X = Math.Max(8, w.X - step); break; // Left
            case 0x27: w.X = Math.Min(Math.Max(8, _lastViewportW - w.Width - 8), w.X + step); break; // Right
            case 0x26: w.Y = Math.Max(8, w.Y - step); break; // Up
            case 0x28: w.Y = Math.Min(Math.Max(8, _lastViewportH - w.Height - 8), w.Y + step); break; // Down
            default: return false;
        }

        w.HasExplicitPosition = true;
        SaveSoon();
        MarkDirty();
        return true;
    }
}
