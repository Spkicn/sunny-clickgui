using System.Runtime.InteropServices;
using Sunny.ClickGui.Runtime;

namespace Sunny.ClickGui.Platform;

public enum MouseButton
{
    Left,
    Right,
    Middle
}

public sealed class OverlayWindow : IDisposable
{
    private const string ClassName = "SunnyClickGuiDCompWindow";
    private readonly WndProcDelegate _wndProc;
    private IntPtr _hwnd;
    private bool _visible;
    private bool _passive;
    private DisplayTopologySnapshot? _displayTopology;

    public IntPtr Handle => _hwnd;
    public int ScreenLeft { get; private set; }
    public int ScreenTop { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int WorkAreaRight { get; private set; }
    public int WorkAreaBottom { get; private set; }
    public bool IsVisible => _visible;
    public bool IsPassiveMode => _visible && _passive;

    public event Action<float, float>? PointerMoved;
    public event Action? PointerLeft;
    public event Action<float, float, MouseButton, bool>? PointerDown;
    public event Action<float, float, MouseButton>? PointerUp;
    public event Action<float, float, MouseButton>? DoubleClicked;
    public event Action<float, float, int>? MouseWheel;
    public event Action<int, bool>? KeyDown;
    public event Action<char>? CharTyped;
    public event Action? Closed;
    /// <summary>Raised after a monitor/work-area topology change resized the overlay in place.</summary>
    public event Action? DisplayChanged;

    private bool _trackingMouseLeave;

    public OverlayWindow()
    {
        _wndProc = WndProc;
    }

    public void Create()
    {
        try { SetProcessDpiAwarenessContext((IntPtr)(-4)); } catch { }

        RefreshDisplayMetrics();
        var topology = _displayTopology!.Value;
        GuiLog.Write("Overlay display " + $"{ScreenLeft},{ScreenTop} {Width}x{Height}; " +
            $"primaryWork={WorkAreaRight}x{WorkAreaBottom}; monitors=" +
            string.Join(",", topology.Monitors.Select(m => $"{m.Right - m.Left}x{m.Bottom - m.Top}@({m.Left},{m.Top})/{m.DpiX}x{m.DpiY}dpi{(m.IsPrimary ? "/primary" : string.Empty)}")));

        IntPtr hInst = GetModuleHandle(null);
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            style = CS_DBLCLKS,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInst,
            hCursor = LoadCursorW(IntPtr.Zero, (IntPtr)IDC_ARROW),
            lpszClassName = ClassName
        };
        RegisterClassExW(ref wc);

        // WS_EX_NOACTIVATE keeps the game (or whichever window was active) in the foreground.
        // The overlay is still a normal mouse target and gets its keyboard input from HotkeyManager.
        uint exStyle = WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOREDIRECTIONBITMAP | WS_EX_NOACTIVATE;
        uint style = WS_POPUP;

        _hwnd = CreateWindowExW(
            exStyle,
            ClassName,
            "Sunny ClickGUI",
            style,
            ScreenLeft,
            ScreenTop,
            Width,
            Height,
            IntPtr.Zero,
            IntPtr.Zero,
            hInst,
            IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException($"CreateWindowExW failed: {Marshal.GetLastWin32Error()}");
        }

        // Required on Win32 HWNDs for Windows.UI.Composition HostBackdropBrush to receive live desktop pixels.
        EnableHostBackdrop(_hwnd);
    }

