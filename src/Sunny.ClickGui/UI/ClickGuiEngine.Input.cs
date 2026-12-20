using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Sunny.ClickGui.Contracts;
using Sunny.ClickGui.Platform;
using Sunny.ClickGui.Rendering;
using Sunny.ClickGui.Runtime;

namespace Sunny.ClickGui.UI;

public sealed partial class ClickGuiEngine
{
    public void HandlePointerLeave()
    {
        _mouseX = -9999f;
        _mouseY = -9999f;
        long now = _clock.ElapsedMilliseconds;
        bool islandHot = _configOpen || _searchFocused || !string.IsNullOrEmpty(_searchQuery);
        _islandExpand.AnimateTo(islandHot ? 1.0 : 0.0, 210, CubicBezier.EaseInOut, now);
        foreach (var mod in _registry.AllModules)
        {
            GetModHoverAnim(mod).AnimateTo(0.0, 120, CubicBezier.EaseInOut, now);
        }
        HandleNotificationPointerLeave();
        MarkDirty();
    }

    public void HandlePointerMove(float x, float y, int viewportW, int viewportH)
    {
        bool pointerMoved = x != _mouseX || y != _mouseY;
        _mouseX = x;
        _mouseY = y;
        long now = _clock.ElapsedMilliseconds;
        bool overNoti = HandleNotificationPointerMove(x, y, viewportW, viewportH);

        if (IsHudEditorActive && HandleHudEditorPointerMove(x, y, viewportW, viewportH))
        {
            return;
        }

        bool islandHot = _islandLayout.Bounds.Contains(x, y) || _configOpen || _searchFocused || !string.IsNullOrEmpty(_searchQuery);
        _islandExpand.AnimateTo(islandHot ? 1.0 : 0.0, islandHot ? 260 : 210, islandHot ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);

        bool searchHot = _searchFocused || !string.IsNullOrEmpty(_searchQuery);
        _searchExpand.AnimateTo(searchHot ? 1.0 : 0.0, searchHot ? 260 : 210, searchHot ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);

        // Smooth per-module hover fade
        bool blockedByPopup = overNoti
                              || (!_keybindClosing && (_keybindTargetModule != null || _keybindTargetIsGui))
                              || (_overlay != null && !_overlayClosing && _overlay.Bounds.Contains(x, y))
                              || (_configOpen && _configLayout.Bounds.Contains(x, y));

        foreach (var pl in _panelLayouts)
        {
            bool inBody = !blockedByPopup && pl.BodyClipRect.Contains(x, y);
            foreach (var ml in pl.Modules)
            {
                bool hov = inBody && !ml.Module.Disabled && ml.RowRect.Contains(x, y);
                var hAnim = GetModHoverAnim(ml.Module);
                double target = hov ? 1.0 : 0.0;
                if (Math.Abs(hAnim.Target - target) > 0.001)
                {
                    hAnim.AnimateTo(target, hov ? 110 : 120, hov ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);
                }
            }
        }

        if (_dragOverlayScroll && _overlay != null && _overlay.ScrollMaxY > 0.5f)
        {
            float trackH = Math.Max(1f, _overlay.ScrollTrackRect.Height - _overlay.ScrollThumbRect.Height);
            double next = _dragOvScrollStartOffset + ((y - _dragOvScrollStartY) / trackH) * _overlay.ScrollMaxY;
            _overlay.ScrollTargetY = Math.Clamp(next, 0.0, _overlay.ScrollMaxY);
            _overlay.ScrollY = _overlay.ScrollTargetY;
            MarkDirty();
            return;
        }

        if (_dragScrollPanel != null)
        {
            float maxBodyH = Math.Max(_tokens.Rem(10), viewportH - _tokens.Rem(7.5));
            float trackH = Math.Max(20f, _dragScrollPanel.BodyClipRect.Height - _tokens.Rem(0.5));
            float thumbH = Math.Max(_tokens.Rem(1.5), _dragScrollPanel.ScrollThumbRect.Height);
            float maxTop = Math.Max(1f, trackH - thumbH);
            float maxScroll = Math.Max(0f, _dragScrollPanel.ContentHeight - maxBodyH);
            float dy = y - _dragScrollStartY;
            _dragScrollPanel.Category.ScrollOffset = Math.Clamp(_dragScrollStartOffset + (dy / maxTop) * maxScroll, 0, maxScroll);
            _scrollActiveUntilMs[_dragScrollPanel.Category] = now + 680;
            MarkDirty();
            return;
        }

        if (_dragPanel != null)
        {
            float dx = x - _dragStartMouseX;
            float dy = y - _dragStartMouseY;
            if (MathF.Abs(dx) > 4f || MathF.Abs(dy) > 4f) _dragMoved = true;
            if (_dragMoved)
            {
                _dragPanel.X = _dragStartPanelX + dx;
                _dragPanel.Y = _dragStartPanelY + dy;
                MarkDirty();
            }
            return;
        }

        if (_dragSlider != null)
        {
            ApplySliderDrag(_dragSlider, x);
            return;
        }

        if (_dragColorPart != 0 && _overlay != null && !_overlayClosing)
        {
            ApplyColorPickerDrag(_overlay, x, y);
            return;
        }

        // Windows can deliver WM_MOUSEMOVE again with unchanged coordinates.
        // Hover targets above are already normalized; do not queue a frame for a no-op move.
        if (pointerMoved) MarkDirty();
    }

    public void HandlePointerDown(float x, float y, MouseButton button, bool shiftHeld, int viewportW, int viewportH)
    {
        _mouseX = x;
        _mouseY = y;
        long now = _clock.ElapsedMilliseconds;
        RebuildLayout(viewportW, viewportH);

        // Keybind modal captures clicks: click outside cancels
        if (!_keybindClosing && (_keybindTargetModule != null || _keybindTargetIsGui))
        {
            float cardW = _tokens.Rem(12.25), cardH = _tokens.Rem(5.5);
            var card = new RectangleF((viewportW - cardW) * 0.5f, (viewportH - cardH) * 0.5f, cardW, cardH);
            if (!card.Contains(x, y)) CloseKeybindModal();
            return;
        }

        if (_editingTextParam != null || _editingColorHex)
        {
            CommitInlineEdit();
        }

        // 0. Bottom-right Notification Stack (click Undo/Unbind or dismiss card)
        if (HandleNotificationPointerDown(x, y, button, viewportW, viewportH))
        {
            return;
        }

        // 1. Active Secondary Overlay Popup
        if (_overlay != null && !_overlayClosing)
        {
            if (_overlay.Bounds.Contains(x, y))
            {
                if (button == MouseButton.Left) HandleOverlayClick(_overlay, x, y);
                return;
            }
            bool clickedSameAnchor = _overlay.AnchorRect.Contains(x, y);
            CloseOverlay();
            if (clickedSameAnchor) return;
        }

        // 2. Config Popover
        if (_configOpen)
        {
            if (_configLayout.Bounds.Contains(x, y))
            {
                if (button == MouseButton.Left) HandleConfigClick(x, y, shiftHeld);
                return;
            }
            if (!_islandLayout.ConfigBtn.Contains(x, y))
            {
                CloseConfigPopover();
            }
        }

        // 3. Top Navigation Bar & Bottom-Center Search Dock
        if (_islandLayout.Bounds.Contains(x, y) || (!IsHudEditorActive && _islandLayout.SearchRect.Contains(x, y)))
        {
            if (button == MouseButton.Left) HandleIslandClick(x, y, viewportW, viewportH);
            return;
        }

        if (IsHudEditorActive)
        {
            HandleHudEditorPointerDown(x, y, button, viewportW, viewportH);
            return;
        }

        _searchFocused = false;
        _profileSearchFocused = false;
        if (_profileRenamingId != null) CommitProfileRename();
        _searchExpand.AnimateTo(string.IsNullOrEmpty(_searchQuery) ? 0.0 : 1.0, 210, CubicBezier.EaseInOut, now);

        // 4. Category Panels (top-most first)
        for (int i = _panelLayouts.Count - 1; i >= 0; i--)
        {
            var pl = _panelLayouts[i];
            if (!GetPanelHitRect(pl).Contains(x, y)) continue;

            pl.Category.ZOrder = ++_zCounter;

            // Floating overlay scrollbar drag hit zone
            if (pl.HasOverflow && button == MouseButton.Left)
            {
                var hitThumb = RectangleF.Inflate(pl.ScrollThumbRect, _tokens.Rem(0.25), _tokens.Rem(0.2));
                if (hitThumb.Contains(x, y))
                {
                    _dragScrollPanel = pl;
                    _dragScrollStartY = y;
                    _dragScrollStartOffset = pl.Category.ScrollOffset;
                    _scrollActiveUntilMs[pl.Category] = now + 680;
                    MarkDirty();
                    return;
                }
            }

            if (OffsetPanelAnchor(pl, pl.HeaderRect).Contains(x, y) && button == MouseButton.Left)
            {
                _dragPanel = pl.Category;
                _dragStartMouseX = x;
                _dragStartMouseY = y;
                _dragStartPanelX = pl.Category.X;
                _dragStartPanelY = pl.Category.Y;
                _dragMoved = false;
                MarkDirty();
                return;
            }

            if (pl.BodyClipRect.Contains(x, y))
            {
                if (pl.Category.IsProfilePanel)
                {
                    HandleProfilePanelClick(pl, x, y, button);
                }
                else
                {
                    HandlePanelBodyClick(pl, x, y, button, shiftHeld);
                }
                return;
            }
        }
    }

