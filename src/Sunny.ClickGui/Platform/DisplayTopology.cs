using System.Runtime.InteropServices;

namespace Sunny.ClickGui.Platform;

/// <summary>One physical-pixel monitor rectangle and its effective (per-monitor) DPI.</summary>
internal readonly record struct DisplayMonitor(
    int Left, int Top, int Right, int Bottom,
    int WorkLeft, int WorkTop, int WorkRight, int WorkBottom,
    uint DpiX, uint DpiY, bool IsPrimary);

/// <summary>
/// Bounds of the union of all monitors plus the primary monitor's work area, expressed in the
/// overlay's own top-left-relative physical-pixel canvas. No DPI virtualization is applied.
/// </summary>
internal readonly record struct DisplayTopologySnapshot(
    int Left, int Top, int Width, int Height, int WorkRight, int WorkBottom,
    IReadOnlyList<DisplayMonitor> Monitors)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
}

internal static class DisplayTopology
{
    // Kept pure so mixed-DPI/negative-origin layouts can be covered without physical monitors.
    // All coordinates are physical pixels; DPI is carried only as metadata for the effective
    // per-monitor scale. The overlay deliberately renders in a 96-DPI pixel canvas so an
    // element has the same physical size and the same hit target on every monitor.
    public static DisplayTopologySnapshot FromMonitors(IReadOnlyList<DisplayMonitor> monitors)
    {
        if (monitors.Count == 0) throw new ArgumentException("At least one monitor is required.", nameof(monitors));

        int left = monitors.Min(m => m.Left);
        int top = monitors.Min(m => m.Top);
        int right = monitors.Max(m => m.Right);
        int bottom = monitors.Max(m => m.Bottom);
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        if (!monitors.Any(m => m.IsPrimary)) primary = monitors[0];

        return new DisplayTopologySnapshot(
            left, top, Math.Max(1, right - left), Math.Max(1, bottom - top),
            primary.WorkRight - left, primary.WorkBottom - top, monitors.ToArray());
    }

    public static DisplayTopologySnapshot Capture()
    {
        var monitors = new List<DisplayMonitor>();
        MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdc, ref RECT monitorRect, IntPtr data) =>
        {
            var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfoW(hMonitor, ref info))
            {
                uint dpiX = 96, dpiY = 96;
                try
                {
                    if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint x, out uint y) == 0 &&
                        x > 0 && y > 0)
                    {
                        dpiX = x;
                        dpiY = y;
                    }
                }
                catch (EntryPointNotFoundException) { }
                catch (DllNotFoundException) { }

                monitors.Add(new DisplayMonitor(
                    info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom,
                    info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom,
                    dpiX, dpiY, (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
            }
            return true;
        };

        if (EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero) && monitors.Count > 0)
        {
            return FromMonitors(monitors);
        }

        // Extremely defensive fallback: same primary-screen metrics the old overlay used.
        int left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int width = Math.Max(800, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int height = Math.Max(600, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        int workRight = width, workBottom = height;
        if (SystemParametersInfoW(SPI_GETWORKAREA, 0, out RECT work, 0) && work.Right > work.Left && work.Bottom > work.Top)
        {
            workRight = work.Right - left;
            workBottom = work.Bottom - top;
        }
        return new DisplayTopologySnapshot(left, top, width, height, workRight, workBottom, Array.Empty<DisplayMonitor>());
    }

    private const uint MONITORINFOF_PRIMARY = 1;
    private const uint MDT_EFFECTIVE_DPI = 0;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const uint SPI_GETWORKAREA = 0x0030;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, uint dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint action, uint param, out RECT rect, uint flags);
}
