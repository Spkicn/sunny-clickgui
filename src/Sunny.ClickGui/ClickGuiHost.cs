using System.Collections.Concurrent;
using System.Diagnostics;
using Sunny.ClickGui.Platform;
using Sunny.ClickGui.Rendering.Transition;
using Sunny.ClickGui.Runtime;
using Sunny.ClickGui.UI;

namespace Sunny.ClickGui;

/// <summary>
/// Public entry point for hosting the decoupled Sunny ClickGUI overlay framework.
/// </summary>
public sealed class ClickGuiHost : IDisposable
{
    public ModuleRegistry Registry { get; }
    public ConfigStore ConfigStore { get; }

    private readonly ClickGuiEngine _engine;
    private readonly ConcurrentQueue<KeyStroke> _pendingUiKeys = new();
    private OverlayWindow? _window;
    private D2DRenderHost? _renderer;
    private HotkeyManager? _hotkeys;
    private FramePerfRecorder? _perf;
    private volatile bool _toggleRequested;
    private volatile string? _pendingGlobalKey;

    public ClickGuiHost(ModuleRegistry registry, ConfigStore? configStore = null)
    {
        Registry = registry;
        Registry.RegisterFrameworkModules();
        ConfigStore = configStore ?? new ConfigStore();
        _engine = new ClickGuiEngine(registry, ConfigStore);
    }

    public void Run(bool autoShow = false)
    {
        _window = new OverlayWindow();
        _window.Create();
        _perf = FramePerfRecorder.TryCreateFromEnvironment();
        _engine.SetOwnerWindow(_window.Handle);
        _engine.SetNotificationAnchor(_window.WorkAreaRight, _window.WorkAreaBottom);
        _engine.ComputeDefaultPanelPositions(_window.Width, _window.Height);
        ConfigStore.Load(Registry);
        _engine.SyncConfigSchemaFromAppearance();
        _engine.SnapAllAnimationsToCurrentState();
        if (!autoShow) _engine.SnapClosed();

        Registry.Context.NotificationRequested += _ => _window?.WakeUp();
        Registry.Context.ToggleClickGuiRequested += () =>
        {
            _toggleRequested = true;
            _window?.WakeUp();
        };

        _renderer = new D2DRenderHost();
        _renderer.InitializeForHwnd(_window.Handle, _window.Width, _window.Height);
        _window.DisplayChanged += HandleDisplayChanged;

        _window.PointerMoved += (x, y) => _engine.HandlePointerMove(x, y, _window.Width, _window.Height);
        _window.PointerLeft += () => _engine.HandlePointerLeave();
        _window.PointerDown += (x, y, btn, shift) => _engine.HandlePointerDown(x, y, btn, shift, _window.Width, _window.Height);
        _window.PointerUp += (x, y, btn) => _engine.HandlePointerUp(x, y, btn);
        _window.DoubleClicked += (x, y, btn) => _engine.HandleDoubleClick(x, y, btn, _window.Width, _window.Height);
        _window.MouseWheel += (x, y, delta) => _engine.HandleMouseWheel(x, y, delta);
        _window.KeyDown += (vk, ctrl) =>
        {
            if (!_engine.HandleKeyDown(vk, ctrl, _window.Width, _window.Height) && vk == 0x1B && _engine.IsOpen)
            {
                HideOverlay();
            }
        };
        _window.CharTyped += ch => _engine.HandleCharTyped(ch);
        _window.Closed += () =>
        {
            if (_hotkeys != null) _hotkeys.CaptureKeyboard = false;
            HotkeyManager.ResetTextComposition();
        };

        _hotkeys = new HotkeyManager();
        // The overlay is deliberately never activated (WS_EX_NOACTIVATE), so normal WM_KEYDOWN/
        // WM_CHAR messages never reach it. While it is open the reusable low-level hook captures
        // key-downs, queues them for the UI thread and swallows them before the game sees them.
        _hotkeys.CapturedKeyDown += stroke =>
        {
            _pendingUiKeys.Enqueue(stroke);
            _window?.WakeUp();
        };
        _hotkeys.KeyPressed += key =>
        {
            if (_engine.IsRecordingKeybind) return;
            if (!string.IsNullOrEmpty(Registry.Appearance.GuiKeybind) &&
                string.Equals(key, Registry.Appearance.GuiKeybind, StringComparison.OrdinalIgnoreCase))
            {
                _toggleRequested = true;
                _window?.WakeUp();
            }
            else
            {
                _pendingGlobalKey = key;
                _window?.WakeUp();
            }
        };
        _hotkeys.Install();

        if (autoShow) ShowOverlay();

        _window.RunMessageLoop(() =>
        {
            while (_pendingUiKeys.TryDequeue(out KeyStroke stroke))
            {
                if (_engine.IsOpen) HandleCapturedKeyStroke(stroke);
            }

            if (_toggleRequested)
            {
                _toggleRequested = false;
                if (_engine.IsOpen && !_engine.IsClosing) HideOverlay();
                else ShowOverlay();
            }

            string? gk = _pendingGlobalKey;
            if (gk != null)
            {
                _pendingGlobalKey = null;
                _engine.HandleGlobalHotkey(gk);
            }

            // If ClickGUI is closed, wake the non-activating click-through overlay for a
            // notification, or keep it alive for an opted-in desktop HUD widget.
            bool hasPassiveContent = _engine.HasActiveNotifications || _engine.HasDesktopHud;
            if (!_engine.IsOpen && !_engine.IsClosing && hasPassiveContent && !_window.IsVisible)
            {
                _renderer.CaptureDesktopSnapshot(_window.ScreenLeft, _window.ScreenTop);
                _window.ShowPassiveOverlay();
                _engine.MarkDirty();
            }

            if (!_window.IsVisible) return false;

            bool perfFrameWasClosing = _engine.IsClosing;
            bool needsFrame = _engine.TickAnimations();
            if (needsFrame)
            {
                long perfFrameStart = _perf != null ? Stopwatch.GetTimestamp() : 0;
                _engine.PrepareBackdrop(_renderer);
                _engine.PrepareTransitionBlur(_renderer);
                _renderer.RenderFrame(host => _engine.Render(host));
                _perf?.Frame(perfFrameStart, perfFrameWasClosing);
            }

            // Never keep a transparent click-through window around with nothing to show.
            if (_window.IsPassiveMode && !_engine.IsOpen && !_engine.IsClosing && !_engine.HasActiveNotifications && !_engine.HasDesktopHud)
            {
                if (!needsFrame)
                {
                    _renderer.RenderFrame(host => _engine.Render(host));
                }
                _window.HideOverlay();
                return false;
            }

            return needsFrame;
        });

        _perf?.Mark("loop-exit");
        _perf?.Dispose();
        _perf = null;
        ConfigStore.Save(Registry);
    }