    public void HandlePointerUp(float x, float y, MouseButton button)
    {
        HandleHudEditorPointerUp();

        if (_dragOverlayScroll)
        {
            _dragOverlayScroll = false;
            MarkDirty();
        }

        if (_dragScrollPanel != null)
        {
            _scrollActiveUntilMs[_dragScrollPanel.Category] = _clock.ElapsedMilliseconds + 680;
            _dragScrollPanel = null;
            MarkDirty();
        }

        if (_dragPanel != null)
        {
            if (!_dragMoved && button == MouseButton.Left)
            {
                _dragPanel.Collapsed = !_dragPanel.Collapsed;
                if (_dragPanel.Collapsed && _overlay != null && !_overlayClosing && _overlay.OwnerModule?.Category == _dragPanel.Title)
                {
                    CloseOverlay();
                }
                SaveSoon();
            }
            else if (_dragMoved)
            {
                SaveSoon();
            }
            _dragPanel = null;
            _dragMoved = false;
            MarkDirty();
        }

        if (_dragSlider != null)
        {
            _dragSlider = null;
            _dragSliderFine = false;
            SaveSoon();
            MarkDirty();
        }

        if (_dragColorPart != 0)
        {
            _dragColorPart = 0;
            SaveSoon();
            MarkDirty();
        }
    }

    public void HandleDoubleClick(float x, float y, MouseButton button, int viewportW, int viewportH)
    {
        if (button != MouseButton.Left) return;

        if (_configOpen && TryStartNumericOrInputEdit(_configLayout.Params, x, y)) return;
        for (int i = _panelLayouts.Count - 1; i >= 0; i--)
        {
            var pl = _panelLayouts[i];
            if (!GetPanelBodyHitRect(pl).Contains(x, y)) continue;
            foreach (var ml in pl.Modules)
            {
                if (ml.Module.Expanded && ml.WellClipRect.Contains(x, y) && TryStartNumericOrInputEdit(ml.Params, x, y)) return;
            }
        }

        // Never swallow rapid clicks on modules, headers, switches, or buttons — forward immediately to interrupt animations
        HandlePointerDown(x, y, button, shiftHeld: false, viewportW, viewportH);
    }

    public void HandleMouseWheel(float x, float y, int delta)
    {
        if (_overlay != null && !_overlayClosing && _overlay.Bounds.Contains(x, y))
        {
            if (_overlay.Kind == OverlayKind.Dropdown)
            {
                float step = _tokens.Rem(1.5625) + _tokens.Rem(0.1875);
                int count = GetFilteredOptions(_overlay).Count;
                float maxScroll = Math.Max(0f, (count - 7) * step);
                double deltaPx = (delta / 120.0) * step * 2.2;
                _overlay.ScrollTargetY = Math.Clamp(_overlay.ScrollTargetY - deltaPx, 0.0, maxScroll);
                MarkDirty();
            }
            else if (_overlay.Kind == OverlayKind.InputPicker)
            {
                float step = _tokens.Rem(1.90) + _tokens.Rem(0.14);
                float maxScroll = _overlay.ScrollMaxY > 0f ? _overlay.ScrollMaxY : Math.Max(0f, (GetFilteredPickerItems(_overlay).Count - 5) * step);
                double deltaPx = (delta / 120.0) * step * 1.8;
                _overlay.ScrollTargetY = Math.Clamp(_overlay.ScrollTargetY - deltaPx, 0.0, maxScroll);
                MarkDirty();
            }
            return;
        }

        float maxBodyH = Math.Max(_tokens.Rem(10), _lastViewportH - _tokens.Rem(7.5));
        for (int i = _panelLayouts.Count - 1; i >= 0; i--)
        {
            var pl = _panelLayouts[i];
            if (pl.Category.IsProfilePanel && HandleProfilePanelWheel(pl, x, y, delta)) return;
            if (!GetPanelBodyHitRect(pl).Contains(x, y) || !pl.HasOverflow) continue;

            float maxScroll = Math.Max(0f, pl.ContentHeight - maxBodyH);
            pl.Category.ScrollOffset = Math.Clamp(pl.Category.ScrollOffset - delta * 0.35, 0, maxScroll);
            _scrollActiveUntilMs[pl.Category] = _clock.ElapsedMilliseconds + 680;
            MarkDirty();
            return;
        }
    }

