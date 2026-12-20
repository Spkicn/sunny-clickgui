using System.Diagnostics;
using System.Drawing;
using Sunny.ClickGui.Contracts;
using Sunny.ClickGui.Platform;
using Sunny.ClickGui.Rendering;
using Sunny.ClickGui.Rendering.Transition;
using Sunny.ClickGui.Runtime;

namespace Sunny.ClickGui.UI;

public sealed partial class ClickGuiEngine
{
    private readonly ModuleRegistry _registry;
    private readonly ConfigStore? _configStore;
    private readonly ThemeTokens _tokens;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    // Virtual Appearance schema for reusing identical ParamDescriptor controls inside Config popover
    private readonly List<ParamDescriptor> _configParams = new();
    private readonly Dictionary<string, ISettingRef> _configSettings = new(StringComparer.OrdinalIgnoreCase);

    // Deterministic layout snapshots
    private readonly IslandLayout _islandLayout = new();
    private readonly List<PanelLayout> _panelLayouts = new();
    private readonly ConfigPopoverLayout _configLayout = new();

    // True asymmetric cubic-bezier animation channels
    private readonly ScalarAnim _guiFade = new(1.0);
    private readonly ScalarAnim _islandExpand = new(0.0);
    private readonly ScalarAnim _searchExpand = new(0.0);
    private readonly ScalarAnim _configFade = new(0.0);
    private readonly ScalarAnim _overlayFade = new(0.0);
    private readonly ScalarAnim _keybindFade = new(0.0);

    private readonly Dictionary<CategoryState, ScalarAnim> _catCollapseAnims = new();
    private readonly Dictionary<ModuleInstance, ScalarAnim> _modWellAnims = new();
    private readonly Dictionary<ModuleInstance, ScalarAnim> _modRippleAnims = new();
    private readonly Dictionary<ModuleInstance, ScalarAnim> _modHoverAnims = new();
    private readonly Dictionary<ModuleInstance, long> _modTriggerStartMs = new();
    private readonly Dictionary<ParamDescriptor, ScalarAnim> _paramVisAnims = new();
    private readonly Dictionary<ParamDescriptor, ScalarAnim> _groupExpandAnims = new();
    private readonly Dictionary<ParamDescriptor, ScalarAnim> _boolAnims = new();
    private readonly Dictionary<string, ScalarAnim> _hoverAnims = new(StringComparer.Ordinal);
    private readonly Dictionary<ParamDescriptor, double> _sliderVisualPct = new();
    private readonly Dictionary<CategoryState, long> _scrollActiveUntilMs = new();
    private readonly HashSet<string> _spaceCollapsedCategories = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<PanelLayout> PanelLayoutsForTesting => _panelLayouts;

    private IntPtr _ownerHwnd;
    public void SetOwnerWindow(IntPtr hwnd) => _ownerHwnd = hwnd;

    private long _lastTickMs;
    private int _lastViewportW = 1400;
    private int _lastViewportH = 900;
    private float _mouseX = -9999f, _mouseY = -9999f;
    private bool _isOpen = true;
    private bool _isClosing;
    private Action? _onCloseComplete;
    private bool _dirty = true;
    private int _zCounter = 20;

    // Search & inline editing
    private string _searchQuery = string.Empty;
    private bool _searchFocused;
    private bool _searchAllSelected;
    private long _caretResetMs;
    private ParamDescriptor? _editingTextParam;
    private string _editingBuffer = string.Empty;
    private bool _editingSliderNumeric;
    private bool _editingColorHex;
    private int _editingColorFieldIdx;

    // Dual-state popovers & modal (logical active vs visual fading-out)
    private bool _configOpen;
    private OverlayPopupState? _overlay;
    private bool _overlayClosing;
    private ModuleInstance? _keybindTargetModule;
    private bool _keybindTargetIsGui;
    private bool _keybindClosing;
    private long _suppressGlobalHotkeyUntilMs;

    // Dragging states
    private CategoryState? _dragPanel;
    private float _dragStartMouseX, _dragStartMouseY;
    private double _dragStartPanelX, _dragStartPanelY;
    private bool _dragMoved;

    private PanelLayout? _dragScrollPanel;
    private float _dragScrollStartY;
    private double _dragScrollStartOffset;

    private bool _dragOverlayScroll;
    private float _dragOvScrollStartY;
    private double _dragOvScrollStartOffset;

    private ParamLayout? _dragSlider;
    private bool _dragSliderFine;
    private float _dragSliderLastX;

    private int _dragColorPart; // 1=SV, 2=Hue, 3=Alpha, 4=GradStop

    public bool IsOpen => _isOpen;
    public bool IsClosing => _isClosing;
    public bool HasActiveNotifications => _notifications.Count > 0 || !_pendingNotifications.IsEmpty;
    public bool IsRecordingKeybind => (!_keybindClosing && (_keybindTargetModule != null || _keybindTargetIsGui))
                                      || _clock.ElapsedMilliseconds < _suppressGlobalHotkeyUntilMs;

    public ClickGuiEngine(ModuleRegistry registry, ConfigStore? configStore = null)
    {
        _registry = registry;
        _configStore = configStore;
        _tokens = new ThemeTokens(registry.Appearance);

        BuildConfigSchema();
        InitializeProfileManager();
        ComputeDefaultPanelPositions(1400, 900);
        SnapAllAnimationsToCurrentState();

        _registry.Context.NotificationRequested += PushNotificationFromContext;
        _registry.Context.NotificationSettingsChanged += _ => MarkDirty();
        _registry.Context.AppearanceSettingsChanged += _ => MarkDirty();

        // The active profile must be loaded before the first BeginOpen; the panel context is
        // attached per transition because it depends on the live layout.
        if (_transitionKind != TransitionKind.Classic)
        {
            _transition.Configure(_transitionKind, registry.Appearance.PanelBlur);
        }
    }

