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
    private ProfileManager? _profileManager;
    private string _profileQuery = string.Empty;
    private bool _profileSearchFocused;
    private string? _profileRenamingId;
    private string _profileRenameBuffer = string.Empty;
    private double _profileListScrollY;
    private long _profileScrollActiveUntilMs;

    private readonly Dictionary<string, ScalarAnim> _profileRippleAnims = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (float OriginX, float OriginY)> _profileRippleOrigins = new(StringComparer.OrdinalIgnoreCase);

    // Unified single giant circular wavefront sweeping across all ClickGUI panels on Profile switch
    private bool _profileWaveActive;
    private long _profileWaveStartMs;
    private float _profileWaveOriginX;
    private float _profileWaveOriginY;
    private float _profileWaveMaxR;
    private readonly Dictionary<ModuleInstance, bool> _profileWaveTargets = new(); // true = turning ON, false = turning OFF

    private static Color4 LerpColor(Color4 a, Color4 b, float t)
    {
        float k = Math.Clamp(t, 0f, 1f);
        return new Color4(a.R + (b.R - a.R) * k, a.G + (b.G - a.G) * k, a.B + (b.B - a.B) * k, a.A + (b.A - a.A) * k);
    }

    private static float MeasureTextWidth(D2DRenderHost host, string text, string fontFamily, float fontSize, FontWeight weight)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        var tf = host.TextFormat(fontFamily, fontSize, weight);
        using var tl = host.DirectWrite.CreateTextLayout(text, tf, 4000f, fontSize * 2f);
        return tl.Metrics.WidthIncludingTrailingWhitespace;
    }

    private void InitializeProfileManager()
    {
        var store = _configStore ?? new ConfigStore();
        _profileManager = new ProfileManager(store);
        _profileManager.LoadOrSeed(_registry);
        foreach (var p in _profileManager.Profiles)
        {
            bool active = string.Equals(p.Id, _profileManager.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
            _profileRippleAnims[p.Id] = new ScalarAnim(active ? 1.0 : 0.0);
            _profileRippleOrigins[p.Id] = (0.5f, 0.5f);
        }
    }

    private ScalarAnim GetProfileRippleAnim(string id, bool isActive)
    {
        if (!_profileRippleAnims.TryGetValue(id, out var anim))
        {
            anim = new ScalarAnim(isActive ? 1.0 : 0.0);
            _profileRippleAnims[id] = anim;
        }
        return anim;
    }

    private bool TickProfileAnimations(long now)
    {
        bool active = false;
        if (_profileManager != null)
        {
            foreach (var p in _profileManager.Profiles)
            {
                bool isAct = string.Equals(p.Id, _profileManager.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
                var anim = GetProfileRippleAnim(p.Id, isAct);
                double target = isAct ? 1.0 : 0.0;
                if (Math.Abs(anim.Target - target) > 0.001)
                {
                    anim.AnimateTo(target, isAct ? 340 : 280, isAct ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);
                }
                active |= anim.Step(now);
            }
        }

        if (_profileWaveActive)
        {
            const double durationMs = 500.0;
            double t = (now - _profileWaveStartMs) / durationMs;
            if (t >= 1.0)
            {
                FinalizeUnifiedProfileWave();
            }
            else
            {
                active = true;
            }
        }

        if (_profileScrollActiveUntilMs > now) active = true;
        return active;
    }

    private float CurrentProfileWaveRadius()
    {
        if (!_profileWaveActive) return 0f;
        double t = Math.Clamp((_clock.ElapsedMilliseconds - _profileWaveStartMs) / 500.0, 0.0, 1.0);
        double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
        return (float)(_profileWaveMaxR * eased);
    }

    private void FinalizeUnifiedProfileWave()
    {
        _profileWaveActive = false;
        foreach (var kv in _profileWaveTargets)
        {
            var mod = kv.Key;
            mod.RippleProgress = mod.Enabled ? 1.0 : 0.0;
            GetModRippleAnim(mod).Snap(mod.RippleProgress);
        }
        _profileWaveTargets.Clear();
        MarkDirty();
    }

    private void TriggerUnifiedProfileWave(List<ModuleInstance> changed, float originX, float originY)
    {
        FinalizeUnifiedProfileWave();
        if (changed.Count == 0) return;

        float maxR = 260f;
        foreach (var pl in _panelLayouts)
        {
            if (pl.Category.IsProfilePanel) continue;
            foreach (var ml in pl.Modules)
            {
                if (!changed.Contains(ml.Module)) continue;
                var r = ml.RowRect;
                float d1 = MathF.Sqrt((originX - r.Left) * (originX - r.Left) + (originY - r.Top) * (originY - r.Top));
                float d2 = MathF.Sqrt((originX - r.Right) * (originX - r.Right) + (originY - r.Top) * (originY - r.Top));
                float d3 = MathF.Sqrt((originX - r.Left) * (originX - r.Left) + (originY - r.Bottom) * (originY - r.Bottom));
                float d4 = MathF.Sqrt((originX - r.Right) * (originX - r.Right) + (originY - r.Bottom) * (originY - r.Bottom));
                maxR = MathF.Max(maxR, MathF.Max(MathF.Max(d1, d2), MathF.Max(d3, d4)));
            }
        }

        _profileWaveOriginX = originX;
        _profileWaveOriginY = originY;
        _profileWaveMaxR = MathF.Ceiling(maxR) + 24f;
        _profileWaveStartMs = _clock.ElapsedMilliseconds;
        _profileWaveTargets.Clear();
        foreach (var mod in changed)
        {
            _profileWaveTargets[mod] = mod.Enabled;
            // Freeze individual module ripple while the unified giant wave drives it
            GetModRippleAnim(mod).Snap(mod.Enabled ? 1.0 : 0.0);
            mod.RippleProgress = mod.Enabled ? 1.0 : 0.0;
        }
        _profileWaveActive = true;
        MarkDirty();
    }

    private void BuildProfilePanelLayout(PanelLayout pl, float px, float py, float panelW, float headH)
    {
        if (_profileManager == null) InitializeProfileManager();

        float pad = _tokens.Rem(0.375);
        float gap = _tokens.Rem(0.3125);
        float barH = MathF.Round(_tokens.Rem(1.625));
        float rowH = MathF.Round(_tokens.Rem(2.1875));
        float rowGap = _tokens.Rem(0.1875);
        float maxListH = MathF.Round(_tokens.Rem(11.25));

        string q = _profileQuery.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _profileManager!.Profiles.ToList()
            : _profileManager!.Profiles.Where(p => p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        bool exactMatch = !string.IsNullOrEmpty(q) &&
                          _profileManager!.Profiles.Any(p => string.Equals(p.Name, q, StringComparison.OrdinalIgnoreCase));
        bool isCreate = !string.IsNullOrEmpty(q) && !exactMatch;

        float innerX = px + pad;
        float innerW = panelW - pad * 2f;
        float btnW = MathF.Round(_tokens.Rem(isCreate ? 2.65 : 2.85));
        float barGap = _tokens.Rem(0.25);

        float barY = py + headH + pad;
        var inputRect = new RectangleF(innerX, barY, Math.Max(30f, innerW - btnW - barGap), barH);
        var actBtnRect = new RectangleF(inputRect.Right + barGap, barY, btnW, barH);

        float listY = barY + barH + gap;
        float contentH = filtered.Count > 0
            ? filtered.Count * rowH + Math.Max(0, filtered.Count - 1) * rowGap
            : MathF.Round(_tokens.Rem(2.1));
        float visListH = Math.Min(maxListH, contentH);
        bool hasOverflow = contentH > maxListH + 1f;
        float maxScroll = Math.Max(0f, contentH - visListH);
        _profileListScrollY = hasOverflow ? Math.Clamp(_profileListScrollY, 0.0, maxScroll) : 0.0;

        float scrollClear = hasOverflow ? _tokens.Rem(0.28) : 0f;
        var listClipRect = new RectangleF(innerX, listY, innerW, visListH);
        float rowW = Math.Max(40f, innerW - scrollClear);

        var profLayout = new ProfilePanelLayout
        {
            InputRect = inputRect,
            ActionBtnRect = actBtnRect,
            IsCreateAction = isCreate,
            ListClipRect = listClipRect,
            ListContentHeight = contentH,
            ListHasOverflow = hasOverflow
        };

        float ry = listY - MathF.Round((float)_profileListScrollY);
        float iconSz = MathF.Round(_tokens.Rem(1.25));
        float iconGap = _tokens.Rem(0.0625);

        foreach (var entry in filtered)
        {
            var rowRect = new RectangleF(innerX, ry, rowW, rowH);
            float rightX = rowRect.Right - _tokens.Rem(0.32);
            float iconY = MathF.Round(rowRect.Y + (rowRect.Height - iconSz) * 0.5f);

            RectangleF delRect = default;
            if (!entry.BuiltIn)
            {
                delRect = new RectangleF(rightX - iconSz, iconY, iconSz, iconSz);
                rightX = delRect.Left - iconGap;
            }
            var renRect = new RectangleF(rightX - iconSz, iconY, iconSz, iconSz);
            rightX = renRect.Left - iconGap;
            var saveRect = new RectangleF(rightX - iconSz, iconY, iconSz, iconSz);

            profLayout.Rows.Add(new ProfileRowLayout
            {
                Entry = entry,
                RowRect = rowRect,
                SaveBtnRect = saveRect,
                RenameBtnRect = renRect,
                DeleteBtnRect = delRect
            });

            ry += rowH + rowGap;
        }

        if (hasOverflow)
        {
            float trackH = Math.Max(16f, visListH - 4f);
            float thumbH = Math.Max(_tokens.Rem(1.25), trackH * (visListH / contentH));
            float thumbY = listY + 2f + (maxScroll > 0.5f ? (float)(_profileListScrollY / maxScroll) * (trackH - thumbH) : 0f);
            profLayout.ScrollThumbRect = new RectangleF(listClipRect.Right - _tokens.Rem(0.20), thumbY, _tokens.Rem(0.18), thumbH);
        }

        pl.Profile = profLayout;
        pl.ContentHeight = pad + barH + gap + visListH + pad;
        pl.HasOverflow = false;
        float visibleBodyH = MathF.Round(pl.ContentHeight * (float)pl.Category.CollapseProgress);
        pl.BodyClipRect = new RectangleF(px, py + headH, panelW, visibleBodyH);
        pl.Bounds = new RectangleF(px, py, panelW, headH + visibleBodyH);
    }

    private void DrawProfilePanelBody(D2DRenderHost host, PanelLayout pl)
    {
        var prof = pl.Profile;
        if (prof == null || _profileManager == null) return;
        var dc = host.Context;
        float ctrlRad = _tokens.Rem(0.25);

        // 1. Top Filter / New Profile input + Import/+Add button
        var inpBg = _profileSearchFocused
            ? ThemeTokens.Rgba(255, 255, 255, 0.09f)
            : ThemeTokens.Rgba(255, 255, 255, 0.055f);
        dc.FillRoundedRectangle(new RoundedRectangle(prof.InputRect, ctrlRad, ctrlRad), host.Brush(inpBg));

        var inpTextR = new RectangleF(prof.InputRect.X + _tokens.Rem(0.4375), prof.InputRect.Y, Math.Max(8f, prof.InputRect.Width - _tokens.Rem(0.875)), prof.InputRect.Height);
        if (string.IsNullOrEmpty(_profileQuery))
        {
            if (_profileSearchFocused && IsCaretVisible())
            {
                float cx = MathF.Round(inpTextR.X) + 0.5f;
                dc.DrawLine(new Vector2(cx, inpTextR.Y + inpTextR.Height * 0.22f), new Vector2(cx, inpTextR.Bottom - inpTextR.Height * 0.22f), host.Brush(_tokens.Accent), 1.2f);
            }
            DrawText(host, "Filter or new…", SansFont, _tokens.Rem(0.656), FontWeight.Normal, _tokens.TextMuted, inpTextR, TextAlignment.Leading);
        }
        else
        {
            DrawText(host, _profileQuery, SansFont, _tokens.Rem(0.656), FontWeight.Normal, _tokens.TextPrimary, inpTextR, TextAlignment.Leading);
            if (_profileSearchFocused && IsCaretVisible())
            {
                float tw = MeasureTextWidth(host, _profileQuery, SansFont, _tokens.Rem(0.656), FontWeight.Normal);
                float cx = Math.Min(inpTextR.Right - 1f, inpTextR.X + tw + 1f);
                dc.DrawLine(new Vector2(cx, inpTextR.Y + inpTextR.Height * 0.22f), new Vector2(cx, inpTextR.Bottom - inpTextR.Height * 0.22f), host.Brush(_tokens.Accent), 1.2f);
            }
        }

        // Import or + Add button
        bool btnHov = prof.ActionBtnRect.Contains(_mouseX, _mouseY);
        float btnHovT = HoverT("prof:actbtn", btnHov, 120, 140);
        var btnBg = prof.IsCreateAction
            ? _tokens.Accent
            : ThemeTokens.Rgba(255, 255, 255, 0.055f + 0.055f * btnHovT);
        var btnFg = prof.IsCreateAction
            ? _tokens.AccentInk
            : LerpColor(_tokens.TextSecondary, _tokens.TextPrimary, btnHovT);
        dc.FillRoundedRectangle(new RoundedRectangle(prof.ActionBtnRect, ctrlRad, ctrlRad), host.Brush(btnBg));
        DrawText(host, prof.IsCreateAction ? "+ Add" : "Import", SansFont, _tokens.Rem(0.625), prof.IsCreateAction ? FontWeight.SemiBold : FontWeight.Medium, btnFg, prof.ActionBtnRect, TextAlignment.Center);

        // 2. Scrollable Profile List
        dc.PushAxisAlignedClip(prof.ListClipRect, AntialiasMode.PerPrimitive);

        if (prof.Rows.Count == 0)
        {
            DrawText(host, "Enter to create", SansFont, _tokens.Rem(0.656), FontWeight.Normal, _tokens.TextMuted, prof.ListClipRect, TextAlignment.Center);
        }
        else
        {
            foreach (var row in prof.Rows)
            {
                if (row.RowRect.Bottom < prof.ListClipRect.Top || row.RowRect.Top > prof.ListClipRect.Bottom) continue;
                DrawProfileRow(host, row);
            }
        }

        dc.PopAxisAlignedClip();

        // Thin custom scrollbar when overflow
        if (prof.ListHasOverflow)
        {
            var sbCol = ThemeTokens.Rgba(255, 255, 255, 0.22f);
            dc.FillRoundedRectangle(
                new RoundedRectangle(prof.ScrollThumbRect, prof.ScrollThumbRect.Width * 0.5f, prof.ScrollThumbRect.Width * 0.5f),
                host.Brush(sbCol));
        }
    }

    private void DrawProfileRow(D2DRenderHost host, ProfileRowLayout row)
    {
        var dc = host.Context;
        var r = row.RowRect;
        var entry = row.Entry;
        bool isActive = string.Equals(entry.Id, _profileManager?.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
        bool isRenaming = string.Equals(entry.Id, _profileRenamingId, StringComparison.OrdinalIgnoreCase);
        bool isHovered = r.Contains(_mouseX, _mouseY);
        float hovT = HoverT($"prof:row:{entry.Id}", isHovered, 120, 140);
        float rad = _tokens.Rem(0.25);

        // Base inactive surface
        var baseBg = ThemeTokens.Rgba(255, 255, 255, 0.02f + 0.035f * hovT);
        dc.FillRoundedRectangle(new RoundedRectangle(r, rad, rad), host.Brush(baseBg));

        string timeText = ProfileManager.FormatRelativeTime(entry.UpdatedUtc);
        float textLeft = r.X + _tokens.Rem(0.5);
        float textRight = hovT > 0.05f && !isRenaming ? row.SaveBtnRect.Left - _tokens.Rem(0.18) : r.Right - _tokens.Rem(0.5);
        float textW = Math.Max(20f, textRight - textLeft);

        float nameH = _tokens.Rem(0.86);
        float metaH = _tokens.Rem(0.66);
        float stackGap = _tokens.Rem(0.0625);
        float stackTop = r.Y + (r.Height - (nameH + stackGap + metaH)) * 0.5f;
        var nameRect = new RectangleF(textLeft, stackTop, textW, nameH);
        var metaRect = new RectangleF(textLeft, stackTop + nameH + stackGap, textW, metaH);

        // Base text
        var nameCol = LerpColor(_tokens.TextSecondary, _tokens.TextPrimary, hovT);
        var metaCol = new Color4(nameCol.R, nameCol.G, nameCol.B, nameCol.A * 0.65f);
        if (!isRenaming)
        {
            DrawText(host, entry.Name, SansFont, _tokens.Rem(0.6875), FontWeight.SemiBold, nameCol, nameRect, TextAlignment.Leading);
        }
        DrawText(host, timeText, MonoFont, _tokens.Rem(0.53125), FontWeight.Normal, metaCol, metaRect, TextAlignment.Leading);

        // ClickGUI-matched dual-layer radial wavefront fill + pixel-inverted text
        double rip = GetProfileRippleAnim(entry.Id, isActive).Value;
        if (rip > 0.002)
        {
            float fillOpacity = isActive && isHovered ? 0.96f : 1.0f;
            var accentCol = new Color4(_tokens.Accent.R, _tokens.Accent.G, _tokens.Accent.B, _tokens.Accent.A * fillOpacity);
            var inkMeta = new Color4(_tokens.AccentInk.R, _tokens.AccentInk.G, _tokens.AccentInk.B, _tokens.AccentInk.A * 0.65f);

            if (rip >= 0.999)
            {
                dc.FillRoundedRectangle(new RoundedRectangle(r, rad, rad), host.Brush(accentCol));
                if (!isRenaming)
                {
                    DrawText(host, entry.Name, SansFont, _tokens.Rem(0.6875), FontWeight.SemiBold, _tokens.AccentInk, nameRect, TextAlignment.Leading);
                }
                DrawText(host, timeText, MonoFont, _tokens.Rem(0.53125), FontWeight.Normal, inkMeta, metaRect, TextAlignment.Leading);
            }
            else
            {
                var origin = _profileRippleOrigins.TryGetValue(entry.Id, out var o) ? o : (OriginX: 0.5f, OriginY: 0.5f);
                float cx = r.X + r.Width * origin.OriginX;
                float cy = r.Y + r.Height * origin.OriginY;
                float maxR = MathF.Sqrt(r.Width * r.Width + r.Height * r.Height) * 1.15f;
                float curR = maxR * (float)rip;

                using var rowClip = host.Factory.CreateRoundedRectangleGeometry(new RoundedRectangle(r, rad, rad));
                using var ellipse = host.Factory.CreateEllipseGeometry(new Ellipse(new Vector2(cx, cy), curR, curR));
                using var combined = host.Factory.CreatePathGeometry();
                using (var sink = combined.Open())
                {
                    rowClip.CombineWithGeometry(ellipse, CombineMode.Intersect, sink);
                    sink.Close();
                }

                dc.PushLayer(new LayerParameters1
                {
                    ContentBounds = r,
                    GeometricMask = combined,
                    MaskAntialiasMode = AntialiasMode.PerPrimitive,
                    MaskTransform = Matrix3x2.Identity,
                    Opacity = 1f
                }, null!);
                dc.FillRectangle(r, host.Brush(accentCol));
                if (!isRenaming)
                {
                    DrawText(host, entry.Name, SansFont, _tokens.Rem(0.6875), FontWeight.SemiBold, _tokens.AccentInk, nameRect, TextAlignment.Leading);
                }
                DrawText(host, timeText, MonoFont, _tokens.Rem(0.53125), FontWeight.Normal, inkMeta, metaRect, TextAlignment.Leading);
                dc.PopLayer();
            }
        }

        // Inline rename input (keeps timestamp below & preserves active/inactive row surface)
        if (isRenaming)
        {
            var renBox = new RectangleF(textLeft - 2f, stackTop - 1f, r.Width - _tokens.Rem(0.95), nameH + 3f);
            var boxBg = isActive ? ThemeTokens.Rgba(11, 13, 19, 0.14f) : ThemeTokens.Rgba(0, 0, 0, 0.28f);
            dc.FillRoundedRectangle(new RoundedRectangle(renBox, 3f, 3f), host.Brush(boxBg));
            var renTextR = new RectangleF(renBox.X + 4f, renBox.Y, Math.Max(8f, renBox.Width - 8f), renBox.Height);
            var fg = isActive ? _tokens.AccentInk : _tokens.TextPrimary;
            DrawText(host, _profileRenameBuffer, SansFont, _tokens.Rem(0.6875), FontWeight.SemiBold, fg, renTextR, TextAlignment.Leading);
            if (IsCaretVisible())
            {
                float tw = MeasureTextWidth(host, _profileRenameBuffer, SansFont, _tokens.Rem(0.6875), FontWeight.SemiBold);
                float cx = Math.Min(renTextR.Right - 1f, renTextR.X + tw + 1f);
                dc.DrawLine(new Vector2(cx, renBox.Y + 2f), new Vector2(cx, renBox.Bottom - 2f), host.Brush(fg), 1.2f);
            }
            return;
        }

        // Transparent hover-only action buttons (Save, Rename, Delete for custom)
        if (hovT > 0.02f)
        {
            var iconFg = isActive ? _tokens.AccentInk : _tokens.TextPrimary;
            var iconBgHov = isActive ? ThemeTokens.Rgba(11, 13, 19, 0.14f) : ThemeTokens.Rgba(255, 255, 255, 0.14f);

            DrawProfileActionButton(host, row.SaveBtnRect, iconFg, iconBgHov, hovT, 0);
            DrawProfileActionButton(host, row.RenameBtnRect, iconFg, iconBgHov, hovT, 1);
            if (!entry.BuiltIn)
            {
                DrawProfileActionButton(host, row.DeleteBtnRect, iconFg, iconBgHov, hovT, 2);
            }
        }
    }

    private void DrawProfileActionButton(D2DRenderHost host, RectangleF rect, Color4 fg, Color4 hovBg, float alpha, int iconKind)
    {
        var dc = host.Context;
        bool hov = rect.Contains(_mouseX, _mouseY);
        if (hov)
        {
            dc.FillRoundedRectangle(new RoundedRectangle(rect, _tokens.Rem(0.1875), _tokens.Rem(0.1875)), host.Brush(hovBg));
        }

        var col = new Color4(fg.R, fg.G, fg.B, fg.A * alpha * (hov ? 1.0f : 0.78f));
        var brush = host.Brush(col);
        float size = _tokens.Rem(0.6875); // Exact 11px @ 1x matching prototype SVG width="11" height="11"
        float ox = rect.X + (rect.Width - size) * 0.5f;
        float oy = rect.Y + (rect.Height - size) * 0.5f;
        float u = size / 24f;
        float sw = MathF.Max(1.05f, 2.0f * u);
        Vector2 P(float vx, float vy) => new(ox + vx * u, oy + vy * u);

        using var stroke = host.Factory.CreateStrokeStyle(new StrokeStyleProperties
        {
            StartCap = CapStyle.Round,
            EndCap = CapStyle.Round,
            LineJoin = LineJoin.Round
        });

        if (iconKind == 0)
        {
            // Lucide Save (24x24): chamfered floppy body + bottom label box
            using var body = host.Factory.CreatePathGeometry();
            using (var sink = body.Open())
            {
                sink.BeginFigure(P(5, 3), FigureBegin.Hollow);
                sink.AddLines(new[] { P(16, 3), P(21, 8), P(21, 19), P(19, 21), P(5, 21), P(3, 19), P(3, 5) });
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }
            dc.DrawGeometry(body, brush, sw, stroke);

            using var label = host.Factory.CreatePathGeometry();
            using (var sink = label.Open())
            {
                sink.BeginFigure(P(7, 21), FigureBegin.Hollow);
                sink.AddLines(new[] { P(7, 13), P(17, 13), P(17, 21) });
                sink.EndFigure(FigureEnd.Open);
                sink.Close();
            }
            dc.DrawGeometry(label, brush, sw, stroke);
        }
        else if (iconKind == 1)
        {
            // Lucide Pencil (24x24): bottom-right baseline + diagonal pen body
            dc.DrawLine(P(12, 20), P(21, 20), brush, sw, stroke);

            using var pen = host.Factory.CreatePathGeometry();
            using (var sink = pen.Open())
            {
                sink.BeginFigure(P(16.5f, 3.5f), FigureBegin.Hollow);
                sink.AddLines(new[] { P(20.5f, 7.5f), P(7, 20), P(3, 21), P(4, 17) });
                sink.EndFigure(FigureEnd.Closed);
                sink.Close();
            }
            dc.DrawGeometry(pen, brush, sw, stroke);
        }
        else
        {
            // Lucide Trash (24x24): lid + handle + tapered bin
            dc.DrawLine(P(3, 6), P(21, 6), brush, sw, stroke);

            using var handle = host.Factory.CreatePathGeometry();
            using (var sink = handle.Open())
            {
                sink.BeginFigure(P(8, 6), FigureBegin.Hollow);
                sink.AddLines(new[] { P(8, 3.5f), P(16, 3.5f), P(16, 6) });
                sink.EndFigure(FigureEnd.Open);
                sink.Close();
            }
            dc.DrawGeometry(handle, brush, sw, stroke);

            using var bin = host.Factory.CreatePathGeometry();
            using (var sink = bin.Open())
            {
                sink.BeginFigure(P(5, 6), FigureBegin.Hollow);
                sink.AddLines(new[] { P(6, 19.5f), P(8, 21), P(16, 21), P(18, 19.5f), P(19, 6) });
                sink.EndFigure(FigureEnd.Open);
                sink.Close();
            }
            dc.DrawGeometry(bin, brush, sw, stroke);
        }
    }

    private bool HandleProfilePanelClick(PanelLayout pl, float x, float y, MouseButton button)
    {
        if (button != MouseButton.Left || pl.Profile == null || _profileManager == null) return false;
        var prof = pl.Profile;

        if (_profileRenamingId != null)
        {
            CommitProfileRename();
        }

        if (prof.InputRect.Contains(x, y))
        {
            _profileSearchFocused = true;
            _searchFocused = false;
            _caretResetMs = _clock.ElapsedMilliseconds;
            MarkDirty();
            return true;
        }

        _profileSearchFocused = false;

        if (prof.ActionBtnRect.Contains(x, y))
        {
            if (prof.IsCreateAction)
            {
                CreateProfileFromBar();
            }
            else
            {
                string? picked = NativeDialogs.BrowseFile(
                    _ownerHwnd,
                    initialPath: null,
                    title: "Import Profile JSON",
                    filter: "JSON Files (*.json)\0*.json\0All Files (*.*)\0*.*\0\0");
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    var imported = _profileManager.ImportFromJsonFile(picked, _registry);
                    if (imported != null)
                    {
                        var changed = _profileManager.ApplyProfile(imported.Id, _registry, snapRipples: false);
                        _profileRippleOrigins[imported.Id] = (0.5f, 0.5f);
                        _profileRippleAnims[imported.Id] = new ScalarAnim(0.0);
                        TriggerUnifiedProfileWave(changed, x, y);
                        SaveSoon();
                        PushNotification(imported.Name, NotificationKind.On, "Profile loaded", key: "profile:active");
                    }
                    else
                    {
                        PushNotification("Import Failed", NotificationKind.Warn, "Invalid profile JSON file", key: "profile:import");
                    }
                }
            }
            MarkDirty();
            return true;
        }

        if (prof.ListClipRect.Contains(x, y))
        {
            foreach (var row in prof.Rows)
            {
                if (!row.RowRect.Contains(x, y)) continue;
                var entry = row.Entry;

                if (row.SaveBtnRect.Contains(x, y))
                {
                    _profileManager.SaveCurrent(entry.Id, _registry);
                    PushNotification(entry.Name, NotificationKind.On, "Profile saved", key: "profile:crud");
                    MarkDirty();
                    return true;
                }

                if (row.RenameBtnRect.Contains(x, y))
                {
                    _profileRenamingId = entry.Id;
                    _profileRenameBuffer = entry.Name;
                    _caretResetMs = _clock.ElapsedMilliseconds;
                    MarkDirty();
                    return true;
                }

                if (!entry.BuiltIn && row.DeleteBtnRect.Contains(x, y))
                {
                    var deleted = _profileManager.Delete(entry.Id);
                    if (deleted != null)
                    {
                        var delEntry = deleted.Value.Entry;
                        int delIdx = deleted.Value.Index;
                        PushNotification(
                            delEntry.Name,
                            NotificationKind.Off,
                            "Profile deleted",
                            key: "profile:delete",
                            actionLabel: "Undo",
                            actionCallback: () =>
                            {
                                _profileManager.RestoreDeleted(delIdx, delEntry);
                                PushNotification(delEntry.Name, NotificationKind.On, "Profile restored", key: "profile:delete");
                                MarkDirty();
                            },
                            durationMsOverride: 3600.0);
                    }
                    MarkDirty();
                    return true;
                }

                // Switch active profile with exact click-origin wavefront + unified giant ClickGUI wavefront
                if (!string.Equals(_profileManager.ActiveProfileId, entry.Id, StringComparison.OrdinalIgnoreCase))
                {
                    float ox = Math.Clamp((x - row.RowRect.X) / Math.Max(1f, row.RowRect.Width), 0f, 1f);
                    float oy = Math.Clamp((y - row.RowRect.Y) / Math.Max(1f, row.RowRect.Height), 0f, 1f);
                    _profileRippleOrigins[entry.Id] = (ox, oy);
                    var changed = _profileManager.ApplyProfile(entry.Id, _registry, snapRipples: false);
                    TriggerUnifiedProfileWave(changed, x, y);
                    SaveSoon();
                    PushNotification(entry.Name, NotificationKind.On, "Profile loaded", key: "profile:active");
                    MarkDirty();
                }
                return true;
            }
        }

        return false;
    }

    private void CreateProfileFromBar()
    {
        if (_profileManager == null) return;
        string trimmed = _profileQuery.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;
        var created = _profileManager.CreateFromCurrent(trimmed, _registry);
        _profileRippleOrigins[created.Id] = (0.5f, 0.5f);
        _profileRippleAnims[created.Id] = new ScalarAnim(0.0);
        _profileQuery = string.Empty;
        _profileSearchFocused = false;
        PushNotification(created.Name, NotificationKind.On, "Profile created", key: "profile:crud");
        MarkDirty();
    }

    private void CommitProfileRename()
    {
        if (_profileManager != null && _profileRenamingId != null)
        {
            _profileManager.Rename(_profileRenamingId, _profileRenameBuffer);
        }
        _profileRenamingId = null;
        _profileRenameBuffer = string.Empty;
        MarkDirty();
    }

    private bool HandleProfilePanelWheel(PanelLayout pl, float x, float y, int delta)
    {
        if (pl.Profile == null || !pl.Profile.ListHasOverflow) return false;
        if (!pl.Profile.ListClipRect.Contains(x, y)) return false;
        float maxScroll = Math.Max(0f, pl.Profile.ListContentHeight - pl.Profile.ListClipRect.Height);
        _profileListScrollY = Math.Clamp(_profileListScrollY - (delta / 120.0) * _tokens.Rem(1.8), 0.0, maxScroll);
        _profileScrollActiveUntilMs = _clock.ElapsedMilliseconds + 600;
        MarkDirty();
        return true;
    }

    private bool HandleProfileKeyDown(int vk)
    {
        if (_profileRenamingId != null)
        {
            if (vk == 0x0D) { CommitProfileRename(); return true; }
            if (vk == 0x1B) { _profileRenamingId = null; _profileRenameBuffer = string.Empty; MarkDirty(); return true; }
            if (vk == 0x08 && _profileRenameBuffer.Length > 0)
            {
                _profileRenameBuffer = _profileRenameBuffer[..^1];
                _caretResetMs = _clock.ElapsedMilliseconds;
                MarkDirty();
                return true;
            }
            return true;
        }

        if (_profileSearchFocused)
        {
            if (vk == 0x0D && !string.IsNullOrWhiteSpace(_profileQuery))
            {
                var hit = _profileManager?.FindByName(_profileQuery);
                if (hit != null)
                {
                    var changed = _profileManager!.ApplyProfile(hit.Id, _registry, snapRipples: false);
                    TriggerUnifiedProfileWave(changed, _lastViewportW * 0.5f, _lastViewportH * 0.5f);
                    _profileQuery = string.Empty;
                    _profileSearchFocused = false;
                    SaveSoon();
                    PushNotification(hit.Name, NotificationKind.On, "Profile loaded", key: "profile:active");
                    MarkDirty();
                }
                else
                {
                    CreateProfileFromBar();
                }
                return true;
            }
            if (vk == 0x1B) { _profileSearchFocused = false; MarkDirty(); return true; }
            if (vk == 0x08 && _profileQuery.Length > 0)
            {
                _profileQuery = _profileQuery[..^1];
                _caretResetMs = _clock.ElapsedMilliseconds;
                MarkDirty();
                return true;
            }
            return true;
        }

        return false;
    }

    private bool HandleProfileCharTyped(char ch)
    {
        if (_profileRenamingId != null)
        {
            if (!char.IsControl(ch) && _profileRenameBuffer.Length < 24)
            {
                _profileRenameBuffer += ch;
                _caretResetMs = _clock.ElapsedMilliseconds;
                MarkDirty();
            }
            return true;
        }

        if (_profileSearchFocused)
        {
            if (!char.IsControl(ch) && _profileQuery.Length < 24)
            {
                _profileQuery += ch;
                _caretResetMs = _clock.ElapsedMilliseconds;
                MarkDirty();
            }
            return true;
        }

        return false;
    }
}