    public bool HandleKeyDown(int vk, bool ctrlHeld, int viewportW, int viewportH)
    {
        // Keybind recording modal
        if (!_keybindClosing && (_keybindTargetModule != null || _keybindTargetIsGui))
        {
            string? nextKey = vk == 0x1B ? null : HotkeyManager.FormatVirtualKey(vk);
            bool isGuiBind = _keybindTargetIsGui;
            var boundMod = _keybindTargetModule;
            if (isGuiBind)
            {
                _registry.Appearance.GuiKeybind = nextKey;
            }
            else if (boundMod != null)
            {
                boundMod.Keybind = nextKey;
            }
            _suppressGlobalHotkeyUntilMs = _clock.ElapsedMilliseconds + 260;
            CloseKeybindModal();
            if (!string.IsNullOrEmpty(nextKey))
            {
                if (!isGuiBind && !string.IsNullOrEmpty(_registry.Appearance.GuiKeybind) &&
                    string.Equals(_registry.Appearance.GuiKeybind, nextKey, StringComparison.OrdinalIgnoreCase))
                {
                    PushNotification(
                        "Keybind Conflict",
                        NotificationKind.Warn,
                        $"{nextKey} is also bound to ClickGUI",
                        key: $"conflict:{nextKey}",
                        actionLabel: "Unbind",
                        actionCallback: () =>
                        {
                            _registry.Appearance.GuiKeybind = null;
                            SaveSoon();
                            MarkDirty();
                            PushNotification("ClickGUI", NotificationKind.Off, "Unbound conflicting key", key: $"conflict:{nextKey}");
                        },
                        durationMsOverride: 4000.0);
                }
                else
                {
                    ModuleInstance? dup = null;
                    foreach (var m in _registry.AllModules)
                    {
                        if (!isGuiBind && m == boundMod) continue;
                        if (!string.IsNullOrEmpty(m.Keybind) && string.Equals(m.Keybind, nextKey, StringComparison.OrdinalIgnoreCase))
                        {
                            dup = m;
                            break;
                        }
                    }
                    if (dup != null)
                    {
                        var capturedDup = dup;
                        PushNotification(
                            "Keybind Conflict",
                            NotificationKind.Warn,
                            $"{nextKey} is also bound to {capturedDup.Name}",
                            key: $"conflict:{nextKey}",
                            actionLabel: "Unbind",
                            actionCallback: () =>
                            {
                                capturedDup.Keybind = null;
                                SaveSoon();
                                MarkDirty();
                                PushNotification(capturedDup.Name, NotificationKind.Off, "Unbound conflicting key", key: $"conflict:{nextKey}");
                            },
                            durationMsOverride: 4000.0);
                    }
                }
            }
            SaveSoon();
            return true;
        }

        // Ctrl+F focuses search bar & selects existing query
        if (ctrlHeld && vk == 0x46)
        {
            _searchFocused = true;
            _searchAllSelected = !string.IsNullOrEmpty(_searchQuery);
            _caretResetMs = _clock.ElapsedMilliseconds;
            long now = _clock.ElapsedMilliseconds;
            _islandExpand.AnimateTo(1.0, 260, CubicBezier.EaseOut, now);
            _searchExpand.AnimateTo(1.0, 260, CubicBezier.EaseOut, now);
            MarkDirty();
            return true;
        }

        if (_editingColorHex)
        {
            _caretResetMs = _clock.ElapsedMilliseconds;
            if (vk == 0x0D) { CommitInlineEdit(); return true; }
            if (vk == 0x1B) { _editingColorHex = false; MarkDirty(); return true; }
            if (vk == 0x09 && _overlay != null)
            {
                TryApplyLiveHexEdit();
                int count = string.Equals(_registry.Appearance.ColorFormat, "HEX", StringComparison.Ordinal) ? 2 : 4;
                _editingColorFieldIdx = (_editingColorFieldIdx + 1) % count;
                var vals = GetColorFieldStrings(GetActiveOverlayColor(_overlay));
                _editingBuffer = _editingColorFieldIdx < vals.Length ? vals[_editingColorFieldIdx].TrimEnd('%') : string.Empty;
                MarkDirty();
                return true;
            }
            if (vk == 0x08 && _editingBuffer.Length > 0)
            {
                _editingBuffer = _editingBuffer[..^1];
                TryApplyLiveHexEdit();
                MarkDirty();
            }
            return true;
        }

        if (_editingTextParam != null)
        {
            _caretResetMs = _clock.ElapsedMilliseconds;
            if (vk == 0x0D) { CommitInlineEdit(); return true; }
            if (vk == 0x1B) { _editingTextParam = null; MarkDirty(); return true; }
            if (ctrlHeld && vk == 0x56 && !_editingSliderNumeric)
            {
                string clip = NativeDialogs.ReadClipboardText().Replace("\r", "").Replace("\n", "");
                if (!string.IsNullOrEmpty(clip))
                {
                    _editingBuffer += clip;
                    _editingTextParam.Setting?.SetBoxedValue(_editingBuffer);
                    MarkDirty();
                }
                return true;
            }
            if (vk == 0x08 && _editingBuffer.Length > 0)
            {
                _editingBuffer = ctrlHeld ? string.Empty : _editingBuffer[..^1];
                if (!_editingSliderNumeric) _editingTextParam.Setting?.SetBoxedValue(_editingBuffer);
                MarkDirty();
            }
            return true;
        }

        if (_overlay != null && !_overlayClosing && _overlay.Kind == OverlayKind.Dropdown && IsLongDropdown(_overlay))
        {
            var filtered = GetFilteredOptions(_overlay);
            if (vk == 0x28 && filtered.Count > 0) // ArrowDown
            {
                _overlay.KeyboardFocusIdx = (_overlay.KeyboardFocusIdx + 1) % filtered.Count;
                EnsureDropdownIndexVisible(_overlay, _overlay.KeyboardFocusIdx);
                MarkDirty();
                return true;
            }
            if (vk == 0x26 && filtered.Count > 0) // ArrowUp
            {
                _overlay.KeyboardFocusIdx = (_overlay.KeyboardFocusIdx <= 0 ? filtered.Count - 1 : _overlay.KeyboardFocusIdx - 1);
                EnsureDropdownIndexVisible(_overlay, _overlay.KeyboardFocusIdx);
                MarkDirty();
                return true;
            }
            if (vk == 0x08 && _overlay.FilterQuery.Length > 0)
            {
                _overlay.FilterQuery = _overlay.FilterQuery[..^1];
                _overlay.ScrollTargetY = 0;
                _overlay.ScrollY = 0;
                _overlay.KeyboardFocusIdx = 0;
                MarkDirty();
                return true;
            }
            if (vk == 0x0D && filtered.Count > 0)
            {
                int pickIdx = _overlay.KeyboardFocusIdx >= 0 && _overlay.KeyboardFocusIdx < filtered.Count ? _overlay.KeyboardFocusIdx : 0;
                string picked = filtered[pickIdx];
                if (_overlay.Param.Kind == ParamKind.Multi)
                {
                    var cur = new List<string>(_overlay.Param.Setting?.BoxedValue as List<string> ?? new List<string>());
                    if (!cur.Remove(picked)) cur.Add(picked);
                    _overlay.Param.Setting?.SetBoxedValue(cur);
                }
                else
                {
                    _overlay.Param.Setting?.SetBoxedValue(picked);
                    CloseOverlayIfTargetHidden();
                    CloseOverlay();
                }
                SaveSoon();
                MarkDirty();
                return true;
            }
        }

        if (_overlay != null && !_overlayClosing && _overlay.Kind == OverlayKind.InputPicker)
        {
            var filtered = GetFilteredPickerItems(_overlay);
            if (vk == 0x28 && filtered.Count > 0)
            {
                _overlay.KeyboardFocusIdx = (_overlay.KeyboardFocusIdx + 1) % filtered.Count;
                EnsurePickerIndexVisible(_overlay, _overlay.KeyboardFocusIdx);
                MarkDirty();
                return true;
            }
            if (vk == 0x26 && filtered.Count > 0)
            {
                _overlay.KeyboardFocusIdx = (_overlay.KeyboardFocusIdx <= 0 ? filtered.Count - 1 : _overlay.KeyboardFocusIdx - 1);
                EnsurePickerIndexVisible(_overlay, _overlay.KeyboardFocusIdx);
                MarkDirty();
                return true;
            }
            if (vk == 0x08 && _overlay.FilterQuery.Length > 0)
            {
                _overlay.FilterQuery = _overlay.FilterQuery[..^1];
                _overlay.ScrollTargetY = 0;
                _overlay.ScrollY = 0;
                _overlay.KeyboardFocusIdx = 0;
                MarkDirty();
                return true;
            }
            if (vk == 0x0D)
            {
                if (_overlay.KeyboardFocusIdx >= 0 && _overlay.KeyboardFocusIdx < filtered.Count)
                {
                    _overlay.Param.Setting?.SetBoxedValue(filtered[_overlay.KeyboardFocusIdx].Value);
                }
                else if (!string.IsNullOrWhiteSpace(_overlay.FilterQuery))
                {
                    _overlay.Param.Setting?.SetBoxedValue(_overlay.FilterQuery.Trim());
                }
                CloseOverlay();
                SaveSoon();
                return true;
            }
        }

        if (HandleProfileKeyDown(vk)) return true;

        if (IsHudEditorActive && HandleHudEditorKeyDown(vk)) return true;

        if (_searchFocused)
        {
            _caretResetMs = _clock.ElapsedMilliseconds;
            if (ctrlHeld && vk == 0x41) // Ctrl+A select all
            {
                _searchAllSelected = !string.IsNullOrEmpty(_searchQuery);
                MarkDirty();
                return true;
            }
            if (ctrlHeld && vk == 0x56) // Ctrl+V paste from clipboard
            {
                string clip = NativeDialogs.ReadClipboardText();
                if (!string.IsNullOrEmpty(clip))
                {
                    if (_searchAllSelected) { _searchQuery = string.Empty; _searchAllSelected = false; }
                    _searchQuery += clip.Replace("\r", "").Replace("\n", " ");
                    MarkDirty();
                }
                return true;
            }
            if (vk == 0x08) // Backspace / Ctrl+Backspace
            {
                if (_searchAllSelected)
                {
                    _searchQuery = string.Empty;
                    _searchAllSelected = false;
                }
                else if (ctrlHeld && _searchQuery.Length > 0)
                {
                    string trimmed = _searchQuery.TrimEnd();
                    int sp = trimmed.LastIndexOf(' ');
                    _searchQuery = sp >= 0 ? trimmed[..(sp + 1)] : string.Empty;
                }
                else if (_searchQuery.Length > 0)
                {
                    _searchQuery = _searchQuery[..^1];
                }
                MarkDirty();
                return true;
            }
            if (vk == 0x0D) // Enter: toggle first matched module (and expand its category if collapsed)
            {
                if (!string.IsNullOrEmpty(_searchQuery))
                {
                    var match = _registry.Categories
                        .SelectMany(c => c.Modules.Select(m => (Cat: c, Mod: m)))
                        .FirstOrDefault(x => !x.Mod.Disabled && MatchesSearch(x.Mod));
                    if (match.Mod != null)
                    {
                        match.Cat.Collapsed = false;
                        match.Mod.Toggle(_registry.Context, 0.5f, 0.5f);
                        if (match.Mod.Kind == ModuleKind.Trigger)
                        {
                            _modTriggerStartMs[match.Mod] = _clock.ElapsedMilliseconds;
                            PushNotification(match.Mod.Name, NotificationKind.Trigger, "Triggered", key: $"mod:{match.Mod.Id}");
                        }
                        else
                        {
                            PushNotification(match.Mod.Name, match.Mod.Enabled ? NotificationKind.On : NotificationKind.Off, key: $"mod:{match.Mod.Id}");
                        }
                        SaveSoon();
                    }
                }
                _searchFocused = false;
                _searchAllSelected = false;
                MarkDirty();
                return true;
            }
        }

        // Esc priority chain: Overlay -> Config -> Clear Search -> Close GUI
        if (vk == 0x1B)
        {
            if (_overlay != null && !_overlayClosing) { CloseOverlay(); return true; }
            if (_configOpen) { CloseConfigPopover(); return true; }
            if (!string.IsNullOrEmpty(_searchQuery))
            {
                _searchQuery = string.Empty;
                _searchFocused = false;
                _searchExpand.AnimateTo(0.0, 200, CubicBezier.EaseInOut, _clock.ElapsedMilliseconds);
                MarkDirty();
                return true;
            }
            return false;
        }

        return false;
    }

