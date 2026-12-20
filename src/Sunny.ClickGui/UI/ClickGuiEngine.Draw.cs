using System.Drawing;
using System.Globalization;
using System.Numerics;
using Sunny.ClickGui.Contracts;
using Sunny.ClickGui.Platform;
using Sunny.ClickGui.Rendering;
using Sunny.ClickGui.Rendering.Transition;
using Sunny.ClickGui.Runtime;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Sunny.ClickGui.UI;

public sealed partial class ClickGuiEngine
{
    private const string SansFont = "Segoe UI";
    private const string MonoFont = "Consolas";

    public void PrepareBackdrop(D2DRenderHost host)
    {
        host.EnsureBlurredBackdrop(_registry.Appearance.PanelBlur, renderSyntheticIfNoCapture: true);
    }

    /// <summary>
    /// Rebuilds the card backdrop for the current transition frame. Must run before the frame's
    /// BeginDraw: the blur pipeline swaps the D2D target, which cannot happen mid-frame.
    /// </summary>
    public void PrepareTransitionBlur(D2DRenderHost host)
    {
        if (host.UsesLiveBackdrop)
        {
            // Keep DWM HostBackdropBrush blur sigma steady during open/close transitions so DWM
            // does not rebuild its blur pyramid mid-animation (which causes visible flicker).
            host.EnsureBlurredBackdrop(_registry.Appearance.PanelBlur, renderSyntheticIfNoCapture: false);
            return;
        }
        TransitionSample frame = CurrentTransitionSample();
        double px = double.IsNaN(frame.CardBlurPx) ? _registry.Appearance.PanelBlur : frame.CardBlurPx;
        host.EnsureBlurredBackdrop(px, renderSyntheticIfNoCapture: true);
    }

    public void Render(D2DRenderHost host)
    {
        host.DrawSyntheticBackdropIfOffscreen();

        if (_transitionKind != TransitionKind.Classic) _transition.SetUserBlur(_registry.Appearance.PanelBlur);
        TransitionSample sample = CurrentTransitionSample();
        _transitionSample = sample;
        if (sample.IsInvisible)
        {
            if (!_isOpen && !_isClosing)
            {
                DrawDesktopHud(host);
            }
            if (HasActiveNotifications)
            {
                DrawNotifications(host);
            }
            return;
        }

        if (sample.BackdropOpacity > 0.001)
        {
            host.DrawBackdropBlend((float)sample.BackdropBlend, (float)sample.BackdropOpacity);
        }

        RebuildLayout(host.Width, host.Height);
        var dc = host.Context;

        float rise = (float)(sample.RiseUnits * _tokens.Rem(0.5));
        bool pushedFade;
        if (_transitionKind == TransitionKind.Classic)
        {
            // Byte-identical legacy path: same threshold, same translation, same remapped opacity.
            pushedFade = _guiFade.Value < 0.999;
            if (pushedFade)
            {
                float dy = (float)((1.0 - _guiFade.Value) * _tokens.Rem(0.5));
                dc.Transform = Matrix3x2.CreateTranslation(0f, dy);
                float classicOpacity = (float)Math.Min(1.0, _guiFade.Value * 1.15);
                dc.PushLayer(new LayerParameters1
                {
                    ContentBounds = new RectangleF(0, 0, host.Width, host.Height),
                    MaskTransform = Matrix3x2.Identity,
                    Opacity = classicOpacity
                }, null!);
                host.PushBackdropOpacity(classicOpacity);
            }
        }
        else
        {
            float opacity = (float)Math.Clamp(sample.ContentOpacity, 0.0, 1.0);
            pushedFade = opacity < 0.9995f || Math.Abs(rise) > 0.001f || Math.Abs(sample.Scale - 1.0) > 0.0005;
            if (pushedFade)
            {
                float cx = host.Width * 0.5f;
                float cy = host.Height * 0.5f;
                var m = Matrix3x2.CreateTranslation(-cx, -cy);
                m *= Matrix3x2.CreateScale((float)sample.Scale);
                m *= Matrix3x2.CreateTranslation(cx, cy + rise);
                dc.Transform = m;
                dc.PushLayer(new LayerParameters1
                {
                    ContentBounds = new RectangleF(0, 0, host.Width, host.Height),
                    MaskTransform = Matrix3x2.Identity,
                    Opacity = opacity
                }, null!);
                host.PushBackdropOpacity(opacity);
            }
        }

        if (IsHudEditorActive)
        {
            DrawHudEditorView(host);
            DrawDynamicIsland(host);
        }
        else
        {
            DrawDynamicIsland(host);
            for (int i = 0; i < _panelLayouts.Count; i++)
            {
                DrawPanelWithTransition(host, _panelLayouts[i], i, sample);
            }
        }

        if (_configOpen || _configFade.Value > 0.001)
        {
            DrawConfigPopover(host);
        }

        if (_overlay != null && _overlayFade.Value > 0.001)
        {
            DrawOverlayPopup(host, _overlay);
        }

        if ((_keybindTargetModule != null || _keybindTargetIsGui) && _keybindFade.Value > 0.001)
        {
            DrawKeybindModal(host);
        }

        if (pushedFade)
        {
            host.PopBackdropOpacity();
            dc.PopLayer();
            dc.Transform = Matrix3x2.Identity;
        }

        DrawNotifications(host);
    }

    /// <summary>
    /// Draws one category panel with the per-panel transition channels: tether clip band,
    /// origin-bloom jitter, and the staggered panel opacity. Falls through to the plain
    /// call when the sample carries no per-panel data (classic and most profiles).
    /// </summary>
    private void DrawPanelWithTransition(D2DRenderHost host, PanelLayout pl, int index, TransitionSample sample)
    {
        var dc = host.Context;
        double alpha = sample.HasPanelAlpha ? sample.AlphaFor(index) : 1.0;
        if (alpha <= 0.001) return;

        double jx = sample.JitterXFor(index);
        double jy = sample.JitterYFor(index);
        double clipProgress = sample.ClipFor(index);
        bool clipped = clipProgress < 0.999;
        bool layered = sample.HasPanelAlpha && alpha < 0.999;

        if (clipped)
        {
            RectangleF clipRect = GetPanelVisibleRect(pl);
            clipRect.X += (float)jx;
            clipRect.Y += (float)jy;
            if (clipRect.Height <= 0.5f) return;
            dc.PushAxisAlignedClip(clipRect, AntialiasMode.PerPrimitive);
        }

        Matrix3x2 baseTransform = dc.Transform;
        if (Math.Abs(jx) > 0.01 || Math.Abs(jy) > 0.01)
        {
            dc.Transform = Matrix3x2.CreateTranslation((float)jx, (float)jy) * baseTransform;
        }

        if (layered)
        {
            float layerAlpha = (float)Math.Clamp(alpha, 0.0, 1.0);
            dc.PushLayer(new LayerParameters1
            {
                ContentBounds = new RectangleF(0, 0, host.Width, host.Height),
                MaskTransform = Matrix3x2.Identity,
                Opacity = layerAlpha
            }, null!);
            host.PushBackdropOpacity(layerAlpha);
        }

        DrawCategoryPanel(host, pl);

        if (layered)
        {
            host.PopBackdropOpacity();
            dc.PopLayer();
        }
        dc.Transform = baseTransform;
        if (clipped) dc.PopAxisAlignedClip();
    }

