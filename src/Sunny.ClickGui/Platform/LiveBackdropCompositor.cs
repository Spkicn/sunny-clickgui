using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Sunny.ClickGui.Runtime;
using Vortice.DXGI;
using Windows.Graphics.Effects;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace Sunny.ClickGui.Platform;

/// <summary>
/// Real-time DWM frosted-glass backdrop host built on Windows.UI.Composition HostBackdropBrush.
/// Composites live desktop Gaussian-blurred rounded surfaces directly on the GPU without GDI
/// screen capture, CPU pixel loops, or fullscreen blur bitmap caches.
/// </summary>
internal sealed class LiveBackdropCompositor : IDisposable
{
    private readonly Compositor _compositor;
    private readonly DesktopWindowTarget _target;
    private readonly ContainerVisual _rootVisual;
    private readonly SpriteVisual _fullscreenVisual;
    private readonly ContainerVisual _surfaceContainer;
    private readonly SpriteVisual _foregroundVisual;
    private readonly CompositionBackdropBrush _hostBackdropBrush;
    private readonly CompositionEffectBrush _screenBlurBrush;
    private readonly CompositionEffectBrush _panelBlurBrush;
    private readonly ICompositionSurface _swapChainSurface;
    private readonly CompositionSurfaceBrush _swapChainBrush;
    private readonly List<SurfaceSlot> _surfacePool = new();

    private IntPtr _dispatcherQueueController;
    private int _activeSurfaceCount;
    private float _fullscreenOpacity;
    private float _appliedFullscreenOpacity = -1f;
    private bool _fullscreenVisible;
    private float _lastPanelBlurSigma = -1f;
    private bool _blurEnabled = true;
    private bool _disposed;

    private sealed class SurfaceSlot : IDisposable
    {
        public SpriteVisual Visual { get; }
        public CompositionRoundedRectangleGeometry Geometry { get; }
        public CompositionGeometricClip Clip { get; }

        private float _x, _y, _w, _h, _r, _opacity;
        private bool _initialized;
        private bool _visible;

        public SurfaceSlot(Compositor compositor, CompositionBrush brush)
        {
            Visual = compositor.CreateSpriteVisual();
            Visual.Brush = brush;
            Visual.IsVisible = false;
            Geometry = compositor.CreateRoundedRectangleGeometry();
            Clip = compositor.CreateGeometricClip(Geometry);
            Visual.Clip = Clip;
        }

        public void Update(float x, float y, float w, float h, float r, float opacity)
        {
            // Only mutate WinRT visual properties when values actually change to prevent
            // redundant DWM composition invalidations during hover/telemetry repaints.
            if (!_initialized || MathF.Abs(_x - x) > 0.05f || MathF.Abs(_y - y) > 0.05f)
            {
                _x = x;
                _y = y;
                Visual.Offset = new Vector3(x, y, 0f);
            }
            if (!_initialized || MathF.Abs(_w - w) > 0.05f || MathF.Abs(_h - h) > 0.05f)
            {
                _w = w;
                _h = h;
                var size = new Vector2(w, h);
                Visual.Size = size;
                Geometry.Size = size;
            }
            if (!_initialized || MathF.Abs(_r - r) > 0.05f)
            {
                _r = r;
                Geometry.CornerRadius = new Vector2(r, r);
            }
            if (!_initialized || MathF.Abs(_opacity - opacity) > 0.002f)
            {
                _opacity = opacity;
                Visual.Opacity = opacity;
            }
            _initialized = true;
            if (!_visible)
            {
                _visible = true;
                Visual.IsVisible = true;
            }
        }

        public void Hide()
        {
            if (_visible)
            {
                _visible = false;
                Visual.IsVisible = false;
            }
        }

        public void Dispose()
        {
            Visual.Clip = null;
            Visual.Brush = null;
            Clip.Dispose();
            Geometry.Dispose();
            Visual.Dispose();
        }
    }