    public void HandleCharTyped(char ch)
    {
        if (char.IsControl(ch)) return;

        if (_editingColorHex)
        {
            _caretResetMs = _clock.ElapsedMilliseconds;
            bool isHexInput = string.Equals(_registry.Appearance.ColorFormat, "HEX", StringComparison.Ordinal) && _editingColorFieldIdx == 0;
            if (isHexInput)
            {
                if (_editingBuffer.Length < 7 && (ch == '#' || Uri.IsHexDigit(ch)))
                {
                    _editingBuffer += char.ToUpperInvariant(ch);
                    TryApplyLiveHexEdit();
                    MarkDirty();
                }
            }
            else if (_editingBuffer.Length < 4 && (char.IsDigit(ch) || ch == '%'))
            {
                _editingBuffer += ch;
                TryApplyLiveHexEdit();
                MarkDirty();
            }
            return;
        }

        if (_editingTextParam != null)
        {
            if (_editingSliderNumeric && !char.IsDigit(ch) && ch != '.' && ch != '-') return;
            _editingBuffer += ch;
            if (!_editingSliderNumeric) _editingTextParam.Setting?.SetBoxedValue(_editingBuffer);
            MarkDirty();
            return;
        }

        if (_overlay != null && !_overlayClosing &&
            ((_overlay.Kind == OverlayKind.Dropdown && IsLongDropdown(_overlay)) || _overlay.Kind == OverlayKind.InputPicker))
        {
            _caretResetMs = _clock.ElapsedMilliseconds;
            _overlay.FilterQuery += ch;
            _overlay.ScrollTargetY = 0;
            _overlay.ScrollY = 0;
            _overlay.KeyboardFocusIdx = 0;
            MarkDirty();
            return;
        }

        if (_searchFocused)
        {
            _caretResetMs = _clock.ElapsedMilliseconds;
            if (_searchAllSelected)
            {
                _searchQuery = string.Empty;
                _searchAllSelected = false;
            }
            _searchQuery += ch;
            MarkDirty();
            return;
        }

        HandleProfileCharTyped(ch);
    }

    public bool HandleGlobalHotkey(string keyLabel)
    {
        if (IsRecordingKeybind) return false;
        if (_isOpen && (_searchFocused || _editingTextParam != null || _editingColorHex)) return false;

        bool any = false;
        foreach (var mod in _registry.AllModules)
        {
            if (!mod.Disabled && !string.IsNullOrEmpty(mod.Keybind) &&
                string.Equals(mod.Keybind, keyLabel, StringComparison.OrdinalIgnoreCase))
            {
                if (mod.Toggle(_registry.Context, 0.5f, 0.5f))
                {
                    if (mod.Kind == ModuleKind.Trigger)
                    {
                        _modTriggerStartMs[mod] = _clock.ElapsedMilliseconds;
                        PushNotification(mod.Name, NotificationKind.Trigger, "Triggered", key: $"mod:{mod.Id}");
                    }
                    else
                    {
                        PushNotification(mod.Name, mod.Enabled ? NotificationKind.On : NotificationKind.Off, key: $"mod:{mod.Id}");
                    }
                    any = true;
                }
            }
        }
        if (any)
        {
            SaveSoon();
            MarkDirty();
        }
        return any;
    }

    private void HandleIslandClick(float x, float y, int viewportW, int viewportH)
    {
        long now = _clock.ElapsedMilliseconds;
        if (_islandLayout.ClickGuiBtn.Contains(x, y))
        {
            SetActiveView(0);
            return;
        }

        if (_islandLayout.HudEditorTab.Contains(x, y))
        {
            SetActiveView(1);
            return;
        }

        if (_islandLayout.ConfigBtn.Contains(x, y))
        {
            if (_configOpen) CloseConfigPopover();
            else
            {
                CloseOverlay();
                _configOpen = true;
                _configFade.AnimateTo(1.0, 200, CubicBezier.EaseOut, now);
                MarkDirty();
            }
            return;
        }

        if (_islandLayout.ResetBtn.Contains(x, y))
        {
            var prevLayout = _registry.Categories.Select(c => (Cat: c, c.X, c.Y, c.Collapsed, c.ZOrder)).ToList();
            ComputeDefaultPanelPositions(viewportW, viewportH);
            SaveSoon();
            PushNotification(
                "Layout",
                NotificationKind.Trigger,
                "Panel positions restored",
                key: "reset:layout",
                actionLabel: "Undo",
                actionCallback: () =>
                {
                    foreach (var item in prevLayout)
                    {
                        item.Cat.X = item.X;
                        item.Cat.Y = item.Y;
                        item.Cat.Collapsed = item.Collapsed;
                        item.Cat.ZOrder = item.ZOrder;
                    }
                    SaveSoon();
                    MarkDirty();
                    PushNotification("Layout", NotificationKind.On, "Previous positions restored", key: "reset:layout");
                },
                durationMsOverride: 3600.0);
            return;
        }

        if (_islandLayout.SearchRect.Contains(x, y))
        {
            _caretResetMs = now;
            if (!string.IsNullOrEmpty(_searchQuery) && _islandLayout.SearchClearRect.Contains(x, y))
            {
                _searchQuery = string.Empty;
                _searchAllSelected = false;
                _searchFocused = true;
                _searchExpand.AnimateTo(1.0, 260, CubicBezier.EaseOut, now);
                MarkDirty();
                return;
            }
            _searchFocused = true;
            _searchAllSelected = false;
            _searchExpand.AnimateTo(1.0, 260, CubicBezier.EaseOut, now);
            MarkDirty();
        }
    }

    private void HandleConfigClick(float x, float y, bool shiftHeld)
    {
        if (_configLayout.KeybindPillRect.Contains(x, y))
        {
            CloseOverlay();
            OpenKeybindModalForGui();
            return;
        }
        if (_configLayout.ResetBtnRect.Contains(x, y))
        {
            var prevColor = _registry.Appearance.StyleColor;
            double prevScale = _registry.Appearance.UiScale;
            double prevBlur = _registry.Appearance.PanelBlur;
            bool prevGrain = _registry.Appearance.GlassGrain;
            double prevGrainOp = _registry.Appearance.GrainOpacity;
            string? prevKey = _registry.Appearance.GuiKeybind;

            CloseOverlay();
            _registry.Appearance.ResetDefaults();
            SyncConfigSchemaFromAppearance();
            SaveSoon();
            PushNotification(
                "Appearance",
                NotificationKind.Trigger,
                "Restored default theme & scale",
                key: "reset:appearance",
                actionLabel: "Undo",
                actionCallback: () =>
                {
                    _registry.Appearance.StyleColor = prevColor;
                    _registry.Appearance.UiScale = prevScale;
                    _registry.Appearance.PanelBlur = prevBlur;
                    _registry.Appearance.GlassGrain = prevGrain;
                    _registry.Appearance.GrainOpacity = prevGrainOp;
                    _registry.Appearance.GuiKeybind = prevKey;
                    SyncConfigSchemaFromAppearance();
                    SaveSoon();
                    MarkDirty();
                    PushNotification("Appearance", NotificationKind.On, "Previous theme restored", key: "reset:appearance");
                },
                durationMsOverride: 3600.0);
            return;
        }
        HandleParamListClick(_configLayout.Params, x, y, shiftHeld);
    }