    private void DrawDynamicIsland(D2DRenderHost host)
    {
        var dc = host.Context;
        var r = _islandLayout.Bounds;
        float grain = (float)_registry.Appearance.EffectiveGrainOpacity;

        // 1. Minimal compact 2-tab top navigation bar (Click GUI · HUD Editor)
        bool fadeTopForHudDrag = IsHudEditorActive && _hudDragWidget != null;
        if (fadeTopForHudDrag)
        {
            dc.PushLayer(new LayerParameters1 { ContentBounds = r, MaskTransform = Matrix3x2.Identity, Opacity = 0.14f }, null!);
            host.PushBackdropOpacity(0.14f);
        }

        float navRad = _tokens.Rem(0.3125);
        host.DrawFrostedSurface(r, navRad, _tokens.StripBg, _tokens.Hairline, grain, elevated: true);

        DrawTopNavTab(host, _islandLayout.ClickGuiBtn, "Click GUI", isActive: !IsHudEditorActive);
        DrawTopNavTab(host, _islandLayout.HudEditorTab, "HUD Editor", isActive: IsHudEditorActive);

        // Crisp 1.5px sliding bottom underline indicator between Click GUI & HUD Editor tabs
        float inset = MathF.Round(_tokens.Rem(0.25));
        float tInd = (float)Math.Clamp(_tabIndicatorAnim.Value, 0.0, 1.0);
        float indX = _islandLayout.ClickGuiBtn.X + (_islandLayout.HudEditorTab.X - _islandLayout.ClickGuiBtn.X) * tInd + inset;
        float indW = _islandLayout.ClickGuiBtn.Width + (_islandLayout.HudEditorTab.Width - _islandLayout.ClickGuiBtn.Width) * tInd - inset * 2f;
        var indR = new RectangleF(indX, r.Bottom - 1.5f, Math.Max(10f, indW), 1.5f);
        dc.FillRoundedRectangle(new RoundedRectangle(indR, 0.75f, 0.75f), host.Brush(_tokens.Accent));

        if (fadeTopForHudDrag)
        {
            host.PopBackdropOpacity();
            dc.PopLayer();
        }

        if (IsHudEditorActive) return;

        // 2. Bottom-center dock search bar (borderless smoked glass)
        var sr = _islandLayout.SearchRect;
        bool snapX = !_searchExpand.IsAnimating;
        float searchRad = _tokens.Rem(0.4375);
        var sTint = _searchFocused || !string.IsNullOrEmpty(_searchQuery)
            ? ThemeTokens.Rgba(16, 19, 27, 0.52f)
            : _tokens.StripBg;
        host.DrawFrostedSurface(sr, searchRad, sTint, _tokens.Hairline, grain, elevated: true);

        float searchIconX = sr.X + _tokens.Rem(0.95);
        DrawSearchIcon(host, snapX ? MathF.Round(searchIconX) : searchIconX, MathF.Round(sr.Y + sr.Height * 0.5f), _tokens.Rem(0.30), _searchFocused ? _tokens.TextPrimary : _tokens.TextMuted);

        bool showKbdHint = !_searchFocused && string.IsNullOrEmpty(_searchQuery);
        float kbdW = _tokens.Rem(2.45);
        float textLeft = sr.X + _tokens.Rem(1.65);
        float textRight = !string.IsNullOrEmpty(_searchQuery)
            ? _islandLayout.SearchClearRect.Left - _tokens.Rem(0.20)
            : (showKbdHint ? sr.Right - kbdW - _tokens.Rem(0.75) : sr.Right - _tokens.Rem(0.65));
        var textRect = new RectangleF(textLeft, sr.Y, Math.Max(4f, textRight - textLeft), sr.Height);

        if (string.IsNullOrEmpty(_searchQuery))
        {
            if (_searchFocused && IsCaretVisible())
            {
                float cyTop = sr.Y + sr.Height * 0.24f;
                dc.DrawLine(new Vector2(MathF.Round(textLeft) + 0.5f, cyTop), new Vector2(MathF.Round(textLeft) + 0.5f, sr.Bottom - sr.Height * 0.24f), host.Brush(_tokens.Accent), 1.25f);
            }
            DrawText(host, "Search…", SansFont, _tokens.Rem(0.70), FontWeight.Normal, _tokens.TextMuted, textRect, TextAlignment.Leading, snapX);

            if (showKbdHint)
            {
                float kbdH = _tokens.Rem(1.05);
                var kbdR = new RectangleF(sr.Right - kbdW - _tokens.Rem(0.55), sr.Y + (sr.Height - kbdH) * 0.5f, kbdW, kbdH);
                dc.FillRoundedRectangle(new RoundedRectangle(kbdR, _tokens.Rem(0.1875), _tokens.Rem(0.1875)), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.05f)));
                DrawText(host, "Ctrl F", MonoFont, _tokens.Rem(0.5625), FontWeight.Normal, _tokens.TextMuted, kbdR, TextAlignment.Center, snapX);
            }
        }
        else
        {
            var tf = host.TextFormat(SansFont, _tokens.Rem(0.70), FontWeight.Normal);
            using var layout = host.DirectWrite.CreateTextLayout(_searchQuery, tf, 4000f, sr.Height);
            float measuredW = layout.Metrics.WidthIncludingTrailingWhitespace;
            float scrollX = Math.Max(0f, measuredW - textRect.Width + 2f);

            dc.PushAxisAlignedClip(textRect, AntialiasMode.PerPrimitive);
            if (_searchFocused && _searchAllSelected)
            {
                var selR = new RectangleF(textRect.X, sr.Y + sr.Height * 0.18f, Math.Min(textRect.Width, measuredW + 2f), sr.Height * 0.64f);
                dc.FillRoundedRectangle(new RoundedRectangle(selR, 2f, 2f), host.Brush(_tokens.AccentSoft(0.28f)));
            }

            DrawText(host, _searchQuery, SansFont, _tokens.Rem(0.70), FontWeight.Normal, _tokens.TextPrimary,
                new RectangleF(textRect.X - scrollX, textRect.Y, Math.Max(textRect.Width, measuredW + 8f), textRect.Height), TextAlignment.Leading, snapX);

            if (_searchFocused && !_searchAllSelected && IsCaretVisible())
            {
                float caretX = MathF.Round(textRect.X + measuredW - scrollX) + 0.5f;
                float cyTop = sr.Y + sr.Height * 0.24f;
                dc.DrawLine(new Vector2(caretX, cyTop), new Vector2(caretX, sr.Bottom - sr.Height * 0.24f), host.Brush(_tokens.Accent), 1.25f);
            }
            dc.PopAxisAlignedClip();

            var cr = _islandLayout.SearchClearRect;
            float crHov = HoverT("island:search-clear", cr.Contains(_mouseX, _mouseY), 120, 160);
            if (crHov > 0.005f)
            {
                dc.FillEllipse(new Ellipse(new Vector2(cr.X + cr.Width * 0.5f, cr.Y + cr.Height * 0.5f), cr.Width * 0.42f, cr.Height * 0.42f), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.12f * crHov)));
            }
            DrawText(host, "×", SansFont, _tokens.Rem(0.80), FontWeight.Normal, ThemeTokens.Lerp(_tokens.TextMuted, _tokens.TextPrimary, crHov), cr, TextAlignment.Center, snapX);
        }
    }

    private void DrawTopNavTab(D2DRenderHost host, RectangleF rect, string label, bool isActive)
    {
        float hov = HoverT($"island:tab:{label}", rect.Contains(_mouseX, _mouseY), 140, 180);
        Color4 fg = isActive
            ? _tokens.TextPrimary
            : ThemeTokens.Lerp(_tokens.TextMuted, _tokens.TextSecondary, hov);
        DrawText(host, label, SansFont, _tokens.Rem(0.65625), FontWeight.Medium, fg, rect, TextAlignment.Center, snapX: true);
    }

    private void DrawIslandSep(D2DRenderHost host, float x, RectangleF islandRect)
    {
        float h = _tokens.Rem(0.8125);
        float y = islandRect.Y + (islandRect.Height - h) * 0.5f;
        host.Context.DrawLine(new Vector2(x, y), new Vector2(x, y + h), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.10f)), 1f);
    }

    private void DrawIslandItem(D2DRenderHost host, RectangleF rect, int iconType, string label, bool isActive, float expand, bool snapX)
    {
        var dc = host.Context;
        float hov = HoverT($"island:item:{iconType}", rect.Contains(_mouseX, _mouseY), 140, 180);
        float act = HoverT($"island:act:{iconType}", isActive, 160, 180);
        float bgAlpha = Math.Max(0.085f * act, 0.065f * hov);
        if (bgAlpha > 0.003f)
        {
            dc.FillRoundedRectangle(new RoundedRectangle(rect, rect.Height * 0.5f, rect.Height * 0.5f), host.Brush(ThemeTokens.Rgba(255, 255, 255, bgAlpha)));
        }

        var fg = ThemeTokens.Lerp(_tokens.TextMuted, _tokens.TextPrimary, Math.Max(act, hov));
        float iconCx = rect.X + _tokens.Rem(0.86);
        float iconCy = MathF.Round(rect.Y + rect.Height * 0.5f);
        float iconSz = _tokens.Rem(0.35);

        if (iconType == 0) DrawGridIcon(host, snapX ? MathF.Round(iconCx) : iconCx, iconCy, iconSz, fg);
        else if (iconType == 1) DrawSlidersIcon(host, snapX ? MathF.Round(iconCx) : iconCx, iconCy, iconSz, fg);
        else DrawResetIcon(host, snapX ? MathF.Round(iconCx) : iconCx, iconCy, iconSz, fg);

        if (expand > 0.04f)
        {
            float labelX = rect.X + _tokens.Rem(1.56);
            float clipW = Math.Max(0f, rect.Right - labelX - _tokens.Rem(0.24));
            if (clipW > 0.5f)
            {
                var labelFg = new Color4(fg.R, fg.G, fg.B, fg.A * Math.Clamp((expand - 0.04f) / 0.96f, 0f, 1f));
                // Reveal fixed-width text through expanding clip curtain (zero reflow/snap jitter)
                dc.PushAxisAlignedClip(new RectangleF(labelX, rect.Y, clipW, rect.Height), AntialiasMode.PerPrimitive);
                DrawText(host, label, SansFont, _tokens.Rem(0.70), FontWeight.Medium, labelFg,
                    new RectangleF(labelX, rect.Y, _tokens.Rem(4.5), rect.Height), TextAlignment.Leading, snapX);
                dc.PopAxisAlignedClip();
            }
        }
    }

    private void DrawCategoryPanel(D2DRenderHost host, PanelLayout pl)
    {
        var dc = host.Context;
        float radius = _tokens.PanelRadius;
        float grain = (float)_registry.Appearance.EffectiveGrainOpacity;
        bool hasSearchHit = !string.IsNullOrEmpty(_searchQuery) && pl.Category.Modules.Any(MatchesSearch);
        var border = (pl.Category.Collapsed && hasSearchHit) ? _tokens.AccentSoft(0.38f) : _tokens.Hairline;

        host.DrawFrostedSurface(pl.Bounds, radius, _tokens.PanelBg, border, grain, elevated: _dragPanel == pl.Category);

        // Seamless centered header (also highlights subtly when collapsed category contains search hits)
        var hr = pl.HeaderRect;
        float headHov = HoverT($"cat:head:{pl.Category.Title}", hr.Contains(_mouseX, _mouseY), 140, 200);
        bool collapsedHit = pl.Category.Collapsed && hasSearchHit;
        if (headHov > 0.005f || collapsedHit)
        {
            using var hClip = host.Factory.CreateRoundedRectangleGeometry(new RoundedRectangle(pl.Bounds, radius, radius));
            dc.PushLayer(new LayerParameters1 { ContentBounds = pl.Bounds, GeometricMask = hClip, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity, Opacity = 1f }, null!);
            var hBg = collapsedHit ? _tokens.AccentSoft(0.11f) : ThemeTokens.Rgba(255, 255, 255, 0.045f * headHov);
            dc.FillRectangle(hr, host.Brush(hBg));
            dc.PopLayer();
        }

        DrawText(host, pl.Category.Title, SansFont, _tokens.Rem(0.8125), FontWeight.SemiBold, _tokens.TextPrimary, hr, TextAlignment.Center);

        float chevVis = Math.Max(headHov, (float)Math.Clamp((1.0 - pl.Category.CollapseProgress) * 3.0, 0.0, 1.0));
        if (chevVis > 0.01f)
        {
            float angleDeg = (float)(-90.0 * (1.0 - pl.Category.CollapseProgress));
            var chevCol = new Color4(_tokens.TextMuted.R, _tokens.TextMuted.G, _tokens.TextMuted.B, _tokens.TextMuted.A * chevVis);
            DrawChevronIcon(host, hr.Right - _tokens.Rem(0.95), hr.Y + hr.Height * 0.5f, _tokens.Rem(0.24), angleDeg, chevCol);
        }

        if (pl.BodyClipRect.Height <= 0.5f) return;

        using var panelClip = host.Factory.CreateRoundedRectangleGeometry(new RoundedRectangle(pl.Bounds, radius, radius));
        dc.PushLayer(new LayerParameters1 { ContentBounds = pl.BodyClipRect, GeometricMask = panelClip, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity, Opacity = 1f }, null!);
        dc.PushAxisAlignedClip(pl.BodyClipRect, AntialiasMode.PerPrimitive);

        if (pl.Category.IsProfilePanel)
        {
            DrawProfilePanelBody(host, pl);
        }
        else
        {
            foreach (var ml in pl.Modules)
            {
                if (ml.RowRect.Bottom < pl.BodyClipRect.Top && ml.WellClipRect.Bottom < pl.BodyClipRect.Top) continue;
                if (ml.RowRect.Top > pl.BodyClipRect.Bottom) break;
                DrawModuleRow(host, ml);
            }
        }

        dc.PopAxisAlignedClip();
        dc.PopLayer();

        // Zero-shift floating overlay scrollbar (only visible while scrolling or dragging)
        if (pl.HasOverflow)
        {
            long now = _clock.ElapsedMilliseconds;
            bool dragging = _dragScrollPanel?.Category == pl.Category;
            float alpha = 0f;
            if (dragging) alpha = 0.55f;
            else if (_scrollActiveUntilMs.TryGetValue(pl.Category, out long until) && now < until)
            {
                alpha = Math.Clamp((until - now) / 260f, 0f, 1f) * 0.42f;
            }

            if (alpha > 0.01f)
            {
                dc.FillRoundedRectangle(
                    new RoundedRectangle(pl.ScrollThumbRect, pl.ScrollThumbRect.Width * 0.5f, pl.ScrollThumbRect.Width * 0.5f),
                    host.Brush(ThemeTokens.Rgba(255, 255, 255, alpha)));
            }
        }
    }

    private void DrawModuleRow(D2DRenderHost host, ModuleLayout ml)
    {
        // Radio shares Toggle's latched fill and circular inverse-text wavefront.
        // Trigger is deliberately excluded: its transient 620 ms waves live below.
        static bool IsRippleModule(ModuleInstance candidate)
            => candidate.Kind == ModuleKind.Toggle || candidate.Kind == ModuleKind.Radio;

        var dc = host.Context;
        var mod = ml.Module;
        var r = ml.RowRect;

        bool hasQuery = !string.IsNullOrEmpty(_searchQuery);
        bool matched = !hasQuery || MatchesSearch(mod);
        float dimOpacity = hasQuery && !matched ? 0.22f : 1.0f;

        if (dimOpacity < 0.99f)
        {
            dc.PushLayer(new LayerParameters1 { ContentBounds = r, MaskTransform = Matrix3x2.Identity, Opacity = dimOpacity }, null!);
        }

        if (!mod.Disabled && mod.HoverProgress > 0.004)
        {
            dc.FillRectangle(r, host.Brush(ThemeTokens.Rgba(255, 255, 255, (float)(0.028 * mod.HoverProgress))));
        }

        if (hasQuery && matched)
        {
            dc.FillRectangle(r, host.Brush(_tokens.AccentSoft(0.09f)));
        }

        var baseTextColor = mod.Disabled ? _tokens.TextDisabled : _tokens.TextSecondary;
        DrawText(host, mod.Name, SansFont, _tokens.Rem(0.75), FontWeight.Medium, baseTextColor, r, TextAlignment.Center);

        // Unified single giant circular wavefront during Profile switch
        if (_profileWaveActive && IsRippleModule(mod) && _profileWaveTargets.TryGetValue(mod, out bool waveOn))
        {
            float curR = CurrentProfileWaveRadius();
            dc.PushAxisAlignedClip(r, AntialiasMode.Aliased);
            if (waveOn)
            {
                using var ellipse = host.Factory.CreateEllipseGeometry(new Ellipse(new Vector2(_profileWaveOriginX, _profileWaveOriginY), curR, curR));
                dc.PushLayer(new LayerParameters1 { ContentBounds = r, GeometricMask = ellipse, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity, Opacity = 1f }, null!);
                dc.FillRectangle(r, host.Brush(_tokens.Accent));
                DrawText(host, mod.Name, SansFont, _tokens.Rem(0.75), FontWeight.Medium, _tokens.AccentInk, r, TextAlignment.Center);
                dc.PopLayer();
            }
            else
            {
                using var rowGeom = host.Factory.CreateRectangleGeometry(r);
                using var ellipse = host.Factory.CreateEllipseGeometry(new Ellipse(new Vector2(_profileWaveOriginX, _profileWaveOriginY), curR, curR));
                using var diff = host.Factory.CreatePathGeometry();
                using (var sink = diff.Open())
                {
                    rowGeom.CombineWithGeometry(ellipse, CombineMode.Exclude, sink);
                    sink.Close();
                }
                dc.PushLayer(new LayerParameters1 { ContentBounds = r, GeometricMask = diff, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity, Opacity = 1f }, null!);
                dc.FillRectangle(r, host.Brush(_tokens.Accent));
                DrawText(host, mod.Name, SansFont, _tokens.Rem(0.75), FontWeight.Medium, _tokens.AccentInk, r, TextAlignment.Center);
                dc.PopLayer();
            }
            dc.PopAxisAlignedClip();
        }
        // Toggle / Radio wavefront circular clip + pixel-accurate inverted text
        else if (IsRippleModule(mod) && mod.RippleProgress > 0.002)
        {
            if (mod.RippleProgress >= 0.999)
            {
                // Fully active: draw directly without an extra geometric mask layer or AA clip seam
                dc.FillRectangle(r, host.Brush(_tokens.Accent));
                DrawText(host, mod.Name, SansFont, _tokens.Rem(0.75), FontWeight.Medium, _tokens.AccentInk, r, TextAlignment.Center);
            }
            else
            {
                float cx = r.X + r.Width * mod.RippleOriginX;
                float cy = r.Y + r.Height * mod.RippleOriginY;
                float maxR = MathF.Sqrt(r.Width * r.Width + r.Height * r.Height) * 1.15f;
                float curR = maxR * (float)mod.RippleProgress;

                dc.PushAxisAlignedClip(r, AntialiasMode.Aliased);
                using var ellipse = host.Factory.CreateEllipseGeometry(new Ellipse(new Vector2(cx, cy), curR, curR));
                dc.PushLayer(new LayerParameters1 { ContentBounds = r, GeometricMask = ellipse, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity, Opacity = 1f }, null!);
                dc.FillRectangle(r, host.Brush(_tokens.Accent));
                DrawText(host, mod.Name, SansFont, _tokens.Rem(0.75), FontWeight.Medium, _tokens.AccentInk, r, TextAlignment.Center);
                dc.PopLayer();
                dc.PopAxisAlignedClip();
            }
        }

        // Trigger dual-wave concentric fill + erase ring
        if (mod.Kind == ModuleKind.Trigger && mod.IsTriggerAnimating)
        {
            float p = (float)mod.TriggerProgress;
            float cx = r.X + r.Width * mod.RippleOriginX;
            float cy = r.Y + r.Height * mod.RippleOriginY;
            float maxR = MathF.Sqrt(r.Width * r.Width + r.Height * r.Height) * 1.25f;
            float outerR = maxR * (float)CubicBezier.EaseOut.Eval(Math.Min(1.0, p * 1.55));
            float innerR = p > 0.28f ? maxR * (float)CubicBezier.EaseInOut.Eval((p - 0.28) / 0.72) : 0f;

            if (outerR > innerR + 0.5f)
            {
                dc.PushAxisAlignedClip(r, AntialiasMode.Aliased);
                using var outerGeo = host.Factory.CreateEllipseGeometry(new Ellipse(new Vector2(cx, cy), outerR, outerR));
                using var ringSinkGeo = host.Factory.CreatePathGeometry();
                using (var sink = ringSinkGeo.Open())
                {
                    if (innerR > 0.5f)
                    {
                        using var innerGeo = host.Factory.CreateEllipseGeometry(new Ellipse(new Vector2(cx, cy), innerR, innerR));
                        outerGeo.CombineWithGeometry(innerGeo, CombineMode.Exclude, sink);
                    }
                    else
                    {
                        outerGeo.Simplify(GeometrySimplificationOption.CubicsAndLines, sink);
                    }
                    sink.Close();
                }

                dc.PushLayer(new LayerParameters1 { ContentBounds = r, GeometricMask = ringSinkGeo, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity, Opacity = 1f }, null!);
                dc.FillRectangle(r, host.Brush(_tokens.Accent));
                DrawText(host, mod.Name, SansFont, _tokens.Rem(0.75), FontWeight.Medium, _tokens.AccentInk, r, TextAlignment.Center);
                dc.PopLayer();
                dc.PopAxisAlignedClip();
            }
        }

        if (dimOpacity < 0.99f) dc.PopLayer();

        // Expanded Parameter Drawer Well
        if (ml.WellClipRect.Height > 0.5f)
        {
            var wr = ml.WellClipRect;
            dc.PushAxisAlignedClip(wr, AntialiasMode.PerPrimitive);
            if (mod.WellProgress < 0.995)
            {
                dc.PushLayer(new LayerParameters1 { ContentBounds = wr, MaskTransform = Matrix3x2.Identity, Opacity = (float)Math.Min(1.0, mod.WellProgress * 1.3) }, null!);
            }

            dc.FillRectangle(wr, host.Brush(_tokens.WellBg));
            dc.DrawLine(new Vector2(wr.Left, wr.Top + 0.5f), new Vector2(wr.Right, wr.Top + 0.5f), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.055f)), 1f);
            dc.DrawLine(new Vector2(wr.Left, wr.Bottom - 0.5f), new Vector2(wr.Right, wr.Bottom - 0.5f), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.055f)), 1f);

            DrawParamList(host, ml.Params);

            if (ml.Params.Count > 0)
            {
                float sepY = ml.KeybindPillRect.Top - _tokens.Rem(0.32);
                dc.DrawLine(
                    new Vector2(wr.X + _tokens.Rem(0.625), sepY),
                    new Vector2(wr.Right - _tokens.Rem(0.625), sepY),
                    host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.06f)), 1f);
            }

            DrawFooterKeybindAndReset(host, $"mod:{mod.Id}", wr.X + _tokens.Rem(0.625), ml.KeybindPillRect, ml.ResetBtnRect, mod.Keybind);

            if (mod.WellProgress < 0.995) dc.PopLayer();
            dc.PopAxisAlignedClip();
        }
    }

    private void DrawFooterKeybindAndReset(D2DRenderHost host, string ownerKey, float labelX, RectangleF kbPill, RectangleF resetBtn, string? keybind)
    {
        var dc = host.Context;
        DrawText(host, "Keybind", SansFont, _tokens.Rem(0.6875), FontWeight.Normal, _tokens.TextSecondary,
            new RectangleF(labelX, kbPill.Y, kbPill.X - labelX - 4f, kbPill.Height), TextAlignment.Leading);

        float kbHov = HoverT($"kb:{ownerKey}", kbPill.Contains(_mouseX, _mouseY), 130, 180);
        var kbBg = ThemeTokens.Lerp(_tokens.ControlBg, _tokens.ControlHoverBg, kbHov);
        var kbBd = ThemeTokens.Lerp(_tokens.Hairline, _tokens.HairlineStrong, kbHov);
        dc.FillRoundedRectangle(new RoundedRectangle(kbPill, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(kbBg));
        dc.DrawRoundedRectangle(new RoundedRectangle(kbPill, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(kbBd), 1f);
        DrawText(host, string.IsNullOrEmpty(keybind) ? "None" : keybind, MonoFont, _tokens.Rem(0.625), FontWeight.Normal,
            string.IsNullOrEmpty(keybind) ? ThemeTokens.Lerp(_tokens.TextMuted, _tokens.TextSecondary, kbHov) : _tokens.TextPrimary, kbPill, TextAlignment.Center);

        float rHov = HoverT($"rst:{ownerKey}", resetBtn.Contains(_mouseX, _mouseY), 140, 190);
        var rBg = ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.035f), ThemeTokens.Rgba(242, 130, 154, 0.11f), rHov);
        var rBd = ThemeTokens.Lerp(_tokens.Hairline, ThemeTokens.Rgba(242, 130, 154, 0.28f), rHov);
        var rFg = ThemeTokens.Lerp(_tokens.TextMuted, ThemeTokens.Rgba(242, 162, 176, 0.96f), rHov);
        dc.FillRoundedRectangle(new RoundedRectangle(resetBtn, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(rBg));
        dc.DrawRoundedRectangle(new RoundedRectangle(resetBtn, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(rBd), 1f);
        DrawText(host, "Reset", SansFont, _tokens.Rem(0.6562), FontWeight.Normal, rFg, resetBtn, TextAlignment.Center);
    }

    private void DrawParamList(D2DRenderHost host, List<ParamLayout> list)
    {
        var dc = host.Context;
        foreach (var pl in list)
        {
            float vis = (float)GetParamVisAnim(pl.Param).Value;
            if (vis <= 0.005f) continue;

            bool clipAnim = vis < 0.995f;
            if (clipAnim)
            {
                dc.PushAxisAlignedClip(pl.Bounds, AntialiasMode.PerPrimitive);
                dc.PushLayer(new LayerParameters1 { ContentBounds = pl.Bounds, MaskTransform = Matrix3x2.Identity, Opacity = vis }, null!);
            }

            DrawParamControl(host, pl);

            if (clipAnim)
            {
                dc.PopLayer();
                dc.PopAxisAlignedClip();
            }
        }
    }

    private void DrawParamControl(D2DRenderHost host, ParamLayout pl)
    {
        var dc = host.Context;
        var p = pl.Param;

        int pKey = p.GetHashCode();
        if (p.Kind == ParamKind.Group)
        {
            var hr = pl.GroupHeaderRect;
            float exp = (float)GetGroupExpandAnim(p).Value;
            float hov = HoverT($"grp:h:{pKey}", hr.Contains(_mouseX, _mouseY), 130, 180);
            if (hov > 0.005f)
            {
                dc.FillRoundedRectangle(new RoundedRectangle(hr, _tokens.Rem(0.1875), _tokens.Rem(0.1875)), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.048f * hov)));
            }

            float angleDeg = -90f * (1f - exp);
            var chevCol = ThemeTokens.Lerp(_tokens.TextMuted, _tokens.Accent, exp);
            DrawChevronIcon(host, hr.X + _tokens.Rem(0.38), hr.Y + hr.Height * 0.5f, _tokens.Rem(0.21), angleDeg, chevCol);
            var grpLabelCol = ThemeTokens.Lerp(p.Expanded ? _tokens.TextSecondary : _tokens.TextMuted, _tokens.TextPrimary, hov * 0.65f);
            DrawText(host, p.Label, SansFont, _tokens.Rem(0.6875), FontWeight.Medium, grpLabelCol,
                new RectangleF(hr.X + _tokens.Rem(0.95), hr.Y, hr.Width - _tokens.Rem(2.1), hr.Height), TextAlignment.Leading);
            DrawText(host, p.VisibleChildCount().ToString(CultureInfo.InvariantCulture), MonoFont, _tokens.Rem(0.5938), FontWeight.Normal, _tokens.TextMuted,
                new RectangleF(hr.Right - _tokens.Rem(1.1), hr.Y, _tokens.Rem(1.0), hr.Height), TextAlignment.Trailing);

            if (exp > 0.005f && pl.Children.Count > 0)
            {
                var childClip = new RectangleF(pl.Bounds.X, hr.Bottom, pl.Bounds.Width, Math.Max(0f, pl.Bounds.Bottom - hr.Bottom));
                dc.PushAxisAlignedClip(childClip, AntialiasMode.PerPrimitive);
                if (exp < 0.995f)
                {
                    dc.PushLayer(new LayerParameters1 { ContentBounds = childClip, MaskTransform = Matrix3x2.Identity, Opacity = exp }, null!);
                }

                float railX = pl.Bounds.X + _tokens.Rem(0.32);
                float railTop = hr.Bottom + _tokens.Rem(0.2);
                float railBot = pl.Bounds.Bottom - _tokens.Rem(0.15);
                if (railBot > railTop)
                {
                    float railHov = HoverT($"grp:rail:{pKey}", pl.Bounds.Contains(_mouseX, _mouseY), 150, 210);
                    var railCol = ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.11f), _tokens.AccentSoft(0.36f), railHov);
                    dc.DrawLine(new Vector2(railX, railTop), new Vector2(railX, railBot), host.Brush(railCol), 1.5f);
                }
                DrawParamList(host, pl.Children);

                if (exp < 0.995f) dc.PopLayer();
                dc.PopAxisAlignedClip();
            }
            return;
        }

        if (p.Kind == ParamKind.Bool)
        {
            float t = (float)GetBoolAnim(p).Value;
            float tColor = Math.Clamp(t, 0f, 1f);
            float swHov = HoverT($"bool:{pKey}", pl.Bounds.Contains(_mouseX, _mouseY), 130, 180);
            DrawText(host, p.Label, SansFont, _tokens.Rem(0.6875), FontWeight.Normal,
                ThemeTokens.Lerp(_tokens.TextSecondary, _tokens.TextPrimary, swHov * 0.45f),
                new RectangleF(pl.Bounds.X, pl.Bounds.Y, pl.InteractiveRect.X - pl.Bounds.X - 4f, pl.Bounds.Height), TextAlignment.Leading);

            var sw = pl.InteractiveRect;
            float r = sw.Height * 0.5f;
            var offBg = ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.14f), ThemeTokens.Rgba(255, 255, 255, 0.21f), swHov);
            var bg = ThemeTokens.Lerp(offBg, _tokens.Accent, tColor);
            dc.FillRoundedRectangle(new RoundedRectangle(sw, r, r), host.Brush(bg));
            float knobR = sw.Height * 0.36f;
            float leftCx = sw.Left + r;
            float rightCx = sw.Right - r;
            float knobCx = leftCx + (rightCx - leftCx) * t;
            var knobCol = ThemeTokens.Lerp(_tokens.TextSecondary, _tokens.AccentInk, tColor);
            dc.FillEllipse(new Ellipse(new Vector2(knobCx, sw.Y + r), knobR, knobR), host.Brush(knobCol));
            return;
        }

        DrawText(host, p.Label, SansFont, _tokens.Rem(0.6875), FontWeight.Normal, _tokens.TextSecondary,
            new RectangleF(pl.Bounds.X, pl.Bounds.Y, pl.Bounds.Width - (p.Kind == ParamKind.Input && p.InputMode != InputMode.Text ? _tokens.Rem(1.1) : 0f), _tokens.Rem(0.95)), TextAlignment.Leading);

        if (p.Kind == ParamKind.Input && p.InputMode != InputMode.Text)
        {
            float wrapHov = HoverT($"editw:{pKey}", pl.Bounds.Contains(_mouseX, _mouseY), 140, 180);
            if (wrapHov > 0.01f)
            {
                var eb = pl.EditBtnRect;
                float ebHov = HoverT($"editb:{pKey}", eb.Contains(_mouseX, _mouseY), 120, 160);
                if (ebHov > 0.005f)
                {
                    dc.FillRoundedRectangle(new RoundedRectangle(eb, 3f, 3f), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.09f * ebHov * wrapHov)));
                }
                var iconCol = ThemeTokens.Lerp(_tokens.TextMuted, _tokens.TextPrimary, ebHov);
                iconCol = new Color4(iconCol.R, iconCol.G, iconCol.B, iconCol.A * wrapHov);
                DrawEditIcon(host, eb.X + eb.Width * 0.5f, eb.Y + eb.Height * 0.5f, _tokens.Rem(0.24), iconCol);
            }
        }

        if (p.Kind == ParamKind.Float)
        {
            double val = p.Setting?.BoxedValue is double d ? d : p.Min;
            float pct = _sliderVisualPct.TryGetValue(p, out double vp)
                ? (float)vp
                : (p.Max > p.Min ? (float)Math.Clamp((val - p.Min) / (p.Max - p.Min), 0.0, 1.0) : 0f);
            var tr = pl.InteractiveRect;
            float thumbR = _tokens.Rem(0.3125);
            float railX = tr.X + thumbR;
            float railW = Math.Max(4f, tr.Width - thumbR * 2f);
            float railH = _tokens.Rem(0.25);
            float railY = tr.Y + (tr.Height - railH) * 0.5f;

            dc.FillRoundedRectangle(new RoundedRectangle(new RectangleF(railX, railY, railW, railH), railH * 0.5f, railH * 0.5f),
                host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.14f)));
            if (pct > 0.001f)
            {
                dc.FillRoundedRectangle(new RoundedRectangle(new RectangleF(railX, railY, railW * pct, railH), railH * 0.5f, railH * 0.5f),
                    host.Brush(_tokens.Accent));
            }

            float thumbHov = HoverT($"sld:{pKey}", _dragSlider == pl || tr.Contains(_mouseX, _mouseY), 130, 180);
            float scaleThumb = 1.0f + 0.18f * thumbHov;
            dc.FillEllipse(new Ellipse(new Vector2(railX + railW * pct, railY + railH * 0.5f), thumbR * scaleThumb, thumbR * scaleThumb),
                host.Brush(_tokens.Accent));

            string fmt = p.Decimals == 0 ? "0" : "0." + new string('0', p.Decimals);
            float sy = pl.ValueRect.Y;
            float sh = pl.ValueRect.Height;
            DrawText(host, p.Min.ToString(fmt, CultureInfo.InvariantCulture), MonoFont, _tokens.Rem(0.61), FontWeight.Normal, _tokens.TextMuted,
                new RectangleF(pl.Bounds.X, sy, pl.Bounds.Width * 0.34f, sh), TextAlignment.Leading);

            string curText = _editingTextParam == p && _editingSliderNumeric ? _editingBuffer + "|" : val.ToString(fmt, CultureInfo.InvariantCulture);
            var valCol = (_dragSlider == pl && _dragSliderFine) || _editingTextParam == p ? _tokens.Accent : _tokens.TextPrimary;
            DrawText(host, curText, MonoFont, _tokens.Rem(0.64), FontWeight.Medium, valCol, pl.ValueRect, TextAlignment.Center);

            DrawText(host, p.Max.ToString(fmt, CultureInfo.InvariantCulture), MonoFont, _tokens.Rem(0.61), FontWeight.Normal, _tokens.TextMuted,
                new RectangleF(pl.Bounds.Right - pl.Bounds.Width * 0.34f, sy, pl.Bounds.Width * 0.34f, sh), TextAlignment.Trailing);
            return;
        }

        var box = pl.InteractiveRect;
        bool isOpen = _overlay != null && !_overlayClosing && _overlay.Param == p;
        float openT = HoverT($"open:{pKey}", isOpen, 170, 160);
        float boxHov = HoverT($"box:{pKey}", box.Contains(_mouseX, _mouseY), 130, 180);
        var boxBg = ThemeTokens.Lerp(ThemeTokens.Lerp(_tokens.ControlBg, _tokens.ControlHoverBg, boxHov), _tokens.AccentSoft(0.12f), openT);
        var boxBd = ThemeTokens.Lerp(ThemeTokens.Lerp(_tokens.Hairline, _tokens.HairlineStrong, boxHov), _tokens.AccentSoft(0.28f), openT);
        dc.FillRoundedRectangle(new RoundedRectangle(box, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(boxBg));
        dc.DrawRoundedRectangle(new RoundedRectangle(box, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(boxBd), 1f);

        if (p.Kind == ParamKind.Enum || p.Kind == ParamKind.Multi)
        {
            string valText = p.Kind == ParamKind.Enum
                ? (p.Setting?.BoxedValue as string ?? "-")
                : FormatMultiText(p.Setting?.BoxedValue as List<string>);
            DrawText(host, valText, SansFont, _tokens.Rem(0.6875), FontWeight.Normal, _tokens.TextPrimary,
                new RectangleF(box.X + _tokens.Rem(0.5), box.Y, box.Width - _tokens.Rem(1.6), box.Height), TextAlignment.Leading);
            DrawChevronIcon(host, box.Right - _tokens.Rem(0.65), box.Y + box.Height * 0.5f, _tokens.Rem(0.21), 180f * openT,
                ThemeTokens.Lerp(_tokens.TextMuted, _tokens.TextSecondary, Math.Max(boxHov, openT)));
        }
        else if (p.Kind == ParamKind.Color)
        {
            var col = p.Setting?.BoxedValue is RgbaColor rc ? rc : RgbaColor.FromHex("#8FA8FF", 1);
            float swSz = _tokens.Rem(0.75);
            var swR = new RectangleF(box.X + _tokens.Rem(0.45), box.Y + (box.Height - swSz) * 0.5f, swSz, swSz);
            DrawCheckerboard(host, swR, 3f);
            dc.FillRoundedRectangle(new RoundedRectangle(swR, 2f, 2f), host.Brush(ThemeTokens.FromRgba(col)));
            dc.DrawRoundedRectangle(new RoundedRectangle(swR, 2f, 2f), host.Brush(_tokens.HairlineStrong), 1f);
            DrawText(host, col.Hex, MonoFont, _tokens.Rem(0.65), FontWeight.Normal, _tokens.TextPrimary,
                new RectangleF(swR.Right + _tokens.Rem(0.45), box.Y, box.Right - swR.Right - _tokens.Rem(0.7), box.Height), TextAlignment.Leading);
        }
        else if (p.Kind == ParamKind.Gradient)
        {
            var g = p.Setting?.BoxedValue as GradientValue ?? new GradientValue(90, new[] { new GradientStopValue(0, RgbaColor.FromHex("#8FA8FF", 1)), new GradientStopValue(100, RgbaColor.FromHex("#68D8AD", 1)) });
            float metaW = _tokens.Rem(1.65);
            var barR = new RectangleF(box.X + _tokens.Rem(0.4), box.Y + _tokens.Rem(0.32), box.Width - metaW - _tokens.Rem(0.7), box.Height - _tokens.Rem(0.64));
            DrawCheckerboard(host, barR, 3f);
            DrawGradientBar(host, barR, g, 2.5f);
            DrawText(host, $"{g.Stops.Count}c", MonoFont, _tokens.Rem(0.60), FontWeight.Normal, _tokens.TextMuted,
                new RectangleF(box.Right - metaW - _tokens.Rem(0.25), box.Y, metaW, box.Height), TextAlignment.Trailing);
        }
        else if (p.Kind == ParamKind.Input)
        {
            string raw = p.Setting?.BoxedValue as string ?? string.Empty;
            bool isEditing = _editingTextParam == p && !_editingSliderNumeric;

            if (isEditing)
            {
                dc.DrawRoundedRectangle(new RoundedRectangle(box, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(_tokens.AccentSoft(0.55f)), 1f);
                var tr = new RectangleF(box.X + _tokens.Rem(0.45), box.Y, box.Width - _tokens.Rem(0.9), box.Height);
                string font = p.InputMode == InputMode.Text ? SansFont : MonoFont;
                var tf = host.TextFormat(font, _tokens.Rem(0.65), FontWeight.Normal);
                using var tl = host.DirectWrite.CreateTextLayout(_editingBuffer, tf, 4000f, tr.Height);
                float mw = tl.Metrics.WidthIncludingTrailingWhitespace;
                float sx = Math.Max(0f, mw - tr.Width + 2f);
                dc.PushAxisAlignedClip(tr, AntialiasMode.PerPrimitive);
                DrawText(host, _editingBuffer, font, _tokens.Rem(0.65), FontWeight.Normal, _tokens.TextPrimary,
                    new RectangleF(tr.X - sx, tr.Y, Math.Max(tr.Width, mw + 8f), tr.Height), TextAlignment.Leading);
                if (IsCaretVisible())
                {
                    float cx = MathF.Round(tr.X + mw - sx) + 0.5f;
                    dc.DrawLine(new Vector2(cx, box.Y + box.Height * 0.22f), new Vector2(cx, box.Bottom - box.Height * 0.22f), host.Brush(_tokens.Accent), 1.25f);
                }
                dc.PopAxisAlignedClip();
            }
            else if (p.InputMode == InputMode.Text)
            {
                string disp = string.IsNullOrEmpty(raw) ? p.Placeholder : raw;
                DrawText(host, disp, SansFont, _tokens.Rem(0.66), FontWeight.Normal,
                    string.IsNullOrEmpty(raw) ? _tokens.TextMuted : _tokens.TextPrimary,
                    new RectangleF(box.X + _tokens.Rem(0.48), box.Y, box.Width - _tokens.Rem(0.95), box.Height), TextAlignment.Leading);
            }
            else if (p.InputMode == InputMode.Process)
            {
                bool live = IsProcessRunning(raw, out int pid);
                float dotR = _tokens.Rem(0.17);
                var dotCol = live ? ThemeTokens.Rgba(104, 216, 173, 0.95f) : _tokens.TextMuted;
                dc.FillEllipse(new Ellipse(new Vector2(box.X + _tokens.Rem(0.55), box.Y + box.Height * 0.5f), dotR, dotR), host.Brush(dotCol));

                float chevArea = _tokens.Rem(1.0);
                float pidW = !string.IsNullOrEmpty(raw) ? _tokens.Rem(2.35) : 0f;
                string disp = string.IsNullOrEmpty(raw) ? p.Placeholder : raw;
                DrawText(host, disp, MonoFont, _tokens.Rem(0.64), FontWeight.Normal,
                    string.IsNullOrEmpty(raw) ? _tokens.TextMuted : _tokens.TextPrimary,
                    new RectangleF(box.X + _tokens.Rem(0.95), box.Y, Math.Max(10f, box.Width - _tokens.Rem(1.1) - pidW - chevArea), box.Height), TextAlignment.Leading);

                if (!string.IsNullOrEmpty(raw))
                {
                    var pidR = new RectangleF(box.Right - chevArea - pidW, box.Y + _tokens.Rem(0.26), pidW - _tokens.Rem(0.15), box.Height - _tokens.Rem(0.52));
                    dc.FillRoundedRectangle(new RoundedRectangle(pidR, 3f, 3f), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.06f)));
                    DrawText(host, live ? pid.ToString(CultureInfo.InvariantCulture) : "idle", MonoFont, _tokens.Rem(0.54), FontWeight.Normal,
                        live ? _tokens.Accent : _tokens.TextMuted, pidR, TextAlignment.Center);
                }
                DrawChevronIcon(host, box.Right - _tokens.Rem(0.55), box.Y + box.Height * 0.5f, _tokens.Rem(0.19), isOpen ? 180f : 0f, _tokens.TextMuted);
            }
            else
            {
                // File / Folder pick-first trigger: leading icon + muted parent + bright leaf + chevron
                float icX = box.X + _tokens.Rem(0.58);
                float icY = box.Y + box.Height * 0.5f;
                if (p.InputMode == InputMode.Folder) DrawFolderIcon(host, icX, icY, _tokens.Rem(0.28), _tokens.TextMuted);
                else DrawFileIcon(host, icX, icY, _tokens.Rem(0.28), _tokens.TextMuted);

                var tr = new RectangleF(box.X + _tokens.Rem(1.08), box.Y, box.Width - _tokens.Rem(2.05), box.Height);
                if (string.IsNullOrEmpty(raw))
                {
                    DrawText(host, p.Placeholder, SansFont, _tokens.Rem(0.64), FontWeight.Normal, _tokens.TextMuted, tr, TextAlignment.Leading);
                }
                else
                {
                    string shortPath = ColorMath.FormatMiddlePath(raw, 20);
                    int sepIdx = Math.Max(shortPath.LastIndexOf('\\'), shortPath.LastIndexOf('/'));
                    if (sepIdx >= 0 && sepIdx < shortPath.Length - 1)
                    {
                        string parentPart = shortPath[..(sepIdx + 1)];
                        string leafPart = shortPath[(sepIdx + 1)..];
                        var tf = host.TextFormat(MonoFont, _tokens.Rem(0.62), FontWeight.Normal);
                        using var pLayout = host.DirectWrite.CreateTextLayout(parentPart, tf, tr.Width, tr.Height);
                        float pw = Math.Min(tr.Width * 0.55f, pLayout.Metrics.WidthIncludingTrailingWhitespace);
                        DrawText(host, parentPart, MonoFont, _tokens.Rem(0.62), FontWeight.Normal, _tokens.TextMuted,
                            new RectangleF(tr.X, tr.Y, pw + 2f, tr.Height), TextAlignment.Leading);
                        DrawText(host, leafPart, MonoFont, _tokens.Rem(0.62), FontWeight.Medium, _tokens.TextPrimary,
                            new RectangleF(tr.X + pw, tr.Y, Math.Max(4f, tr.Width - pw), tr.Height), TextAlignment.Leading);
                    }
                    else
                    {
                        DrawText(host, shortPath, MonoFont, _tokens.Rem(0.62), FontWeight.Medium, _tokens.TextPrimary, tr, TextAlignment.Leading);
                    }
                }
                DrawChevronIcon(host, box.Right - _tokens.Rem(0.55), box.Y + box.Height * 0.5f, _tokens.Rem(0.19), isOpen ? 180f : 0f, _tokens.TextMuted);
            }
        }
    }

    private void DrawConfigPopover(D2DRenderHost host)
    {
        var dc = host.Context;
        float e = (float)_configFade.Value;
        float grain = (float)_registry.Appearance.EffectiveGrainOpacity;
        var r = _configLayout.Bounds;

        bool anim = e < 0.999f;
        var prevT = dc.Transform;
        if (anim)
        {
            float popOp = Math.Min(1f, e * 1.25f);
            dc.Transform = Matrix3x2.CreateTranslation(0f, (1f - e) * -_tokens.Rem(0.35)) * prevT;
            dc.PushLayer(new LayerParameters1 { ContentBounds = new RectangleF(r.X - 24, r.Y - 24, r.Width + 48, r.Height + 48), MaskTransform = Matrix3x2.Identity, Opacity = popOp }, null!);
            host.PushBackdropOpacity(popOp);
        }

        host.DrawFrostedSurface(r, _tokens.PopoverRadius, _tokens.PopoverBg, _tokens.Hairline, grain, elevated: true);

        using var clip = host.Factory.CreateRoundedRectangleGeometry(new RoundedRectangle(r, _tokens.PopoverRadius, _tokens.PopoverRadius));
        dc.PushLayer(new LayerParameters1 { ContentBounds = r, GeometricMask = clip, MaskAntialiasMode = AntialiasMode.PerPrimitive, MaskTransform = Matrix3x2.Identity, Opacity = 1f }, null!);

        var hr = _configLayout.HeaderRect;
        dc.FillRectangle(hr, host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.045f)));
        dc.DrawLine(new Vector2(hr.Left, hr.Bottom - 0.5f), new Vector2(hr.Right, hr.Bottom - 0.5f), host.Brush(_tokens.Hairline), 1f);
        DrawText(host, "Appearance", SansFont, _tokens.Rem(0.6875), FontWeight.SemiBold, _tokens.TextPrimary,
            new RectangleF(hr.X + _tokens.Rem(0.75), hr.Y, hr.Width - _tokens.Rem(1.5), hr.Height), TextAlignment.Leading);

        DrawParamList(host, _configLayout.Params);

        float sepY = _configLayout.KeybindPillRect.Top - _tokens.Rem(0.32);
        dc.DrawLine(
            new Vector2(r.X + _tokens.Rem(0.75), sepY),
            new Vector2(r.Right - _tokens.Rem(0.75), sepY),
            host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.06f)), 1f);

        DrawFooterKeybindAndReset(host, "cfg:gui", r.X + _tokens.Rem(0.75), _configLayout.KeybindPillRect, _configLayout.ResetBtnRect, _registry.Appearance.GuiKeybind);

        dc.PopLayer();

        if (anim)
        {
            host.PopBackdropOpacity();
            dc.PopLayer();
            dc.Transform = prevT;
        }
    }

    private void DrawOverlayPopup(D2DRenderHost host, OverlayPopupState ov)
    {
        var dc = host.Context;
        float e = (float)_overlayFade.Value;
        float grain = (float)_registry.Appearance.EffectiveGrainOpacity;
        var b = ov.Bounds;

        bool anim = e < 0.999f;
        var prevT = dc.Transform;
        if (anim)
        {
            float popOp = Math.Min(1f, e * 1.25f);
            dc.Transform = Matrix3x2.CreateTranslation(0f, (1f - e) * -_tokens.Rem(0.3)) * prevT;
            dc.PushLayer(new LayerParameters1 { ContentBounds = new RectangleF(b.X - 24, b.Y - 24, b.Width + 48, b.Height + 48), MaskTransform = Matrix3x2.Identity, Opacity = popOp }, null!);
            host.PushBackdropOpacity(popOp);
        }

        host.DrawFrostedSurface(b, _tokens.PopoverRadius, _tokens.PopoverBg, _tokens.Hairline, grain, elevated: true);

        if (ov.Kind == OverlayKind.Dropdown) DrawDropdownOverlay(host, ov);
        else if (ov.Kind == OverlayKind.ColorPicker) DrawColorPickerOverlay(host, ov);
        else if (ov.Kind == OverlayKind.GradientPicker) DrawGradientPickerOverlay(host, ov);
        else if (ov.Kind == OverlayKind.InputPicker) DrawInputPickerOverlay(host, ov);

        if (anim)
        {
            host.PopBackdropOpacity();
            dc.PopLayer();
            dc.Transform = prevT;
        }
    }

    private void DrawDropdownOverlay(D2DRenderHost host, OverlayPopupState ov)
    {
        var dc = host.Context;
        var b = ov.Bounds;
        float pad = _tokens.Rem(0.3125);
        float y = b.Y + pad;
        float w = b.Width - pad * 2f;
        bool isLong = IsLongDropdown(ov);
        bool isMulti = ov.Param.Kind == ParamKind.Multi;
        var items = GetFilteredOptions(ov);

        if (isLong)
        {
            var fr = new RectangleF(b.X + pad, y, w, _tokens.Rem(1.5));
            dc.FillRoundedRectangle(new RoundedRectangle(fr, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(ThemeTokens.Rgba(8, 10, 15, 0.25f)));
            dc.DrawRoundedRectangle(new RoundedRectangle(fr, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(_tokens.Hairline), 1f);
            string ph = ov.SearchPlaceholder ?? $"Filter {ov.Param.Options.Count} options…";
            string ft = string.IsNullOrEmpty(ov.FilterQuery) ? ph : ov.FilterQuery + "|";
            DrawText(host, ft, SansFont, _tokens.Rem(0.65), FontWeight.Normal,
                string.IsNullOrEmpty(ov.FilterQuery) ? _tokens.TextMuted : _tokens.TextPrimary,
                new RectangleF(fr.X + _tokens.Rem(0.4), fr.Y, fr.Width - _tokens.Rem(0.8), fr.Height), TextAlignment.Leading);
            y = fr.Bottom + _tokens.Rem(0.3);
        }

        var selectedList = ov.Param.Setting?.BoxedValue as List<string> ?? new List<string>();
        if (isLong && isMulti)
        {
            var br = new RectangleF(b.X + pad, y, w, _tokens.Rem(1.35));
            float allHov = HoverT("ov:multi:all", br.Contains(_mouseX, _mouseY), 120, 160);
            if (allHov > 0.005f)
            {
                dc.FillRoundedRectangle(new RoundedRectangle(br, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.055f * allHov)));
            }
            int visSelCount = items.Count(o => selectedList.Contains(o));
            bool allSel = items.Count > 0 && visSelCount == items.Count;
            bool partialSel = visSelCount > 0 && visSelCount < items.Count;
            DrawCheckbox(host, new RectangleF(br.X + _tokens.Rem(0.35), br.Y + (br.Height - _tokens.Rem(0.75)) * 0.5f, _tokens.Rem(0.75), _tokens.Rem(0.75)), allSel, partialSel);
            DrawText(host, "All", SansFont, _tokens.Rem(0.65), FontWeight.Medium, ThemeTokens.Lerp(_tokens.TextSecondary, _tokens.TextPrimary, allHov),
                new RectangleF(br.X + _tokens.Rem(1.35), br.Y, br.Width * 0.45f, br.Height), TextAlignment.Leading);
            DrawText(host, $"{selectedList.Count}/{ov.Param.Options.Count}", MonoFont, _tokens.Rem(0.60), FontWeight.Normal, _tokens.TextMuted,
                new RectangleF(br.X, br.Y, br.Width - _tokens.Rem(0.35), br.Height), TextAlignment.Trailing);
            y = br.Bottom + _tokens.Rem(0.2);
        }

        float rowH = _tokens.Rem(1.5625);
        float gap = _tokens.Rem(0.1875);
        float step = rowH + gap;
        bool hasScroll = items.Count > 7;
        float rowW = hasScroll ? w - _tokens.Rem(0.36) : w;
        float listTopY = y;
        int maxVis = Math.Min(7, items.Count);
        float listH = maxVis * rowH + Math.Max(0, maxVis - 1) * gap;
        float totalH = items.Count * rowH + Math.Max(0, items.Count - 1) * gap;
        float maxScroll = Math.Max(0f, totalH - listH);
        ov.ScrollMaxY = maxScroll;
        ov.ScrollTargetY = Math.Clamp(ov.ScrollTargetY, 0.0, maxScroll);
        ov.ScrollY = Math.Clamp(ov.ScrollY, 0.0, maxScroll);

        if (items.Count == 0)
        {
            ov.ScrollTrackRect = default;
            ov.ScrollThumbRect = default;
            DrawText(host, "No matches", SansFont, _tokens.Rem(0.65), FontWeight.Normal, _tokens.TextMuted,
                new RectangleF(b.X + pad, y, w, rowH), TextAlignment.Center);
            return;
        }

        var listClip = new RectangleF(b.X + pad, listTopY, rowW, listH);
        dc.PushAxisAlignedClip(listClip, AntialiasMode.PerPrimitive);

        float scrollPx = (float)ov.ScrollY;
        int firstIdx = Math.Max(0, (int)MathF.Floor(scrollPx / step) - 1);
        int lastIdx = Math.Min(items.Count - 1, (int)MathF.Ceiling((scrollPx + listH) / step) + 1);
        bool pointerInList = listClip.Contains(_mouseX, _mouseY);

        for (int itemIdx = firstIdx; itemIdx <= lastIdx; itemIdx++)
        {
            string opt = items[itemIdx];
            float iy = listTopY + itemIdx * step - scrollPx;
            var rr = new RectangleF(b.X + pad, iy, rowW, rowH);
            bool sel = isMulti ? selectedList.Contains(opt) : string.Equals(ov.Param.Setting?.BoxedValue as string, opt, StringComparison.Ordinal);
            float hovT = HoverT($"ov:opt:{itemIdx}", pointerInList && rr.Contains(_mouseX, _mouseY), 110, 160);
            bool kbFocus = itemIdx == ov.KeyboardFocusIdx;

            if (sel || hovT > 0.005f || kbFocus)
            {
                var bg = sel
                    ? ThemeTokens.Lerp(_tokens.AccentSoft(0.11f), _tokens.AccentSoft(0.16f), hovT)
                    : ThemeTokens.Rgba(255, 255, 255, kbFocus ? Math.Max(0.085f, 0.06f * hovT) : 0.06f * hovT);
                dc.FillRoundedRectangle(new RoundedRectangle(rr, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(bg));
            }
            if (kbFocus)
            {
                dc.DrawRoundedRectangle(new RoundedRectangle(rr, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(_tokens.AccentSoft(0.32f)), 1f);
            }

            var itemFg = sel ? _tokens.TextPrimary : ThemeTokens.Lerp(_tokens.TextSecondary, _tokens.TextPrimary, hovT * 0.7f);
            if (isMulti)
            {
                float cbSz = _tokens.Rem(0.75);
                DrawCheckbox(host, new RectangleF(rr.X + _tokens.Rem(0.38), rr.Y + (rowH - cbSz) * 0.5f, cbSz, cbSz), sel, false);
                DrawText(host, opt, SansFont, _tokens.Rem(0.68), sel ? FontWeight.Medium : FontWeight.Normal,
                    itemFg,
                    new RectangleF(rr.X + _tokens.Rem(1.38), rr.Y, rr.Width - _tokens.Rem(1.65), rowH), TextAlignment.Leading);
            }
            else
            {
                DrawText(host, opt, SansFont, _tokens.Rem(0.68), sel ? FontWeight.Medium : FontWeight.Normal,
                    itemFg,
                    new RectangleF(rr.X + _tokens.Rem(0.45), rr.Y, rr.Width - _tokens.Rem(1.6), rowH), TextAlignment.Leading);
                if (sel)
                {
                    DrawCheckIcon(host, rr.Right - _tokens.Rem(0.68), rr.Y + rowH * 0.5f, _tokens.Rem(0.24), _tokens.Accent);
                }
            }
        }

        dc.PopAxisAlignedClip();

        if (hasScroll && maxScroll > 0.5f)
        {
            float sbW = _tokens.Rem(0.1875);
            float thumbH = Math.Max(_tokens.Rem(1.2), listH * (listH / totalH));
            float thumbY = listTopY + (float)(ov.ScrollY / maxScroll) * Math.Max(0f, listH - thumbH);
            ov.ScrollTrackRect = new RectangleF(b.Right - pad - _tokens.Rem(0.35), listTopY, _tokens.Rem(0.45), listH);
            ov.ScrollThumbRect = new RectangleF(b.Right - pad - sbW, thumbY, sbW, thumbH);
            float sbHov = HoverT("ov:sb", _dragOverlayScroll || ov.ScrollTrackRect.Contains(_mouseX, _mouseY), 120, 180);
            float sbAlpha = 0.22f + 0.30f * sbHov;
            dc.FillRoundedRectangle(new RoundedRectangle(ov.ScrollThumbRect, sbW * 0.5f, sbW * 0.5f), host.Brush(ThemeTokens.Rgba(255, 255, 255, sbAlpha)));
        }
        else
        {
            ov.ScrollTrackRect = default;
            ov.ScrollThumbRect = default;
        }
    }

    private readonly struct ColorPickerLayout
    {
        public RectangleF HeaderRect { get; init; }
        public RectangleF AngleBtn { get; init; }
        public RectangleF AddBtn { get; init; }
        public RectangleF DelBtn { get; init; }
        public RectangleF GradBarRect { get; init; }
        public float PinTopY { get; init; }
        public float PinSize { get; init; }
        public RectangleF SvRect { get; init; }
        public RectangleF HueRect { get; init; }
        public RectangleF AlphaRect { get; init; }
        public RectangleF FormatBtn { get; init; }
        public RectangleF[] FieldRects { get; init; }
        public RectangleF PresetsRowRect { get; init; }
    }

    private ColorPickerLayout ComputeColorPickerLayout(OverlayPopupState ov)
    {
        var b = ov.Bounds;
        bool isGrad = ov.Kind == OverlayKind.GradientPicker;
        float pad = _tokens.Rem(0.625);
        float gap = isGrad ? _tokens.Rem(0.5625) : _tokens.Rem(0.5);
        float x = b.X + pad;
        float w = b.Width - pad * 2f;
        float y = b.Y + pad;

        RectangleF headerRect = default, angleBtn = default, addBtn = default, delBtn = default, gradBarRect = default;
        float pinTopY = 0f, pinSz = _tokens.Rem(0.6875);

        if (isGrad)
        {
            float hdrH = _tokens.Rem(1.25);
            headerRect = new RectangleF(x, y, w, hdrH);
            float btnGap = _tokens.Rem(0.25);
            float delW = _tokens.Rem(1.35);
            float addW = _tokens.Rem(1.35);
            float angW = _tokens.Rem(2.35);
            delBtn = new RectangleF(x + w - delW, y, delW, hdrH);
            addBtn = new RectangleF(delBtn.X - btnGap - addW, y, addW, hdrH);
            angleBtn = new RectangleF(addBtn.X - btnGap - angW, y, angW, hdrH);
            y += hdrH + gap;

            gradBarRect = new RectangleF(x, y + _tokens.Rem(0.125), w, _tokens.Rem(1.0));
            pinTopY = gradBarRect.Bottom + _tokens.Rem(0.10);
            y += _tokens.Rem(1.85) + gap;
        }

        var svRect = new RectangleF(x, y, w, _tokens.Rem(7.0));
        y = svRect.Bottom + gap;

        var hueRect = new RectangleF(x, y, w, _tokens.Rem(0.625));
        y = hueRect.Bottom + gap;

        var alphaRect = new RectangleF(x, y, w, _tokens.Rem(0.625));
        y = alphaRect.Bottom + gap;

        float metaH = _tokens.Rem(1.375);
        float fmtW = _tokens.Rem(2.5);
        float metaGap = _tokens.Rem(0.3125);
        var fmtBtn = new RectangleF(x, y, fmtW, metaH);

        float hostX = fmtBtn.Right + metaGap;
        float hostW = w - fmtW - metaGap;
        RectangleF[] fields;
        if (string.Equals(_registry.Appearance.ColorFormat, "HEX", StringComparison.Ordinal))
        {
            float aW = _tokens.Rem(2.375);
            float fGap = _tokens.Rem(0.25);
            fields = new[]
            {
                new RectangleF(hostX, y, Math.Max(20f, hostW - aW - fGap), metaH),
                new RectangleF(hostX + hostW - aW, y, aW, metaH)
            };
        }
        else
        {
            float cGap = _tokens.Rem(0.1875);
            float cw = (hostW - cGap * 3f) / 4f;
            fields = new[]
            {
                new RectangleF(hostX, y, cw, metaH),
                new RectangleF(hostX + (cw + cGap) * 1f, y, cw, metaH),
                new RectangleF(hostX + (cw + cGap) * 2f, y, cw, metaH),
                new RectangleF(hostX + (cw + cGap) * 3f, y, cw, metaH)
            };
        }
        y += metaH + gap + _tokens.Rem(0.125);

        float preH = isGrad ? _tokens.Rem(0.75) : _tokens.Rem(0.875);
        var presetsRow = new RectangleF(x, y, w, preH);

        return new ColorPickerLayout
        {
            HeaderRect = headerRect,
            AngleBtn = angleBtn,
            AddBtn = addBtn,
            DelBtn = delBtn,
            GradBarRect = gradBarRect,
            PinTopY = pinTopY,
            PinSize = pinSz,
            SvRect = svRect,
            HueRect = hueRect,
            AlphaRect = alphaRect,
            FormatBtn = fmtBtn,
            FieldRects = fields,
            PresetsRowRect = presetsRow
        };
    }

    private string[] GetColorFieldStrings(RgbaColor col)
    {
        int aPct = (int)Math.Round(col.ClampedAlpha * 100.0);
        string fmt = _registry.Appearance.ColorFormat;
        if (string.Equals(fmt, "HEX", StringComparison.Ordinal))
        {
            return new[] { col.Hex, $"{aPct}%" };
        }
        if (string.Equals(fmt, "RGBA", StringComparison.Ordinal))
        {
            return new[]
            {
                col.R.ToString(CultureInfo.InvariantCulture),
                col.G.ToString(CultureInfo.InvariantCulture),
                col.B.ToString(CultureInfo.InvariantCulture),
                aPct.ToString(CultureInfo.InvariantCulture)
            };
        }
        if (string.Equals(fmt, "HSB", StringComparison.Ordinal))
        {
            var (h, s, v) = ColorMath.RgbToHsv(col.R, col.G, col.B);
            return new[]
            {
                ((int)Math.Round(h)).ToString(CultureInfo.InvariantCulture),
                ((int)Math.Round(s * 100.0)).ToString(CultureInfo.InvariantCulture),
                ((int)Math.Round(v * 100.0)).ToString(CultureInfo.InvariantCulture),
                aPct.ToString(CultureInfo.InvariantCulture)
            };
        }
        var (hl, sl, ll) = ColorMath.RgbToHsl(col.R, col.G, col.B);
        return new[]
        {
            ((int)Math.Round(hl)).ToString(CultureInfo.InvariantCulture),
            ((int)Math.Round(sl * 100.0)).ToString(CultureInfo.InvariantCulture),
            ((int)Math.Round(ll * 100.0)).ToString(CultureInfo.InvariantCulture),
            aPct.ToString(CultureInfo.InvariantCulture)
        };
    }

    private void DrawColorPickerOverlay(D2DRenderHost host, OverlayPopupState ov)
    {
        var dc = host.Context;
        var col = ov.Param.Setting?.BoxedValue is RgbaColor rc ? rc : RgbaColor.FromHex("#EAECEF", 1);
        var lay = ComputeColorPickerLayout(ov);
        DrawHsvaEditor(host, lay, col);

        // 7 rectangular quick color presets (prototype .cp-preset-dot)
        var pr = lay.PresetsRowRect;
        float gap = _tokens.Rem(0.3125);
        float itemW = (pr.Width - gap * (ColorMath.PresetHexes.Length - 1)) / ColorMath.PresetHexes.Length;
        for (int i = 0; i < ColorMath.PresetHexes.Length; i++)
        {
            var pc = RgbaColor.FromHex(ColorMath.PresetHexes[i], 1.0);
            var baseR = new RectangleF(pr.X + i * (itemW + gap), pr.Y, itemW, pr.Height);
            float hov = HoverT($"ov:cpre:{i}", baseR.Contains(_mouseX, _mouseY), 110, 160);
            float growX = baseR.Width * 0.05f * hov;
            float growY = baseR.Height * 0.05f * hov;
            var r = new RectangleF(baseR.X - growX, baseR.Y - growY, baseR.Width + growX * 2f, baseR.Height + growY * 2f);
            float rad = _tokens.Rem(0.125);
            dc.FillRoundedRectangle(new RoundedRectangle(r, rad, rad), host.Brush(ThemeTokens.FromRgba(pc)));
            dc.DrawRoundedRectangle(new RoundedRectangle(r, rad, rad), host.Brush(ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.18f), ThemeTokens.Rgba(255, 255, 255, 0.65f), hov)), 1f);
        }
    }

    private void DrawGradientPickerOverlay(D2DRenderHost host, OverlayPopupState ov)
    {
        var dc = host.Context;
        var g = ov.Param.Setting?.BoxedValue as GradientValue ?? new GradientValue(90, new[] { new GradientStopValue(0, RgbaColor.FromHex("#8FA8FF", 1)), new GradientStopValue(100, RgbaColor.FromHex("#68D8AD", 1)) });
        ov.ActiveGradientStop = Math.Clamp(ov.ActiveGradientStop, 0, Math.Max(0, g.Stops.Count - 1));
        var lay = ComputeColorPickerLayout(ov);

        // Header: GRADIENT + [Angle°] [+] [×]
        DrawText(host, "GRADIENT", SansFont, _tokens.Rem(0.625), FontWeight.SemiBold, _tokens.TextMuted,
            new RectangleF(lay.HeaderRect.X, lay.HeaderRect.Y, lay.AngleBtn.X - lay.HeaderRect.X - 4f, lay.HeaderRect.Height), TextAlignment.Leading);

        DrawGradMiniBtn(host, "ang", lay.AngleBtn, $"{g.Angle}°", disabled: false, danger: false);
        DrawGradMiniBtn(host, "add", lay.AddBtn, "+", disabled: g.Stops.Count >= 5, danger: false);
        DrawGradMiniBtn(host, "del", lay.DelBtn, "×", disabled: g.Stops.Count <= 2, danger: true);

        // Horizontal 90° preview bar with checkerboard + 1px border
        var barR = lay.GradBarRect;
        DrawGradientBar(host, barR, new GradientValue(90, g.Stops), _tokens.Rem(0.1875));
        dc.DrawRoundedRectangle(new RoundedRectangle(barR, _tokens.Rem(0.1875), _tokens.Rem(0.1875)), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.18f)), 1f);

        // Square draggable stop pins hanging below the bar (matching .gp-stop-pin)
        for (int i = 0; i < g.Stops.Count; i++)
        {
            var st = g.Stops[i];
            bool active = i == ov.ActiveGradientStop;
            float cx = barR.X + barR.Width * (float)(st.Position / 100.0);
            float sz = lay.PinSize;
            var hitR = new RectangleF(cx - sz * 0.5f, lay.PinTopY, sz, sz);
            float hov = HoverT($"ov:gpin:{i}", hitR.Contains(_mouseX, _mouseY), 110, 150);
            float scale = 1f + 0.12f * hov;
            float s2 = sz * scale;
            var pinR = new RectangleF(cx - s2 * 0.5f, lay.PinTopY + (sz - s2) * 0.5f, s2, s2);
            float pr = _tokens.Rem(0.125);

            if (active)
            {
                var haloR = new RectangleF(pinR.X - 2.5f, pinR.Y - 2.5f, pinR.Width + 5f, pinR.Height + 5f);
                dc.DrawRoundedRectangle(new RoundedRectangle(haloR, pr + 2f, pr + 2f), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.55f)), 1.4f);
                var darkR = new RectangleF(pinR.X - 1f, pinR.Y - 1f, pinR.Width + 2f, pinR.Height + 2f);
                dc.DrawRoundedRectangle(new RoundedRectangle(darkR, pr + 1f, pr + 1f), host.Brush(ThemeTokens.Rgba(0, 0, 0, 0.80f)), 1.5f);
            }

            dc.FillRoundedRectangle(new RoundedRectangle(pinR, pr, pr), host.Brush(ThemeTokens.FromRgba(st.Color)));
            var borderCol = active ? ThemeTokens.Rgba(255, 255, 255, 1f) : ThemeTokens.Rgba(255, 255, 255, 0.65f);
            dc.DrawRoundedRectangle(new RoundedRectangle(pinR, pr, pr), host.Brush(borderCol), 1.5f);
        }

        DrawHsvaEditor(host, lay, g.Stops[ov.ActiveGradientStop].Color);

        // 5 Gradient Preset Swatches ONLY (matching .gp-presets)
        var preR = lay.PresetsRowRect;
        float gpGap = _tokens.Rem(0.3125);
        float gpW = (preR.Width - gpGap * (ColorMath.GradientPresets.Length - 1)) / ColorMath.GradientPresets.Length;
        for (int i = 0; i < ColorMath.GradientPresets.Length; i++)
        {
            var baseR = new RectangleF(preR.X + i * (gpW + gpGap), preR.Y, gpW, preR.Height);
            float gpHov = HoverT($"ov:gpre:{i}", baseR.Contains(_mouseX, _mouseY), 120, 170);
            float growX = baseR.Width * 0.03f * gpHov;
            float growY = baseR.Height * 0.06f * gpHov;
            var r = new RectangleF(baseR.X - growX, baseR.Y - growY, baseR.Width + growX * 2f, baseR.Height + growY * 2f);
            float rad = _tokens.Rem(0.125);
            DrawGradientBar(host, r, new GradientValue(90, ColorMath.GradientPresets[i]), rad);
            dc.DrawRoundedRectangle(new RoundedRectangle(r, rad, rad), host.Brush(ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.18f), ThemeTokens.Rgba(255, 255, 255, 0.65f), gpHov)), 1f);
        }
    }

    private void DrawGradMiniBtn(D2DRenderHost host, string id, RectangleF rect, string text, bool disabled, bool danger)
    {
        var dc = host.Context;
        float hov = disabled ? 0f : HoverT($"ov:gbtn:{id}", rect.Contains(_mouseX, _mouseY), 110, 160);
        float rad = _tokens.Rem(0.125);
        var bg = danger
            ? ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.04f), ThemeTokens.Rgba(244, 108, 128, 0.16f), hov)
            : ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.04f), ThemeTokens.Rgba(255, 255, 255, 0.10f), hov);
        var bd = danger
            ? ThemeTokens.Lerp(_tokens.Hairline, ThemeTokens.Rgba(244, 108, 128, 0.36f), hov)
            : ThemeTokens.Lerp(_tokens.Hairline, _tokens.HairlineStrong, hov);
        var fg = danger
            ? ThemeTokens.Lerp(_tokens.TextSecondary, ThemeTokens.Rgba(255, 155, 169, 1f), hov)
            : ThemeTokens.Lerp(_tokens.TextSecondary, _tokens.TextPrimary, hov);
        if (disabled)
        {
            bg = new Color4(bg.R, bg.G, bg.B, bg.A * 0.35f);
            bd = new Color4(bd.R, bd.G, bd.B, bd.A * 0.35f);
            fg = new Color4(fg.R, fg.G, fg.B, fg.A * 0.32f);
        }
        dc.FillRoundedRectangle(new RoundedRectangle(rect, rad, rad), host.Brush(bg));
        dc.DrawRoundedRectangle(new RoundedRectangle(rect, rad, rad), host.Brush(bd), 1f);
        DrawText(host, text, MonoFont, _tokens.Rem(0.625), FontWeight.Normal, fg, rect, TextAlignment.Center);
    }

    private void DrawHsvaEditor(D2DRenderHost host, ColorPickerLayout lay, RgbaColor col)
    {
        var dc = host.Context;
        var (h, s, v) = ColorMath.RgbToHsv(col.R, col.G, col.B);
        var (hr, hg, hb) = ColorMath.HsvToRgb(h, 1.0, 1.0);

        // 2D SV Box (7rem tall, 3px radius, 1px hairline border)
        var svR = lay.SvRect;
        float svRad = _tokens.Rem(0.1875);
        dc.FillRoundedRectangle(new RoundedRectangle(svR, svRad, svRad), host.Brush(ThemeTokens.Rgba(hr, hg, hb, 1f)));

        using (var wBrush = host.CreateLinearGradientBrush(new Vector2(svR.Left, svR.Top), new Vector2(svR.Right, svR.Top),
            (0f, new Color4(1f, 1f, 1f, 1f)), (1f, new Color4(1f, 1f, 1f, 0f))))
        {
            dc.FillRoundedRectangle(new RoundedRectangle(svR, svRad, svRad), wBrush);
        }
        using (var bBrush = host.CreateLinearGradientBrush(new Vector2(svR.Left, svR.Top), new Vector2(svR.Left, svR.Bottom),
            (0f, new Color4(0f, 0f, 0f, 0f)), (1f, new Color4(0f, 0f, 0f, 1f))))
        {
            dc.FillRoundedRectangle(new RoundedRectangle(svR, svRad, svRad), bBrush);
        }
        dc.DrawRoundedRectangle(new RoundedRectangle(svR, svRad, svRad), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.14f)), 1f);

        float cx = svR.X + svR.Width * (float)s;
        float cy = svR.Y + svR.Height * (float)(1.0 - v);
        float curR = _tokens.Rem(0.3125);
        dc.DrawEllipse(new Ellipse(new Vector2(cx, cy), curR + 0.8f, curR + 0.8f), host.Brush(ThemeTokens.Rgba(0, 0, 0, 0.65f)), 1.6f);
        dc.DrawEllipse(new Ellipse(new Vector2(cx, cy), curR, curR), host.Brush(ThemeTokens.Rgba(255, 255, 255, 1f)), 1.5f);

        // Flat rounded-rect Hue Strip + Vertical Bar Thumb (matching .cp-hue-strip + .cp-strip-thumb)
        var hueR = lay.HueRect;
        float stripRad = _tokens.Rem(0.125);
        using (var hBrush = host.CreateLinearGradientBrush(new Vector2(hueR.Left, hueR.Top), new Vector2(hueR.Right, hueR.Top),
            (0.00f, ThemeTokens.Rgba(255, 59, 48, 1f)),
            (0.17f, ThemeTokens.Rgba(255, 204, 0, 1f)),
            (0.33f, ThemeTokens.Rgba(52, 199, 89, 1f)),
            (0.50f, ThemeTokens.Rgba(0, 199, 190, 1f)),
            (0.67f, ThemeTokens.Rgba(0, 122, 255, 1f)),
            (0.83f, ThemeTokens.Rgba(175, 82, 222, 1f)),
            (1.00f, ThemeTokens.Rgba(255, 59, 48, 1f))))
        {
            dc.FillRoundedRectangle(new RoundedRectangle(hueR, stripRad, stripRad), hBrush);
        }
        dc.DrawRoundedRectangle(new RoundedRectangle(hueR, stripRad, stripRad), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.14f)), 1f);
        DrawStripThumb(host, hueR.X + hueR.Width * (float)(h / 360.0), hueR.Y + hueR.Height * 0.5f);

        // Flat rounded-rect Alpha Strip + Checkerboard + Vertical Bar Thumb
        var alpR = lay.AlphaRect;
        DrawCheckerboard(host, alpR, 3.5f);
        using (var aBrush = host.CreateLinearGradientBrush(new Vector2(alpR.Left, alpR.Top), new Vector2(alpR.Right, alpR.Top),
            (0f, ThemeTokens.Rgba(col.R, col.G, col.B, 0f)),
            (1f, ThemeTokens.Rgba(col.R, col.G, col.B, 1f))))
        {
            dc.FillRoundedRectangle(new RoundedRectangle(alpR, stripRad, stripRad), aBrush);
        }
        dc.DrawRoundedRectangle(new RoundedRectangle(alpR, stripRad, stripRad), host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.14f)), 1f);
        DrawStripThumb(host, alpR.X + alpR.Width * (float)col.ClampedAlpha, alpR.Y + alpR.Height * 0.5f);

        // Meta Row: [Format Btn] + Split Editable Inputs (HEX+A% or 4-channel grid)
        float fmtHov = HoverT("ov:cp:fmt", lay.FormatBtn.Contains(_mouseX, _mouseY), 120, 170);
        float inRad = _tokens.Rem(0.1875);
        dc.FillRoundedRectangle(new RoundedRectangle(lay.FormatBtn, inRad, inRad),
            host.Brush(ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.05f), ThemeTokens.Rgba(255, 255, 255, 0.10f), fmtHov)));
        dc.DrawRoundedRectangle(new RoundedRectangle(lay.FormatBtn, inRad, inRad),
            host.Brush(ThemeTokens.Lerp(_tokens.Hairline, _tokens.HairlineStrong, fmtHov)), 1f);
        DrawText(host, _registry.Appearance.ColorFormat, MonoFont, _tokens.Rem(0.5938), FontWeight.Medium,
            ThemeTokens.Lerp(_tokens.TextSecondary, _tokens.TextPrimary, fmtHov), lay.FormatBtn, TextAlignment.Center);

        var vals = GetColorFieldStrings(col);
        bool isHexFmt = string.Equals(_registry.Appearance.ColorFormat, "HEX", StringComparison.Ordinal);
        bool showCaret = ((_clock.ElapsedMilliseconds - _caretResetMs) / 520) % 2 == 0;

        for (int i = 0; i < lay.FieldRects.Length && i < vals.Length; i++)
        {
            var fr = lay.FieldRects[i];
            bool focused = _editingColorHex && _editingColorFieldIdx == i;
            float fHov = HoverT($"ov:cp:f{i}", fr.Contains(_mouseX, _mouseY), 110, 160);
            var fBg = focused
                ? ThemeTokens.Rgba(8, 10, 16, 0.74f)
                : ThemeTokens.Lerp(ThemeTokens.Rgba(255, 255, 255, 0.04f), ThemeTokens.Rgba(255, 255, 255, 0.075f), fHov);
            var fBd = focused
                ? _tokens.AccentSoft(0.55f)
                : ThemeTokens.Lerp(_tokens.Hairline, _tokens.HairlineStrong, fHov);
            dc.FillRoundedRectangle(new RoundedRectangle(fr, inRad, inRad), host.Brush(fBg));
            dc.DrawRoundedRectangle(new RoundedRectangle(fr, inRad, inRad), host.Brush(fBd), 1f);

            string text = focused ? (_editingBuffer + (showCaret ? "|" : "")) : vals[i];
            var align = isHexFmt
                ? (i == 0 ? TextAlignment.Leading : TextAlignment.Trailing)
                : TextAlignment.Center;
            var tr = isHexFmt
                ? new RectangleF(fr.X + _tokens.Rem(0.30), fr.Y, Math.Max(4f, fr.Width - _tokens.Rem(0.60)), fr.Height)
                : fr;
            var fg = (isHexFmt && i == 1 && !focused) ? _tokens.TextSecondary : _tokens.TextPrimary;
            DrawText(host, text, MonoFont, isHexFmt && i == 0 ? _tokens.Rem(0.6562) : _tokens.Rem(0.625), FontWeight.Normal, fg, tr, align);
        }
    }

    private void DrawStripThumb(D2DRenderHost host, float cx, float cy)
    {
        var dc = host.Context;
        float tw = _tokens.Rem(0.375);
        float th = _tokens.Rem(0.75);
        var tr = new RectangleF(cx - tw * 0.5f, cy - th * 0.5f, tw, th);
        float rad = _tokens.Rem(0.125);
        dc.FillRoundedRectangle(new RoundedRectangle(tr, rad, rad), host.Brush(ThemeTokens.Rgba(255, 255, 255, 1f)));
        dc.DrawRoundedRectangle(new RoundedRectangle(tr, rad, rad), host.Brush(ThemeTokens.Rgba(0, 0, 0, 0.55f)), 1f);
    }

    private void DrawInputPickerOverlay(D2DRenderHost host, OverlayPopupState ov)
    {
        var dc = host.Context;
        var b = ov.Bounds;
        float pad = _tokens.Rem(0.45);
        float y = b.Y + pad;
        float w = b.Width - pad * 2f;

        // Top bar: filter input + Browse.../Refresh action chip
        float actionW = _tokens.Rem(3.6);
        var filterR = new RectangleF(b.X + pad, y, w - actionW - _tokens.Rem(0.3), _tokens.Rem(1.45));
        dc.FillRoundedRectangle(new RoundedRectangle(filterR, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(ThemeTokens.Rgba(8, 10, 15, 0.25f)));
        dc.DrawRoundedRectangle(new RoundedRectangle(filterR, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(_tokens.Hairline), 1f);
        string placeholder = ov.Param.InputMode == InputMode.Process ? "Filter or type process…" : "Filter or type path…";
        string ft = string.IsNullOrEmpty(ov.FilterQuery) ? placeholder : ov.FilterQuery + (IsCaretVisible() ? "|" : "");
        DrawText(host, ft, SansFont, _tokens.Rem(0.62), FontWeight.Normal,
            string.IsNullOrEmpty(ov.FilterQuery) ? _tokens.TextMuted : _tokens.TextPrimary,
            new RectangleF(filterR.X + _tokens.Rem(0.38), filterR.Y, filterR.Width - _tokens.Rem(0.75), filterR.Height), TextAlignment.Leading);

        var actionR = new RectangleF(filterR.Right + _tokens.Rem(0.3), y, actionW, _tokens.Rem(1.45));
        string actionLabel = ov.Param.InputMode == InputMode.Process ? "Refresh" : "Browse…";
        DrawMiniChip(host, actionR, actionLabel);
        y += _tokens.Rem(1.80);

        var items = GetFilteredPickerItems(ov);
        float rowH = _tokens.Rem(1.90);
        float gap = _tokens.Rem(0.14);
        float step = rowH + gap;
        float footY = b.Bottom - pad - _tokens.Rem(1.30);
        float listTopY = y;
        float listH = Math.Max(rowH, footY - _tokens.Rem(0.36) - listTopY);
        float totalH = items.Count * rowH + Math.Max(0, items.Count - 1) * gap;
        float maxScroll = Math.Max(0f, totalH - listH);
        bool hasScroll = maxScroll > 0.5f;
        float rowW = hasScroll ? w - _tokens.Rem(0.36) : w;
        ov.ScrollMaxY = maxScroll;
        ov.ScrollTargetY = Math.Clamp(ov.ScrollTargetY, 0.0, maxScroll);
        ov.ScrollY = Math.Clamp(ov.ScrollY, 0.0, maxScroll);

        var listClip = new RectangleF(b.X + pad, listTopY, rowW, listH);
        dc.PushAxisAlignedClip(listClip, AntialiasMode.PerPrimitive);

        float scrollPx = (float)ov.ScrollY;
        int firstIdx = Math.Max(0, (int)MathF.Floor(scrollPx / step) - 1);
        int lastIdx = Math.Min(items.Count - 1, (int)MathF.Ceiling((scrollPx + listH) / step) + 1);
        bool pointerInList = listClip.Contains(_mouseX, _mouseY);

        for (int itemIdx = firstIdx; itemIdx <= lastIdx; itemIdx++)
        {
            var (val, sub, sec) = items[itemIdx];
            float iy = listTopY + itemIdx * step - scrollPx;
            var rr = new RectangleF(b.X + pad, iy, rowW, rowH);
            float hovT = HoverT($"ov:pick:{itemIdx}", pointerInList && rr.Contains(_mouseX, _mouseY), 110, 160);
            bool kb = itemIdx == ov.KeyboardFocusIdx;
            if (hovT > 0.005f || kb)
            {
                dc.FillRoundedRectangle(new RoundedRectangle(rr, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(ThemeTokens.Rgba(255, 255, 255, kb ? Math.Max(0.085f, 0.065f * hovT) : 0.065f * hovT)));
            }

            string primary = ov.Param.InputMode == InputMode.Process ? val : Path.GetFileName(val.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(primary)) primary = val;
            string subLine = !string.IsNullOrEmpty(sec) ? sec : ColorMath.FormatMiddlePath(Path.GetDirectoryName(val) ?? val, 28);

            DrawText(host, primary, SansFont, _tokens.Rem(0.68), FontWeight.Medium, _tokens.TextPrimary,
                new RectangleF(rr.X + _tokens.Rem(0.4), rr.Y + _tokens.Rem(0.14), rr.Width - _tokens.Rem(3.2), _tokens.Rem(0.9)), TextAlignment.Leading);
            DrawText(host, subLine, MonoFont, _tokens.Rem(0.55), FontWeight.Normal, _tokens.TextMuted,
                new RectangleF(rr.X + _tokens.Rem(0.4), rr.Y + _tokens.Rem(1.02), rr.Width - _tokens.Rem(0.8), _tokens.Rem(0.75)), TextAlignment.Leading);
            DrawText(host, sub, MonoFont, _tokens.Rem(0.58), FontWeight.Normal, _tokens.Accent,
                new RectangleF(rr.Right - _tokens.Rem(2.8), rr.Y + _tokens.Rem(0.14), _tokens.Rem(2.4), _tokens.Rem(0.9)), TextAlignment.Trailing);
        }

        dc.PopAxisAlignedClip();

        if (hasScroll)
        {
            float sbW = _tokens.Rem(0.1875);
            float thumbH = Math.Max(_tokens.Rem(1.2), listH * (listH / totalH));
            float thumbY = listTopY + (float)(ov.ScrollY / maxScroll) * Math.Max(0f, listH - thumbH);
            ov.ScrollTrackRect = new RectangleF(b.Right - pad - _tokens.Rem(0.35), listTopY, _tokens.Rem(0.45), listH);
            ov.ScrollThumbRect = new RectangleF(b.Right - pad - sbW, thumbY, sbW, thumbH);
            float sbHov = HoverT("ov:sb", _dragOverlayScroll || ov.ScrollTrackRect.Contains(_mouseX, _mouseY), 120, 180);
            float sbAlpha = 0.22f + 0.30f * sbHov;
            dc.FillRoundedRectangle(new RoundedRectangle(ov.ScrollThumbRect, sbW * 0.5f, sbW * 0.5f), host.Brush(ThemeTokens.Rgba(255, 255, 255, sbAlpha)));
        }
        else
        {
            ov.ScrollTrackRect = default;
            ov.ScrollThumbRect = default;
        }

        // Bottom footer: Copy | Clear
        dc.DrawLine(new Vector2(b.X + pad, footY - _tokens.Rem(0.26)), new Vector2(b.Right - pad, footY - _tokens.Rem(0.26)), host.Brush(_tokens.Hairline), 1f);
        float btnW = (w - _tokens.Rem(0.35)) * 0.5f;
        DrawMiniChip(host, new RectangleF(b.X + pad, footY, btnW, _tokens.Rem(1.30)), "Copy");
        DrawMiniChip(host, new RectangleF(b.X + pad + btnW + _tokens.Rem(0.35), footY, btnW, _tokens.Rem(1.30)), "Clear");
    }

    private void DrawKeybindModal(D2DRenderHost host)
    {
        var dc = host.Context;
        float e = (float)_keybindFade.Value;

        dc.FillRectangle(new RectangleF(0, 0, host.Width, host.Height), host.Brush(ThemeTokens.Rgba(8, 10, 15, 0.34f * e)));

        float cardW = _tokens.Rem(12.25);
        float cardH = _tokens.Rem(5.5);
        float dy = (1f - e) * -_tokens.Rem(0.25);
        var card = new RectangleF(MathF.Round((host.Width - cardW) * 0.5f), MathF.Round((host.Height - cardH) * 0.5f + dy), cardW, cardH);

        if (e < 0.999f)
        {
            dc.PushLayer(new LayerParameters1 { ContentBounds = new RectangleF(card.X - 24, card.Y - 24, card.Width + 48, card.Height + 48), MaskTransform = Matrix3x2.Identity, Opacity = e }, null!);
            host.PushBackdropOpacity(e);
        }

        host.DrawFrostedSurface(card, _tokens.PanelRadius, _tokens.PopoverBg, _tokens.Hairline, (float)_registry.Appearance.EffectiveGrainOpacity, elevated: true);

        string targetLabel = _keybindTargetIsGui
            ? "Config › ClickGUI"
            : $"{_keybindTargetModule?.Category} › {_keybindTargetModule?.Name}";

        DrawText(host, "Bind Key", SansFont, _tokens.Rem(0.75), FontWeight.SemiBold, _tokens.TextPrimary,
            new RectangleF(card.X, card.Y + _tokens.Rem(0.95), card.Width, _tokens.Rem(1.1)), TextAlignment.Center);
        DrawText(host, targetLabel, SansFont, _tokens.Rem(0.6875), FontWeight.Medium, _tokens.Accent,
            new RectangleF(card.X, card.Y + _tokens.Rem(2.2), card.Width, _tokens.Rem(1.0)), TextAlignment.Center);
        DrawText(host, "Press any key · Esc to unbind", SansFont, _tokens.Rem(0.625), FontWeight.Normal, _tokens.TextMuted,
            new RectangleF(card.X, card.Y + _tokens.Rem(3.55), card.Width, _tokens.Rem(1.0)), TextAlignment.Center);

        if (e < 0.999f)
        {
            host.PopBackdropOpacity();
            dc.PopLayer();
        }
    }

    private void DrawGradientBar(D2DRenderHost host, RectangleF rect, GradientValue g, float radius)
    {
        var dc = host.Context;
        var sorted = g.Stops.OrderBy(s => s.Position).ToList();
        if (sorted.Count < 2)
        {
            dc.FillRoundedRectangle(new RoundedRectangle(rect, radius, radius), host.Brush(_tokens.Accent));
            return;
        }
        double rad = (g.Angle - 90) * (Math.PI / 180.0);
        float dx = (float)Math.Cos(rad) * rect.Width * 0.5f;
        float dy = (float)Math.Sin(rad) * rect.Height * 0.5f;
        var center = new Vector2(rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f);
        var pairs = sorted.Select(s => ((float)(s.Position / 100.0), ThemeTokens.FromRgba(s.Color))).ToArray();
        using var brush = host.CreateLinearGradientBrush(center - new Vector2(dx, dy), center + new Vector2(dx, dy), pairs);
        dc.FillRoundedRectangle(new RoundedRectangle(rect, radius, radius), brush);
    }

    private static void DrawCheckerboard(D2DRenderHost host, RectangleF rect, float cell)
    {
        var dc = host.Context;
        dc.PushAxisAlignedClip(rect, AntialiasMode.PerPrimitive);
        var light = host.Brush(ThemeTokens.Rgba(255, 255, 255, 0.16f));
        var dark = host.Brush(ThemeTokens.Rgba(0, 0, 0, 0.24f));
        dc.FillRectangle(rect, dark);
        for (float y = rect.Y; y < rect.Bottom; y += cell)
        {
            int row = (int)((y - rect.Y) / cell);
            for (float x = rect.X + (row % 2 == 0 ? 0f : cell); x < rect.Right; x += cell * 2f)
            {
                dc.FillRectangle(new RectangleF(x, y, Math.Min(cell, rect.Right - x), Math.Min(cell, rect.Bottom - y)), light);
            }
        }
        dc.PopAxisAlignedClip();
    }

    private void DrawCheckbox(D2DRenderHost host, RectangleF rect, bool checkedState, bool partialState = false)
    {
        var dc = host.Context;
        if (checkedState)
        {
            dc.FillRoundedRectangle(new RoundedRectangle(rect, 2.5f, 2.5f), host.Brush(_tokens.Accent));
            DrawCheckIcon(host, rect.X + rect.Width * 0.5f, rect.Y + rect.Height * 0.5f, rect.Width * 0.34f, _tokens.AccentInk);
        }
        else if (partialState)
        {
            dc.FillRoundedRectangle(new RoundedRectangle(rect, 2.5f, 2.5f), host.Brush(_tokens.AccentSoft(0.24f)));
            dc.DrawRoundedRectangle(new RoundedRectangle(rect, 2.5f, 2.5f), host.Brush(_tokens.AccentSoft(0.72f)), 1f);
            float cy = rect.Y + rect.Height * 0.5f;
            dc.DrawLine(new Vector2(rect.X + rect.Width * 0.24f, cy), new Vector2(rect.Right - rect.Width * 0.24f, cy), host.Brush(_tokens.Accent), 1.6f);
        }
        else
        {
            dc.DrawRoundedRectangle(new RoundedRectangle(rect, 2.5f, 2.5f), host.Brush(_tokens.HairlineStrong), 1f);
        }
    }

    private static void DrawFileIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        var dc = host.Context;
        var b = host.Brush(color);
        var rect = new RectangleF(cx - r * 0.72f, cy - r * 0.9f, r * 1.44f, r * 1.8f);
        dc.DrawRoundedRectangle(new RoundedRectangle(rect, 1.5f, 1.5f), b, 1.2f);
        dc.DrawLine(new Vector2(cx - r * 0.35f, cy - r * 0.1f), new Vector2(cx + r * 0.35f, cy - r * 0.1f), b, 1.1f);
        dc.DrawLine(new Vector2(cx - r * 0.35f, cy + r * 0.35f), new Vector2(cx + r * 0.22f, cy + r * 0.35f), b, 1.1f);
    }

    private static void DrawFolderIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        var dc = host.Context;
        var b = host.Brush(color);
        var body = new RectangleF(cx - r * 0.9f, cy - r * 0.48f, r * 1.8f, r * 1.22f);
        dc.DrawRoundedRectangle(new RoundedRectangle(body, 1.5f, 1.5f), b, 1.2f);
        dc.DrawLine(new Vector2(cx - r * 0.85f, cy - r * 0.48f), new Vector2(cx - r * 0.25f, cy - r * 0.78f), b, 1.2f);
        dc.DrawLine(new Vector2(cx - r * 0.25f, cy - r * 0.78f), new Vector2(cx + r * 0.12f, cy - r * 0.48f), b, 1.2f);
    }

    private static void DrawEditIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        var dc = host.Context;
        var b = host.Brush(color);
        dc.DrawLine(new Vector2(cx - r * 0.7f, cy + r * 0.7f), new Vector2(cx + r * 0.65f, cy - r * 0.65f), b, 1.3f);
        dc.DrawLine(new Vector2(cx - r * 0.8f, cy + r * 0.85f), new Vector2(cx + r * 0.8f, cy + r * 0.85f), b, 1.1f);
    }

    private void DrawMiniChip(D2DRenderHost host, RectangleF rect, string text)
    {
        var dc = host.Context;
        float hov = HoverT($"chip:{text}", rect.Contains(_mouseX, _mouseY), 120, 170);
        dc.FillRoundedRectangle(new RoundedRectangle(rect, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(ThemeTokens.Lerp(_tokens.ControlBg, _tokens.ControlHoverBg, hov)));
        dc.DrawRoundedRectangle(new RoundedRectangle(rect, _tokens.ControlRadius, _tokens.ControlRadius), host.Brush(ThemeTokens.Lerp(_tokens.Hairline, _tokens.HairlineStrong, hov)), 1f);
        DrawText(host, text, MonoFont, _tokens.Rem(0.60), FontWeight.Medium, _tokens.TextPrimary, rect, TextAlignment.Center);
    }

    /* ---------------- Crisp Vector Icons (matching prototype-gemini SVGs) ---------------- */

    private static void DrawStarIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        using var geo = host.Factory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            float ir = r * 0.32f;
            sink.BeginFigure(new Vector2(cx, cy - r), FigureBegin.Filled);
            sink.AddLine(new Vector2(cx + ir, cy - ir));
            sink.AddLine(new Vector2(cx + r, cy));
            sink.AddLine(new Vector2(cx + ir, cy + ir));
            sink.AddLine(new Vector2(cx, cy + r));
            sink.AddLine(new Vector2(cx - ir, cy + ir));
            sink.AddLine(new Vector2(cx - r, cy));
            sink.AddLine(new Vector2(cx - ir, cy - ir));
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        host.Context.DrawGeometry(geo, host.Brush(color), 1.35f);
    }

    private static void DrawGridIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        var dc = host.Context;
        var b = host.Brush(color);
        float gap = r * 0.28f;
        float cell = r - gap * 0.5f;
        float rad = cell * 0.25f;
        dc.DrawRoundedRectangle(new RoundedRectangle(new RectangleF(cx - r, cy - r, cell, cell), rad, rad), b, 1.25f);
        dc.DrawRoundedRectangle(new RoundedRectangle(new RectangleF(cx + gap * 0.5f, cy - r, cell, cell), rad, rad), b, 1.25f);
        dc.DrawRoundedRectangle(new RoundedRectangle(new RectangleF(cx - r, cy + gap * 0.5f, cell, cell), rad, rad), b, 1.25f);
        dc.DrawRoundedRectangle(new RoundedRectangle(new RectangleF(cx + gap * 0.5f, cy + gap * 0.5f, cell, cell), rad, rad), b, 1.25f);
    }

    private static void DrawSlidersIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        var dc = host.Context;
        var b = host.Brush(color);
        float y1 = cy - r * 0.48f, y2 = cy + r * 0.48f;
        dc.DrawLine(new Vector2(cx - r, y1), new Vector2(cx + r, y1), b, 1.25f);
        dc.DrawLine(new Vector2(cx - r, y2), new Vector2(cx + r, y2), b, 1.25f);
        dc.FillEllipse(new Ellipse(new Vector2(cx - r * 0.35f, y1), r * 0.26f, r * 0.26f), b);
        dc.FillEllipse(new Ellipse(new Vector2(cx + r * 0.35f, y2), r * 0.26f, r * 0.26f), b);
    }

    private static void DrawResetIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        var dc = host.Context;
        var b = host.Brush(color);
        using var geo = host.Factory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            sink.BeginFigure(new Vector2(cx - r * 0.72f, cy - r * 0.35f), FigureBegin.Hollow);
            sink.AddArc(new ArcSegment(new Vector2(cx - r * 0.72f, cy + r * 0.42f), new SizeF(r * 0.85f, r * 0.85f), 0f, SweepDirection.Clockwise, ArcSize.Large));
            sink.EndFigure(FigureEnd.Open);
            sink.Close();
        }
        dc.DrawGeometry(geo, b, 1.25f);
        dc.DrawLine(new Vector2(cx - r * 0.82f, cy - r * 0.82f), new Vector2(cx - r * 0.72f, cy - r * 0.32f), b, 1.25f);
        dc.DrawLine(new Vector2(cx - r * 0.22f, cy - r * 0.32f), new Vector2(cx - r * 0.72f, cy - r * 0.32f), b, 1.25f);
    }

    private static void DrawSearchIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        var dc = host.Context;
        var b = host.Brush(color);
        float cr = r * 0.72f;
        dc.DrawEllipse(new Ellipse(new Vector2(cx - r * 0.14f, cy - r * 0.14f), cr, cr), b, 1.3f);
        dc.DrawLine(new Vector2(cx + cr * 0.55f, cy + cr * 0.55f), new Vector2(cx + r * 0.95f, cy + r * 0.95f), b, 1.35f);
    }

    private static void DrawChevronIcon(D2DRenderHost host, float cx, float cy, float r, float angleDeg, Color4 color)
    {
        var dc = host.Context;
        var prev = dc.Transform;
        if (MathF.Abs(angleDeg) > 0.1f)
        {
            dc.Transform = Matrix3x2.CreateRotation(angleDeg * (MathF.PI / 180f), new Vector2(cx, cy)) * prev;
        }
        var b = host.Brush(color);
        dc.DrawLine(new Vector2(cx - r, cy - r * 0.45f), new Vector2(cx, cy + r * 0.52f), b, 1.35f);
        dc.DrawLine(new Vector2(cx, cy + r * 0.52f), new Vector2(cx + r, cy - r * 0.45f), b, 1.35f);
        if (MathF.Abs(angleDeg) > 0.1f) dc.Transform = prev;
    }

    private static void DrawCheckIcon(D2DRenderHost host, float cx, float cy, float r, Color4 color)
    {
        var dc = host.Context;
        var b = host.Brush(color);
        dc.DrawLine(new Vector2(cx - r * 0.95f, cy + r * 0.05f), new Vector2(cx - r * 0.22f, cy + r * 0.78f), b, 1.6f);
        dc.DrawLine(new Vector2(cx - r * 0.22f, cy + r * 0.78f), new Vector2(cx + r * 0.98f, cy - r * 0.72f), b, 1.6f);
    }

    private bool IsCaretVisible()
        => ((_clock.ElapsedMilliseconds - _caretResetMs) / 530) % 2 == 0;

    private void DrawText(D2DRenderHost host, string text, string family, float size, FontWeight weight, Color4 color, RectangleF rect, TextAlignment align, bool snapX = true)
    {
        if (string.IsNullOrEmpty(text) || rect.Width <= 1f || rect.Height <= 1f) return;
        var layoutRect = snapX
            ? new RectangleF(MathF.Round(rect.X), MathF.Round(rect.Y), MathF.Round(rect.Width), MathF.Round(rect.Height))
            : new RectangleF(rect.X, MathF.Round(rect.Y), rect.Width, MathF.Round(rect.Height));
        var tf = host.TextFormat(family, size, weight);
        tf.TextAlignment = align;
        tf.ParagraphAlignment = ParagraphAlignment.Center;
        host.Context.DrawText(text, tf, layoutRect, host.Brush(color), DrawTextOptions.Clip);
    }

    private bool MatchesSearch(ModuleInstance mod)
    {
        string q = _searchQuery.Trim();
        if (string.IsNullOrEmpty(q)) return true;
        if (mod.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        return MatchesParamSearch(mod.Module.Parameters, q);
    }

    private static bool MatchesParamSearch(IReadOnlyList<ParamDescriptor> list, string q)
    {
        foreach (var p in list)
        {
            if (p.Label.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
            if (p.Kind == ParamKind.Group && MatchesParamSearch(p.Children, q)) return true;
        }
        return false;
    }

    private static string FormatMultiText(List<string>? selected)
    {
        if (selected == null || selected.Count == 0) return "None";
        if (selected.Count <= 2) return string.Join(" · ", selected);
        return $"{selected[0]} +{selected.Count - 1}";
    }
}
