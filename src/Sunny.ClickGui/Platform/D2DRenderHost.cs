using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Sunny.ClickGui.Runtime;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct2D1.Effects;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WIC;
using D2DAlphaMode = Vortice.DCommon.AlphaMode;
using D2DBitmapInterpolationMode = Vortice.Direct2D1.BitmapInterpolationMode;
using D2DBorderMode = Vortice.Direct2D1.BorderMode;
using D2DFactoryType = Vortice.Direct2D1.FactoryType;
using D2DPixelFormat = Vortice.DCommon.PixelFormat;
using D2DTextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode;
using D3DFeatureLevel = Vortice.Direct3D.FeatureLevel;
using DxgiAlphaMode = Vortice.DXGI.AlphaMode;

namespace Sunny.ClickGui.Platform;

public sealed class D2DRenderHost : IDisposable
{
    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private IDXGISwapChain1? _swapChain;
    private IDCompositionDevice? _dcompDevice;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;
    private LiveBackdropCompositor? _liveBackdrop;
    private readonly Stack<float> _backdropOpacityStack = new();
    private float _currentBackdropOpacity = 1f;

    private ID2D1Factory1? _d2dFactory;
    private ID2D1Device? _d2dDevice;
    private ID2D1DeviceContext? _dc;
    private IDWriteFactory? _dwrite;

    private ID2D1Bitmap1? _backdropRaw;
    private ID2D1Bitmap1? _backdropBlurred;
    private ID2D1Bitmap1? _backdropScreenBlur;
    private ID2D1BitmapBrush? _grainBrush;
    private double _lastBlurRadius = -1;
    private bool _screenBlurDirty = true;
    private bool _isLiveDesktopMode;

    private readonly Dictionary<(string Font, float Size, FontWeight Weight), IDWriteTextFormat> _textFormats = new();
    private readonly Dictionary<Color4, ID2D1SolidColorBrush> _brushes = new();

    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool UsesLiveBackdrop => _liveBackdrop != null;
    public ID2D1DeviceContext Context => _dc ?? throw new InvalidOperationException("D2DRenderHost not initialized.");
    public ID2D1Factory1 Factory => _d2dFactory ?? throw new InvalidOperationException("D2DRenderHost not initialized.");
    public IDWriteFactory DirectWrite => _dwrite ?? throw new InvalidOperationException("D2DRenderHost not initialized.");

    public void InitializeForHwnd(IntPtr hwnd, int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _isLiveDesktopMode = true;

        CreateDeviceResources();

        using var dxgiDevice = _d3dDevice!.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var dxgiFactory = adapter.GetParent<IDXGIFactory2>();

        var swapDesc = new SwapChainDescription1
        {
            Width = Width,
            Height = Height,
            Format = Format.B8G8R8A8_UNorm,
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            SampleDescription = new SampleDescription(1, 0),
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = DxgiAlphaMode.Premultiplied
        };

        _swapChain = dxgiFactory.CreateSwapChainForComposition(_d3dDevice, swapDesc);
        _liveBackdrop = LiveBackdropCompositor.TryCreate(hwnd, _swapChain, Width, Height);
        if (_liveBackdrop == null)
        {
            _dcompDevice = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
            _dcompDevice.CreateTargetForHwnd(hwnd, true, out _dcompTarget);
            _dcompVisual = _dcompDevice.CreateVisual();
            _dcompVisual.SetContent(_swapChain);
            _dcompTarget!.SetRoot(_dcompVisual);
            _dcompDevice.Commit();
        }

        CreateGrainBrush();
    }

    public void InitializeOffscreen(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        _isLiveDesktopMode = false;

        CreateDeviceResources();
        CreateGrainBrush();
    }

    private void CreateDeviceResources()
    {
        var flags = DeviceCreationFlags.BgraSupport;
        var levels = new[] { D3DFeatureLevel.Level_11_1, D3DFeatureLevel.Level_11_0, D3DFeatureLevel.Level_10_1, D3DFeatureLevel.Level_10_0 };

        // Prefer Hardware GPU, fall back seamlessly to WARP software device
        var hr = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            flags,
            levels,
            out _d3dDevice,
            out _d3dContext);