    private void HandlePanelBodyClick(PanelLayout pl, float x, float y, MouseButton button, bool shiftHeld)
    {
        foreach (var ml in pl.Modules)
        {
            if (ml.RowRect.Contains(x, y))
            {
                if (ml.Module.Disabled) return;
                if (button == MouseButton.Left)
                {
                    float rx = Math.Clamp((x - ml.RowRect.X) / Math.Max(1f, ml.RowRect.Width), 0f, 1f);
                    float ry = Math.Clamp((y - ml.RowRect.Y) / Math.Max(1f, ml.RowRect.Height), 0f, 1f);
                    ml.Module.Toggle(_registry.Context, rx, ry);
                    if (ml.Module.Kind == ModuleKind.Trigger)
                    {
                        _modTriggerStartMs[ml.Module] = _clock.ElapsedMilliseconds;
                        PushNotification(ml.Module.Name, NotificationKind.Trigger, "Triggered", key: $"mod:{ml.Module.Id}");
                    }
                    else
                    {
                        PushNotification(ml.Module.Name, ml.Module.Enabled ? NotificationKind.On : NotificationKind.Off, key: $"mod:{ml.Module.Id}");
                    }
                    SaveSoon();
                    MarkDirty();
                }
                // A Radio group is a single choice: its rows never own a parameter drawer.
                else if (button == MouseButton.Right && ml.Module.Kind != ModuleKind.Radio)
                {
                    ml.Module.Expanded = !ml.Module.Expanded;
                    if (!ml.Module.Expanded && _overlay != null && !_overlayClosing && _overlay.OwnerModule == ml.Module) CloseOverlay();
                    SaveSoon();
                    MarkDirty();
                }
                return;
            }

            // Closing drawer immediately yields clicks so user can interrupt / click rows below
            if (ml.Module.Expanded && ml.WellClipRect.Height > 0.5f && ml.WellClipRect.Contains(x, y) && button == MouseButton.Left)
            {
                if (ml.KeybindPillRect.Contains(x, y))
                {
                    CloseOverlay();
                    OpenKeybindModalForModule(ml.Module);
                    return;
                }
                if (ml.ResetBtnRect.Contains(x, y))
                {
                    if (_overlay?.OwnerModule == ml.Module) CloseOverlay();
                    var prevSnap = CaptureParamSnapshot(ml.Module.Module.Parameters);
                    var capturedMod = ml.Module;
                    ml.Module.ResetParameters(_registry.Context);
                    SaveSoon();
                    MarkDirty();
                    PushNotification(
                        capturedMod.Name,
                        NotificationKind.Trigger,
                        "Settings reset to default",
                        key: $"reset:{capturedMod.Id}",
                        actionLabel: prevSnap.Count > 0 ? "Undo" : null,
                        actionCallback: prevSnap.Count > 0
                            ? () =>
                            {
                                RestoreParamSnapshot(capturedMod.Module.Parameters, prevSnap);
                                SaveSoon();
                                MarkDirty();
                                PushNotification(capturedMod.Name, NotificationKind.On, "Previous settings restored", key: $"reset:{capturedMod.Id}");
                            }
                            : null,
                        durationMsOverride: 3600.0);
                    return;
                }
                if (HandleParamListClick(ml.Params, x, y, shiftHeld)) return;
            }
        }
    }

    private bool HandleParamListClick(List<ParamLayout> list, float x, float y, bool shiftHeld)
    {
        foreach (var pl in list)
        {
            var p = pl.Param;
            if (!p.IsVisible()) continue;

            if (p.Kind == ParamKind.Group)
            {
                if (pl.GroupHeaderRect.Contains(x, y))
                {
                    p.Expanded = !p.Expanded;
                    if (!p.Expanded && _overlay != null && !_overlayClosing && GroupContainsParam(p, _overlay.Param)) CloseOverlay();
                    SaveSoon();
                    MarkDirty();
                    return true;
                }
                if (p.Expanded && HandleParamListClick(pl.Children, x, y, shiftHeld)) return true;
                continue;
            }

            if (p.Kind == ParamKind.Input && p.InputMode != InputMode.Text && pl.EditBtnRect.Contains(x, y))
            {
                CloseOverlay();
                _editingTextParam = p;
                _editingSliderNumeric = false;
                _editingBuffer = p.Setting?.BoxedValue as string ?? string.Empty;
                _caretResetMs = _clock.ElapsedMilliseconds;
                MarkDirty();
                return true;
            }

            if (!pl.InteractiveRect.Contains(x, y)) continue;

            if (p.Kind == ParamKind.Bool)
            {
                bool cur = p.Setting?.BoxedValue is bool b && b;
                p.Setting?.SetBoxedValue(!cur);
                CloseOverlayIfTargetHidden();
                SaveSoon();
                MarkDirty();
                return true;
            }

            if (p.Kind == ParamKind.Float)
            {
                _dragSlider = pl;
                _dragSliderFine = shiftHeld;
                _dragSliderLastX = x;
                if (!shiftHeld) ApplySliderDrag(pl, x);
                MarkDirty();
                return true;
            }

            if (p.Kind is ParamKind.Enum or ParamKind.Multi)
            {
                OpenOverlay(OverlayKind.Dropdown, pl);
                return true;
            }

            if (p.Kind == ParamKind.Color)
            {
                OpenOverlay(OverlayKind.ColorPicker, pl);
                return true;
            }

            if (p.Kind == ParamKind.Gradient)
            {
                OpenOverlay(OverlayKind.GradientPicker, pl);
                return true;
            }

            if (p.Kind == ParamKind.Input)
            {
                if (p.InputMode == InputMode.Text)
                {
                    _editingTextParam = p;
                    _editingSliderNumeric = false;
                    _editingBuffer = p.Setting?.BoxedValue as string ?? string.Empty;
                    MarkDirty();
                }
                else
                {
                    OpenOverlay(OverlayKind.InputPicker, pl);
                }
                return true;
            }
        }
        return false;
    }

    private void ApplySliderDrag(ParamLayout pl, float x)
    {
        var p = pl.Param;
        float thumbR = _tokens.Rem(0.3125);
        float railX = pl.InteractiveRect.X + thumbR;
        float railW = Math.Max(4f, pl.InteractiveRect.Width - thumbR * 2f);

        if (_dragSliderFine)
        {
            double cur = p.Setting?.BoxedValue is double d ? d : p.Min;
            double delta = ((x - _dragSliderLastX) / railW) * (p.Max - p.Min) * 0.1;
            _dragSliderLastX = x;
            p.Setting?.SetBoxedValue(cur + delta);
        }
        else
        {
            double ratio = Math.Clamp((x - railX) / railW, 0.0, 1.0);
            p.Setting?.SetBoxedValue(p.Min + ratio * (p.Max - p.Min));
        }
        MarkDirty();
    }