    private static void EnableHostBackdrop(IntPtr hwnd)
    {
        var accent = new ACCENT_POLICY
        {
            AccentState = 5, // ACCENT_ENABLE_HOSTBACKDROP
            AccentFlags = 0,
            GradientColor = 0,
            AnimationId = 0
        };
        int size = Marshal.SizeOf<ACCENT_POLICY>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new WINDOWCOMPOSITIONATTRIBDATA
            {
                Attribute = 19, // WCA_ACCENT_POLICY
                Data = ptr,
                SizeOfData = size
            };
            SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>
    /// Re-reads the physical monitor union and the primary work area. The whole desktop stays a
    /// single 96-DPI pixel canvas; per-monitor DPI is never allowed to virtualize mouse input or
    /// shrink the spanning window. Tests cover negative-origin, vertical and mixed-DPI layouts.
    /// </summary>
    public void RefreshDisplayMetrics()
    {
        var next = DisplayTopology.Capture();
        _displayTopology = next;
        ScreenLeft = next.Left;
        ScreenTop = next.Top;
        Width = Math.Max(800, next.Width);
        Height = Math.Max(600, next.Height);
        WorkAreaRight = Math.Clamp(next.WorkRight, 200, Width);
        WorkAreaBottom = Math.Clamp(next.WorkBottom, 200, Height);
    }

    public void RefreshWorkArea() => RefreshDisplayMetrics();

    public void ShowOverlay()
    {
        if (_hwnd == IntPtr.Zero) return;
        SetClickThrough(false);
        // Never activate on show: the previously focused window must keep focus.
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        _visible = true;
        _passive = false;
    }

    /// <summary>
    /// Shows the overlay in click-through, non-activating HUD mode (used for notifications while ClickGUI is closed).
    /// </summary>
    public void ShowPassiveOverlay()
    {
        if (_hwnd == IntPtr.Zero) return;
        SetClickThrough(true);
        if (!_visible)
        {
            ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
            _visible = true;
        }
        _passive = true;
    }

    public void HideOverlay()
    {
        if (_hwnd == IntPtr.Zero) return;
        ShowWindow(_hwnd, SW_HIDE);
        _visible = false;
        _passive = false;
    }

    private void SetClickThrough(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero) return;
        long style = GetWindowLongPtrW(_hwnd, GWL_EXSTYLE).ToInt64();
        // WS_EX_TRANSPARENT only enables cross-process DWM click-through when paired with WS_EX_LAYERED.
        // WS_EX_NOACTIVATE is part of the base window style (both interactive and passive).
        long mask = WS_EX_LAYERED | WS_EX_TRANSPARENT;
        long next = clickThrough ? (style | mask) : (style & ~mask);
        if (next != style)
        {
            SetWindowLongPtrW(_hwnd, GWL_EXSTYLE, new IntPtr(next));
            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }
    }