    private LiveBackdropCompositor(
        IntPtr dispatcherQueueController,
        Compositor compositor,
        DesktopWindowTarget target,
        ContainerVisual rootVisual,
        SpriteVisual fullscreenVisual,
        ContainerVisual surfaceContainer,
        SpriteVisual foregroundVisual,
        CompositionBackdropBrush hostBackdropBrush,
        CompositionEffectBrush screenBlurBrush,
        CompositionEffectBrush panelBlurBrush,
        ICompositionSurface swapChainSurface,
        CompositionSurfaceBrush swapChainBrush)
    {
        _dispatcherQueueController = dispatcherQueueController;
        _compositor = compositor;
        _target = target;
        _rootVisual = rootVisual;
        _fullscreenVisual = fullscreenVisual;
        _surfaceContainer = surfaceContainer;
        _foregroundVisual = foregroundVisual;
        _hostBackdropBrush = hostBackdropBrush;
        _screenBlurBrush = screenBlurBrush;
        _panelBlurBrush = panelBlurBrush;
        _swapChainSurface = swapChainSurface;
        _swapChainBrush = swapChainBrush;
    }

    public static LiveBackdropCompositor? TryCreate(IntPtr hwnd, IDXGISwapChain1 swapChain, int width, int height)
    {
        IntPtr dqc = IntPtr.Zero;
        try
        {
            var opts = new DispatcherQueueOptions
            {
                dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
                threadType = 2,   // DQTYPE_THREAD_CURRENT
                apartmentType = 2 // DQTAT_COM_STA
            };
            int dqHr = Native.CreateDispatcherQueueController(opts, out dqc);
            if (dqHr != 0 && dqHr != unchecked((int)0x80070005))
            {
                dqc = IntPtr.Zero;
            }

            var compositor = new Compositor();
            IntPtr compositorAbi = MarshalInspectable<Compositor>.FromManaged(compositor);

            DesktopWindowTarget target;
            ICompositionSurface swapChainSurface;
            try
            {
                target = CreateDesktopWindowTarget(compositorAbi, hwnd, isTopmost: true);
                swapChainSurface = CreateSwapChainSurface(compositorAbi, swapChain.NativePointer);
            }
            finally
            {
                Marshal.Release(compositorAbi);
            }

            var hostBackdrop = compositor.CreateHostBackdropBrush();
            var wrappers = GraphicsEffectComWrappers.Instance;

            // 1. Subtle fullscreen veil blur when ClickGUI is open (sigma = 3.2, static)
            var screenBlurDef = new NativeEffect(
                name: "ScreenBlur",
                clsid: NativeEffect.ClsidGaussianBlur,
                properties: new (string, object)[]
                {
                    ("BlurAmount", 3.2f),
                    ("Optimization", 1u),
                    ("BorderMode", 1u)
                },
                source: new CompositionEffectSourceParameter("backdrop"));

            using var screenFactory = CreateEffectFactory(compositor, wrappers, screenBlurDef, null);
            var screenBrush = screenFactory.CreateBrush();
            screenBrush.SetSourceParameter("backdrop", hostBackdrop);

            // 2. Direct HostBackdropBrush -> GaussianBlur for cards/popovers/HUD
            var panelBlurDef = new NativeEffect(
                name: "Blur",
                clsid: NativeEffect.ClsidGaussianBlur,
                properties: new (string, object)[]
                {
                    ("BlurAmount", 15.0f),
                    ("Optimization", 1u), // Balanced
                    ("BorderMode", 1u)    // Hard (required for HostBackdropBrush)
                },
                source: new CompositionEffectSourceParameter("backdrop"));

            using var panelFactory = CreateEffectFactory(compositor, wrappers, panelBlurDef, new[] { "Blur.BlurAmount" });
            var panelBrush = panelFactory.CreateBrush();
            panelBrush.SetSourceParameter("backdrop", hostBackdrop);

            var size = new Vector2(width, height);
            var root = compositor.CreateContainerVisual();
            root.Size = size;

            var fullscreenVisual = compositor.CreateSpriteVisual();
            fullscreenVisual.Size = size;
            fullscreenVisual.Brush = screenBrush;
            fullscreenVisual.Opacity = 0f;
            fullscreenVisual.IsVisible = false;

            var surfaceContainer = compositor.CreateContainerVisual();
            surfaceContainer.Size = size;

            var swapChainBrush = compositor.CreateSurfaceBrush(swapChainSurface);
            swapChainBrush.Stretch = CompositionStretch.Fill;

            var foregroundVisual = compositor.CreateSpriteVisual();
            foregroundVisual.Size = size;
            foregroundVisual.Brush = swapChainBrush;

            root.Children.InsertAtTop(fullscreenVisual);
            root.Children.InsertAtTop(surfaceContainer);
            root.Children.InsertAtTop(foregroundVisual);
            target.Root = root;

            GuiLog.Write("LiveBackdropCompositor initialized (DWM HostBackdropBrush real-time blur active)");
            return new LiveBackdropCompositor(
                dqc,
                compositor,
                target,
                root,
                fullscreenVisual,
                surfaceContainer,
                foregroundVisual,
                hostBackdrop,
                screenBrush,
                panelBrush,
                swapChainSurface,
                swapChainBrush);
        }
        catch (Exception ex)
        {
            if (dqc != IntPtr.Zero) Marshal.Release(dqc);
            GuiLog.Write($"LiveBackdropCompositor unavailable, falling back to static capture: {ex.Message}");
            return null;
        }
    }