    /// <summary>
    /// Renders one deterministic frame to PNG. <paramref name="kind"/> plus
    /// <paramref name="animElapsedMs"/>/<paramref name="animOpen"/> sample any mid-transition
    /// frame of a profile; leaving the defaults reproduces the legacy fully-open snapshot.
    /// </summary>
    public void RenderOffscreen(
        string outputPath,
        int width = 1400,
        int height = 900,
        bool demo = false,
        double? fadeOverride = null,
        TransitionKind kind = TransitionKind.SplitTether,
        double animElapsedMs = -1.0,
        bool animOpen = true,
        bool hudEditor = false)
    {
        using var renderer = new D2DRenderHost();
        renderer.InitializeOffscreen(width, height);
        _engine.ComputeDefaultPanelPositions(width, height);
        _engine.SnapOpenForRender(demo, fadeOverride);
        _engine.RebuildLayout(width, height);
        if (hudEditor)
        {
            _engine.SetActiveView(1, animate: false);
            _engine.RebuildLayout(width, height);
        }
        if (kind != TransitionKind.Classic)
        {
            // A negative time means the caller did not ask for a mid-transition sample: land on the
            // endpoint for the requested direction instead of t = 0 (1e9 clamps to the last frame).
            double sampleMs = animElapsedMs >= 0.0 ? animElapsedMs : 1e9;
            _engine.SetTransitionFrame(kind, animOpen, sampleMs);
        }
        _engine.PrepareBackdrop(renderer);
        _engine.PrepareTransitionBlur(renderer);
        renderer.RenderOffscreenToPng(outputPath, host => _engine.Render(host));
        GuiLog.Write($"Rendered offscreen snapshot -> {outputPath} ({width}x{height})");
    }

    /// <summary>Selects the open/close animation profile used by the live overlay.</summary>
    public void SetTransitionKind(TransitionKind kind) => _engine.SetTransitionKind(kind);