    private void BuildConfigSchema()
    {
        var b = new ModuleSchemaBuilder(_configParams, _configSettings);
        b.Color("style", "Style", _registry.Appearance.StyleColor.Hex, _registry.Appearance.StyleColor.ClampedAlpha)
         .OnChange(c =>
         {
             _registry.Appearance.StyleColor = c;
             MarkDirty();
         });

        b.Group("glass-grp", "Glass Surface", g =>
        {
            g.Float("scale", "UI Scale", 0.90, 1.50, _registry.Appearance.UiScale, 0.05, 2)
             .OnChange(v =>
             {
                 double prev = _registry.Appearance.UiScale;
                 double next = Math.Clamp(v, 0.90, 1.50);
                 _registry.Appearance.UiScale = next;
                 if (Math.Abs(next - prev) > 0.001 && prev > 0.1)
                 {
                     double ratio = next / prev;
                     double cx = _lastViewportW * 0.5;
                     foreach (var cat in _registry.Categories)
                     {
                         cat.X = cx + (cat.X - cx) * ratio;
                         cat.Y = cat.Y * ratio;
                     }
                 }
                 MarkDirty();
             });
            g.Float("blur", "Panel Blur", 12, 56, _registry.Appearance.PanelBlur, 2, 0)
             .OnChange(v =>
             {
                 _registry.Appearance.PanelBlur = v;
                 MarkDirty();
             });
            var grain = g.Bool("grain", "Glass Grain", _registry.Appearance.GlassGrain)
             .OnChange(v =>
             {
                 _registry.Appearance.GlassGrain = v;
                 MarkDirty();
             });
            g.Float("grainOpacity", "Grain Opacity", 0.01, 0.12, _registry.Appearance.GrainOpacity, 0.01, 2)
             .VisibleWhen(() => grain.Value)
             .OnChange(v =>
             {
                 _registry.Appearance.GrainOpacity = v;
                 MarkDirty();
             });
        }, expanded: true);
    }

    public void SyncConfigSchemaFromAppearance()
    {
        var a = _registry.Appearance;
        _configSettings["style"].SetBoxedValue(a.StyleColor, notify: false);
        _configSettings["scale"].SetBoxedValue(a.UiScale, notify: false);
        _configSettings["blur"].SetBoxedValue(a.PanelBlur, notify: false);
        _configSettings["grain"].SetBoxedValue(a.GlassGrain, notify: false);
        _configSettings["grainOpacity"].SetBoxedValue(a.GrainOpacity, notify: false);
        MarkDirty();
    }

    public void SnapAllAnimationsToCurrentState()
    {
        foreach (var cat in _registry.Categories)
        {
            GetCatCollapseAnim(cat).Snap(cat.Collapsed ? 0.0 : 1.0);
            cat.CollapseProgress = cat.Collapsed ? 0.0 : 1.0;
            foreach (var mod in cat.Modules)
            {
                GetModWellAnim(mod).Snap(mod.Expanded ? 1.0 : 0.0);
                GetModRippleAnim(mod).Snap(mod.Enabled ? 1.0 : 0.0);
                GetModHoverAnim(mod).Snap(0.0);
                mod.WellProgress = mod.Expanded ? 1.0 : 0.0;
                mod.RippleProgress = mod.Enabled ? 1.0 : 0.0;
                SnapParamTree(mod.Module.Parameters);
            }
        }
        SnapParamTree(_configParams);
        _hoverAnims.Clear();
    }

    private void SnapParamTree(IReadOnlyList<ParamDescriptor> list)
    {
        foreach (var p in list)
        {
            GetParamVisAnim(p).Snap(p.IsVisible() ? 1.0 : 0.0);
            if (p.Kind == ParamKind.Group)
            {
                GetGroupExpandAnim(p).Snap(p.Expanded ? 1.0 : 0.0);
                SnapParamTree(p.Children);
            }
            else if (p.Kind == ParamKind.Bool)
            {
                bool on = p.Setting?.BoxedValue is bool b && b;
                GetBoolAnim(p).Snap(on ? 1.0 : 0.0);
            }
            else if (p.Kind == ParamKind.Float && p.Max > p.Min)
            {
                double val = p.Setting?.BoxedValue is double d ? d : p.Min;
                _sliderVisualPct[p] = Math.Clamp((val - p.Min) / (p.Max - p.Min), 0.0, 1.0);
            }
        }
    }

