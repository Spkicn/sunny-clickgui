using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.Numerics;
using Sunny.ClickGui.Contracts;
using Sunny.ClickGui.Platform;
using Sunny.ClickGui.Rendering;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Sunny.ClickGui.UI;

public sealed partial class ClickGuiEngine
{
    private enum NotificationKind
    {
        On,
        Off,
        Trigger,
        Warn
    }

    private sealed class NotificationEntry
    {
        public string? Key;
        public NotificationKind Kind;
        public string Title = string.Empty;
        public string Description = string.Empty;
        public int Count = 1;
        public string? ActionLabel;
        public Action? ActionCallback;

        public double TotalMs = 2800.0;
        public double RemainingMs = 2800.0;
        public long CreatedAtMs;
        public long LastResumedMs;
        public bool Paused;
        public bool Closing;

        public readonly ScalarAnim EnterAnim = new(0.0);
        public long WaveStartMs = -10000;
        public long PulseStartMs = -10000;

        // Smooth depth-stack / list interpolation state
        public double VisualOffsetY;
        public double VisualScale = 1.0;
        public double VisualOpacity = 1.0;
        public bool LayoutInitialized;

        // Live hit-test rects updated during Draw/Layout
        public RectangleF CardRect;
        public RectangleF ActionBtnRect;
    }

    private readonly List<NotificationEntry> _notifications = new();
    private readonly ConcurrentQueue<NotificationRequest> _pendingNotifications = new();
    private bool _notiStackHovered;
    private RectangleF _notiStackBounds;
    private NotificationEntry? _hoveredNoti;
    private NotificationEntry? _hoveredNotiAction;
    private int _notiAnchorRight;
    private int _notiAnchorBottom;

    public void SetNotificationAnchor(int right, int bottom)
    {
        _notiAnchorRight = right;
        _notiAnchorBottom = bottom;
    }

    private NotificationSettings CurrentNotiSettings => _registry.Context.NotificationSettings;

    private void PushNotification(
        string title,
        NotificationKind kind,
        string description = "",
        string? key = null,
        string? actionLabel = null,
        Action? actionCallback = null,
        double? durationMsOverride = null)
    {
        var cfg = CurrentNotiSettings;
        if (!cfg.Enabled) return;

        long now = _clock.ElapsedMilliseconds;
        double totalMs = Math.Clamp(durationMsOverride ?? (cfg.DurationSeconds * 1000.0), 900.0, 10000.0);
        string resolvedDesc = string.IsNullOrEmpty(description)
            ? kind switch
            {
                NotificationKind.On => "Module enabled",
                NotificationKind.Off => "Module disabled",
                NotificationKind.Warn => "Notice",
                _ => "Triggered"
            }
            : description;

        string? resolvedActionLabel = cfg.ActionButtons ? actionLabel : null;
        Action? resolvedActionCb = cfg.ActionButtons ? actionCallback : null;

        // Smart Coalesce: update matching live notification in-place with wavefront flip + ×N counter
        if (cfg.SmartCoalesce && !string.IsNullOrEmpty(key))
        {
            var existing = _notifications.Find(n => !n.Closing && string.Equals(n.Key, key, StringComparison.Ordinal));
            if (existing != null)
            {
                existing.Count++;
                existing.Kind = kind;
                existing.Title = title;
                existing.Description = resolvedDesc;
                existing.ActionLabel = resolvedActionLabel;
                existing.ActionCallback = resolvedActionCb;
                existing.TotalMs = totalMs;
                existing.RemainingMs = totalMs;
                existing.LastResumedMs = now;
                existing.PulseStartMs = now;
                if (cfg.WavefrontFlash) existing.WaveStartMs = now;

                // Promote to newest (front-most)
                _notifications.Remove(existing);
                _notifications.Add(existing);
                MarkDirty();
                return;
            }
        }

        int maxVis = Math.Clamp(cfg.MaxVisible, 2, 6);
        int activeCount = 0;
        for (int i = 0; i < _notifications.Count; i++)
        {
            if (!_notifications[i].Closing) activeCount++;
        }
        while (activeCount >= maxVis)
        {
            var oldest = _notifications.Find(n => !n.Closing);
            if (oldest == null) break;
            BeginDismissNotification(oldest, now);
            activeCount--;
        }

        var entry = new NotificationEntry
        {
            Key = key,
            Kind = kind,
            Title = title,
            Description = resolvedDesc,
            Count = 1,
            ActionLabel = resolvedActionLabel,
            ActionCallback = resolvedActionCb,
            TotalMs = totalMs,
            RemainingMs = totalMs,
            CreatedAtMs = now,
            LastResumedMs = now,
            Paused = _notiStackHovered && IsDepthStackMode(cfg),
            WaveStartMs = cfg.WavefrontFlash ? now : -10000
        };

        (double enterMs, CubicBezier enterCurve) = GetNotiEnterCurve(cfg.Motion);
        entry.EnterAnim.Snap(0.0);
        entry.EnterAnim.AnimateTo(1.0, enterMs, enterCurve, now);

        _notifications.Add(entry);
        MarkDirty();
    }

    private void PushNotificationFromContext(NotificationRequest req)
    {
        if (req == null) return;
        _pendingNotifications.Enqueue(req);
        MarkDirty();
    }

    private void DrainPendingNotifications()
    {
        while (_pendingNotifications.TryDequeue(out var req))
        {
            var kind = req.Kind?.ToLowerInvariant() switch
            {
                "on" => NotificationKind.On,
                "off" => NotificationKind.Off,
                "warn" => NotificationKind.Warn,
                _ => NotificationKind.Trigger
            };
            PushNotification(
                req.Title,
                kind,
                req.Description,
                req.Key,
                req.ActionLabel,
                req.ActionCallback,
                req.DurationMs);
        }
    }