    private void HandleOverlayClick(OverlayPopupState ov, float x, float y)
    {
        if (ov.Kind == OverlayKind.Dropdown)
        {
            float pad = _tokens.Rem(0.3125);
            float cy = ov.Bounds.Y + pad;
            bool isLong = IsLongDropdown(ov);
            bool isMulti = ov.Param.Kind == ParamKind.Multi;
            var items = GetFilteredOptions(ov);

            if (isLong) cy += _tokens.Rem(1.8);
            if (isLong && isMulti)
            {
                var allRect = new RectangleF(ov.Bounds.X + pad, cy, ov.Bounds.Width - pad * 2f, _tokens.Rem(1.35));
                if (allRect.Contains(x, y))
                {
                    var cur = new List<string>(ov.Param.Setting?.BoxedValue as List<string> ?? new List<string>());
                    bool allSel = items.Count > 0 && items.All(o => cur.Contains(o));
                    if (allSel) cur.RemoveAll(o => items.Contains(o));
                    else foreach (var o in items) if (!cur.Contains(o)) cur.Add(o);
                    ov.Param.Setting?.SetBoxedValue(cur);
                    SaveSoon();
                    MarkDirty();
                    return;
                }
                cy += _tokens.Rem(1.55);
            }

            if (ov.ScrollMaxY > 0.5f && ov.ScrollTrackRect.Contains(x, y))
            {
                if (!ov.ScrollThumbRect.Contains(x, y))
                {
                    float frac = Math.Clamp((y - ov.ScrollTrackRect.Y - ov.ScrollThumbRect.Height * 0.5f) / Math.Max(1f, ov.ScrollTrackRect.Height - ov.ScrollThumbRect.Height), 0f, 1f);
                    ov.ScrollTargetY = frac * ov.ScrollMaxY;
                    ov.ScrollY = ov.ScrollTargetY;
                }
                _dragOverlayScroll = true;
                _dragOvScrollStartY = y;
                _dragOvScrollStartOffset = ov.ScrollY;
                MarkDirty();
                return;
            }

            float rowH = _tokens.Rem(1.5625);
            float gap = _tokens.Rem(0.1875);
            float step = rowH + gap;
            int maxVis = Math.Min(7, items.Count);
            float listH = maxVis * rowH + Math.Max(0, maxVis - 1) * gap;
            if (y >= cy && y <= cy + listH)
            {
                int realIdx = (int)MathF.Floor((y - cy + (float)ov.ScrollY) / step);
                if (realIdx >= 0 && realIdx < items.Count)
                {
                    string picked = items[realIdx];
                    if (isMulti)
                    {
                        var cur = new List<string>(ov.Param.Setting?.BoxedValue as List<string> ?? new List<string>());
                        if (!cur.Remove(picked)) cur.Add(picked);
                        ov.Param.Setting?.SetBoxedValue(cur);
                        SaveSoon();
                        MarkDirty();
                    }
                    else
                    {
                        ov.Param.Setting?.SetBoxedValue(picked);
                        CloseOverlayIfTargetHidden();
                        CloseOverlay();
                        SaveSoon();
                    }
                }
            }
            return;
        }

        if (ov.Kind is OverlayKind.ColorPicker or OverlayKind.GradientPicker)
        {
            HandleColorOrGradientOverlayClick(ov, x, y);
            return;
        }

        if (ov.Kind == OverlayKind.InputPicker)
        {
            float pad = _tokens.Rem(0.45);
            float w = ov.Bounds.Width - pad * 2f;
            float actionW = _tokens.Rem(3.6);
            var actionR = new RectangleF(ov.Bounds.X + pad + (w - actionW), ov.Bounds.Y + pad, actionW, _tokens.Rem(1.45));
            if (actionR.Contains(x, y))
            {
                if (ov.Param.InputMode == InputMode.Process)
                {
                    _processCacheTimeMs = 0;
                    ov.PickerItems = BuildInputPickerItems(InputMode.Process);
                    ov.ScrollTargetY = 0;
                    ov.ScrollY = 0;
                    MarkDirty();
                }
                else
                {
                    string? picked = ov.Param.InputMode == InputMode.Folder
                        ? NativeDialogs.BrowseFolder(_ownerHwnd)
                        : NativeDialogs.BrowseFile(_ownerHwnd, ov.Param.Setting?.BoxedValue as string);
                    if (!string.IsNullOrEmpty(picked))
                    {
                        ov.Param.Setting?.SetBoxedValue(picked);
                        CloseOverlay();
                        SaveSoon();
                    }
                }
                return;
            }

            // Bottom Copy / Clear footer
            float footY = ov.Bounds.Bottom - pad - _tokens.Rem(1.30);
            float btnW = (w - _tokens.Rem(0.35)) * 0.5f;
            var copyR = new RectangleF(ov.Bounds.X + pad, footY, btnW, _tokens.Rem(1.30));
            var clearR = new RectangleF(ov.Bounds.X + pad + btnW + _tokens.Rem(0.35), footY, btnW, _tokens.Rem(1.30));
            if (copyR.Contains(x, y))
            {
                string cur = ov.Param.Setting?.BoxedValue as string ?? string.Empty;
                if (!string.IsNullOrEmpty(cur)) NativeDialogs.WriteClipboardText(cur);
                return;
            }
            if (clearR.Contains(x, y))
            {
                ov.Param.Setting?.SetBoxedValue(string.Empty);
                CloseOverlay();
                SaveSoon();
                return;
            }

            if (ov.ScrollMaxY > 0.5f && ov.ScrollTrackRect.Contains(x, y))
            {
                if (!ov.ScrollThumbRect.Contains(x, y))
                {
                    float frac = Math.Clamp((y - ov.ScrollTrackRect.Y - ov.ScrollThumbRect.Height * 0.5f) / Math.Max(1f, ov.ScrollTrackRect.Height - ov.ScrollThumbRect.Height), 0f, 1f);
                    ov.ScrollTargetY = frac * ov.ScrollMaxY;
                    ov.ScrollY = ov.ScrollTargetY;
                }
                _dragOverlayScroll = true;
                _dragOvScrollStartY = y;
                _dragOvScrollStartOffset = ov.ScrollY;
                MarkDirty();
                return;
            }

            float cy = ov.Bounds.Y + pad + _tokens.Rem(1.80);
            float rowStep = _tokens.Rem(1.90) + _tokens.Rem(0.14);
            var items = GetFilteredPickerItems(ov);
            if (y >= cy && y < footY - _tokens.Rem(0.26))
            {
                int realIdx = (int)MathF.Floor((y - cy + (float)ov.ScrollY) / rowStep);
                if (realIdx >= 0 && realIdx < items.Count)
                {
                    ov.Param.Setting?.SetBoxedValue(items[realIdx].Value);
                    CloseOverlay();
                    SaveSoon();
                }
            }
        }
    }

    private void HandleColorOrGradientOverlayClick(OverlayPopupState ov, float x, float y)
    {
        var lay = ComputeColorPickerLayout(ov);

        if (ov.Kind == OverlayKind.GradientPicker)
        {
            var g = (ov.Param.Setting?.BoxedValue as GradientValue)?.Clone() ?? new GradientValue();

            if (lay.AngleBtn.Contains(x, y))
            {
                int[] angles = { 0, 45, 90, 135, 180 };
                int nextIdx = (Array.IndexOf(angles, g.Angle) + 1) % angles.Length;
                g.Angle = angles[nextIdx];
                ov.Param.Setting?.SetBoxedValue(g);
                SaveSoon();
                MarkDirty();
                return;
            }
            if (lay.AddBtn.Contains(x, y) && g.Stops.Count < 5)
            {
                g.Stops.Add(ColorMath.CreateInterpolatedStop(g.Stops));
                ov.ActiveGradientStop = g.Stops.Count - 1;
                ov.Param.Setting?.SetBoxedValue(g);
                SaveSoon();
                MarkDirty();
                return;
            }
            if (lay.DelBtn.Contains(x, y) && g.Stops.Count > 2)
            {
                g.Stops.RemoveAt(Math.Clamp(ov.ActiveGradientStop, 0, g.Stops.Count - 1));
                ov.ActiveGradientStop = Math.Clamp(ov.ActiveGradientStop, 0, g.Stops.Count - 1);
                ov.Param.Setting?.SetBoxedValue(g);
                SaveSoon();
                MarkDirty();
                return;
            }

            // Hit-test square stop pins below bar first (so dragging pins never accidentally inserts)
            for (int i = g.Stops.Count - 1; i >= 0; i--)
            {
                float cx = lay.GradBarRect.X + lay.GradBarRect.Width * (float)(g.Stops[i].Position / 100.0);
                var pinHit = new RectangleF(cx - lay.PinSize * 0.7f, lay.PinTopY - 2f, lay.PinSize * 1.4f, lay.PinSize + 4f);
                if (pinHit.Contains(x, y))
                {
                    ov.ActiveGradientStop = i;
                    _dragColorPart = 4;
                    MarkDirty();
                    return;
                }
            }

            // Click on gradient bar -> add interpolated stop at click position
            if (lay.GradBarRect.Contains(x, y) && g.Stops.Count < 5)
            {
                double clickPos = Math.Round(Math.Clamp((x - lay.GradBarRect.X) / lay.GradBarRect.Width * 100.0, 0.0, 100.0));
                if (g.Stops.Any(s => Math.Abs(s.Position - clickPos) < 3.0))
                {
                    clickPos = Math.Clamp(clickPos + 5.0, 3.0, 97.0);
                }
                var colAt = ColorMath.SampleGradient(g.Stops, clickPos);
                g.Stops.Add(new GradientStopValue(clickPos, colAt));
                ov.ActiveGradientStop = g.Stops.Count - 1;
                ov.Param.Setting?.SetBoxedValue(g);
                _dragColorPart = 4;
                SaveSoon();
                MarkDirty();
                return;
            }
        }

        if (lay.SvRect.Contains(x, y)) { _dragColorPart = 1; ApplyColorPickerDrag(ov, x, y); return; }
        if (lay.HueRect.Contains(x, y)) { _dragColorPart = 2; ApplyColorPickerDrag(ov, x, y); return; }
        if (lay.AlphaRect.Contains(x, y)) { _dragColorPart = 3; ApplyColorPickerDrag(ov, x, y); return; }

        if (lay.FormatBtn.Contains(x, y))
        {
            _editingColorHex = false;
            int next = (Array.IndexOf(ColorMath.ColorFormats, _registry.Appearance.ColorFormat) + 1) % ColorMath.ColorFormats.Length;
            _registry.Appearance.ColorFormat = ColorMath.ColorFormats[next];
            SaveSoon();
            MarkDirty();
            return;
        }

        for (int i = 0; i < lay.FieldRects.Length; i++)
        {
            if (lay.FieldRects[i].Contains(x, y))
            {
                _editingColorHex = true;
                _editingColorFieldIdx = i;
                _caretResetMs = _clock.ElapsedMilliseconds;
                var vals = GetColorFieldStrings(GetActiveOverlayColor(ov));
                _editingBuffer = i < vals.Length ? vals[i].TrimEnd('%') : string.Empty;
                MarkDirty();
                return;
            }
        }

        var preR = lay.PresetsRowRect;
        float preGap = _tokens.Rem(0.3125);
        if (ov.Kind == OverlayKind.ColorPicker)
        {
            float itemW = (preR.Width - preGap * (ColorMath.PresetHexes.Length - 1)) / ColorMath.PresetHexes.Length;
            for (int i = 0; i < ColorMath.PresetHexes.Length; i++)
            {
                var dotR = new RectangleF(preR.X + i * (itemW + preGap), preR.Y, itemW, preR.Height);
                if (dotR.Contains(x, y))
                {
                    var nextCol = RgbaColor.FromHex(ColorMath.PresetHexes[i], GetActiveOverlayColor(ov).ClampedAlpha);
                    SetActiveOverlayColor(ov, nextCol);
                    SaveSoon();
                    MarkDirty();
                    return;
                }
            }
        }
        else if (ov.Kind == OverlayKind.GradientPicker)
        {
            float gpW = (preR.Width - preGap * (ColorMath.GradientPresets.Length - 1)) / ColorMath.GradientPresets.Length;
            for (int i = 0; i < ColorMath.GradientPresets.Length; i++)
            {
                var pr = new RectangleF(preR.X + i * (gpW + preGap), preR.Y, gpW, preR.Height);
                if (pr.Contains(x, y))
                {
                    var curG = ov.Param.Setting?.BoxedValue as GradientValue;
                    var nextG = new GradientValue(curG?.Angle ?? 90, ColorMath.GradientPresets[i]);
                    ov.ActiveGradientStop = 0;
                    ov.Param.Setting?.SetBoxedValue(nextG);
                    SaveSoon();
                    MarkDirty();
                    return;
                }
            }
        }
    }