    public void Resize(int width, int height)
    {
        if (_disposed) return;
        var size = new Vector2(Math.Max(1, width), Math.Max(1, height));
        _rootVisual.Size = size;
        _fullscreenVisual.Size = size;
        _surfaceContainer.Size = size;
        _foregroundVisual.Size = size;
    }

    public void UpdatePanelBlur(double blurRadiusPx)
    {
        if (_disposed) return;
        double clamped = Math.Clamp(blurRadiusPx, 0.0, 48.0);
        _blurEnabled = clamped >= 0.5;
        if (!_blurEnabled) return;

        // Keep sigma in DWM HostBackdropBrush's stable hardware kernel range (0.5 .. 24.0).
        float sigma = (float)Math.Clamp(clamped * 0.50, 0.5, 24.0);
        if (MathF.Abs(_lastPanelBlurSigma - sigma) < 0.1f) return;
        _lastPanelBlurSigma = sigma;
        _panelBlurBrush.Properties.InsertScalar("Blur.BlurAmount", sigma);
    }

    public void BeginFrame()
    {
        if (_disposed) return;
        _activeSurfaceCount = 0;
        _fullscreenOpacity = 0f;
    }

    public void SetFullscreenBlur(float opacity)
    {
        if (_disposed) return;
        _fullscreenOpacity = Math.Clamp(opacity, 0f, 1f);
    }

    public void AddSurface(RectangleF rect, float radius, float opacity)
    {
        if (_disposed || !_blurEnabled || opacity <= 0.005f || rect.Width <= 0.5f || rect.Height <= 0.5f) return;

        SurfaceSlot slot;
        if (_activeSurfaceCount < _surfacePool.Count)
        {
            slot = _surfacePool[_activeSurfaceCount];
        }
        else
        {
            slot = new SurfaceSlot(_compositor, _panelBlurBrush);
            _surfacePool.Add(slot);
            _surfaceContainer.Children.InsertAtTop(slot.Visual);
        }
        _activeSurfaceCount++;

        float r = Math.Clamp(radius, 0f, MathF.Min(rect.Width, rect.Height) * 0.5f);
        slot.Update(rect.X, rect.Y, rect.Width, rect.Height, r, Math.Clamp(opacity, 0f, 1f));
    }

    public void EndFrame()
    {
        if (_disposed) return;

        bool showFull = _fullscreenOpacity > 0.005f;
        if (showFull != _fullscreenVisible)
        {
            _fullscreenVisible = showFull;
            _fullscreenVisual.IsVisible = showFull;
        }
        if (showFull && MathF.Abs(_appliedFullscreenOpacity - _fullscreenOpacity) > 0.002f)
        {
            _appliedFullscreenOpacity = _fullscreenOpacity;
            _fullscreenVisual.Opacity = _fullscreenOpacity;
        }

        for (int i = _activeSurfaceCount; i < _surfacePool.Count; i++)
        {
            _surfacePool[i].Hide();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var slot in _surfacePool) slot.Dispose();
        _surfacePool.Clear();

        _target.Root = null;
        _foregroundVisual.Brush = null;
        _fullscreenVisual.Brush = null;

        _swapChainBrush.Dispose();
        (_swapChainSurface as IDisposable)?.Dispose();
        _panelBlurBrush.Dispose();
        _screenBlurBrush.Dispose();
        _hostBackdropBrush.Dispose();
        _foregroundVisual.Dispose();
        _surfaceContainer.Dispose();
        _fullscreenVisual.Dispose();
        _rootVisual.Dispose();
        _target.Dispose();
        _compositor.Dispose();

        if (_dispatcherQueueController != IntPtr.Zero)
        {
            Marshal.Release(_dispatcherQueueController);
            _dispatcherQueueController = IntPtr.Zero;
        }
    }