    private void BeginDismissNotification(NotificationEntry entry, long now)
    {
        if (entry.Closing) return;
        entry.Closing = true;
        entry.Paused = true;
        double exitMs = GetNotiExitDurationMs(CurrentNotiSettings.Motion);
        entry.EnterAnim.AnimateTo(0.0, exitMs, CubicBezier.EaseExit, now);
        MarkDirty();
    }

    private static bool IsDepthStackMode(NotificationSettings cfg)
        => string.Equals(cfg.StackMode, "Depth Stack", StringComparison.OrdinalIgnoreCase);

    private static (double DurationMs, CubicBezier Curve) GetNotiEnterCurve(string motion)
        => motion?.ToLowerInvariant() switch
        {
            "curtain" => (270.0, CubicBezier.EaseOut),
            "rise" => (260.0, CubicBezier.EaseOut),
            "elastic" => (320.0, CubicBezier.EaseSpring),
            "optical" => (250.0, CubicBezier.EaseOut),
            _ => (240.0, CubicBezier.EaseOut)
        };

    private static double GetNotiExitDurationMs(string motion)
        => motion?.ToLowerInvariant() switch
        {
            "curtain" => (210.0),
            "rise" => (180.0),
            "elastic" => (165.0),
            "optical" => (180.0),
            _ => (165.0)
        };

    private double GetRemainingMs(NotificationEntry entry, long now)
    {
        if (entry.Closing) return 0.0;
        if (entry.Paused) return Math.Max(0.0, entry.RemainingMs);
        return Math.Max(0.0, entry.RemainingMs - (now - entry.LastResumedMs));
    }

    private void PauseNotification(NotificationEntry entry, long now)
    {
        if (entry.Closing || entry.Paused) return;
        entry.RemainingMs = Math.Max(120.0, entry.RemainingMs - (now - entry.LastResumedMs));
        entry.Paused = true;
    }

    private void ResumeNotification(NotificationEntry entry, long now)
    {
        if (entry.Closing || !entry.Paused) return;
        entry.Paused = false;
        entry.LastResumedMs = now;
    }

    private bool TickNotifications(long now, double dt)
    {
        DrainPendingNotifications();

        if (_notifications.Count == 0)
        {
            _notiStackHovered = false;
            _hoveredNoti = null;
            _hoveredNotiAction = null;
            _notiStackBounds = default;
            return false;
        }

        var cfg = CurrentNotiSettings;
        bool depthMode = IsDepthStackMode(cfg);
        double damp = 1.0 - Math.Exp(-18.0 * dt);
        bool active = false;

        // 1. Advance enter/exit animations and check expirations
        for (int i = _notifications.Count - 1; i >= 0; i--)
        {
            var n = _notifications[i];
            if (n.EnterAnim.Step(now)) active = true;

            if (!n.Closing)
            {
                double left = GetRemainingMs(n, now);
                if (left <= 0.0)
                {
                    BeginDismissNotification(n, now);
                    active = true;
                }
                else
                {
                    // Progress countdown or breathing animation requires continuous frames while live
                    if (!n.Paused || string.Equals(cfg.ProgressStyle, "Backdrop Fill", StringComparison.OrdinalIgnoreCase))
                    {
                        active = true;
                    }
                }
            }
            else if (!n.EnterAnim.IsAnimating && n.EnterAnim.Value <= 0.001)
            {
                _notifications.RemoveAt(i);
                active = true;
                continue;
            }

            if (now - n.WaveStartMs < 500) active = true;
            if (now - n.PulseStartMs < 240) active = true;
        }

        if (_notifications.Count == 0)
        {
            _notiStackHovered = false;
            _hoveredNoti = null;
            _hoveredNotiAction = null;
            _notiStackBounds = default;
            return active;
        }

        // 2. Compute target stack positions (newest at bottom, index = count - 1)
        float cardH = (float)_tokens.Rem(3.1875);
        float gap = (float)_tokens.Rem(0.4375);
        float scale = (float)_tokens.Scale;

        int liveRank = 0;
        double expandedOffset = 0.0;

        for (int i = _notifications.Count - 1; i >= 0; i--)
        {
            var n = _notifications[i];
            int rank = liveRank;
            if (!n.Closing) liveRank++;

            double targetY;
            double targetScale;
            double targetOpacity;

            if (!depthMode || _notiStackHovered)
            {
                targetY = expandedOffset;
                targetScale = 1.0;
                targetOpacity = 1.0;
                if (!n.Closing) expandedOffset += cardH + gap;
            }
            else
            {
                if (rank == 0)
                {
                    targetY = 0.0;
                    targetScale = 1.0;
                    targetOpacity = 1.0;
                }
                else if (rank == 1)
                {
                    targetY = 9.0 * scale;
                    targetScale = 0.95;
                    targetOpacity = 0.76;
                }
                else if (rank == 2)
                {
                    targetY = 17.0 * scale;
                    targetScale = 0.90;
                    targetOpacity = 0.48;
                }
                else
                {
                    targetY = 22.0 * scale;
                    targetScale = 0.86;
                    targetOpacity = 0.0;
                }
            }

            if (!n.LayoutInitialized)
            {
                n.VisualOffsetY = targetY;
                n.VisualScale = targetScale;
                n.VisualOpacity = targetOpacity;
                n.LayoutInitialized = true;
            }
            else
            {
                if (Math.Abs(n.VisualOffsetY - targetY) > 0.15)
                {
                    n.VisualOffsetY += (targetY - n.VisualOffsetY) * damp;
                    active = true;
                }
                else n.VisualOffsetY = targetY;

                if (Math.Abs(n.VisualScale - targetScale) > 0.001)
                {
                    n.VisualScale += (targetScale - n.VisualScale) * damp;
                    active = true;
                }
                else n.VisualScale = targetScale;

                if (Math.Abs(n.VisualOpacity - targetOpacity) > 0.003)
                {
                    n.VisualOpacity += (targetOpacity - n.VisualOpacity) * damp;
                    active = true;
                }
                else n.VisualOpacity = targetOpacity;
            }
        }

        UpdateNotificationRects(_lastViewportW, _lastViewportH);
        return active;
    }