    public void ComputeDefaultPanelPositions(int viewportW, int viewportH)
    {
        _lastViewportW = viewportW;
        _lastViewportH = viewportH;
        float scale = _tokens.Scale;
        float panelW = _tokens.PanelWidth;
        var cats = _registry.Categories;
        int topRowCount = Math.Min(5, cats.Count);
        float gap = topRowCount > 1
            ? Math.Clamp((viewportW - 80f * scale - panelW * topRowCount) / (topRowCount - 1), 12f, 22f * scale)
            : 18f * scale;
        float totalW = panelW * topRowCount + gap * Math.Max(0, topRowCount - 1);
        float startX = Math.Max(14f, MathF.Floor((viewportW - totalW) * 0.5f));
        float topY = MathF.Round(66f * scale);

        // A plugin may add any number of categories after the built-in columns. Those
        // used to spill onto a fixed second row, underneath already-tall categories.
        // Keep the curated built-in arrangement, then flow Profile and unknown extras
        // underneath the measured column bottoms so there are no dead gaps or overlaps.
        var extras = new List<CategoryState>();
        CategoryState? profileCat = null;
        int topCol = 0;
        for (int i = 0; i < cats.Count; i++)
        {
            var cat = cats[i];
            if (cat.IsProfilePanel)
            {
                profileCat = cat;
                cat.X = startX;
                cat.Y = topY;
            }
            else if (string.Equals(cat.Title, "World", StringComparison.OrdinalIgnoreCase) && topCol >= topRowCount)
            {
                cat.X = startX + 3 * (panelW + gap);
                cat.Y = MathF.Round(288f * scale);
            }
            else if (string.Equals(cat.Title, "System", StringComparison.OrdinalIgnoreCase) && topCol >= topRowCount)
            {
                cat.X = startX + 1 * (panelW + gap);
                cat.Y = MathF.Round(310f * scale);
            }
            else if (string.Equals(cat.Title, "Process", StringComparison.OrdinalIgnoreCase) && topCol >= topRowCount)
            {
                cat.X = startX + 1 * (panelW + gap);
                cat.Y = MathF.Round(418f * scale);
            }
            else if (topCol < topRowCount)
            {
                cat.X = startX + topCol * (panelW + gap);
                cat.Y = topY;
                topCol++;
            }
            else
            {
                extras.Add(cat);
                cat.X = startX;
                cat.Y = topY;
            }
            cat.ZOrder = ++_zCounter;
        }

        if (extras.Count == 0 && profileCat == null)
        {
            MarkDirty();
            return;
        }

        // Releasing our own space-saving default must not overwrite a user's choice
        // for a built-in category. Only titles in this set are retried on reflow.
        foreach (string title in _spaceCollapsedCategories.ToArray())
        {
            var previous = cats.FirstOrDefault(c => string.Equals(c.Title, title, StringComparison.OrdinalIgnoreCase));
            if (previous != null)
            {
                previous.Collapsed = false;
                previous.CollapseProgress = 1.0;
            }
            _spaceCollapsedCategories.Remove(title);
        }

        var dynamicSet = new HashSet<CategoryState>(extras);
        if (profileCat != null) dynamicSet.Add(profileCat);

        // Measure with the real row/parameter layout, not a guessed row count.
        BuildPanelLayouts(viewportW, viewportH);
        var heights = dynamicSet.ToDictionary(
            c => c,
            c => _panelLayouts.First(p => ReferenceEquals(p.Category, c)).Bounds.Height);

        float verticalGap = MathF.Round(16f * scale);
        var nextY = new float[topRowCount];
        // Empty columns start one verticalGap above topY so the first card placed there lands flush on topY.
        Array.Fill(nextY, topY - verticalGap);
        foreach (var layout in _panelLayouts)
        {
            if (dynamicSet.Contains(layout.Category)) continue;
            int column = NearestDefaultColumn(layout.Bounds.Left, startX, panelW, gap, topRowCount);
            nextY[column] = MathF.Max(nextY[column], layout.Bounds.Bottom);
        }

        float footerReserve = _tokens.Rem(1.125) + MathF.Round(_tokens.Rem(2.125)) + verticalGap;
        float bottomLimit = viewportH - footerReserve;
        float headerH = MathF.Round(_tokens.PanelHeaderHeight);

        // Place Profile directly below column 3 (if available and it fits), otherwise flow normally.
        if (profileCat != null)
        {
            float pHeight = heights[profileCat];
            int preferredCol = topRowCount > 3 ? 3 : ChooseDefaultColumn(nextY, pHeight, verticalGap, bottomLimit);
            if (nextY[preferredCol] + verticalGap + pHeight > bottomLimit)
            {
                preferredCol = ChooseDefaultColumn(nextY, pHeight, verticalGap, bottomLimit);
            }
            float py = nextY[preferredCol] + verticalGap;
            profileCat.X = startX + preferredCol * (panelW + gap);
            profileCat.Y = py;
            nextY[preferredCol] = py + pHeight;
        }

        foreach (var cat in extras)
        {
            float height = heights[cat];
            int best = ChooseDefaultColumn(nextY, height, verticalGap, bottomLimit);
            float y = nextY[best] + verticalGap;

            // A very full desktop should remain usable rather than clamping the last
            // plugin card back on top of its neighbours. Start only that extra as a
            // header; the user can still open it from its own header.
            if (y + height > bottomLimit && y + headerH <= bottomLimit)
            {
                cat.Collapsed = true;
                cat.CollapseProgress = 0.0;
                _spaceCollapsedCategories.Add(cat.Title);
                height = headerH;
                best = ChooseDefaultColumn(nextY, height, verticalGap, bottomLimit);
                y = nextY[best] + verticalGap;
            }

            cat.X = startX + best * (panelW + gap);
            cat.Y = y;
            nextY[best] = y + height;
        }

        BuildPanelLayouts(viewportW, viewportH);
        MarkDirty();
    }