    private void ShowOverlay()
    {
        if (_window == null || _renderer == null) return;
        if (!_window.IsVisible || _window.IsPassiveMode)
        {
            // Temporarily hide passive HUD before BitBlt so notifications are not baked into desktop blur
            if (_window.IsPassiveMode) _window.HideOverlay();
            _renderer.CaptureDesktopSnapshot(_window.ScreenLeft, _window.ScreenTop);
            _window.ShowOverlay();
        }
        _engine.BeginOpen();
        _perf?.Mark("show");
        if (_hotkeys != null) _hotkeys.CaptureKeyboard = true;
        HotkeyManager.ResetTextComposition();
    }

    private void HideOverlay()
    {
        if (_window == null || !_engine.IsOpen || _engine.IsClosing) return;
        _perf?.Mark("hide");
        _engine.BeginClose(() =>
        {
            if (_hotkeys != null) _hotkeys.CaptureKeyboard = false;
            HotkeyManager.ResetTextComposition();
            ConfigStore.Save(Registry);
            if (_engine.HasActiveNotifications || _engine.HasDesktopHud)
            {
                // Keep the resident clean backdrop: no hide/capture/show cycle when returning to
                // the desktop HUD, so the transition and later metric repaints stay flicker-free.
                _window.ShowPassiveOverlay();
                _engine.MarkDirty();
            }
            else
            {
                _window.HideOverlay();
                _perf?.Mark("hidden");
            }
        });
    }

    /// <summary>
    /// Keeps the full physical-pixel overlay, renderer, panels and notification anchors coherent
    /// after a monitor is added/removed/reconfigured, the taskbar work area moves, or Windows sends
    /// a per-monitor DPI change. Coordinates stay relative to the primary screen / virtual origin,
    /// including negative origins when a monitor lies left of or above the primary monitor.
    /// </summary>
    private void HandleDisplayChanged()
    {
        if (_window == null || _renderer == null) return;
        bool resized = _renderer.Resize(_window.Width, _window.Height);
        _engine.SetNotificationAnchor(_window.WorkAreaRight, _window.WorkAreaBottom);
        if (resized)
        {
            _engine.ComputeDefaultPanelPositions(_window.Width, _window.Height);
            // A visible overlay has an old-sized desktop capture (or passive notification). Hide
            // it for the GDI capture so its own DirectComposition content is not baked into the
            // backdrop, then restore the same no-activate/passive modality without touching focus.
            if (_window.IsVisible && !_renderer.UsesLiveBackdrop)
            {
                bool wasPassive = _window.IsPassiveMode;
                _window.HideOverlay();
                _renderer.CaptureDesktopSnapshot(_window.ScreenLeft, _window.ScreenTop);
                if (wasPassive) _window.ShowPassiveOverlay(); else _window.ShowOverlay();
            }
        }
        _engine.MarkDirty();
        _window.WakeUp();
    }

    private void HandleCapturedKeyStroke(KeyStroke stroke)
    {
        if (_window == null) return;

        string? label = HotkeyManager.FormatVirtualKey(stroke.VirtualKey, stroke.ScanCode);
        bool recording = _engine.IsRecordingKeybind;
        bool guiHotkey = !recording && !stroke.IsRepeat && !string.IsNullOrEmpty(label) &&
            !string.IsNullOrEmpty(Registry.Appearance.GuiKeybind) &&
            string.Equals(label, Registry.Appearance.GuiKeybind, StringComparison.OrdinalIgnoreCase);

        // Match the ordering of the old focused path: the hook-level toggle fires before the
        // key-down reaches the GUI, while a keybind recording session owns every key instead.
        if (guiHotkey)
        {
            _toggleRequested = true;
            _window.WakeUp();
        }

        bool handled = _engine.HandleKeyDown(stroke.VirtualKey, stroke.CtrlHeld, _window.Width, _window.Height);

        if (!recording && !guiHotkey && !string.IsNullOrEmpty(label))
        {
            _engine.HandleGlobalHotkey(label);
        }

        if (!handled && stroke.VirtualKey == 0x1B && _engine.IsOpen)
        {
            HideOverlay();
            return;
        }

        // A focused window would receive WM_CHAR after the key-down. Synthesize that text here;
        // control characters (Enter, Backspace, Ctrl shortcuts) are handled by HandleKeyDown above.
        foreach (char ch in HotkeyManager.TranslateToText(stroke))
        {
            if (!char.IsControl(ch)) _engine.HandleCharTyped(ch);
        }
    }

    public void Dispose()
    {
        _hotkeys?.Dispose();
        _renderer?.Dispose();
        _window?.Dispose();
        _perf?.Dispose();
        _perf = null;
    }
}