    private void UpdateNotificationRects(int viewportW, int viewportH)
    {
        if (_notifications.Count == 0)
        {
            _notiStackBounds = default;
            return;
        }

        float margin = (float)_tokens.Rem(1.0);
        float cardW = (float)_tokens.Rem(15.25);
        float cardH = (float)_tokens.Rem(3.1875);
        float anchorR = _notiAnchorRight > 0 ? Math.Min(_notiAnchorRight, viewportW) : viewportW;
        float anchorB = _notiAnchorBottom > 0 ? Math.Min(_notiAnchorBottom, viewportH) : viewportH;
        float baseLeft = anchorR - margin - cardW;
        float baseTop = anchorB - margin - cardH;

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;

        for (int i = 0; i < _notifications.Count; i++)
        {
            var n = _notifications[i];
            float sc = (float)n.VisualScale;
            float w = cardW * sc;
            float h = cardH * sc;
            float x = baseLeft + (cardW - w) * 0.5f;
            float y = baseTop - (float)n.VisualOffsetY + (cardH - h);
            n.CardRect = new RectangleF(x, y, w, h);

            if (!string.IsNullOrEmpty(n.ActionLabel))
            {
                float btnH = (float)_tokens.Rem(1.375) * sc;
                float btnW = (float)_tokens.Rem(Math.Max(2.6, n.ActionLabel.Length * 0.48 + 0.9)) * sc;
                float btnPadR = (float)_tokens.Rem(0.6875) * sc;
                n.ActionBtnRect = new RectangleF(
                    x + w - btnPadR - btnW,
                    y + (h - btnH) * 0.5f,
                    btnW,
                    btnH);
            }
            else
            {
                n.ActionBtnRect = default;
            }

            if (!n.Closing && n.VisualOpacity > 0.05)
            {
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x + w);
                maxY = Math.Max(maxY, y + h);
            }
        }