    private void TryApplyLiveHexEdit()
    {
        if (_overlay == null) return;
        var cur = GetActiveOverlayColor(_overlay);
        string fmt = _registry.Appearance.ColorFormat;

        if (string.Equals(fmt, "HEX", StringComparison.Ordinal))
        {
            if (_editingColorFieldIdx == 0)
            {
                string clean = _editingBuffer.Trim().TrimStart('#');
                if (clean.Length is 3 or 6)
                {
                    SetActiveOverlayColor(_overlay, RgbaColor.FromHex(clean, cur.ClampedAlpha));
                    SaveSoon();
                }
            }
            else if (int.TryParse(_editingBuffer.Trim().TrimEnd('%'), out int aPct))
            {
                double a = Math.Clamp(aPct, 0, 100) / 100.0;
                SetActiveOverlayColor(_overlay, new RgbaColor(cur.R, cur.G, cur.B, a));
                SaveSoon();
            }
            return;
        }

        if (!int.TryParse(_editingBuffer.Trim().TrimEnd('%'), out int v)) return;

        if (_editingColorFieldIdx == 3)
        {
            SetActiveOverlayColor(_overlay, new RgbaColor(cur.R, cur.G, cur.B, Math.Clamp(v, 0, 100) / 100.0));
            SaveSoon();
            return;
        }

        if (string.Equals(fmt, "RGBA", StringComparison.Ordinal))
        {
            byte r = _editingColorFieldIdx == 0 ? (byte)Math.Clamp(v, 0, 255) : cur.R;
            byte g = _editingColorFieldIdx == 1 ? (byte)Math.Clamp(v, 0, 255) : cur.G;
            byte b = _editingColorFieldIdx == 2 ? (byte)Math.Clamp(v, 0, 255) : cur.B;
            SetActiveOverlayColor(_overlay, new RgbaColor(r, g, b, cur.ClampedAlpha));
            SaveSoon();
        }
        else if (string.Equals(fmt, "HSB", StringComparison.Ordinal))
        {
            var (h, s, bv) = ColorMath.RgbToHsv(cur.R, cur.G, cur.B);
            if (_editingColorFieldIdx == 0) h = Math.Clamp(v, 0, 359);
            else if (_editingColorFieldIdx == 1) s = Math.Clamp(v, 0, 100) / 100.0;
            else if (_editingColorFieldIdx == 2) bv = Math.Clamp(v, 0, 100) / 100.0;
            var (r, g, b) = ColorMath.HsvToRgb(h, s, bv);
            SetActiveOverlayColor(_overlay, new RgbaColor(r, g, b, cur.ClampedAlpha));
            SaveSoon();
        }
        else
        {
            var (h, s, l) = ColorMath.RgbToHsl(cur.R, cur.G, cur.B);
            if (_editingColorFieldIdx == 0) h = Math.Clamp(v, 0, 359);
            else if (_editingColorFieldIdx == 1) s = Math.Clamp(v, 0, 100) / 100.0;
            else if (_editingColorFieldIdx == 2) l = Math.Clamp(v, 0, 100) / 100.0;
            var (r, g, b) = ColorMath.HslToRgb(h, s, l);
            SetActiveOverlayColor(_overlay, new RgbaColor(r, g, b, cur.ClampedAlpha));
            SaveSoon();
        }
    }

    private void ApplyColorPickerDrag(OverlayPopupState ov, float x, float y)
    {
        var lay = ComputeColorPickerLayout(ov);

        if (_dragColorPart == 4 && ov.Kind == OverlayKind.GradientPicker)
        {
            var g = (ov.Param.Setting?.BoxedValue as GradientValue)?.Clone();
            if (g != null && ov.ActiveGradientStop < g.Stops.Count)
            {
                g.Stops[ov.ActiveGradientStop].Position = Math.Round(Math.Clamp((x - lay.GradBarRect.X) / lay.GradBarRect.Width * 100.0, 0.0, 100.0));
                ov.Param.Setting?.SetBoxedValue(g);
                MarkDirty();
            }
            return;
        }

        var svR = lay.SvRect;
        var cur = GetActiveOverlayColor(ov);
        var (h, s, v) = ColorMath.RgbToHsv(cur.R, cur.G, cur.B);
        double a = cur.ClampedAlpha;

        if (_dragColorPart == 1)
        {
            s = Math.Clamp((x - svR.X) / svR.Width, 0.0, 1.0);
            v = Math.Clamp(1.0 - (y - svR.Y) / svR.Height, 0.0, 1.0);
        }
        else if (_dragColorPart == 2)
        {
            h = Math.Clamp((x - lay.HueRect.X) / lay.HueRect.Width * 359.0, 0.0, 359.0);
        }
        else if (_dragColorPart == 3)
        {
            a = Math.Round(Math.Clamp((x - lay.AlphaRect.X) / lay.AlphaRect.Width, 0.0, 1.0) * 100.0) / 100.0;
        }

        var (r, g2, b) = ColorMath.HsvToRgb(h, s, v);
        SetActiveOverlayColor(ov, new RgbaColor(r, g2, b, a));
        MarkDirty();
    }

    private static RgbaColor GetActiveOverlayColor(OverlayPopupState ov)
    {
        if (ov.Kind == OverlayKind.GradientPicker && ov.Param.Setting?.BoxedValue is GradientValue gv && gv.Stops.Count > 0)
        {
            return gv.Stops[Math.Clamp(ov.ActiveGradientStop, 0, gv.Stops.Count - 1)].Color;
        }
        return ov.Param.Setting?.BoxedValue is RgbaColor rc ? rc : RgbaColor.FromHex("#EAECEF", 1.0);
    }

    private static void SetActiveOverlayColor(OverlayPopupState ov, RgbaColor next)
    {
        if (ov.Kind == OverlayKind.GradientPicker && ov.Param.Setting?.BoxedValue is GradientValue gv && gv.Stops.Count > 0)
        {
            var clone = gv.Clone();
            clone.Stops[Math.Clamp(ov.ActiveGradientStop, 0, clone.Stops.Count - 1)].Color = next;
            ov.Param.Setting.SetBoxedValue(clone);
        }
        else
        {
            ov.Param.Setting?.SetBoxedValue(next);
        }
    }

    private void OpenOverlay(OverlayKind kind, ParamLayout pl)
    {
        if (_overlay != null && _overlay.Param == pl.Param)
        {
            if (!_overlayClosing)
            {
                CloseOverlay();
                return;
            }
            // Interrupt fade-out and reverse smoothly from current opacity
            _overlayClosing = false;
            _overlayFade.AnimateTo(1.0, 180, CubicBezier.EaseOut, _clock.ElapsedMilliseconds);
            MarkDirty();
            return;
        }

        var ov = new OverlayPopupState
        {
            Kind = kind,
            Param = pl.Param,
            OwnerModule = pl.OwnerModule,
            IsConfigParam = pl.IsConfigParam,
            AnchorRect = pl.InteractiveRect
        };

        if (kind == OverlayKind.InputPicker)
        {
            ov.PickerItems = BuildInputPickerItems(pl.Param.InputMode);
        }
        else if (kind == OverlayKind.Dropdown && pl.Param.Options.Count > 6)
        {
            string? curSel = pl.Param.Kind == ParamKind.Enum
                ? pl.Param.Setting?.BoxedValue as string
                : (pl.Param.Setting?.BoxedValue as List<string>)?.FirstOrDefault();
            if (!string.IsNullOrEmpty(curSel))
            {
                int selIdx = -1;
                for (int i = 0; i < pl.Param.Options.Count; i++)
                {
                    if (string.Equals(pl.Param.Options[i], curSel, StringComparison.Ordinal)) { selIdx = i; break; }
                }
                if (selIdx >= 0)
                {
                    ov.KeyboardFocusIdx = selIdx;
                    EnsureDropdownIndexVisible(ov, selIdx, snap: true);
                }
            }
        }

        _overlay = ov;
        _overlayClosing = false;
        _overlayFade.Snap(0.0);
        _overlayFade.AnimateTo(1.0, 200, CubicBezier.EaseOut, _clock.ElapsedMilliseconds);
        MarkDirty();
    }