    public void RunMessageLoop(Func<bool> onTick)
    {
        while (true)
        {
            while (PeekMessageW(out MSG msg, IntPtr.Zero, 0, 0, PM_REMOVE))
            {
                if (msg.message == WM_QUIT) return;
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }

            if (!onTick())
            {
                // Yield cleanly when idle so CPU stays near 0%
                MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 16, QS_ALLINPUT);
            }
        }
    }

    public void RequestQuit()
    {
        if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    public void WakeUp()
    {
        if (_hwnd != IntPtr.Zero) PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_NCHITTEST:
                if (_passive) return (IntPtr)HTTRANSPARENT;
                break;
            case WM_MOUSEACTIVATE:
                // Clicks must be delivered to the overlay without activating it or moving focus.
                return (IntPtr)MA_NOACTIVATE;
            case WM_MOUSEMOVE:
                if (!_trackingMouseLeave)
                {
                    var tme = new TRACKMOUSEEVENT
                    {
                        cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                        dwFlags = TME_LEAVE,
                        hwndTrack = hwnd
                    };
                    TrackMouseEvent(ref tme);
                    _trackingMouseLeave = true;
                }
                PointerMoved?.Invoke(GetX(lParam), GetY(lParam));
                return IntPtr.Zero;
            case WM_MOUSELEAVE:
                _trackingMouseLeave = false;
                PointerLeft?.Invoke();
                return IntPtr.Zero;
            case WM_LBUTTONDOWN:
                SetCapture(hwnd);
                PointerDown?.Invoke(GetX(lParam), GetY(lParam), MouseButton.Left, IsShiftDown());
                return IntPtr.Zero;
            case WM_LBUTTONUP:
                ReleaseCapture();
                PointerUp?.Invoke(GetX(lParam), GetY(lParam), MouseButton.Left);
                return IntPtr.Zero;
            case WM_LBUTTONDBLCLK:
                DoubleClicked?.Invoke(GetX(lParam), GetY(lParam), MouseButton.Left);
                return IntPtr.Zero;
            case WM_RBUTTONDOWN:
            case WM_RBUTTONDBLCLK:
                PointerDown?.Invoke(GetX(lParam), GetY(lParam), MouseButton.Right, IsShiftDown());
                return IntPtr.Zero;
            case WM_RBUTTONUP:
                PointerUp?.Invoke(GetX(lParam), GetY(lParam), MouseButton.Right);
                return IntPtr.Zero;
            case WM_MOUSEWHEEL:
                int delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                GetCursorPos(out POINT pt);
                ScreenToClient(hwnd, ref pt);
                MouseWheel?.Invoke(pt.X, pt.Y, delta);
                return IntPtr.Zero;
            case WM_KEYDOWN:
            case WM_SYSKEYDOWN:
                bool ctrl = (GetKeyState(VK_CONTROL) & 0x8000) != 0;
                KeyDown?.Invoke((int)wParam.ToInt64(), ctrl);
                return IntPtr.Zero;
            case WM_CHAR:
                char ch = (char)wParam.ToInt64();
                CharTyped?.Invoke(ch);
                return IntPtr.Zero;
            case WM_CLOSE:
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WM_DPICHANGED:
                // DefWindowProc applies the suggested DPI-scaled window rectangle. This overlay
                // deliberately spans the full physical monitor union and renders with SetDpi(96),
                // so accepting that rectangle would shrink it and misalign mixed-DPI monitors.
                GuiLog.Write($"Overlay WM_DPICHANGED dpi={(wParam.ToInt64() & 0xFFFF)}x{((wParam.ToInt64() >> 16) & 0xFFFF)}; physical canvas kept");
                return IntPtr.Zero;
            case WM_DISPLAYCHANGE:
                RefreshTopologyAfterDisplayChange();
                return IntPtr.Zero;
            case WM_SETTINGCHANGE:
                if (wParam.ToInt64() == SPI_SETWORKAREA) RefreshTopologyAfterDisplayChange();
                return IntPtr.Zero;
            case WM_DESTROY:
                Closed?.Invoke();
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void RefreshTopologyAfterDisplayChange()
    {
        var old = _displayTopology;
        RefreshDisplayMetrics();
        var current = _displayTopology!.Value;
        if (old.HasValue && old.Value.Left == current.Left && old.Value.Top == current.Top &&
            old.Value.Width == current.Width && old.Value.Height == current.Height &&
            old.Value.WorkRight == current.WorkRight && old.Value.WorkBottom == current.WorkBottom) return;

        if (_hwnd != IntPtr.Zero)
        {
            SetWindowPos(_hwnd, IntPtr.Zero, ScreenLeft, ScreenTop, Width, Height,
                SWP_NOZORDER | SWP_NOACTIVATE);
        }
        GuiLog.Write($"Overlay topology changed -> {ScreenLeft},{ScreenTop} {Width}x{Height}; primaryWork={WorkAreaRight}x{WorkAreaBottom}");
        try { DisplayChanged?.Invoke(); }
        catch (Exception ex) { GuiLog.Write($"Overlay DisplayChanged handler failed: {ex.Message}"); }
    }

    private static float GetX(IntPtr lParam) => (short)(lParam.ToInt64() & 0xFFFF);
    private static float GetY(IntPtr lParam) => (short)((lParam.ToInt64() >> 16) & 0xFFFF);
    private static bool IsShiftDown() => (GetKeyState(VK_SHIFT) & 0x8000) != 0;

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }

    private const uint CS_DBLCLKS = 0x0008;
    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TRANSPARENT = 0x00000020;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_LAYERED = 0x00080000;
    private const uint WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const uint WS_EX_NOACTIVATE = 0x08000000;
    private const int GWL_EXSTYLE = -20;
    private const int HTTRANSPARENT = -1;
    private const int MA_NOACTIVATE = 3;
    private const uint WM_MOUSEACTIVATE = 0x0021;
    private const uint WM_NCHITTEST = 0x0084;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int IDC_ARROW = 32512;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const uint SPI_GETWORKAREA = 0x0030;
    private const uint PM_REMOVE = 0x0001;
    private const uint QS_ALLINPUT = 0x04FF;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;

    private const uint WM_DESTROY = 0x0002;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_QUIT = 0x0012;
    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_CHAR = 0x0102;
    private const uint WM_SYSKEYDOWN = 0x0104;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint WM_DISPLAYCHANGE = 0x007E;
    private const uint WM_DPICHANGED = 0x02E0;
    private const uint SPI_SETWORKAREA = 0x002F;
    private const uint WM_MOUSEMOVE = 0x0200;
    private const uint WM_LBUTTONDOWN = 0x0201;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONDOWN = 0x0204;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_RBUTTONDBLCLK = 0x0206;
    private const uint WM_MOUSEWHEEL = 0x020A;
    private const uint WM_MOUSELEAVE = 0x02A3;
    private const uint TME_LEAVE = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public uint cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [StructLayout(LayoutKind.Sequential)]
    private struct ACCENT_POLICY
    {
        public int AccentState;
        public int AccentFlags;
        public uint GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint MsgWaitForMultipleObjects(uint nCount, IntPtr pHandles, bool fWaitAll, uint dwMilliseconds, uint dwWakeMask);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadCursorW(IntPtr hInstance, IntPtr lpCursorName);
    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, out RECT pvParam, uint fWinIni);
}