        if (minX < maxX && minY < maxY)
        {
            float pad = (float)_tokens.Rem(0.35);
            _notiStackBounds = new RectangleF(minX - pad, minY - pad, (maxX - minX) + pad * 2f, (maxY - minY) + pad * 2f);
        }
        else
        {
            _notiStackBounds = default;
        }
    }

    private bool HandleNotificationPointerMove(float x, float y, int viewportW, int viewportH)
    {
        if (_notifications.Count == 0) return false;
        UpdateNotificationRects(viewportW, viewportH);

        long now = _clock.ElapsedMilliseconds;
        var cfg = CurrentNotiSettings;
        bool depthMode = IsDepthStackMode(cfg);

        bool wasStackHovered = _notiStackHovered;
        bool overStack = _notiStackBounds.Width > 0 && _notiStackBounds.Contains(x, y);

        NotificationEntry? hitCard = null;
        NotificationEntry? hitAction = null;
        for (int i = _notifications.Count - 1; i >= 0; i--)
        {
            var n = _notifications[i];
            if (n.Closing || n.VisualOpacity < 0.05) continue;
            if (n.CardRect.Contains(x, y))
            {
                hitCard = n;
                if (n.ActionBtnRect.Width > 0 && n.ActionBtnRect.Contains(x, y))
                {
                    hitAction = n;
                }
                break;
            }
        }

        if (depthMode)
        {
            _notiStackHovered = overStack || hitCard != null;
            if (_notiStackHovered != wasStackHovered)
            {
                if (_notiStackHovered)
                {
                    foreach (var n in _notifications) PauseNotification(n, now);
                }
                else
                {
                    foreach (var n in _notifications) ResumeNotification(n, now);
                }
                MarkDirty();
            }
        }
        else
        {
            _notiStackHovered = false;
            foreach (var n in _notifications)
            {
                if (n == hitCard) PauseNotification(n, now);
                else ResumeNotification(n, now);
            }
        }

        if (_hoveredNoti != hitCard || _hoveredNotiAction != hitAction)
        {
            _hoveredNoti = hitCard;
            _hoveredNotiAction = hitAction;
            MarkDirty();
        }

        return hitCard != null;
    }

    private void HandleNotificationPointerLeave()
    {
        if (_notifications.Count == 0) return;
        long now = _clock.ElapsedMilliseconds;
        bool changed = _notiStackHovered || _hoveredNoti != null || _hoveredNotiAction != null;
        _notiStackHovered = false;
        _hoveredNoti = null;
        _hoveredNotiAction = null;
        foreach (var n in _notifications) ResumeNotification(n, now);
        if (changed) MarkDirty();
    }

    private bool HandleNotificationPointerDown(float x, float y, MouseButton button, int viewportW, int viewportH)
    {
        if (_notifications.Count == 0 || button != MouseButton.Left) return false;
        UpdateNotificationRects(viewportW, viewportH);

        long now = _clock.ElapsedMilliseconds;
        for (int i = _notifications.Count - 1; i >= 0; i--)
        {
            var n = _notifications[i];
            if (n.Closing || n.VisualOpacity < 0.05) continue;
            if (!n.CardRect.Contains(x, y)) continue;

            if (n.ActionBtnRect.Width > 0 && n.ActionBtnRect.Contains(x, y) && n.ActionCallback != null)
            {
                var cb = n.ActionCallback;
                BeginDismissNotification(n, now);
                cb();
                return true;
            }

            BeginDismissNotification(n, now);
            return true;
        }

        return false;
    }

    private void DrawNotifications(D2DRenderHost host)
    {
        if (_notifications.Count == 0) return;
        UpdateNotificationRects(host.Width, host.Height);

        var cfg = CurrentNotiSettings;
        long now = _clock.ElapsedMilliseconds;
        string motion = (cfg.Motion ?? "Curtain").ToLowerInvariant();
        string progStyle = (cfg.ProgressStyle ?? "Backdrop Fill").ToLowerInvariant();

        // Draw oldest first so newest (front-most) renders cleanly on top
        for (int i = 0; i < _notifications.Count; i++)
        {
            var n = _notifications[i];
            float enter = (float)Math.Clamp(n.EnterAnim.Value, 0.0, 1.15);
            float baseOpacity = (float)Math.Clamp(n.VisualOpacity * Math.Clamp(enter, 0f, 1f), 0.0, 1.0);
            if (baseOpacity <= 0.01f) continue;

            DrawSingleNotification(host, n, cfg, motion, progStyle, now, enter, baseOpacity);
        }
    }

    private void DrawSingleNotification(
        D2DRenderHost host,
        NotificationEntry n,
        NotificationSettings cfg,
        string motion,
        string progStyle,
        long now,
        float enter,
        float baseOpacity)
    {
        var dc = host.Context;
        var rect = n.CardRect;
        float sc = (float)n.VisualScale;
        float radius = (float)_tokens.Rem(0.3125) * sc;

        // Compute motion-specific geometry transform & curtain clip
        float dx = 0f, dy = 0f, mScale = 1f;
        float anchorX = rect.X + rect.Width * 0.5f;
        float anchorY = rect.Y + rect.Height * 0.5f;
        float bodyOffsetX = 0f;
        float bodyAlpha = 1f;
        RectangleF? curtainClip = null;

        float tClamped = Math.Clamp(enter, 0f, 1f);
        float inv = 1f - tClamped;

        switch (motion)
        {
            case "curtain":
            {
                if (!n.Closing)
                {
                    if (inv > 0.002f)
                    {
                        float clipLeft = rect.X + rect.Width * inv;
                        curtainClip = new RectangleF(clipLeft, rect.Y - 40f, Math.Max(0f, rect.Right - clipLeft) + 32f, rect.Height + 90f);
                    }
                    float bt = Math.Clamp((tClamped - 0.16f) / 0.84f, 0f, 1f);
                    bodyAlpha = bt;
                    bodyOffsetX = (float)_tokens.Rem(0.4375) * (1f - bt) * sc;
                }
                else
                {
                    float padL = 32f * tClamped;
                    float clipW = rect.Width * tClamped;
                    curtainClip = new RectangleF(rect.X - padL, rect.Y - 40f, Math.Max(0f, clipW) + padL, rect.Height + 90f);
                    float bt = Math.Clamp((tClamped - 0.35f) / 0.65f, 0f, 1f);
                    bodyAlpha = bt;
                    bodyOffsetX = -(float)_tokens.Rem(0.3125) * (1f - bt) * sc;
                }
                break;
            }
            case "rise":
            {
                dy = (float)_tokens.Rem(n.Closing ? 0.45 : 0.75) * inv * sc;
                mScale = 1f - 0.045f * inv;
                break;
            }
            case "elastic":
            {
                anchorX = rect.Right;
                anchorY = rect.Bottom;
                float rawInv = 1f - enter;
                dy = (float)_tokens.Rem(n.Closing ? 0.35 : 0.5) * Math.Max(0f, rawInv) * sc;
                mScale = 1f - (n.Closing ? 0.11f : 0.14f) * rawInv;
                bodyAlpha = Math.Clamp((tClamped - 0.12f) / 0.88f, 0f, 1f);
                break;
            }
            case "optical":
            {
                dy = n.Closing ? 0f : (float)_tokens.Rem(0.25) * inv * sc;
                mScale = 1f - 0.038f * inv;
                break;
            }
            default: // "slide"
            {
                dx = (float)_tokens.Rem(n.Closing ? 0.625 : 0.875) * inv * sc;
                mScale = 1f - 0.025f * inv;
                break;
            }
        }

        var prevTransform = dc.Transform;
        if (Math.Abs(dx) > 0.01f || Math.Abs(dy) > 0.01f || Math.Abs(mScale - 1f) > 0.0005f)
        {
            var m = Matrix3x2.CreateTranslation(-anchorX, -anchorY)
                  * Matrix3x2.CreateScale(mScale)
                  * Matrix3x2.CreateTranslation(anchorX + dx, anchorY + dy);
            dc.Transform = m * prevTransform;
        }

        bool pushedLayer = baseOpacity < 0.998f;
        if (pushedLayer)
        {
            dc.PushLayer(new LayerParameters1
            {
                ContentBounds = new RectangleF(rect.X - 60f, rect.Y - 60f, rect.Width + 120f, rect.Height + 120f),
                MaskTransform = Matrix3x2.Identity,
                Opacity = baseOpacity
            }, null!);
            host.PushBackdropOpacity(baseOpacity);
        }

        if (curtainClip.HasValue)
        {
            dc.PushAxisAlignedClip(curtainClip.Value, AntialiasMode.PerPrimitive);
        }

        // 1. Frosted surface (borderless; cursor proximity glow illuminates edge on approach)
        var borderColor = new Color4(0f, 0f, 0f, 0f);
        float grain = _registry.Appearance.GlassGrain ? (float)_registry.Appearance.GrainOpacity : 0f;
        host.DrawFrostedSurface(rect, radius, _tokens.PopoverBg, borderColor, grain, elevated: true, shadowIntensity: 1.65f);

        // Compute normalized progress (1.0 -> 0.0)
        double remainingMs = GetRemainingMs(n, now);
        float progress = (float)Math.Clamp(remainingMs / Math.Max(1.0, n.TotalMs), 0.0, 1.0);

        // Clip internal card elements cleanly to rounded card shape
        using var cardClipGeo = host.Factory.CreateRoundedRectangleGeometry(new RoundedRectangle(rect, radius, radius));
        dc.PushLayer(new LayerParameters1
        {
            ContentBounds = rect,
            GeometricMask = cardClipGeo,
            MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity,
            Opacity = 1f
        }, null!);

        // Compute proximity glow intensity (cursor distance to card within 145px scaled radius)
        float glowIntensity = 0f;
        if (cfg.ProximityGlow && _mouseX > -9000f && _mouseY > -9000f && !n.Closing)
        {
            float proxR = 145f * (float)_tokens.Scale;
            float clampedX = Math.Clamp(_mouseX, rect.X, rect.Right);
            float clampedY = Math.Clamp(_mouseY, rect.Y, rect.Bottom);
            float gx = _mouseX - clampedX;
            float gy = _mouseY - clampedY;
            float dist = MathF.Sqrt(gx * gx + gy * gy);
            if (dist < proxR)
            {
                glowIntensity = dist <= 0f ? 1f : MathF.Pow(1f - dist / proxR, 1.45f);
            }
        }

        // 2. Backdrop Fill progress with cyclic brightness breathing (1.9s ease-in-out)
        if (progStyle == "backdrop fill" && progress > 0.001f)
        {
            float fillW = rect.Width * progress;
            var fillRect = new RectangleF(rect.X, rect.Y, fillW, rect.Height);
            double phase = ((now - n.CreatedAtMs) % 1900L) / 1900.0;
            float breathe = (float)(0.32 + 0.68 * (0.5 - 0.5 * Math.Cos(phase * Math.PI * 2.0)));

            Color4 fillTint = GetNotiFillTint(n.Kind, breathe);
            Color4 edgeColor = GetNotiEdgeColor(n.Kind);
            dc.FillRectangle(fillRect, host.Brush(fillTint));
            if (fillW > 1f && fillW < rect.Width - 0.5f)
            {
                dc.DrawLine(
                    new Vector2(rect.X + fillW - 0.5f, rect.Y),
                    new Vector2(rect.X + fillW - 0.5f, rect.Bottom),
                    host.Brush(edgeColor),
                    1f);
            }
        }

        // 2b. Proximity Cursor Surface Glow (soft radial wash inside card)
        if (glowIntensity > 0.005f)
        {
            float bgR = (float)_tokens.Rem(12.0) * sc;
            Color4 gBase = GetNotiGlowBaseColor(n.Kind);
            float peakA = n.Kind == NotificationKind.Off ? 0.11f : (n.Kind == NotificationKind.Warn ? 0.20f : 0.17f);
            float midA = n.Kind == NotificationKind.Off ? 0.03f : (n.Kind == NotificationKind.Warn ? 0.06f : 0.05f);
            using var bgBrush = host.CreateRadialGradientBrush(
                new Vector2(_mouseX, _mouseY),
                bgR,
                bgR,
                (0f, new Color4(gBase.R, gBase.G, gBase.B, peakA * glowIntensity)),
                (0.45f, new Color4(gBase.R, gBase.G, gBase.B, midA * glowIntensity)),
                (0.72f, new Color4(gBase.R, gBase.G, gBase.B, 0f)));
            dc.FillRectangle(rect, bgBrush);
        }

        // 3. Left Rail progress (inset cleanly inside rounded corners)
        bool hasLeftRail = progStyle == "left rail";
        if (hasLeftRail)
        {
            float railX = rect.X + (float)_tokens.Rem(0.375) * sc;
            float railPadY = (float)_tokens.Rem(0.5625) * sc;
            float railH = Math.Max(4f, rect.Height - railPadY * 2f);
            var trackR = new RectangleF(railX, rect.Y + railPadY, 2f, railH);
            dc.FillRoundedRectangle(new RoundedRectangle(trackR, 1f, 1f), host.Brush(new Color4(1f, 1f, 1f, 0.09f)));

            float activeH = railH * progress;
            if (activeH > 0.5f)
            {
                var activeR = new RectangleF(railX, rect.Y + railPadY + (railH - activeH), 2f, activeH);
                dc.FillRoundedRectangle(new RoundedRectangle(activeR, 1f, 1f), host.Brush(GetNotiAccentColor(n.Kind)));
            }
        }

        // 4. Card body (icon + title + count/timer + description + optional action button)
        DrawNotificationContent(host, n, rect, sc, hasLeftRail, progStyle == "mono timer", remainingMs, bodyOffsetX, bodyAlpha, inverted: false, now);

        // 5. Wavefront Flash pixel-accurate color invert sweep (460ms)
        if (cfg.WavefrontFlash && now - n.WaveStartMs >= 0 && now - n.WaveStartMs < 460)
        {
            double wt = (now - n.WaveStartMs) / 460.0;
            double eased = CubicBezier.EaseOut.Eval(wt);
            float w1 = (float)Math.Clamp(eased / 0.42, 0.0, 1.0);
            float w2 = (float)Math.Clamp((eased - 0.42) / 0.58, 0.0, 1.0);
            float x1 = rect.X + rect.Width * w2;
            float x2 = rect.X + rect.Width * w1;
            if (x2 - x1 > 0.5f)
            {
                dc.PushAxisAlignedClip(new RectangleF(x1, rect.Y, x2 - x1, rect.Height), AntialiasMode.PerPrimitive);
                Color4 waveBg = n.Kind switch
                {
                    NotificationKind.Off => new Color4(0.82f, 0.85f, 0.89f, 0.92f),
                    NotificationKind.Warn => new Color4(0.886f, 0.722f, 0.420f, 1f),
                    _ => _tokens.Accent
                };
                dc.FillRectangle(rect, host.Brush(waveBg));
                DrawNotificationContent(host, n, rect, sc, hasLeftRail, progStyle == "mono timer", remainingMs, bodyOffsetX, 1f, inverted: true, now);
                dc.PopAxisAlignedClip();
            }
        }

        // 6. Bottom Bar progress
        if (progStyle == "bottom bar")
        {
            var barTrack = new RectangleF(rect.X, rect.Bottom - 2f, rect.Width, 2f);
            dc.FillRectangle(barTrack, host.Brush(new Color4(1f, 1f, 1f, 0.06f)));
            if (progress > 0.001f)
            {
                var barFill = new RectangleF(rect.X, rect.Bottom - 2f, rect.Width * progress, 2f);
                var c = GetNotiAccentColor(n.Kind);
                dc.FillRectangle(barFill, host.Brush(new Color4(c.R, c.G, c.B, 0.80f)));
            }
        }

        dc.PopLayer(); // card rounded clip

        // 7. Proximity Cursor 1px Rounded Border Glow (follows cursor along card perimeter)
        if (glowIntensity > 0.005f)
        {
            float edgeR = (float)_tokens.Rem(9.5) * sc;
            Color4 gBase = GetNotiGlowBaseColor(n.Kind);
            float peakA = n.Kind == NotificationKind.Off ? 0.52f : (n.Kind == NotificationKind.Warn ? 0.85f : 0.78f);
            float midA = n.Kind == NotificationKind.Off ? 0.14f : (n.Kind == NotificationKind.Warn ? 0.28f : 0.24f);
            var inset = new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, Math.Max(0f, rect.Width - 1f), Math.Max(0f, rect.Height - 1f));
            using var edgeBrush = host.CreateRadialGradientBrush(
                new Vector2(_mouseX, _mouseY),
                edgeR,
                edgeR,
                (0f, new Color4(gBase.R, gBase.G, gBase.B, peakA * glowIntensity)),
                (0.42f, new Color4(gBase.R, gBase.G, gBase.B, midA * glowIntensity)),
                (0.72f, new Color4(gBase.R, gBase.G, gBase.B, 0f)));
            dc.DrawRoundedRectangle(new RoundedRectangle(inset, radius, radius), edgeBrush, 1.15f);
        }

        if (curtainClip.HasValue)
        {
            dc.PopAxisAlignedClip();
        }
        if (pushedLayer)
        {
            host.PopBackdropOpacity();
            dc.PopLayer();
        }
        dc.Transform = prevTransform;
    }

    private void DrawNotificationContent(
        D2DRenderHost host,
        NotificationEntry n,
        RectangleF rect,
        float sc,
        bool hasLeftRail,
        bool showMonoTimer,
        double remainingMs,
        float offsetX,
        float alpha,
        bool inverted,
        long now)
    {
        if (alpha <= 0.01f) return;
        var dc = host.Context;

        float padL = (float)_tokens.Rem(hasLeftRail ? 0.9375 : 0.75) * sc;
        float padR = (float)_tokens.Rem(0.6875) * sc;
        float iconSize = (float)_tokens.Rem(1.5) * sc;
        float gap = (float)_tokens.Rem(0.5625) * sc;
        float iconRadius = (float)_tokens.Rem(0.1875) * sc;

        // Subtle icon pulse on Smart Coalesce
        float pulseScale = 1f;
        if (now - n.PulseStartMs >= 0 && now - n.PulseStartMs < 220)
        {
            float pt = (float)((now - n.PulseStartMs) / 220.0);
            pulseScale = 1f + 0.12f * (float)Math.Sin(pt * Math.PI);
        }

        float iconX = rect.X + padL + offsetX;
        float iconY = rect.Y + (rect.Height - iconSize) * 0.5f;
        float scaledIcon = iconSize * pulseScale;
        var iconRect = new RectangleF(
            iconX + (iconSize - scaledIcon) * 0.5f,
            iconY + (iconSize - scaledIcon) * 0.5f,
            scaledIcon,
            scaledIcon);

        Color4 inkDark = n.Kind == NotificationKind.On || n.Kind == NotificationKind.Trigger
            ? _tokens.AccentInk
            : new Color4(0.043f, 0.051f, 0.075f, 1f);

        Color4 iconBg;
        Color4 iconFg;
        if (inverted)
        {
            iconBg = new Color4(inkDark.R, inkDark.G, inkDark.B, 0.14f * alpha);
            iconFg = new Color4(inkDark.R, inkDark.G, inkDark.B, alpha);
        }
        else
        {
            var acc = GetNotiAccentColor(n.Kind);
            iconBg = n.Kind == NotificationKind.Off
                ? new Color4(1f, 1f, 1f, 0.06f * alpha)
                : new Color4(acc.R, acc.G, acc.B, 0.14f * alpha);
            iconFg = n.Kind == NotificationKind.Off
                ? new Color4(_tokens.TextMuted.R, _tokens.TextMuted.G, _tokens.TextMuted.B, _tokens.TextMuted.A * alpha)
                : new Color4(acc.R, acc.G, acc.B, alpha);
        }

        dc.FillRoundedRectangle(new RoundedRectangle(iconRect, iconRadius, iconRadius), host.Brush(iconBg));
        DrawNotificationIconGlyph(host, n.Kind, iconRect, iconFg);

        // Action button on right if present
        float contentRight = rect.Right - padR + offsetX;
        if (!string.IsNullOrEmpty(n.ActionLabel) && n.ActionBtnRect.Width > 0)
        {
            var btnR = new RectangleF(n.ActionBtnRect.X + offsetX, n.ActionBtnRect.Y, n.ActionBtnRect.Width, n.ActionBtnRect.Height);
            bool btnHov = _hoveredNotiAction == n;
            float btnRad = (float)_tokens.Rem(0.25) * sc;

            Color4 btnBg, btnBorder, btnText;
            if (inverted)
            {
                btnBg = new Color4(inkDark.R, inkDark.G, inkDark.B, 0.14f * alpha);
                btnBorder = new Color4(inkDark.R, inkDark.G, inkDark.B, 0.28f * alpha);
                btnText = new Color4(inkDark.R, inkDark.G, inkDark.B, alpha);
            }
            else if (btnHov)
            {
                var acc = GetNotiAccentColor(n.Kind);
                btnBg = new Color4(acc.R, acc.G, acc.B, 0.20f * alpha);
                btnBorder = new Color4(acc.R, acc.G, acc.B, 0.48f * alpha);
                btnText = new Color4(_tokens.TextPrimary.R, _tokens.TextPrimary.G, _tokens.TextPrimary.B, alpha);
            }
            else
            {
                btnBg = new Color4(1f, 1f, 1f, 0.07f * alpha);
                btnBorder = new Color4(1f, 1f, 1f, 0.16f * alpha);
                btnText = new Color4(_tokens.TextPrimary.R, _tokens.TextPrimary.G, _tokens.TextPrimary.B, alpha);
            }

            dc.FillRoundedRectangle(new RoundedRectangle(btnR, btnRad, btnRad), host.Brush(btnBg));

            var btnFmt = host.TextFormat(SansFont, (float)_tokens.Rem(0.625) * sc, FontWeight.Medium);
            btnFmt.TextAlignment = TextAlignment.Center;
            btnFmt.ParagraphAlignment = ParagraphAlignment.Center;
            dc.DrawText(n.ActionLabel, btnFmt, btnR, host.Brush(btnText));

            contentRight = btnR.X - (float)_tokens.Rem(0.5) * sc;
        }

        // Right meta badges on title row (Mono Timer + ×N Count pill)
        float textLeft = iconX + iconSize + gap;
        float titleRight = contentRight;
        float topLineY = rect.Y + rect.Height * 0.20f;
        float lineH = rect.Height * 0.32f;

        if (showMonoTimer)
        {
            string tStr = string.Create(CultureInfo.InvariantCulture, $"{remainingMs / 1000.0:0.0}s");
            float tw = (float)_tokens.Rem(1.85) * sc;
            var tr = new RectangleF(titleRight - tw, topLineY, tw, lineH);
            var tFmt = host.TextFormat(MonoFont, (float)_tokens.Rem(0.59375) * sc, FontWeight.Normal);
            tFmt.TextAlignment = TextAlignment.Trailing;
            tFmt.ParagraphAlignment = ParagraphAlignment.Center;
            Color4 tc = inverted
                ? new Color4(inkDark.R, inkDark.G, inkDark.B, 0.72f * alpha)
                : new Color4(_tokens.TextMuted.R, _tokens.TextMuted.G, _tokens.TextMuted.B, _tokens.TextMuted.A * alpha);
            dc.DrawText(tStr, tFmt, tr, host.Brush(tc));
            titleRight = tr.X - (float)_tokens.Rem(0.25) * sc;
        }

        if (n.Count >= 2)
        {
            string cStr = $"×{n.Count}";
            float cw = (float)_tokens.Rem(Math.Max(1.35, cStr.Length * 0.44 + 0.45)) * sc;
            float ch = (float)_tokens.Rem(0.95) * sc;
            var cr = new RectangleF(titleRight - cw, topLineY + (lineH - ch) * 0.5f, cw, ch);
            Color4 cBg, cFg;
            if (inverted)
            {
                cBg = new Color4(inkDark.R, inkDark.G, inkDark.B, 0.16f * alpha);
                cFg = new Color4(inkDark.R, inkDark.G, inkDark.B, alpha);
            }
            else if (n.Kind == NotificationKind.Off)
            {
                cBg = new Color4(1f, 1f, 1f, 0.09f * alpha);
                cFg = new Color4(_tokens.TextSecondary.R, _tokens.TextSecondary.G, _tokens.TextSecondary.B, alpha);
            }
            else
            {
                var acc = GetNotiAccentColor(n.Kind);
                cBg = new Color4(acc.R, acc.G, acc.B, 0.16f * alpha);
                cFg = new Color4(acc.R, acc.G, acc.B, alpha);
            }
            dc.FillRoundedRectangle(new RoundedRectangle(cr, ch * 0.5f, ch * 0.5f), host.Brush(cBg));
            var cFmt = host.TextFormat(MonoFont, (float)_tokens.Rem(0.58) * sc, FontWeight.Medium);
            cFmt.TextAlignment = TextAlignment.Center;
            cFmt.ParagraphAlignment = ParagraphAlignment.Center;
            dc.DrawText(cStr, cFmt, cr, host.Brush(cFg));
            titleRight = cr.X - (float)_tokens.Rem(0.28) * sc;
        }

        // Title
        float titleW = Math.Max(10f, titleRight - textLeft);
        var titleRect = new RectangleF(textLeft, topLineY, titleW, lineH);
        var titleFmt = host.TextFormat(SansFont, (float)_tokens.Rem(0.75) * sc, FontWeight.SemiBold);
        titleFmt.TextAlignment = TextAlignment.Leading;
        titleFmt.ParagraphAlignment = ParagraphAlignment.Center;
        titleFmt.WordWrapping = WordWrapping.NoWrap;
        Color4 titleColor = inverted
            ? new Color4(inkDark.R, inkDark.G, inkDark.B, alpha)
            : new Color4(_tokens.TextPrimary.R, _tokens.TextPrimary.G, _tokens.TextPrimary.B, _tokens.TextPrimary.A * alpha);
        dc.DrawText(n.Title, titleFmt, titleRect, host.Brush(titleColor), DrawTextOptions.Clip);

        // Subtitle / description
        float descW = Math.Max(10f, contentRight - textLeft);
        var descRect = new RectangleF(textLeft, rect.Y + rect.Height * 0.52f, descW, rect.Height * 0.30f);
        var descFmt = host.TextFormat(SansFont, (float)_tokens.Rem(0.65625) * sc, FontWeight.Normal);
        descFmt.TextAlignment = TextAlignment.Leading;
        descFmt.ParagraphAlignment = ParagraphAlignment.Center;
        descFmt.WordWrapping = WordWrapping.NoWrap;
        Color4 descColor = inverted
            ? new Color4(inkDark.R, inkDark.G, inkDark.B, 0.72f * alpha)
            : new Color4(_tokens.TextMuted.R, _tokens.TextMuted.G, _tokens.TextMuted.B, _tokens.TextMuted.A * alpha);
        dc.DrawText(n.Description, descFmt, descRect, host.Brush(descColor), DrawTextOptions.Clip);
    }

    private static void DrawNotificationIconGlyph(D2DRenderHost host, NotificationKind kind, RectangleF r, Color4 color)
    {
        var dc = host.Context;
        var brush = host.Brush(color);
        float cx = r.X + r.Width * 0.5f;
        float cy = r.Y + r.Height * 0.5f;
        float u = r.Width * 0.24f;
        float sw = Math.Max(1.3f, r.Width * 0.082f);

        switch (kind)
        {
            case NotificationKind.On:
                dc.DrawLine(new Vector2(cx - u * 0.95f, cy + u * 0.05f), new Vector2(cx - u * 0.18f, cy + u * 0.78f), brush, sw);
                dc.DrawLine(new Vector2(cx - u * 0.18f, cy + u * 0.78f), new Vector2(cx + u * 1.05f, cy - u * 0.72f), brush, sw);
                break;

            case NotificationKind.Off:
                dc.DrawLine(new Vector2(cx - u * 0.78f, cy - u * 0.78f), new Vector2(cx + u * 0.78f, cy + u * 0.78f), brush, sw);
                dc.DrawLine(new Vector2(cx + u * 0.78f, cy - u * 0.78f), new Vector2(cx - u * 0.78f, cy + u * 0.78f), brush, sw);
                break;

            case NotificationKind.Warn:
                dc.DrawLine(new Vector2(cx, cy - u * 0.92f), new Vector2(cx, cy + u * 0.22f), brush, sw);
                dc.FillEllipse(new Ellipse(new Vector2(cx, cy + u * 0.78f), sw * 0.58f, sw * 0.58f), brush);
                break;

            default: // Trigger lightning bolt
                dc.DrawLine(new Vector2(cx + u * 0.20f, cy - u * 1.05f), new Vector2(cx - u * 0.65f, cy + u * 0.08f), brush, sw);
                dc.DrawLine(new Vector2(cx - u * 0.65f, cy + u * 0.08f), new Vector2(cx + u * 0.65f, cy + u * 0.08f), brush, sw);
                dc.DrawLine(new Vector2(cx + u * 0.65f, cy + u * 0.08f), new Vector2(cx - u * 0.20f, cy + u * 1.05f), brush, sw);
                break;
        }
    }

    private Color4 GetNotiAccentColor(NotificationKind kind) => kind switch
    {
        NotificationKind.Off => new Color4(1f, 1f, 1f, 0.36f),
        NotificationKind.Warn => new Color4(0.886f, 0.722f, 0.420f, 1f),
        _ => _tokens.Accent
    };

    private Color4 GetNotiGlowBaseColor(NotificationKind kind) => kind switch
    {
        NotificationKind.Off => new Color4(1f, 1f, 1f, 1f),
        NotificationKind.Warn => new Color4(0.886f, 0.722f, 0.420f, 1f),
        _ => _tokens.Accent
    };

    private Color4 GetNotiFillTint(NotificationKind kind, float breathe) => kind switch
    {
        NotificationKind.Off => new Color4(1f, 1f, 1f, 0.12f * breathe),
        NotificationKind.Warn => new Color4(0.886f, 0.722f, 0.420f, 0.22f * breathe),
        _ => new Color4(_tokens.Accent.R, _tokens.Accent.G, _tokens.Accent.B, 0.18f * breathe)
    };

    private Color4 GetNotiEdgeColor(NotificationKind kind) => kind switch
    {
        NotificationKind.Off => new Color4(1f, 1f, 1f, 0.11f),
        NotificationKind.Warn => new Color4(0.886f, 0.722f, 0.420f, 0.24f),
        _ => new Color4(_tokens.Accent.R, _tokens.Accent.G, _tokens.Accent.B, 0.18f)
    };

    // Parameter snapshot helpers for Undo action buttons
    private static Dictionary<string, object?> CaptureParamSnapshot(IReadOnlyList<ParamDescriptor> list)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var p in list)
        {
            if (p.Kind == ParamKind.Group)
            {
                map[p.Id] = (p.Expanded, CaptureParamSnapshot(p.Children));
            }
            else if (p.Setting != null)
            {
                object? val = p.Setting.BoxedValue;
                if (val is List<string> ls) val = new List<string>(ls);
                else if (val is GradientValue g) val = new GradientValue(g.Angle, g.Stops.Select(s => new GradientStopValue(s.Position, s.Color)).ToList());
                map[p.Id] = val;
            }
        }
        return map;
    }

    private static void RestoreParamSnapshot(IReadOnlyList<ParamDescriptor> list, Dictionary<string, object?> snap)
    {
        foreach (var p in list)
        {
            if (!snap.TryGetValue(p.Id, out var val)) continue;
            if (p.Kind == ParamKind.Group && val is ValueTuple<bool, Dictionary<string, object?>> grp)
            {
                p.Expanded = grp.Item1;
                RestoreParamSnapshot(p.Children, grp.Item2);
            }
            else if (p.Setting != null && val != null)
            {
                p.Setting.SetBoxedValue(val, notify: true);
            }
        }
    }
}