    private static CompositionEffectFactory CreateEffectFactory(
        Compositor compositor,
        GraphicsEffectComWrappers wrappers,
        NativeEffect effect,
        IEnumerable<string>? animatableProperties)
    {
        IntPtr abi = wrappers.GetOrCreateComInterfaceForObject(effect, CreateComInterfaceFlags.None);
        try
        {
            var winrtEffect = MarshalInterface<IGraphicsEffect>.FromAbi(abi);
            return animatableProperties != null
                ? compositor.CreateEffectFactory(winrtEffect, animatableProperties)
                : compositor.CreateEffectFactory(winrtEffect);
        }
        finally
        {
            Marshal.Release(abi);
        }
    }

    private static unsafe DesktopWindowTarget CreateDesktopWindowTarget(IntPtr compositorAbi, IntPtr hwnd, bool isTopmost)
    {
        Guid iid = new("29E691FA-4567-4DCA-B319-D0F207EB6807"); // ICompositorDesktopInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(compositorAbi, ref iid, out IntPtr interop));
        try
        {
            IntPtr* vtbl = *(IntPtr**)interop;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)vtbl[3];
            IntPtr targetAbi = IntPtr.Zero;
            Marshal.ThrowExceptionForHR(fn(interop, hwnd, isTopmost ? 1 : 0, &targetAbi));
            try
            {
                return MarshalInspectable<DesktopWindowTarget>.FromAbi(targetAbi);
            }
            finally
            {
                if (targetAbi != IntPtr.Zero) Marshal.Release(targetAbi);
            }
        }
        finally
        {
            Marshal.Release(interop);
        }
    }

    private static unsafe ICompositionSurface CreateSwapChainSurface(IntPtr compositorAbi, IntPtr swapChainPtr)
    {
        Guid iid = new("25297D5C-3AD4-4C9C-B5CF-E36A38512330"); // ICompositorInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(compositorAbi, ref iid, out IntPtr interop));
        try
        {
            IntPtr* vtbl = *(IntPtr**)interop;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)vtbl[4];
            IntPtr surfaceAbi = IntPtr.Zero;
            Marshal.ThrowExceptionForHR(fn(interop, swapChainPtr, &surfaceAbi));
            try
            {
                return MarshalInterface<ICompositionSurface>.FromAbi(surfaceAbi);
            }
            finally
            {
                if (surfaceAbi != IntPtr.Zero) Marshal.Release(surfaceAbi);
            }
        }
        finally
        {
            Marshal.Release(interop);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    private static class Native
    {
        [DllImport("CoreMessaging.dll")]
        public static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr dispatcherQueueController);

        [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll", CharSet = CharSet.Unicode)]
        public static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);
    }

    private sealed class NativeEffect
    {
        public static readonly Guid ClsidSaturation = new("5CB2D9CF-327D-459F-A0CE-40C0B2086BF7");
        public static readonly Guid ClsidGaussianBlur = new("1FEB6D69-2FE6-4AC9-8C58-1D7F93E7A6A5");

        public string Name { get; set; }
        public Guid Clsid { get; }
        public (string Name, object Value)[] Properties { get; }
        public object Source { get; }

        public NativeEffect(string name, Guid clsid, (string Name, object Value)[] properties, object source)
        {
            Name = name;
            Clsid = clsid;
            Properties = properties;
            Source = source;
        }
    }

    private sealed unsafe class GraphicsEffectComWrappers : ComWrappers
    {
        private static readonly Guid IID_IInspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
        private static readonly Guid IID_IPropertyValue = new("4BD682DD-7554-40E9-9A9B-82654EDE7E62");
        private static readonly Guid IID_IGraphicsEffect = new("CB51C0CE-8FE6-4636-B202-861FAA07D8F3");
        private static readonly Guid IID_IGraphicsEffectSource = new("2D8F9DDC-4339-4EB9-9216-F9DEB75658A2");
        private static readonly Guid IID_IGraphicsEffectD2D1Interop = new("2FC57384-A068-44D7-A331-30982FCF7177");

        private static readonly ComInterfaceEntry* s_entries;
        public static GraphicsEffectComWrappers Instance { get; } = new();

        static GraphicsEffectComWrappers()
        {
            GetIUnknownImpl(out IntPtr fpQi, out IntPtr fpAddRef, out IntPtr fpRelease);

            var eff = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(GraphicsEffectComWrappers), sizeof(IntPtr) * 8);
            eff[0] = fpQi; eff[1] = fpAddRef; eff[2] = fpRelease;
            eff[3] = (IntPtr)(delegate* unmanaged<IntPtr, uint*, Guid**, int>)&GetIids;
            eff[4] = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr*, int>)&GetRuntimeClassName;
            eff[5] = (IntPtr)(delegate* unmanaged<IntPtr, int*, int>)&GetTrustLevel;
            eff[6] = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr*, int>)&GetName;
            eff[7] = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int>)&PutName;

            var src = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(GraphicsEffectComWrappers), sizeof(IntPtr) * 6);
            src[0] = fpQi; src[1] = fpAddRef; src[2] = fpRelease;
            src[3] = eff[3]; src[4] = eff[4]; src[5] = eff[5];

            var interop = (IntPtr*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(GraphicsEffectComWrappers), sizeof(IntPtr) * 9);
            interop[0] = fpQi; interop[1] = fpAddRef; interop[2] = fpRelease;
            interop[3] = (IntPtr)(delegate* unmanaged<IntPtr, Guid*, int>)&GetEffectId;
            interop[4] = (IntPtr)(delegate* unmanaged<IntPtr, char*, uint*, uint*, int>)&GetNamedPropertyMapping;
            interop[5] = (IntPtr)(delegate* unmanaged<IntPtr, uint*, int>)&GetPropertyCount;
            interop[6] = (IntPtr)(delegate* unmanaged<IntPtr, uint, IntPtr*, int>)&GetProperty;
            interop[7] = (IntPtr)(delegate* unmanaged<IntPtr, uint, IntPtr*, int>)&GetSource;
            interop[8] = (IntPtr)(delegate* unmanaged<IntPtr, uint*, int>)&GetSourceCount;

            s_entries = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(GraphicsEffectComWrappers), sizeof(ComInterfaceEntry) * 4);
            s_entries[0] = new ComInterfaceEntry { IID = IID_IGraphicsEffect, Vtable = (IntPtr)eff };
            s_entries[1] = new ComInterfaceEntry { IID = IID_IGraphicsEffectSource, Vtable = (IntPtr)src };
            s_entries[2] = new ComInterfaceEntry { IID = IID_IGraphicsEffectD2D1Interop, Vtable = (IntPtr)interop };
            s_entries[3] = new ComInterfaceEntry { IID = IID_IInspectable, Vtable = (IntPtr)eff };
        }

        protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
        {
            if (obj is NativeEffect)
            {
                count = 4;
                return s_entries;
            }
            count = 0;
            return null;
        }

        protected override object? CreateObject(IntPtr externalComObject, CreateObjectFlags flags) => null;
        protected override void ReleaseObjects(System.Collections.IEnumerable objects) { }

        [UnmanagedCallersOnly]
        private static int GetIids(IntPtr thisPtr, uint* iidCount, Guid** iids)
        {
            *iidCount = 0; *iids = null; return 0;
        }

        [UnmanagedCallersOnly]
        private static int GetRuntimeClassName(IntPtr thisPtr, IntPtr* className)
        {
            var eff = ComInterfaceDispatch.GetInstance<NativeEffect>((ComInterfaceDispatch*)thisPtr);
            return Native.WindowsCreateString(eff.Name, eff.Name.Length, out *className);
        }

        [UnmanagedCallersOnly]
        private static int GetTrustLevel(IntPtr thisPtr, int* trustLevel)
        {
            *trustLevel = 0; return 0;
        }

        [UnmanagedCallersOnly]
        private static int GetName(IntPtr thisPtr, IntPtr* name)
        {
            var eff = ComInterfaceDispatch.GetInstance<NativeEffect>((ComInterfaceDispatch*)thisPtr);
            return Native.WindowsCreateString(eff.Name, eff.Name.Length, out *name);
        }

        [UnmanagedCallersOnly]
        private static int PutName(IntPtr thisPtr, IntPtr name) => 0;

        [UnmanagedCallersOnly]
        private static int GetEffectId(IntPtr thisPtr, Guid* id)
        {
            var eff = ComInterfaceDispatch.GetInstance<NativeEffect>((ComInterfaceDispatch*)thisPtr);
            *id = eff.Clsid;
            return 0;
        }

        [UnmanagedCallersOnly]
        private static int GetNamedPropertyMapping(IntPtr thisPtr, char* namePtr, uint* index, uint* mapping)
        {
            try
            {
                var eff = ComInterfaceDispatch.GetInstance<NativeEffect>((ComInterfaceDispatch*)thisPtr);
                string name = Marshal.PtrToStringUni((IntPtr)namePtr) ?? string.Empty;
                for (uint i = 0; i < eff.Properties.Length; i++)
                {
                    if (string.Equals(eff.Properties[i].Name, name, StringComparison.Ordinal))
                    {
                        *index = i;
                        *mapping = 1;
                        return 0;
                    }
                }
                return unchecked((int)0x80070057);
            }
            catch { return unchecked((int)0x80004005); }
        }

        [UnmanagedCallersOnly]
        private static int GetPropertyCount(IntPtr thisPtr, uint* count)
        {
            var eff = ComInterfaceDispatch.GetInstance<NativeEffect>((ComInterfaceDispatch*)thisPtr);
            *count = (uint)eff.Properties.Length;
            return 0;
        }

        [UnmanagedCallersOnly]
        private static int GetProperty(IntPtr thisPtr, uint index, IntPtr* value)
        {
            try
            {
                var eff = ComInterfaceDispatch.GetInstance<NativeEffect>((ComInterfaceDispatch*)thisPtr);
                if (index >= eff.Properties.Length) return unchecked((int)0x80070057);
                object raw = eff.Properties[index].Value;
                object pv = raw switch
                {
                    float f => Windows.Foundation.PropertyValue.CreateSingle(f),
                    uint u => Windows.Foundation.PropertyValue.CreateUInt32(u),
                    int n => Windows.Foundation.PropertyValue.CreateInt32(n),
                    _ => throw new NotSupportedException()
                };
                IntPtr insp = MarshalInspectable<object>.FromManaged(pv);
                Guid iidPv = IID_IPropertyValue;
                int hr = Marshal.QueryInterface(insp, ref iidPv, out IntPtr pvPtr);
                Marshal.Release(insp);
                if (hr != 0) return hr;
                *value = pvPtr;
                return 0;
            }
            catch { return unchecked((int)0x80004005); }
        }

        [UnmanagedCallersOnly]
        private static int GetSource(IntPtr thisPtr, uint index, IntPtr* source)
        {
            try
            {
                var eff = ComInterfaceDispatch.GetInstance<NativeEffect>((ComInterfaceDispatch*)thisPtr);
                if (index != 0) return unchecked((int)0x80070057);
                if (eff.Source is NativeEffect child)
                {
                    *source = Instance.GetOrCreateComInterfaceForObject(child, CreateComInterfaceFlags.None);
                    return 0;
                }
                if (eff.Source is IGraphicsEffectSource winrtSrc)
                {
                    *source = MarshalInterface<IGraphicsEffectSource>.FromManaged(winrtSrc);
                    return 0;
                }
                return unchecked((int)0x80070057);
            }
            catch { return unchecked((int)0x80004005); }
        }

        [UnmanagedCallersOnly]
        private static int GetSourceCount(IntPtr thisPtr, uint* count)
        {
            *count = 1;
            return 0;
        }
    }
}