    private static int NearestDefaultColumn(float x, float startX, float panelW, float gap, int columns)
    {
        int best = 0;
        float bestDistance = float.MaxValue;
        for (int c = 0; c < columns; c++)
        {
            float distance = MathF.Abs(x - MathF.Round(startX + c * (panelW + gap)));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = c;
            }
        }
        return best;
    }

    private static int ChooseDefaultColumn(float[] nextY, float height, float verticalGap, float bottomLimit)
    {
        int best = 0;
        float bestBottom = float.MaxValue;
        for (int c = 0; c < nextY.Length; c++)
        {
            float top = nextY[c] + verticalGap;
            float bottom = top + height;
            // Prefer a column where the whole card stays above the footer. If none
            // does, choose the one with the most room before clamping would occur.
            float score = bottom <= bottomLimit ? bottom : 1_000_000f + bottom;
            if (score < bestBottom)
            {
                bestBottom = score;
                best = c;
            }
        }
        return best;
    }

    public void MarkDirty() => _dirty = true;

    public void BeginOpen()
    {
        long now = _clock.ElapsedMilliseconds;
        _isOpen = true;
        _isClosing = false;
        _onCloseComplete = null;
        if (_guiFade.Value >= 0.999) _guiFade.Snap(0.0);
        _guiFade.AnimateTo(1.0, 220, CubicBezier.EaseOut, now);
        if (_transitionKind != TransitionKind.Classic)
        {
            _transition.SetUserBlur(_registry.Appearance.PanelBlur);
            _transition.SetPanelContext(BuildPanelContext());
            _transition.Begin(open: true, now, _transition.IsActive ? _transition.Sample : null);
        }
        RefreshTransitionSample();
        MarkDirty();
    }

    public void BeginClose(Action? onComplete = null)
    {
        long now = _clock.ElapsedMilliseconds;
        _isClosing = true;
        _onCloseComplete = onComplete;
        DismissOverlays();
        HandleNotificationPointerLeave();
        _guiFade.AnimateTo(0.0, 170, CubicBezier.EaseExit, now);
        if (_transitionKind != TransitionKind.Classic)
        {
            _transition.SetUserBlur(_registry.Appearance.PanelBlur);
            _transition.SetPanelContext(BuildPanelContext());
            _transition.Begin(open: false, now, _transition.IsActive ? _transition.Sample : null);
        }
        RefreshTransitionSample();
        MarkDirty();
    }

    public void SnapClosed()
    {
        _isOpen = false;
        _isClosing = false;
        _onCloseComplete = null;
        DismissOverlays();
        HandleNotificationPointerLeave();
        _guiFade.Snap(0.0);
        if (_transitionKind != TransitionKind.Classic)
        {
            _transition.Configure(_transitionKind, _registry.Appearance.PanelBlur);
            _transition.Snap(TransitionProfiles.Get(_transitionKind).Closed);
        }
        RefreshTransitionSample();
    }

    public void SnapOpenForRender(bool demo, double? fadeOverride = null)
    {
        _isOpen = true;
        _isClosing = false;
        _guiFade.Snap(fadeOverride ?? 1.0);
        if (demo)
        {
            _configOpen = false;
            _configFade.Snap(0.0);
        }
        SnapAllAnimationsToCurrentState();
        if (_transitionKind != TransitionKind.Classic)
        {
            _transition.Configure(_transitionKind, _registry.Appearance.PanelBlur);
            _transition.SetPanelContext(BuildPanelContext());
            _transition.Snap(TransitionProfiles.Get(_transitionKind).Open);
        }
        RefreshTransitionSample();
        MarkDirty();
    }

    public void DismissOverlays()
    {
        _overlay = null;
        _overlayClosing = false;
        _overlayFade.Snap(0.0);
        _configOpen = false;
        _configFade.Snap(0.0);
        _keybindTargetModule = null;
        _keybindTargetIsGui = false;
        _keybindClosing = false;
        _keybindFade.Snap(0.0);
        _editingTextParam = null;
        _editingColorHex = false;
        _searchFocused = false;
        _dragPanel = null;
        _dragSlider = null;
        _dragScrollPanel = null;
        _dragOverlayScroll = false;
        _dragColorPart = 0;
        MarkDirty();
    }

    private ScalarAnim GetCatCollapseAnim(CategoryState cat)
    {
        if (!_catCollapseAnims.TryGetValue(cat, out var anim))
        {
            anim = new ScalarAnim(cat.Collapsed ? 0.0 : 1.0);
            _catCollapseAnims[cat] = anim;
        }
        return anim;
    }

    private ScalarAnim GetModWellAnim(ModuleInstance mod)
    {
        if (!_modWellAnims.TryGetValue(mod, out var anim))
        {
            anim = new ScalarAnim(mod.Expanded ? 1.0 : 0.0);
            _modWellAnims[mod] = anim;
        }
        return anim;
    }

    private ScalarAnim GetModRippleAnim(ModuleInstance mod)
    {
        if (!_modRippleAnims.TryGetValue(mod, out var anim))
        {
            anim = new ScalarAnim(mod.Enabled ? 1.0 : 0.0);
            _modRippleAnims[mod] = anim;
        }
        return anim;
    }

    private ScalarAnim GetModHoverAnim(ModuleInstance mod)
    {
        if (!_modHoverAnims.TryGetValue(mod, out var anim))
        {
            anim = new ScalarAnim(0.0);
            _modHoverAnims[mod] = anim;
        }
        return anim;
    }

    private ScalarAnim GetParamVisAnim(ParamDescriptor p)
    {
        if (!_paramVisAnims.TryGetValue(p, out var anim))
        {
            anim = new ScalarAnim(p.IsVisible() ? 1.0 : 0.0);
            _paramVisAnims[p] = anim;
        }
        return anim;
    }

    private ScalarAnim GetGroupExpandAnim(ParamDescriptor p)
    {
        if (!_groupExpandAnims.TryGetValue(p, out var anim))
        {
            anim = new ScalarAnim(p.Expanded ? 1.0 : 0.0);
            _groupExpandAnims[p] = anim;
        }
        return anim;
    }

    private ScalarAnim GetBoolAnim(ParamDescriptor p)
    {
        if (!_boolAnims.TryGetValue(p, out var anim))
        {
            bool on = p.Setting?.BoxedValue is bool b && b;
            anim = new ScalarAnim(on ? 1.0 : 0.0);
            _boolAnims[p] = anim;
        }
        return anim;
    }

    private float HoverT(string key, bool hovered, int inMs = 140, int outMs = 190)
    {
        if (!hovered && !_hoverAnims.TryGetValue(key, out _))
        {
            return 0f;
        }

        long now = _clock.ElapsedMilliseconds;
        if (!_hoverAnims.TryGetValue(key, out var anim))
        {
            anim = new ScalarAnim(0.0);
            _hoverAnims[key] = anim;
        }

        double target = hovered ? 1.0 : 0.0;
        if (Math.Abs(anim.Target - target) > 0.001)
        {
            anim.AnimateTo(target, hovered ? inMs : outMs, hovered ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);
            _dirty = true;
        }

        anim.Step(now);
        return (float)Math.Clamp(anim.Value, 0.0, 1.0);
    }

    private void ClearOverlayHoverAnims()
    {
        if (_hoverAnims.Count == 0) return;
        List<string>? toRemove = null;
        foreach (var k in _hoverAnims.Keys)
        {
            if (k.StartsWith("ov:", StringComparison.Ordinal) || k.StartsWith("chip:", StringComparison.Ordinal))
            {
                (toRemove ??= new List<string>()).Add(k);
            }
        }
        if (toRemove != null)
        {
            foreach (var k in toRemove) _hoverAnims.Remove(k);
        }
    }

    public bool TickAnimations()
    {
        long now = _clock.ElapsedMilliseconds;
        double dt = _lastTickMs == 0 ? 0.016 : Math.Clamp((now - _lastTickMs) / 1000.0, 0.001, 0.05);
        _lastTickMs = now;
        bool active = false;

        active |= _guiFade.Step(now);
        if (_transitionKind != TransitionKind.Classic && _transition.IsActive)
        {
            active |= _transition.Step(now);
        }
        active |= _islandExpand.Step(now);
        active |= _searchExpand.Step(now);
        active |= _tabIndicatorAnim.Step(now);
        active |= _configFade.Step(now);
        active |= _overlayFade.Step(now);
        active |= _keybindFade.Step(now);
        active |= TickProfileAnimations(now);
        active |= TickNotifications(now, dt);

        if (_overlay != null && Math.Abs(_overlay.ScrollTargetY - _overlay.ScrollY) > 0.15)
        {
            double ovDamp = 1.0 - Math.Exp(-18.0 * dt);
            _overlay.ScrollY += (_overlay.ScrollTargetY - _overlay.ScrollY) * ovDamp;
            if (Math.Abs(_overlay.ScrollTargetY - _overlay.ScrollY) <= 0.15)
            {
                _overlay.ScrollY = _overlay.ScrollTargetY;
            }
            active = true;
        }

        if (_overlayClosing && !_overlayFade.IsAnimating && _overlayFade.Value <= 0.001)
        {
            _overlay = null;
            _overlayClosing = false;
            ClearOverlayHoverAnims();
        }

        if (_keybindClosing && !_keybindFade.IsAnimating && _keybindFade.Value <= 0.001)
        {
            _keybindTargetModule = null;
            _keybindTargetIsGui = false;
            _keybindClosing = false;
        }

        bool closeSettled = _transitionKind == TransitionKind.Classic
            ? !_guiFade.IsAnimating && _guiFade.Value <= 0.001
            : !_transition.IsActive && _transition.Sample.IsInvisible;

        if (_isClosing && closeSettled)
        {
            _isOpen = false;
            _isClosing = false;
            var cb = _onCloseComplete;
            _onCloseComplete = null;
            cb?.Invoke();
        }

        foreach (var cat in _registry.Categories)
        {
            var cAnim = GetCatCollapseAnim(cat);
            double cTarget = cat.Collapsed ? 0.0 : 1.0;
            if (Math.Abs(cAnim.Target - cTarget) > 0.001)
            {
                cAnim.AnimateTo(cTarget, cat.Collapsed ? 180 : 250, cat.Collapsed ? CubicBezier.EaseInOut : CubicBezier.EaseOut, now);
            }
            active |= cAnim.Step(now);
            cat.CollapseProgress = cAnim.Value;

            if (_scrollActiveUntilMs.TryGetValue(cat, out long until) && now < until + 60)
            {
                active = true;
            }

            foreach (var mod in cat.Modules)
            {
                var wAnim = GetModWellAnim(mod);
                double wTarget = mod.Expanded ? 1.0 : 0.0;
                if (Math.Abs(wAnim.Target - wTarget) > 0.001)
                {
                    wAnim.AnimateTo(wTarget, mod.Expanded ? 240 : 160, mod.Expanded ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);
                }
                active |= wAnim.Step(now);
                mod.WellProgress = wAnim.Value;

                var rAnim = GetModRippleAnim(mod);
                double rTarget = mod.Enabled ? 1.0 : 0.0;
                if (Math.Abs(rAnim.Target - rTarget) > 0.001)
                {
                    rAnim.AnimateTo(rTarget, mod.Enabled ? 340 : 280, mod.Enabled ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);
                }
                active |= rAnim.Step(now);
                mod.RippleProgress = rAnim.Value;

                var hAnim = GetModHoverAnim(mod);
                active |= hAnim.Step(now);
                mod.HoverProgress = hAnim.Value;

                if (mod.IsTriggerAnimating)
                {
                    if (!_modTriggerStartMs.TryGetValue(mod, out long tStart))
                    {
                        tStart = now;
                        _modTriggerStartMs[mod] = tStart;
                    }
                    double p = (now - tStart) / 620.0;
                    if (p >= 1.0)
                    {
                        mod.TriggerProgress = 0.0;
                        mod.IsTriggerAnimating = false;
                        _modTriggerStartMs.Remove(mod);
                    }
                    else
                    {
                        mod.TriggerProgress = p;
                        active = true;
                    }
                }

                active |= StepParamTreeAnims(mod.Module.Parameters, now, dt);
            }
        }

        active |= StepParamTreeAnims(_configParams, now, dt);

        if (_hoverAnims.Count > 0)
        {
            List<string>? prune = null;
            foreach (var (k, hAnim) in _hoverAnims)
            {
                bool moving = hAnim.Step(now);
                active |= moving;
                if (!moving && hAnim.Value <= 0.001 && hAnim.Target <= 0.001)
                {
                    (prune ??= new List<string>()).Add(k);
                }
            }
            if (prune != null)
            {
                foreach (var k in prune) _hoverAnims.Remove(k);
            }
        }

        // Keep caret blinking smoothly while any text field or search is focused
        if (_searchFocused || _editingTextParam != null || _editingColorHex)
        {
            active = true;
        }

        TickLiveHud(now);
        bool needsRender = _dirty || active;
        _dirty = false;
        return needsRender;
    }

    private bool StepParamTreeAnims(IReadOnlyList<ParamDescriptor> list, long now, double dt)
    {
        bool active = false;
        double damping = 1.0 - Math.Exp(-18.0 * dt);

        foreach (var p in list)
        {
            var vAnim = GetParamVisAnim(p);
            double vTarget = p.IsVisible() ? 1.0 : 0.0;
            if (Math.Abs(vAnim.Target - vTarget) > 0.001)
            {
                vAnim.AnimateTo(vTarget, vTarget > 0.5 ? 220 : 160, vTarget > 0.5 ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);
            }
            active |= vAnim.Step(now);

            if (p.Kind == ParamKind.Group)
            {
                var gAnim = GetGroupExpandAnim(p);
                double gTarget = p.Expanded ? 1.0 : 0.0;
                if (Math.Abs(gAnim.Target - gTarget) > 0.001)
                {
                    gAnim.AnimateTo(gTarget, p.Expanded ? 230 : 160, p.Expanded ? CubicBezier.EaseOut : CubicBezier.EaseInOut, now);
                }
                active |= gAnim.Step(now);
                active |= StepParamTreeAnims(p.Children, now, dt);
            }
            else if (p.Kind == ParamKind.Bool)
            {
                bool on = p.Setting?.BoxedValue is bool b && b;
                var bAnim = GetBoolAnim(p);
                double target = on ? 1.0 : 0.0;
                if (Math.Abs(bAnim.Target - target) > 0.001)
                {
                    bAnim.AnimateTo(target, 180, CubicBezier.EaseTactile, now);
                }
                active |= bAnim.Step(now);
            }
            else if (p.Kind == ParamKind.Float && p.Max > p.Min)
            {
                double val = p.Setting?.BoxedValue is double d ? d : p.Min;
                double targetPct = Math.Clamp((val - p.Min) / (p.Max - p.Min), 0.0, 1.0);
                if (!_sliderVisualPct.TryGetValue(p, out double curPct))
                {
                    _sliderVisualPct[p] = targetPct;
                }
                else if (Math.Abs(targetPct - curPct) > 0.0005)
                {
                    curPct += (targetPct - curPct) * damping;
                    if (Math.Abs(targetPct - curPct) <= 0.0005) curPct = targetPct;
                    _sliderVisualPct[p] = curPct;
                    active = true;
                }
            }
        }
        RefreshTransitionSample();
        return active;
    }

    public void RebuildLayout(int viewportW, int viewportH)
    {
        _lastViewportW = viewportW;
        _lastViewportH = viewportH;
        BuildIslandLayout(viewportW, viewportH);
        BuildPanelLayouts(viewportW, viewportH);
        if (_configOpen || _configFade.Value > 0.001)
        {
            BuildConfigPopoverLayout(viewportW, viewportH);
        }
        if (_overlay != null)
        {
            UpdateOverlayBounds(viewportW, viewportH);
        }
    }

    private bool IsIslandAnimating => _islandExpand.IsAnimating || _searchExpand.IsAnimating;

    private void BuildIslandLayout(int viewportW, int viewportH)
    {
        // 1. Minimal compact 2-tab top navigation bar (Click GUI · HUD Editor)
        float h = MathF.Round(_tokens.IslandHeight);
        float top = MathF.Round(_tokens.IslandTop);
        float padX = _tokens.Rem(0.25);
        float tabGap = _tokens.Rem(0.0625);
        float tab1W = _tokens.Rem(4.15);
        float tab2W = _tokens.Rem(4.85);
        float totalW = padX * 2f + tab1W + tabGap + tab2W;
        float left = MathF.Round((viewportW - totalW) * 0.5f);

        _islandLayout.Bounds = new RectangleF(left, top, MathF.Round(totalW), h);
        _islandLayout.BrandRect = default;
        _islandLayout.ConfigBtn = default;
        _islandLayout.ResetBtn = default;

        float x = left + padX;
        _islandLayout.ClickGuiBtn = new RectangleF(MathF.Round(x), top, MathF.Round(tab1W), h);
        x += tab1W + tabGap;
        _islandLayout.HudEditorTab = new RectangleF(MathF.Round(x), top, MathF.Round(tab2W), h);

        // 2. Bottom-center dock search bar (avoids taskbar work area when live)
        float sExp = (float)_searchExpand.Value;
        bool snap = !_searchExpand.IsAnimating;
        float Snap(float v) => snap ? MathF.Round(v) : v;

        float searchW = _tokens.Rem(12.5) + _tokens.Rem(4.5) * sExp;
        float searchH = MathF.Round(_tokens.Rem(2.125));
        float anchorB = _notiAnchorBottom > 0 ? Math.Min(_notiAnchorBottom, viewportH) : viewportH;
        float searchLeft = Snap((viewportW - searchW) * 0.5f);
        float searchTop = MathF.Round(anchorB - _tokens.Rem(1.125) - searchH);

        _islandLayout.SearchRect = new RectangleF(searchLeft, searchTop, Snap(searchW), searchH);
        float clrSz = MathF.Round(_tokens.Rem(1.15));
        _islandLayout.SearchClearRect = new RectangleF(
            Snap(_islandLayout.SearchRect.Right - clrSz - _tokens.Rem(0.35)),
            MathF.Round(searchTop + (searchH - clrSz) * 0.5f),
            clrSz,
            clrSz);
    }

    private void BuildPanelLayouts(int viewportW, int viewportH)
    {
        _panelLayouts.Clear();
        float panelW = MathF.Round(_tokens.PanelWidth);
        float headH = MathF.Round(_tokens.PanelHeaderHeight);
        float rowH = MathF.Round(_tokens.ModuleRowHeight);
        float maxBodyH = MathF.Round(Math.Max(_tokens.Rem(10), viewportH - _tokens.Rem(7.5)));

        foreach (var cat in _registry.Categories.OrderBy(c => c.ZOrder))
        {
            float px = MathF.Round((float)Math.Clamp(cat.X, 10, Math.Max(10, viewportW - panelW - 10)));
            float py = MathF.Round((float)Math.Clamp(cat.Y, _tokens.Rem(3.5), Math.Max(_tokens.Rem(3.5), viewportH - headH - 10)));
            cat.X = px;
            cat.Y = py;

            var pl = new PanelLayout
            {
                Category = cat,
                HeaderRect = new RectangleF(px, py, panelW, headH)
            };

            if (cat.IsProfilePanel)
            {
                BuildProfilePanelLayout(pl, px, py, panelW, headH);
                _panelLayouts.Add(pl);
                continue;
            }

            // Measure total content height first so ScrollOffset is clamped before laying out rows (eliminates bounce)
            float totalContentH = 0f;
            foreach (var mod in cat.Modules)
            {
                totalContentH += rowH;
                if (!mod.Disabled && mod.WellProgress > 0.001)
                {
                    totalContentH += MathF.Round(MeasureWellHeight(mod.Module.Parameters, panelW - _tokens.Rem(1.25)) * (float)mod.WellProgress);
                }
            }

            float maxScroll = Math.Max(0f, totalContentH - maxBodyH);
            cat.ScrollOffset = totalContentH > maxBodyH + 1f ? Math.Clamp(cat.ScrollOffset, 0, maxScroll) : 0;

            float cursorY = py + headH - MathF.Round((float)cat.ScrollOffset);
            foreach (var mod in cat.Modules)
            {
                var ml = new ModuleLayout
                {
                    Category = cat,
                    Module = mod,
                    RowRect = new RectangleF(px, cursorY, panelW, rowH)
                };
                cursorY += rowH;

                if (!mod.Disabled && mod.WellProgress > 0.001)
                {
                    float fullWellH = MeasureWellHeight(mod.Module.Parameters, panelW - _tokens.Rem(1.25));
                    float visWellH = MathF.Round(fullWellH * (float)mod.WellProgress);
                    ml.WellClipRect = new RectangleF(px, cursorY, panelW, visWellH);

                    float innerX = px + _tokens.Rem(0.625);
                    float innerW = panelW - _tokens.Rem(1.25);
                    float wy = cursorY + _tokens.Rem(0.5);

                    LayoutParamList(mod.Module.Parameters, mod, false, innerX, ref wy, innerW, ml.Params);

                    if (mod.Module.Parameters.Count > 0)
                    {
                        wy += _tokens.Rem(0.56);
                    }

                    float kbH = _tokens.Rem(1.375);
                    float pillW = _tokens.Rem(3.3);
                    ml.KeybindPillRect = new RectangleF(innerX + innerW - pillW, wy, pillW, kbH);
                    wy += kbH + _tokens.Rem(0.4375);
                    ml.ResetBtnRect = new RectangleF(innerX, wy, innerW, kbH);

                    cursorY += visWellH;
                }

                pl.Modules.Add(ml);
            }

            float clampedBodyH = Math.Min(totalContentH, maxBodyH) * (float)cat.CollapseProgress;
            pl.ContentHeight = totalContentH;
            pl.HasOverflow = totalContentH > maxBodyH + 1f && cat.CollapseProgress > 0.98;
            pl.BodyClipRect = new RectangleF(px, py + headH, panelW, clampedBodyH);
            pl.Bounds = new RectangleF(px, py, panelW, headH + clampedBodyH);

            if (pl.HasOverflow)
            {
                float trackPad = _tokens.Rem(0.25);
                float trackH = Math.Max(20f, clampedBodyH - trackPad * 2f);
                float thumbH = Math.Max(_tokens.Rem(1.5), trackH * (clampedBodyH / totalContentH));
                float thumbY = py + headH + trackPad + ((float)cat.ScrollOffset / Math.Max(1f, maxScroll)) * Math.Max(0f, trackH - thumbH);
                pl.ScrollThumbRect = new RectangleF(px + panelW - _tokens.Rem(0.3125), thumbY, _tokens.Rem(0.1875), thumbH);
            }

            _panelLayouts.Add(pl);
        }
    }

    private void BuildConfigPopoverLayout(int viewportW, int viewportH)
    {
        float popW = _tokens.Rem(12.5);
        float headH = _tokens.Rem(1.875);
        float padX = _tokens.Rem(0.75);
        float innerW = popW - padX * 2f;
        float bodyH = MeasureWellHeight(_configParams, innerW, isConfig: true);
        float totalH = headH + bodyH;

        float left = _islandLayout.ConfigBtn.Right - popW;
        float top = _islandLayout.ConfigBtn.Bottom + _tokens.Rem(0.5);
        left = Math.Clamp(left, 10f, Math.Max(10f, viewportW - popW - 10f));
        if (top + totalH > viewportH - 12f) top = Math.Max(10f, _islandLayout.Bounds.Top - totalH - 6f);

        _configLayout.Bounds = new RectangleF(MathF.Round(left), MathF.Round(top), MathF.Round(popW), MathF.Round(totalH));
        _configLayout.HeaderRect = new RectangleF(_configLayout.Bounds.X, _configLayout.Bounds.Y, _configLayout.Bounds.Width, headH);
        _configLayout.Params.Clear();

        float wy = _configLayout.Bounds.Y + headH + _tokens.Rem(0.625);
        LayoutParamList(_configParams, null, true, _configLayout.Bounds.X + padX, ref wy, innerW, _configLayout.Params);

        wy += _tokens.Rem(0.56);
        float kbH = _tokens.Rem(1.375);
        float pillW = _tokens.Rem(3.4);
        _configLayout.KeybindPillRect = new RectangleF(_configLayout.Bounds.X + padX + innerW - pillW, wy, pillW, kbH);
        wy += kbH + _tokens.Rem(0.4375);
        _configLayout.ResetBtnRect = new RectangleF(_configLayout.Bounds.X + padX, wy, innerW, kbH);
    }

    private float MeasureWellHeight(IReadOnlyList<ParamDescriptor> list, float width, bool isConfig = false)
    {
        float h = isConfig ? _tokens.Rem(0.625) : _tokens.Rem(0.5);
        float gap = isConfig ? _tokens.Rem(0.625) : _tokens.Rem(0.5);
        bool first = true;

        foreach (var p in list)
        {
            float vis = (float)GetParamVisAnim(p).Value;
            if (vis <= 0.001f) continue;
            if (!first) h += gap * vis;
            first = false;
            h += MeasureParamHeight(p) * vis;
        }

        if (!first) h += _tokens.Rem(0.56);
        float kbH = _tokens.Rem(1.375);
        h += kbH + _tokens.Rem(0.4375) + kbH + _tokens.Rem(0.625);
        return h;
    }

    private float MeasureParamHeight(ParamDescriptor p)
    {
        if (p.Kind == ParamKind.Group)
        {
            float headH = _tokens.Rem(1.375);
            float exp = (float)GetGroupExpandAnim(p).Value;
            if (exp <= 0.001f) return headH;

            float childH = _tokens.Rem(0.32);
            bool first = true;
            foreach (var c in p.Children)
            {
                float cVis = (float)GetParamVisAnim(c).Value;
                if (cVis <= 0.001f) continue;
                if (!first) childH += _tokens.Rem(0.5) * cVis;
                first = false;
                childH += MeasureParamHeight(c) * cVis;
            }
            childH += _tokens.Rem(0.18);
            return headH + childH * exp;
        }

        return p.Kind switch
        {
            ParamKind.Bool => _tokens.Rem(1.25),
            ParamKind.Float => _tokens.Rem(2.85),
            ParamKind.Input when p.InputMode != InputMode.Text => _tokens.Rem(2.70),
            _ => _tokens.Rem(2.55)
        };
    }

    private void LayoutParamList(
        IReadOnlyList<ParamDescriptor> list,
        ModuleInstance? mod,
        bool isConfig,
        float x,
        ref float y,
        float width,
        List<ParamLayout> target)
    {
        float gap = isConfig ? _tokens.Rem(0.625) : _tokens.Rem(0.5);
        bool first = true;

        foreach (var p in list)
        {
            float vis = (float)GetParamVisAnim(p).Value;
            if (vis <= 0.001f) continue;

            if (!first) y += gap * vis;
            first = false;

            float startY = y;
            var pl = new ParamLayout { Param = p, OwnerModule = mod, IsConfigParam = isConfig };

            if (p.Kind == ParamKind.Group)
            {
                float headH = _tokens.Rem(1.375);
                pl.GroupHeaderRect = new RectangleF(x, y, width, headH);
                float exp = (float)GetGroupExpandAnim(p).Value;
                float groupTotalH = MeasureParamHeight(p) * vis;

                if (exp > 0.001f)
                {
                    float cy = y + headH + _tokens.Rem(0.32);
                    float indent = _tokens.Rem(0.6875);
                    LayoutParamList(p.Children, mod, false, x + indent, ref cy, width - indent, pl.Children);
                }

                y = startY + groupTotalH;
                pl.Bounds = new RectangleF(x, startY, width, groupTotalH);
                target.Add(pl);
                continue;
            }

            float fullH = MeasureParamHeight(p);
            float curH = fullH * vis;
            pl.Bounds = new RectangleF(x, y, width, curH);

            if (p.Kind == ParamKind.Bool)
            {
                float swW = _tokens.Rem(1.75), swH = _tokens.Rem(0.9375);
                pl.InteractiveRect = new RectangleF(x + width - swW, y + (fullH - swH) * 0.5f, swW, swH);
            }
            else if (p.Kind == ParamKind.Float)
            {
                float trackY = y + _tokens.Rem(1.05);
                float trackH = _tokens.Rem(0.85);
                pl.InteractiveRect = new RectangleF(x, trackY, width, trackH);
                pl.ValueRect = new RectangleF(x + width * 0.3f, trackY + trackH - _tokens.Rem(0.05), width * 0.4f, _tokens.Rem(0.95));
            }
            else
            {
                float ctrlH = p.Kind == ParamKind.Input && p.InputMode != InputMode.Text ? _tokens.Rem(1.625) : _tokens.Rem(1.5);
                pl.InteractiveRect = new RectangleF(x, y + fullH - ctrlH, width, ctrlH);
                if (p.Kind == ParamKind.Input && p.InputMode != InputMode.Text)
                {
                    float ebSz = _tokens.Rem(0.95);
                    pl.EditBtnRect = new RectangleF(x + width - ebSz, y, ebSz, ebSz);
                }
            }

            y += curH;
            target.Add(pl);
        }
    }

    private void UpdateOverlayBounds(int viewportW, int viewportH)
    {
        if (_overlay == null) return;
        RectangleF? live = FindLiveAnchorRect(_overlay.Param, _overlay.OwnerModule, _overlay.IsConfigParam);
        if (live.HasValue) _overlay.AnchorRect = live.Value;

        var a = _overlay.AnchorRect;
        float w = _overlay.Kind switch
        {
            OverlayKind.ColorPicker => _tokens.Rem(13.375),
            OverlayKind.GradientPicker => _tokens.Rem(14.5),
            OverlayKind.InputPicker => Math.Max(a.Width, _tokens.Rem(15.5)),
            _ => _overlay.CustomMinWidth > 0f ? Math.Max(a.Width, _overlay.CustomMinWidth) : a.Width
        };

        float h = _overlay.Kind switch
        {
            OverlayKind.ColorPicker => _tokens.Rem(13.9),
            OverlayKind.GradientPicker => _tokens.Rem(18.3),
            OverlayKind.InputPicker => _tokens.Rem(15.2),
            _ => ComputeDropdownHeight(_overlay)
        };

        float left = _overlay.AlignLeft ? a.Left : (w <= a.Width + 2f ? a.Left : a.Right - w);
        float top = a.Bottom + 4f;
        left = Math.Clamp(left, 10f, Math.Max(10f, viewportW - w - 10f));
        if (top + h > viewportH - 14f) top = Math.Max(10f, a.Top - h - 4f);
        _overlay.Bounds = new RectangleF(MathF.Round(left), MathF.Round(top), MathF.Round(w), MathF.Round(h));
    }

    private static bool IsLongDropdown(OverlayPopupState ov)
        => ov.AlwaysSearch || ov.Param.Options.Count > 6;

    private float ComputeDropdownHeight(OverlayPopupState ov)
    {
        bool isLong = IsLongDropdown(ov);
        bool isMulti = ov.Param.Kind == ParamKind.Multi;
        int visibleCount = Math.Min(7, Math.Max(1, GetFilteredOptions(ov).Count));
        float rowH = _tokens.Rem(1.5625);
        float gap = _tokens.Rem(0.1875);
        float h = _tokens.Rem(0.625) + visibleCount * rowH + Math.Max(0, visibleCount - 1) * gap;
        if (isLong) h += _tokens.Rem(1.85);
        if (isLong && isMulti) h += _tokens.Rem(1.55);
        return h;
    }

    private List<string> GetFilteredOptions(OverlayPopupState ov)
    {
        string q = ov.FilterQuery.Trim();
        if (string.IsNullOrEmpty(q)) return ov.Param.Options.ToList();
        return ov.Param.Options.Where(o => o.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private RectangleF? FindLiveAnchorRect(ParamDescriptor param, ModuleInstance? mod, bool isConfig)
    {
        if (_overlay != null && _overlay.IsHudWidgetsPicker && param == _hudWidgetsMultiParam)
        {
            BuildHudEditorDockLayout(_lastViewportW, _lastViewportH);
            return _hudDockWidgetsBtn;
        }
        if (isConfig) return FindParamRectInList(_configLayout.Params, param);
        foreach (var pl in _panelLayouts)
        {
            foreach (var ml in pl.Modules)
            {
                if (ml.Module != mod) continue;
                RectangleF? found = FindParamRectInList(ml.Params, param);
                return found is RectangleF rect ? OffsetPanelAnchor(pl, rect) : null;
            }
        }
        return null;
    }

    private static RectangleF? FindParamRectInList(List<ParamLayout> list, ParamDescriptor target)
    {
        foreach (var pl in list)
        {
            if (pl.Param == target) return pl.InteractiveRect;
            if (pl.Children.Count > 0)
            {
                var found = FindParamRectInList(pl.Children, target);
                if (found.HasValue) return found;
            }
        }
        return null;
    }
}