        if (hr.Failure || _d3dDevice == null)
        {
            D3D11.D3D11CreateDevice(
                null,
                DriverType.Warp,
                flags,
                levels,
                out _d3dDevice,
                out _d3dContext).CheckError();
            GuiLog.Write("D2DRenderHost initialized with WARP fallback");
        }
        else
        {
            GuiLog.Write("D2DRenderHost initialized with Hardware D3D11");
        }

        _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(D2DFactoryType.SingleThreaded);
        using var dxgiDevice = _d3dDevice!.QueryInterface<IDXGIDevice>();
        _d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
        _dc = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _dc.SetDpi(96f, 96f);
        _dc.AntialiasMode = AntialiasMode.PerPrimitive;
        _dc.TextAntialiasMode = D2DTextAntialiasMode.Grayscale;

        _dwrite = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        try
        {
            // Crisp symmetric grayscale text rendering matching Chrome/VS Code on transparent DComp surfaces
            using var renderParams = _dwrite.CreateCustomRenderingParams(
                gamma: 1.8f,
                enhancedContrast: 0.5f,
                clearTypeLevel: 0.0f,
                pixelGeometry: PixelGeometry.Flat,
                renderingMode: RenderingMode.NaturalSymmetric);
            _dc.TextRenderingParams = renderParams;
        }
        catch
        {
            // Keep default params if custom creation is unavailable
        }
    }

    public void CaptureDesktopSnapshot(int screenLeft, int screenTop)
    {
        // Live DWM HostBackdropBrush composites real-time desktop pixels directly on the GPU.
        if (_liveBackdrop != null || _dc == null || Width <= 0 || Height <= 0) return;

        // Capture underlying desktop pixels via GDI BitBlt into a BGRA buffer for real backdrop blur
        try
        {
            IntPtr hdcScreen = GetDC(IntPtr.Zero);
            IntPtr hdcMem = CreateCompatibleDC(hdcScreen);

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = Width,
                    biHeight = -Height, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            IntPtr hBitmap = CreateDIBSection(hdcScreen, ref bmi, 0, out IntPtr bitsPtr, IntPtr.Zero, 0);
            if (hBitmap != IntPtr.Zero && bitsPtr != IntPtr.Zero)
            {
                IntPtr oldObj = SelectObject(hdcMem, hBitmap);
                BitBlt(hdcMem, 0, 0, Width, Height, hdcScreen, screenLeft, screenTop, SRCCOPY);
                SelectObject(hdcMem, oldObj);

                // Force opaque alpha on captured desktop pixels
                unsafe
                {
                    byte* p = (byte*)bitsPtr;
                    int total = Width * Height * 4;
                    for (int i = 3; i < total; i += 4) p[i] = 255;
                }

                _backdropRaw?.Dispose();
                var props = new BitmapProperties1(
                    new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
                    96f, 96f,
                    BitmapOptions.None);
                _backdropRaw = _dc.CreateBitmap(new Size(Width, Height), bitsPtr, Width * 4, props);
                _lastBlurRadius = -1;
                _screenBlurDirty = true;

                DeleteObject(hBitmap);
            }

            DeleteDC(hdcMem);
            ReleaseDC(IntPtr.Zero, hdcScreen);
        }
        catch (Exception ex)
        {
            GuiLog.Write($"CaptureDesktopSnapshot fallback: {ex.Message}");
        }
    }

    public void EnsureBlurredBackdrop(double blurRadiusPx, bool renderSyntheticIfNoCapture)
    {
        if (_liveBackdrop != null)
        {
            _liveBackdrop.UpdatePanelBlur(blurRadiusPx);
            return;
        }
        if (_dc == null) return;

        if (_backdropRaw == null && renderSyntheticIfNoCapture)
        {
            BuildSyntheticBackdrop();
        }

        if (_backdropRaw == null) return;

        // Subtle fullscreen background blur (built once per desktop capture, zero per-frame blur cost)
        if (_screenBlurDirty || _backdropScreenBlur == null)
        {
            _screenBlurDirty = false;
            if (_backdropScreenBlur == null)
            {
                var sbProps = new BitmapProperties1(
                    new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
                    96f, 96f,
                    BitmapOptions.Target);
                _backdropScreenBlur = _dc.CreateBitmap(new Size(Width, Height), sbProps);
            }

            var prevT = _dc.Target;
            _dc.Target = _backdropScreenBlur;
            _dc.BeginDraw();
            _dc.Clear(new Color4(0.04f, 0.05f, 0.07f, 1f));
            try
            {
                using var screenBlur = new GaussianBlur(_dc);
                screenBlur.SetInput(0, _backdropRaw, true);
                screenBlur.StandardDeviation = 3.2f;
                screenBlur.Optimization = GaussianBlurOptimization.Quality;
                screenBlur.BorderMode = D2DBorderMode.Soft;
                _dc.DrawImage(screenBlur);
            }
            catch
            {
                var full = new RectangleF(0, 0, Width, Height);
                _dc.DrawBitmap(_backdropRaw, full, 1f, D2DBitmapInterpolationMode.Linear, full);
            }
            _dc.EndDraw();
            _dc.Target = prevT;
        }

        double clampedBlur = Math.Clamp(blurRadiusPx, 4.0, 56.0);
        if (_backdropBlurred != null && Math.Abs(_lastBlurRadius - clampedBlur) < 0.5)
        {
            return;
        }

        _lastBlurRadius = clampedBlur;

        // Reuse existing blurred target bitmap to avoid GPU allocation churn during slider drag
        if (_backdropBlurred == null)
        {
            var targetProps = new BitmapProperties1(
                new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
                96f, 96f,
                BitmapOptions.Target);
            _backdropBlurred = _dc.CreateBitmap(new Size(Width, Height), targetProps);
        }

        var prevTarget = _dc.Target;
        _dc.Target = _backdropBlurred;
        _dc.BeginDraw();
        _dc.Clear(new Color4(0.04f, 0.05f, 0.07f, 1f));

        try
        {
            // Match prototype-gemini: saturate(160%) + high-quality smooth Gaussian blur
            using var sat = new Saturation(_dc);
            sat.SetInput(0, _backdropRaw, true);
            sat.Value = 1.55f;

            using var blur = new GaussianBlur(_dc);
            blur.SetInputEffect(0, sat, true);
            blur.StandardDeviation = (float)(clampedBlur * 0.55);
            blur.Optimization = GaussianBlurOptimization.Quality;
            blur.BorderMode = D2DBorderMode.Soft;
            _dc.DrawImage(blur);
        }
        catch
        {
            var full = new RectangleF(0, 0, Width, Height);
            _dc.DrawBitmap(_backdropRaw, full, 1f, D2DBitmapInterpolationMode.Linear, full);
        }

        _dc.EndDraw();
        _dc.Target = prevTarget;
    }

    private void BuildSyntheticBackdrop()
    {
        if (_dc == null) return;
        _backdropRaw?.Dispose();
        _screenBlurDirty = true;
        var props = new BitmapProperties1(
            new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.Target);
        _backdropRaw = _dc.CreateBitmap(new Size(Width, Height), props);

        var prevTarget = _dc.Target;
        _dc.Target = _backdropRaw;
        _dc.BeginDraw();

        // Atmospheric fallback backdrop for offscreen --render verification
        using var skyBrush = CreateLinearGradientBrush(
            new Vector2(0, 0), new Vector2(0, Height),
            (0.00f, new Color4(0.102f, 0.133f, 0.200f, 1f)),
            (0.38f, new Color4(0.153f, 0.196f, 0.278f, 1f)),
            (0.72f, new Color4(0.204f, 0.204f, 0.271f, 1f)),
            (1.00f, new Color4(0.118f, 0.129f, 0.176f, 1f)));
        _dc.FillRectangle(new RectangleF(0, 0, Width, Height), skyBrush);

        using var blueLight = CreateRadialGradientBrush(
            new Vector2(Width * 0.66f, Height * 0.24f), Width * 0.44f, Height * 0.46f,
            (0f, new Color4(0.518f, 0.675f, 0.910f, 0.40f)),
            (1f, new Color4(0.518f, 0.675f, 0.910f, 0f)));
        _dc.FillRectangle(new RectangleF(0, 0, Width, Height), blueLight);

        using var warmLight = CreateRadialGradientBrush(
            new Vector2(Width * 0.22f, Height * 0.62f), Width * 0.40f, Height * 0.42f,
            (0f, new Color4(0.839f, 0.596f, 0.518f, 0.32f)),
            (1f, new Color4(0.839f, 0.596f, 0.518f, 0f)));
        _dc.FillRectangle(new RectangleF(0, 0, Width, Height), warmLight);

        _dc.EndDraw();
        _dc.Target = prevTarget;
    }

    private void CreateGrainBrush()
    {
        if (_dc == null) return;
        // Ultra-fine, low-contrast optical micro-frost grain (avoids harsh TV-static noise)
        const int sz = 256;
        var data = new byte[sz * sz * 4];
        var rng = new Random(421337);
        for (int i = 0; i < data.Length; i += 4)
        {
            // Triangular distribution centered tightly around soft luminance
            int n = (rng.Next(0, 128) + rng.Next(0, 128)) / 2;
            byte a = (byte)Math.Clamp(n, 0, 110);
            data[i] = a;
            data[i + 1] = a;
            data[i + 2] = a;
            data[i + 3] = a;
        }

        var props = new BitmapProperties1(
            new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.None);
        unsafe
        {
            fixed (byte* ptr = data)
            {
                using var bmp = _dc.CreateBitmap(new Size(sz, sz), (IntPtr)ptr, sz * 4, props);
                _grainBrush?.Dispose();
                _grainBrush = _dc.CreateBitmapBrush(bmp, new BitmapBrushProperties1
                {
                    ExtendModeX = ExtendMode.Wrap,
                    ExtendModeY = ExtendMode.Wrap,
                    InterpolationMode = Vortice.Direct2D1.InterpolationMode.Linear
                });
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct NativeD2DGradientStop
    {
        public float Position;
        public float R;
        public float G;
        public float B;
        public float A;
    }

    /// <summary>
    /// Creates an ID2D1GradientStopCollection using tight 20-byte native D2D1_GRADIENT_STOP layout,
    /// avoiding the 32-byte SIMD padding ABI mismatch in Vortice.Direct2D1 2.4.2 on .NET 6.
    /// </summary>
    public unsafe ID2D1GradientStopCollection CreateNativeGradientStops(ReadOnlySpan<(float Pos, Color4 Color)> stops)
    {
        var nativeStops = new NativeD2DGradientStop[stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            var c = stops[i].Color;
            nativeStops[i] = new NativeD2DGradientStop
            {
                Position = stops[i].Pos,
                R = c.R,
                G = c.G,
                B = c.B,
                A = c.A
            };
        }

        IntPtr rtPtr = _dc!.NativePointer;
        IntPtr* vtbl = *(IntPtr**)rtPtr;
        // ID2D1RenderTarget::CreateGradientStopCollection is vtable slot 9
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, NativeD2DGradientStop*, uint, int, int, out IntPtr, int>)vtbl[9];
        fixed (NativeD2DGradientStop* pStops = nativeStops)
        {
            int hr = fn(rtPtr, pStops, (uint)nativeStops.Length, (int)Gamma.StandardRgb, (int)ExtendMode.Clamp, out IntPtr colPtr);
            if (hr < 0 || colPtr == IntPtr.Zero)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
            return new ID2D1GradientStopCollection(colPtr);
        }
    }

    public ID2D1LinearGradientBrush CreateLinearGradientBrush(Vector2 start, Vector2 end, params (float Pos, Color4 Color)[] stops)
    {
        using var col = CreateNativeGradientStops(stops);
        return _dc!.CreateLinearGradientBrush(new LinearGradientBrushProperties(start, end), col);
    }

    public ID2D1RadialGradientBrush CreateRadialGradientBrush(Vector2 center, float rx, float ry, params (float Pos, Color4 Color)[] stops)
    {
        using var col = CreateNativeGradientStops(stops);
        return _dc!.CreateRadialGradientBrush(new RadialGradientBrushProperties(center, Vector2.Zero, rx, ry), col);
    }

    public ID2D1SolidColorBrush Brush(Color4 color)
    {
        if (!_brushes.TryGetValue(color, out var b))
        {
            b = _dc!.CreateSolidColorBrush(color);
            _brushes[color] = b;
        }
        return b;
    }

    public IDWriteTextFormat TextFormat(string family, float size, FontWeight weight = FontWeight.Normal)
    {
        float qSize = MathF.Round(size * 4f) / 4f;
        var key = (family, qSize, weight);
        if (!_textFormats.TryGetValue(key, out var tf))
        {
            tf = _dwrite!.CreateTextFormat(family, null, weight, Vortice.DirectWrite.FontStyle.Normal, FontStretch.Normal, qSize, "en-us");
            tf.WordWrapping = WordWrapping.NoWrap;
            _textFormats[key] = tf;
        }
        return tf;
    }

    public void DrawSyntheticBackdropIfOffscreen()
    {
        if (!_isLiveDesktopMode && _backdropRaw != null && _dc != null)
        {
            var full = new RectangleF(0, 0, Width, Height);
            _dc.DrawBitmap(_backdropRaw, full, 1f, D2DBitmapInterpolationMode.Linear, full);
        }
    }

    public void PushBackdropOpacity(float opacity)
    {
        _backdropOpacityStack.Push(_currentBackdropOpacity);
        _currentBackdropOpacity *= Math.Clamp(opacity, 0f, 1f);
    }

    public void PopBackdropOpacity()
    {
        _currentBackdropOpacity = _backdropOpacityStack.Count > 0 ? _backdropOpacityStack.Pop() : 1f;
    }

    public void DrawFullscreenBackdropBlur(float opacity)
    {
        if (_dc == null || opacity <= 0.001f) return;
        float clamped = Math.Clamp(opacity, 0f, 1f);
        var full = new RectangleF(0, 0, Width, Height);
        if (_liveBackdrop != null)
        {
            _liveBackdrop.SetFullscreenBlur(clamped);
        }
        else if (_backdropScreenBlur != null)
        {
            _dc.DrawBitmap(_backdropScreenBlur, full, clamped, D2DBitmapInterpolationMode.Linear, full);
        }
        // Gentle cool dark scrim so frosted panels stand out cleanly over bright windows
        _dc.FillRectangle(full, Brush(new Color4(0.031f, 0.039f, 0.063f, 0.14f * clamped)));
    }

    /// <summary>
    /// Draws the backdrop while cross-fading between the untouched capture and the pre-blurred
    /// version (<paramref name="blurredAlpha"/> 0 = sharp capture, 1 = fully blurred). Both
    /// bitmaps are already resident, so this costs one extra blended bitmap draw per frame and
    /// never re-runs a Gaussian.
    /// </summary>
    public void DrawBackdropBlend(float blurredAlpha, float opacity)
    {
        if (_dc == null || opacity <= 0.001f) return;

        float a = Math.Clamp(opacity, 0f, 1f);
        float blend = Math.Clamp(blurredAlpha, 0f, 1f);
        var full = new RectangleF(0, 0, Width, Height);

        if (_liveBackdrop != null)
        {
            _liveBackdrop.SetFullscreenBlur(a * blend);
        }
        else
        {
            if (blend < 0.999f && _backdropRaw != null)
            {
                _dc.DrawBitmap(_backdropRaw, full, a * (1f - blend), D2DBitmapInterpolationMode.Linear, full);
            }
            if (_backdropScreenBlur != null)
            {
                _dc.DrawBitmap(_backdropScreenBlur, full, a * blend, D2DBitmapInterpolationMode.Linear, full);
            }
        }

        // Same cool dark scrim as the classic path, scaled by the backdrop opacity
        _dc.FillRectangle(full, Brush(new Color4(0.031f, 0.039f, 0.063f, 0.14f * a)));
    }

    /// <summary>
    /// Draws a flat frosted-glass rounded surface with soft elevation shadow, real blurred backdrop clip, tint, grain, and hairline border.
    /// </summary>
    public void DrawFrostedSurface(RectangleF rect, float radius, Color4 tint, Color4 borderColor, float grainOpacity, bool elevated = false, float shadowIntensity = 1f)
    {
        if (_dc == null) return;

        // Smooth multi-pass elevation shadow (weightless flat depth)
        int passes = elevated ? 8 : 7;
        float maxSpread = (elevated ? 18f : 14f) * (shadowIntensity > 1f ? 1f + (shadowIntensity - 1f) * 0.45f : 1f);
        float yOffset = (elevated ? 9f : 7f) * (shadowIntensity > 1f ? 1f + (shadowIntensity - 1f) * 0.35f : 1f);
        for (int i = passes; i >= 1; i--)
        {
            float t = (float)i / passes;
            float spread = maxSpread * t;
            float falloff = (1f - t) * (1f - t);
            float alpha = Math.Clamp((elevated ? 0.11f : 0.085f) * shadowIntensity * (0.28f + 0.72f * falloff), 0f, 0.42f);
            var sr = new RectangleF(rect.X - spread * 0.55f, rect.Y - spread * 0.18f + yOffset * t, rect.Width + spread * 1.1f, rect.Height + spread * 1.05f);
            _dc.FillRoundedRectangle(new RoundedRectangle(sr, radius + spread * 0.45f, radius + spread * 0.45f), Brush(new Color4(0f, 0f, 0f, alpha)));
        }

        // Clipped frosted glass fill
        using var clipGeo = _d2dFactory!.CreateRoundedRectangleGeometry(new RoundedRectangle(rect, radius, radius));
        _dc.PushLayer(new LayerParameters1
        {
            ContentBounds = rect,
            GeometricMask = clipGeo,
            MaskAntialiasMode = AntialiasMode.PerPrimitive,
            MaskTransform = Matrix3x2.Identity,
            Opacity = 1f
        }, null!);

        if (_liveBackdrop != null)
        {
            var m = _dc.Transform;
            var tl = Vector2.Transform(new Vector2(rect.Left, rect.Top), m);
            var br = Vector2.Transform(new Vector2(rect.Right, rect.Bottom), m);
            var screenRect = new RectangleF(tl.X, tl.Y, MathF.Max(0f, br.X - tl.X), MathF.Max(0f, br.Y - tl.Y));
            float sx = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
            _liveBackdrop.AddSurface(screenRect, radius * sx, _currentBackdropOpacity);
        }
        else if (_backdropBlurred != null)
        {
            _dc.DrawBitmap(_backdropBlurred, rect, 1f, D2DBitmapInterpolationMode.Linear, rect);
        }

        _dc.FillRectangle(rect, Brush(tint));

        if (_grainBrush != null && grainOpacity > 0.001f)
        {
            _grainBrush.Opacity = grainOpacity * 0.35f;
            _dc.FillRectangle(rect, _grainBrush);
        }

        _dc.PopLayer();

        // Crisp 1px neutral hairline
        if (borderColor.A > 0.001f)
        {
            var inset = new RectangleF(rect.X + 0.5f, rect.Y + 0.5f, Math.Max(0, rect.Width - 1f), Math.Max(0, rect.Height - 1f));
            _dc.DrawRoundedRectangle(new RoundedRectangle(inset, radius, radius), Brush(borderColor), 1f);
        }
    }

    /// <summary>
    /// Resizes the composition swap chain and discards cached blur targets that belong to the old
    /// physical-pixel canvas. Called from a topology/DPI notification, never while a frame is
    /// being drawn. The next frame captures and builds its backdrop at the new dimensions.
    /// </summary>
    public bool Resize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == Width && height == Height) return false;

        if (_isLiveDesktopMode)
        {
            if (_swapChain == null || _dc == null)
                throw new InvalidOperationException("Render host is not initialized for live composition.");
            _dc.Target = null;
            _swapChain.ResizeBuffers(2, width, height, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
        }

        int oldWidth = Width, oldHeight = Height;
        Width = width;
        Height = height;
        _liveBackdrop?.Resize(width, height);
        _backdropRaw?.Dispose(); _backdropRaw = null;
        _backdropScreenBlur?.Dispose(); _backdropScreenBlur = null;
        _backdropBlurred?.Dispose(); _backdropBlurred = null;
        _lastBlurRadius = -1;
        _screenBlurDirty = true;
        GuiLog.Write($"D2DRenderHost resized {oldWidth}x{oldHeight} -> {width}x{height}");
        return true;
    }

    public void RenderFrame(Action<D2DRenderHost> draw)
    {
        if (_swapChain == null || _dc == null) return;

        using var surface = _swapChain.GetBuffer<IDXGISurface>(0);
        var props = new BitmapProperties1(
            new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.Target | BitmapOptions.CannotDraw);
        using var target = _dc.CreateBitmapFromDxgiSurface(surface, props);

        _backdropOpacityStack.Clear();
        _currentBackdropOpacity = 1f;
        _liveBackdrop?.BeginFrame();

        _dc.Target = target;
        _dc.BeginDraw();
        _dc.Clear(new Color4(0f, 0f, 0f, 0f));
        draw(this);
        _dc.EndDraw();
        _dc.Target = null;

        _liveBackdrop?.EndFrame();
        _swapChain.Present(1, PresentFlags.None);
    }

    public void RenderOffscreenToPng(string outputPath, Action<D2DRenderHost> draw)
    {
        if (_dc == null) throw new InvalidOperationException("Host not initialized.");

        var gpuProps = new BitmapProperties1(
            new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.Target);
        using var renderBmp = _dc.CreateBitmap(new Size(Width, Height), gpuProps);

        _dc.Target = renderBmp;
        _dc.BeginDraw();
        _dc.Clear(new Color4(0.03f, 0.035f, 0.05f, 1f));
        draw(this);
        _dc.EndDraw();
        _dc.Target = null;

        var cpuProps = new BitmapProperties1(
            new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied),
            96f, 96f,
            BitmapOptions.CpuRead | BitmapOptions.CannotDraw);
        using var staging = _dc.CreateBitmap(new Size(Width, Height), cpuProps);
        staging.CopyFromBitmap(renderBmp);

        var mapped = staging.Map(MapOptions.Read);
        try
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            using var wic = new IWICImagingFactory();
            using var stream = wic.CreateStream(outputPath, FileAccess.Write);
            using var encoder = wic.CreateEncoder(ContainerFormat.Png);
            encoder.Initialize(stream, BitmapEncoderCacheOption.NoCache);
            using var frame = encoder.CreateNewFrame(out var bag);
            bag?.Dispose();
            frame.Initialize();
            frame.SetSize(Width, Height);
            var pf = Vortice.WIC.PixelFormat.Format32bppPBGRA;
            frame.SetPixelFormat(ref pf);
            var pixelBytes = new byte[mapped.Pitch * Height];
            Marshal.Copy(mapped.Bits, pixelBytes, 0, pixelBytes.Length);
            frame.WritePixels(Height, mapped.Pitch, pixelBytes);
            frame.Commit();
            encoder.Commit();
        }
        finally
        {
            staging.Unmap();
        }
    }

    public void Dispose()
    {
        foreach (var tf in _textFormats.Values) tf.Dispose();
        _textFormats.Clear();
        foreach (var b in _brushes.Values) b.Dispose();
        _brushes.Clear();

        _grainBrush?.Dispose();
        _backdropBlurred?.Dispose();
        _backdropScreenBlur?.Dispose();
        _backdropRaw?.Dispose();
        _dwrite?.Dispose();
        _dc?.Dispose();
        _d2dDevice?.Dispose();
        _d2dFactory?.Dispose();
        _liveBackdrop?.Dispose();
        _liveBackdrop = null;
        _dcompVisual?.Dispose();
        _dcompTarget?.Dispose();
        _dcompDevice?.Dispose();
        _swapChain?.Dispose();
        _d3dContext?.Dispose();
        _d3dDevice?.Dispose();
    }

    private const int SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int w, int h, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
}