    private void EnsureDropdownIndexVisible(OverlayPopupState ov, int idx, bool snap = false)
    {
        float rowH = _tokens.Rem(1.5625);
        float gap = _tokens.Rem(0.1875);
        float step = rowH + gap;
        float listH = 7 * rowH + 6 * gap;
        double itemTop = idx * step;
        double itemBot = itemTop + rowH;
        if (itemTop < ov.ScrollTargetY) ov.ScrollTargetY = itemTop;
        else if (itemBot > ov.ScrollTargetY + listH) ov.ScrollTargetY = itemBot - listH;
        if (snap) ov.ScrollY = ov.ScrollTargetY;
    }

    private void EnsurePickerIndexVisible(OverlayPopupState ov, int idx)
    {
        float rowH = _tokens.Rem(1.90);
        float gap = _tokens.Rem(0.14);
        float step = rowH + gap;
        float listH = 5 * rowH + 4 * gap;
        double itemTop = idx * step;
        double itemBot = itemTop + rowH;
        if (itemTop < ov.ScrollTargetY) ov.ScrollTargetY = itemTop;
        else if (itemBot > ov.ScrollTargetY + listH) ov.ScrollTargetY = itemBot - listH;
    }

    private long _processCacheTimeMs;
    private Dictionary<string, int> _processCache = new(StringComparer.OrdinalIgnoreCase);

    private bool IsProcessRunning(string procName, out int pid)
    {
        pid = 0;
        if (string.IsNullOrWhiteSpace(procName)) return false;
        long now = _clock.ElapsedMilliseconds;
        if (now - _processCacheTimeMs > 1800 || _processCache.Count == 0)
        {
            _processCacheTimeMs = now;
            var next = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    string key = p.ProcessName + ".exe";
                    if (!next.ContainsKey(key)) next[key] = p.Id;
                }
            }
            catch { }
            _processCache = next;
        }
        string clean = procName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? procName : procName + ".exe";
        return _processCache.TryGetValue(clean, out pid);
    }

    private List<(string Value, string Sub, string Secondary)> GetFilteredPickerItems(OverlayPopupState ov)
    {
        string q = ov.FilterQuery.Trim();
        if (string.IsNullOrEmpty(q)) return ov.PickerItems;
        return ov.PickerItems
            .Where(x => x.Value.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || x.Secondary.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || x.Sub.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static List<(string Value, string Sub, string Secondary)> BuildInputPickerItems(InputMode mode)
    {
        if (mode == InputMode.Process)
        {
            try
            {
                return Process.GetProcesses()
                    .Where(p => !string.IsNullOrWhiteSpace(p.ProcessName))
                    .OrderByDescending(p => p.MainWindowHandle != IntPtr.Zero)
                    .ThenBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
                    .Take(20)
                    .Select(p =>
                    {
                        string title = string.Empty;
                        try { title = p.MainWindowTitle; } catch { }
                        return (p.ProcessName + ".exe", p.Id.ToString(CultureInfo.InvariantCulture), string.IsNullOrWhiteSpace(title) ? "Background Process" : title);
                    })
                    .ToList();
            }
            catch
            {
                return new List<(string, string, string)> { ("javaw.exe", "14280", "Minecraft"), ("explorer.exe", "4108", "Windows Shell") };
            }
        }

        if (mode == InputMode.Folder)
        {
            return new List<(string, string, string)>
            {
                (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunnyToolbox"), "dir", "AppData Config"),
                (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "dir", "User Documents"),
                (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "dir", "Desktop")
            };
        }

        return new List<(string, string, string)>
        {
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunnyToolbox", "config.json"), "json", "Sunny Config"),
            (@"C:\Windows\Fonts\segoeui.ttf", "ttf", "System Sans Font"),
            (@"C:\Windows\Fonts\consola.ttf", "ttf", "System Mono Font")
        };
    }

    private void CloseOverlay()
    {
        if (_overlay == null || _overlayClosing) return;
        _overlayClosing = true;
        _editingColorHex = false;
        _overlayFade.AnimateTo(0.0, 145, CubicBezier.EaseExit, _clock.ElapsedMilliseconds);
        MarkDirty();
    }

    private void CloseConfigPopover()
    {
        if (_overlay != null && !_overlayClosing && _overlay.IsConfigParam) CloseOverlay();
        _configOpen = false;
        _configFade.AnimateTo(0.0, 150, CubicBezier.EaseExit, _clock.ElapsedMilliseconds);
        MarkDirty();
    }

    private void OpenKeybindModalForModule(ModuleInstance mod)
    {
        _keybindTargetModule = mod;
        _keybindTargetIsGui = false;
        _keybindClosing = false;
        _keybindFade.AnimateTo(1.0, 180, CubicBezier.EaseOut, _clock.ElapsedMilliseconds);
        MarkDirty();
    }

    private void OpenKeybindModalForGui()
    {
        _keybindTargetModule = null;
        _keybindTargetIsGui = true;
        _keybindClosing = false;
        _keybindFade.AnimateTo(1.0, 180, CubicBezier.EaseOut, _clock.ElapsedMilliseconds);
        MarkDirty();
    }

    private void CloseKeybindModal()
    {
        if (_keybindClosing) return;
        _keybindClosing = true;
        _keybindFade.AnimateTo(0.0, 130, CubicBezier.EaseExit, _clock.ElapsedMilliseconds);
        MarkDirty();
    }

    private bool TryStartNumericOrInputEdit(List<ParamLayout> list, float x, float y)
    {
        foreach (var pl in list)
        {
            if (pl.Param.Kind == ParamKind.Group && pl.Param.Expanded && TryStartNumericOrInputEdit(pl.Children, x, y)) return true;
            if (pl.Param.Kind == ParamKind.Float && pl.ValueRect.Contains(x, y))
            {
                _editingTextParam = pl.Param;
                _editingSliderNumeric = true;
                double val = pl.Param.Setting?.BoxedValue is double d ? d : pl.Param.Min;
                _editingBuffer = val.ToString(CultureInfo.InvariantCulture);
                _caretResetMs = _clock.ElapsedMilliseconds;
                MarkDirty();
                return true;
            }
            if (pl.Param.Kind == ParamKind.Input && pl.Param.InputMode != InputMode.Text && pl.InteractiveRect.Contains(x, y))
            {
                CloseOverlay();
                _editingTextParam = pl.Param;
                _editingSliderNumeric = false;
                _editingBuffer = pl.Param.Setting?.BoxedValue as string ?? string.Empty;
                _caretResetMs = _clock.ElapsedMilliseconds;
                MarkDirty();
                return true;
            }
        }
        return false;
    }

    private void CommitInlineEdit()
    {
        if (_editingColorHex)
        {
            TryApplyLiveHexEdit();
            _editingColorHex = false;
            MarkDirty();
            return;
        }
        if (_editingTextParam == null) return;
        if (_editingSliderNumeric && double.TryParse(_editingBuffer, NumberStyles.Float, CultureInfo.InvariantCulture, out double num))
        {
            _editingTextParam.Setting?.SetBoxedValue(num);
        }
        else if (!_editingSliderNumeric)
        {
            _editingTextParam.Setting?.SetBoxedValue(_editingBuffer);
        }
        _editingTextParam = null;
        _editingSliderNumeric = false;
        SaveSoon();
        MarkDirty();
    }

    private void CloseOverlayIfTargetHidden()
    {
        if (_overlay != null && !_overlayClosing && !_overlay.Param.IsVisible())
        {
            CloseOverlay();
        }
    }

    private static bool GroupContainsParam(ParamDescriptor group, ParamDescriptor target)
    {
        foreach (var c in group.Children)
        {
            if (c == target) return true;
            if (c.Kind == ParamKind.Group && GroupContainsParam(c, target)) return true;
        }
        return false;
    }

    private void SaveSoon() => _configStore?.Save(_registry);
}
