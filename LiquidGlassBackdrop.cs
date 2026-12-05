using Windows.Graphics.DirectX.Direct3D11;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using WinRT;
using WinUIComp = Windows.UI.Composition;

namespace LiquidHUD;

public sealed record GpuAdapterInfo(
    int Index,
    string Name,
    uint VendorId,
    ulong DedicatedVramBytes,
    long Luid,
    bool IsIntegrated);

public static unsafe class GpuAdapterEnumerator
{
    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IidDxgiAdapter1 = new("29038f61-3839-4626-91fd-086879011a05");
    private const uint DxgiAdapterFlagSoftware = 2;
    private const uint D3D11CreateDeviceBgraSupport = 0x20;
    private const uint D3D11SdkVersion = 7;

    public static List<GpuAdapterInfo> EnumerateAdapters()
    {
        var raw = new List<(int Index, string Name, uint VendorId, ulong Vram, long Luid)>();
        Guid iidFactory = IidDxgiFactory1;
        if (CreateDXGIFactory1(ref iidFactory, out IntPtr factory) < 0 || factory == IntPtr.Zero)
            return [];

        try
        {
            IntPtr* fVt = *(IntPtr**)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)fVt[12];

            for (uint i = 0; ; i++)
            {
                int hr = enumAdapters1(factory, i, out IntPtr adapter);
                if (hr < 0 || adapter == IntPtr.Zero) break;

                try
                {
                    IntPtr* aVt = *(IntPtr**)adapter;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, out DXGI_ADAPTER_DESC1, int>)aVt[10];
                    if (getDesc1(adapter, out var desc) >= 0)
                    {
                        if ((desc.Flags & DxgiAdapterFlagSoftware) != 0 || desc.VendorId == 0x1414)
                            continue;

                        string name = ReadFixedString(desc.Description, 128).Trim();
                        if (string.IsNullOrWhiteSpace(name)) name = $"GPU #{i}";
                        raw.Add(((int)i, name, desc.VendorId, (ulong)desc.DedicatedVideoMemory, desc.AdapterLuid));
                    }
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        finally
        {
            Marshal.Release(factory);
        }

        if (raw.Count == 0) return [];

        ulong maxVram = raw.Max(a => a.Vram);
        var result = new List<GpuAdapterInfo>(raw.Count);
        foreach (var a in raw)
        {
            bool isIntegrated = raw.Count > 1
                ? (a.Vram < maxVram && (a.VendorId == 0x8086 || a.VendorId == 0x1002 || a.Vram < 2UL * 1024 * 1024 * 1024))
                : ((a.VendorId == 0x8086 || a.VendorId == 0x1002) && a.Vram < 1536UL * 1024 * 1024);

            result.Add(new GpuAdapterInfo(a.Index, a.Name, a.VendorId, a.Vram, a.Luid, isIntegrated));
        }

        return result;
    }

    public static GpuAdapterInfo? FindAdapterForMode(string mode, IReadOnlyList<GpuAdapterInfo> adapters)
    {
        if (adapters.Count == 0) return null;

        if (string.Equals(mode, "iGPU", StringComparison.OrdinalIgnoreCase))
            return adapters.FirstOrDefault(a => a.IsIntegrated) ?? adapters.OrderBy(a => a.DedicatedVramBytes).First();

        if (string.Equals(mode, "dGPU", StringComparison.OrdinalIgnoreCase))
            return adapters.FirstOrDefault(a => !a.IsIntegrated) ?? adapters.OrderByDescending(a => a.DedicatedVramBytes).First();

        return null;
    }

    internal static CanvasDevice CreateCanvasDeviceForMode(
        string gpuMode,
        out IntPtr d3dDevice,
        out IntPtr d3dContext,
        out long adapterLuid)
    {
        d3dDevice = IntPtr.Zero;
        d3dContext = IntPtr.Zero;
        adapterLuid = 0;

        IntPtr selectedAdapter = IntPtr.Zero;
        try
        {
            var adapters = EnumerateAdapters();
            var target = FindAdapterForMode(gpuMode, adapters);
            if (target is not null)
                selectedAdapter = AcquireAdapterByIndex((uint)target.Index);

            int driverType = selectedAdapter != IntPtr.Zero ? 0 : 1; // 0 = UNKNOWN (with adapter), 1 = HARDWARE
            int hr = D3D11CreateDevice(
                selectedAdapter, driverType, IntPtr.Zero, D3D11CreateDeviceBgraSupport,
                IntPtr.Zero, 0, D3D11SdkVersion,
                out d3dDevice, out _, out d3dContext);

            if (hr < 0 && selectedAdapter != IntPtr.Zero)
            {
                hr = D3D11CreateDevice(
                    IntPtr.Zero, 1, IntPtr.Zero, D3D11CreateDeviceBgraSupport,
                    IntPtr.Zero, 0, D3D11SdkVersion,
                    out d3dDevice, out _, out d3dContext);
            }

            if (hr < 0 || d3dDevice == IntPtr.Zero)
                return CanvasDevice.GetSharedDevice();

            Guid iidDxgiDev = IidDxgiDevice;
            if (Marshal.QueryInterface(d3dDevice, ref iidDxgiDev, out IntPtr dxgiDev) >= 0 && dxgiDev != IntPtr.Zero)
            {
                try
                {
                    adapterLuid = QueryAdapterLuidFromDxgiDevice(dxgiDev);

                    if (CreateDirect3D11DeviceFromDXGIDevice(dxgiDev, out IntPtr winrtDevPtr) >= 0 && winrtDevPtr != IntPtr.Zero)
                    {
                        try
                        {
                            var winrtDev = MarshalInterface<IDirect3DDevice>.FromAbi(winrtDevPtr);
                            return CanvasDevice.CreateFromDirect3D11Device(winrtDev);
                        }
                        finally
                        {
                            Marshal.Release(winrtDevPtr);
                        }
                    }
                }
                finally
                {
                    Marshal.Release(dxgiDev);
                }
            }
        }
        catch (Exception ex)
        {
            App.LogError("GpuAdapter.CreateDevice", ex.Message);
        }
        finally
        {
            if (selectedAdapter != IntPtr.Zero) Marshal.Release(selectedAdapter);
        }

        if (d3dContext != IntPtr.Zero) { Marshal.Release(d3dContext); d3dContext = IntPtr.Zero; }
        if (d3dDevice != IntPtr.Zero) { Marshal.Release(d3dDevice); d3dDevice = IntPtr.Zero; }
        return CanvasDevice.GetSharedDevice();
    }

    private static IntPtr AcquireAdapterByIndex(uint index)
    {
        Guid iidFactory = IidDxgiFactory1;
        if (CreateDXGIFactory1(ref iidFactory, out IntPtr factory) < 0 || factory == IntPtr.Zero)
            return IntPtr.Zero;
        try
        {
            IntPtr* fVt = *(IntPtr**)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)fVt[12];
            return enumAdapters1(factory, index, out IntPtr adapter) >= 0 ? adapter : IntPtr.Zero;
        }
        finally
        {
            Marshal.Release(factory);
        }
    }

    private static long QueryAdapterLuidFromDxgiDevice(IntPtr dxgiDev)
    {
        IntPtr* vt = *(IntPtr**)dxgiDev;
        var getAdapter = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vt[7];
        if (getAdapter(dxgiDev, out IntPtr adapter) < 0 || adapter == IntPtr.Zero)
            return 0;

        try
        {
            Guid iidAdapter1 = IidDxgiAdapter1;
            if (Marshal.QueryInterface(adapter, ref iidAdapter1, out IntPtr adapter1) >= 0 && adapter1 != IntPtr.Zero)
            {
                try
                {
                    IntPtr* aVt = *(IntPtr**)adapter1;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, out DXGI_ADAPTER_DESC1, int>)aVt[10];
                    if (getDesc1(adapter1, out var desc) >= 0)
                        return desc.AdapterLuid;
                }
                finally
                {
                    Marshal.Release(adapter1);
                }
            }
        }
        finally
        {
            Marshal.Release(adapter);
        }

        return 0;
    }

    private static string ReadFixedString(char* ptr, int maxChars)
    {
        int len = 0;
        while (len < maxChars && ptr[len] != '\0') len++;
        return new string(ptr, 0, len);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DXGI_ADAPTER_DESC1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [DllImport("dxgi.dll")]
    internal static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [DllImport("d3d11.dll")]
    internal static extern int D3D11CreateDevice(
        IntPtr pAdapter, int driverType, IntPtr software, uint flags,
        IntPtr pFeatureLevels, uint featureLevels, uint sdkVersion,
        out IntPtr ppDevice, out int pFeatureLevel, out IntPtr ppImmediateContext);

    [DllImport("d3d11.dll")]
    internal static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("d3d11.dll")]
    internal static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);
}


public sealed class LiquidAdaptiveSystemBackdrop : SystemBackdrop, IDisposable
{
    private ICompositionSupportsSystemBackdrop? _target;
    private WinUIComp.Compositor? _compositor;
    private WinUIComp.CompositionColorBrush? _transparentBrush;

    private D3D11SurfaceUploader? _uploader;
    private WinUIComp.CompositionBackdropBrush? _hostBackdropBrush;
    private WinUIComp.CompositionDrawingSurface? _maskSurface;
    private WinUIComp.CompositionSurfaceBrush? _maskSurfaceBrush;
    private WinUIComp.CompositionEffectFactory? _effectFactory;
    private WinUIComp.CompositionEffectBrush? _effectBrush;
    private WinUIComp.CompositionMaskBrush? _maskBrush;

    private bool _dwmBlurActive;
    private int _maskW, _maskH;
    private double _cachedRadius = -1;
    private bool _disposed;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        _target = connectedTarget;

        try
        {
            WindowsSystemDispatcherQueueHelper.EnsureWindowsSystemDispatcherQueueController();
            _compositor ??= new WinUIComp.Compositor();
            _transparentBrush ??= _compositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            _target.SystemBackdrop = _transparentBrush;
        }
        catch (Exception ex) { App.LogError("AdaptiveBackdrop.Connect", ex.ToString()); }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        try { disconnectedTarget.SystemBackdrop = null; } catch { }
        _target = null;
        base.OnTargetDisconnected(disconnectedTarget);
    }

    public void SetTransparentMode()
    {
        if (_disposed || !_dwmBlurActive) return;
        _dwmBlurActive = false;
        if (_target is not null && _transparentBrush is not null)
        {
            try { _target.SystemBackdrop = _transparentBrush; } catch { }
        }
    }

    public void UpdateDwmBlur(int physW, int physH, double effectiveScale, HudConfig config)
    {
        if (_disposed || _target is null || _compositor is null || physW < 8 || physH < 8) return;

        try
        {
            _dwmBlurActive = true;
            _uploader ??= new D3D11SurfaceUploader(_compositor);
            _hostBackdropBrush ??= _compositor.CreateHostBackdropBrush();

            float scale = (float)Math.Clamp(effectiveScale, 0.5, 4.0);
            float radiusPx = MathF.Min((float)config.CornerRadius * scale, MathF.Min(physW, physH) * 0.5f);

            WinUIComp.CompositionDrawingSurface? oldMaskSurf = null;
            WinUIComp.CompositionSurfaceBrush? oldMaskBrush = null;

            bool needMask = _maskSurfaceBrush is null
                || Math.Abs(_maskW - physW) >= 2
                || Math.Abs(_maskH - physH) >= 2
                || Math.Abs(_cachedRadius - radiusPx) > 0.5;

            if (needMask)
            {
                byte[] maskBytes = LiquidGlassMath.GenerateRoundedRectMaskBytes(physW, physH, radiusPx);
                var newMaskSurf = _uploader.CreateSurfaceFromBgra(physW, physH, maskBytes);
                var newMaskBrush = _compositor.CreateSurfaceBrush(newMaskSurf);
                newMaskBrush.Stretch = WinUIComp.CompositionStretch.Fill;
                newMaskBrush.BitmapInterpolationMode = WinUIComp.CompositionBitmapInterpolationMode.Linear;

                oldMaskSurf = _maskSurface;
                oldMaskBrush = _maskSurfaceBrush;
                _maskSurface = newMaskSurf;
                _maskSurfaceBrush = newMaskBrush;
                _maskW = physW;
                _maskH = physH;
                _cachedRadius = radiusPx;
            }

            float blur = (float)Math.Clamp((config.BlurAmount + config.FrostAmount * 6.5) * scale, 0.0, 56.0);
            var blurEffect = new GaussianBlurEffect
            {
                Name = "Blur",
                BlurAmount = blur,
                BorderMode = EffectBorderMode.Hard,
                Optimization = EffectOptimization.Balanced,
                Source = new WinUIComp.CompositionEffectSourceParameter("Backdrop")
            };

            var colorGrade = new ColorMatrixEffect
            {
                Name = "ColorGrade",
                ColorMatrix = LiquidGlassMath.BuildLiquidGlassColorMatrix(config.DarkTint, config.GlassOpacity, config.FrostAmount),
                AlphaMode = CanvasAlphaMode.Premultiplied,
                ClampOutput = true,
                Source = blurEffect
            };

            var newFactory = _compositor.CreateEffectFactory(colorGrade, ["Blur.BlurAmount"]);
            var newEffectBrush = newFactory.CreateBrush();
            newEffectBrush.SetSourceParameter("Backdrop", _hostBackdropBrush);

            var newFinalMask = _compositor.CreateMaskBrush();
            newFinalMask.Source = newEffectBrush;
            newFinalMask.Mask = _maskSurfaceBrush;

            var oldFinalMask = _maskBrush;
            var oldEffectBrush = _effectBrush;
            var oldFactory = _effectFactory;

            _maskBrush = newFinalMask;
            _effectBrush = newEffectBrush;
            _effectFactory = newFactory;

            _target.SystemBackdrop = _maskBrush;

            oldFinalMask?.Dispose();
            oldEffectBrush?.Dispose();
            oldFactory?.Dispose();
            oldMaskBrush?.Dispose();
            oldMaskSurf?.Dispose();
        }
        catch (Exception ex) { App.LogError("AdaptiveBackdrop.DwmBlur", ex.Message); }
    }

    public void UpdateFastDwmBlur(double effectiveScale, HudConfig config)
    {
        if (!_dwmBlurActive || _effectBrush is null) return;
        try
        {
            float scale = (float)Math.Clamp(effectiveScale, 0.5, 4.0);
            float blur = (float)Math.Clamp((config.BlurAmount + config.FrostAmount * 6.5) * scale, 0.0, 56.0);
            _effectBrush.Properties.InsertScalar("Blur.BlurAmount", blur);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_target is not null) { try { _target.SystemBackdrop = null; } catch { } }
        _maskBrush?.Dispose(); _effectBrush?.Dispose(); _effectFactory?.Dispose();
        _maskSurfaceBrush?.Dispose(); _maskSurface?.Dispose(); _hostBackdropBrush?.Dispose();
        _transparentBrush?.Dispose(); _uploader?.Dispose(); _compositor?.Dispose();
    }
}

public sealed class LiquidGlassSurfaceEngine : IDisposable
{
    private const int CaptureMarginPx = 48;

    private readonly FrameworkElement _hostElement;
    private readonly LiquidAdaptiveSystemBackdrop _systemBackdrop;
    private readonly Compositor _compositor;
    private CanvasDevice _canvasDevice;
    private IntPtr _d3dDevice, _d3dContext;
    private string _gpuMode = "Auto";
    private readonly CompositionGraphicsDevice _graphicsDevice;
    private readonly SpriteVisual _glassVisual;
    private readonly HybridBackdropCapturer _capturer;

    private CompositionDrawingSurface? _outputSurface;
    private CompositionSurfaceBrush? _outputBrush;
    private int _outPhysW, _outPhysH;

    private CanvasBitmap? _backdropBitmap;
    private CanvasBitmap? _normalMapBitmap;
    private CanvasBitmap? _specularBitmap;
    private CanvasBitmap? _frostGrainBitmap;
    private CanvasRenderTarget? _halfResTarget;

    private double _cachedCornerRadius = -1, _cachedBevelWidth = -1, _cachedScale = -1;
    private double _cachedSpecular = -1, _cachedDispersion = -1;
    private bool _dwmFallbackNotified;
    private bool _disposed;

    public LiquidGlassSurfaceEngine(
        FrameworkElement hostElement,
        IntPtr mainWindowHwnd,
        LiquidAdaptiveSystemBackdrop systemBackdrop,
        Action<bool> setExcludeFromCapture, string renderGpuMode = "Auto")
    {
        _hostElement = hostElement;
        _systemBackdrop = systemBackdrop;
        _capturer = new HybridBackdropCapturer(mainWindowHwnd, setExcludeFromCapture);

        Visual hostVisual = ElementCompositionPreview.GetElementVisual(_hostElement);
        _compositor = hostVisual.Compositor;

        _gpuMode = renderGpuMode;
        _canvasDevice = GpuAdapterEnumerator.CreateCanvasDeviceForMode(renderGpuMode, out _d3dDevice, out _d3dContext, out _);
        _graphicsDevice = CanvasComposition.CreateCompositionGraphicsDevice(_compositor, _canvasDevice);

        _glassVisual = _compositor.CreateSpriteVisual();
        ElementCompositionPreview.SetElementChildVisual(_hostElement, _glassVisual);
    }

    public void SetRenderGpuMode(string gpuMode)
    {
        if (string.Equals(_gpuMode, gpuMode, StringComparison.OrdinalIgnoreCase)) return;
        _gpuMode = gpuMode;
        if (_d3dContext != IntPtr.Zero) { Marshal.Release(_d3dContext); _d3dContext = IntPtr.Zero; }
        if (_d3dDevice != IntPtr.Zero) { Marshal.Release(_d3dDevice); _d3dDevice = IntPtr.Zero; }
        _canvasDevice = GpuAdapterEnumerator.CreateCanvasDeviceForMode(gpuMode, out _d3dDevice, out _d3dContext, out _);
        _outPhysW = _outPhysH = 0;
        _cachedCornerRadius = _cachedBevelWidth = _cachedScale = -1;
    }

    public void SetCaptureVisibilityPreference(bool visibleInCapture)
    {
        _dwmFallbackNotified = false;
        _systemBackdrop.SetTransparentMode();
        _capturer.SetVisibleInCapture(visibleInCapture);
    }

    public void UpdateAndRender(
        int windowX, int windowY, int physWidth, int physHeight,
        double effectiveScale, HudConfig config,
        bool recaptureBackdrop = true, bool opticalConfigChanged = false)
    {
        if (_disposed || physWidth < 8 || physHeight < 8) return;

        float logicalW = (float)_hostElement.ActualWidth;
        float logicalH = (float)_hostElement.ActualHeight;
        if (logicalW < 4f || logicalH < 4f) return;

        _glassVisual.Size = new Vector2(logicalW, logicalH);

        if (config.PowerSavingGlass)
        {
            _systemBackdrop.UpdateDwmBlur(physWidth, physHeight, effectiveScale, config);
            EnsureOutputSurface(physWidth, physHeight);
            if (_outputSurface is not null)
            {
                if (_outputBrush is not null) _glassVisual.Brush = _outputBrush;
                float psScale = (float)Math.Clamp(effectiveScale, 0.5, 4.0);
                float psRadius = MathF.Min((float)config.CornerRadius * psScale, MathF.Min(physWidth, physHeight) * 0.5f);
                float psBevel = Math.Clamp((float)config.BevelWidth * psScale, 6f, MathF.Min(physWidth, physHeight) * 0.45f);
                EnsureLensTextures(physWidth, physHeight, psRadius, psBevel, psScale, config);

                using var psDs = CanvasComposition.CreateDrawingSession(_outputSurface);
                psDs.Clear(Windows.UI.Color.FromArgb(0, 0, 0, 0));
                if (_specularBitmap is not null && config.SpecularIntensity > 0.005)
                    psDs.DrawImage(_specularBitmap, new Rect(0, 0, physWidth, physHeight));
            }
            return;
        }
        _systemBackdrop.SetTransparentMode();

        EnsureOutputSurface(physWidth, physHeight);
        if (_outputSurface is null) return;

        float scale = (float)Math.Clamp(effectiveScale, 0.5, 4.0);
        float radiusPx = MathF.Min((float)config.CornerRadius * scale, MathF.Min(physWidth, physHeight) * 0.5f);
        float bevelPx = Math.Clamp((float)config.BevelWidth * scale, 6f, MathF.Min(physWidth, physHeight) * 0.45f);

        EnsureLensTextures(physWidth, physHeight, radiusPx, bevelPx, scale, config);

        bool useDwmFallback = _capturer.IsInDwmFallbackMode;

        if (!useDwmFallback && recaptureBackdrop)
        {
            int capW = physWidth + CaptureMarginPx * 2;
            int capH = physHeight + CaptureMarginPx * 2;

            if (_capturer.Capture(windowX - CaptureMarginPx, windowY - CaptureMarginPx, capW, capH, out byte[] pixels))
            {
                if (_backdropBitmap is null
                    || (int)_backdropBitmap.SizeInPixels.Width != capW
                    || (int)_backdropBitmap.SizeInPixels.Height != capH)
                {
                    _backdropBitmap?.Dispose();
                    _backdropBitmap = CanvasBitmap.CreateFromBytes(
                        _canvasDevice, pixels, capW, capH,
                        Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f);
                }
                else
                {
                    _backdropBitmap.SetPixelBytes(pixels);
                }
            }

            useDwmFallback = _capturer.IsInDwmFallbackMode;
        }

        if (useDwmFallback)
        {
            if (!_dwmFallbackNotified || opticalConfigChanged)
            {
                _dwmFallbackNotified = true;
                _systemBackdrop.UpdateDwmBlur(physWidth, physHeight, effectiveScale, config);
            }
            else
            {
                _systemBackdrop.UpdateFastDwmBlur(effectiveScale, config);
            }
        }
        else if (_dwmFallbackNotified)
        {
            _dwmFallbackNotified = false;
            _systemBackdrop.SetTransparentMode();
        }

        using var ds = CanvasComposition.CreateDrawingSession(_outputSurface);
        ds.Clear(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        using var clipGeo = CanvasGeometry.CreateRoundedRectangle(
            _canvasDevice, new Rect(0, 0, physWidth, physHeight), radiusPx, radiusPx);

        float frost = (float)Math.Clamp(config.FrostAmount, 0.0, 1.0);
        float tintStrength = (float)Math.Clamp(config.TintStrength, 0.0, 1.0);

        using (ds.CreateLayer(1f, clipGeo))
        {
            if (!useDwmFallback && _backdropBitmap is not null && _normalMapBitmap is not null)
            {
                if (config.HalfResRefraction)
                {
                    int hw = Math.Max(4, physWidth / 2);
                    int hh = Math.Max(4, physHeight / 2);
                    if (_halfResTarget is null || (int)_halfResTarget.SizeInPixels.Width != hw || (int)_halfResTarget.SizeInPixels.Height != hh)
                    {
                        _halfResTarget?.Dispose();
                        _halfResTarget = new CanvasRenderTarget(_canvasDevice, hw, hh, 96f, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, CanvasAlphaMode.Premultiplied);
                    }
                    using (var halfDs = _halfResTarget.CreateDrawingSession())
                    {
                        halfDs.Clear(Windows.UI.Color.FromArgb(0, 0, 0, 0));
                        halfDs.Transform = Matrix3x2.CreateScale(0.5f, 0.5f);
                        DrawRefractedBackdrop(halfDs, scale, frost, config);
                    }
                    ds.DrawImage(_halfResTarget, new Rect(0, 0, physWidth, physHeight), new Rect(0, 0, hw, hh), 1f, CanvasImageInterpolation.Linear);
                }
                else
                {
                    DrawRefractedBackdrop(ds, scale, frost, config);
                }
            }

            if (tintStrength > 0.005f)
            {
                var (tr, tg, tb) = config.GetTintRgb();
                byte tintAlpha = (byte)Math.Clamp(MathF.Round(tintStrength * 148f), 0, 170);
                ds.FillRectangle(0, 0, physWidth, physHeight, Windows.UI.Color.FromArgb(tintAlpha, tr, tg, tb));
            }

            if (frost > 0.01f)
            {
                byte veilAlpha = (byte)Math.Clamp(MathF.Round(frost * 52f), 0, 90);
                ds.FillRectangle(0, 0, physWidth, physHeight, Windows.UI.Color.FromArgb(veilAlpha, 240, 245, 255));

                if (_frostGrainBitmap is not null)
                {
                    ds.DrawImage(
                        _frostGrainBitmap,
                        new Rect(0, 0, physWidth, physHeight),
                        new Rect(0, 0, _frostGrainBitmap.SizeInPixels.Width, _frostGrainBitmap.SizeInPixels.Height),
                        frost * 0.28f);
                }
            }
        }

        if (_specularBitmap is not null && config.SpecularIntensity > 0.005)
            ds.DrawImage(_specularBitmap, new Rect(0, 0, physWidth, physHeight));
    }

    private void DrawRefractedBackdrop(CanvasDrawingSession ds, float scale, float frost, HudConfig config)
    {
        using var alignedBackdrop = new Transform2DEffect
        {
            Source = _backdropBitmap!,
            TransformMatrix = Matrix3x2.CreateTranslation(-CaptureMarginPx, -CaptureMarginPx),
            InterpolationMode = CanvasImageInterpolation.Linear
        };

        float effectiveBlur = (float)Math.Clamp((config.BlurAmount + frost * 6.5) * scale, 0.0, 56.0);
        using var blurEffect = new GaussianBlurEffect
        {
            Source = alignedBackdrop,
            BlurAmount = effectiveBlur,
            BorderMode = EffectBorderMode.Hard,
            Optimization = EffectOptimization.Balanced
        };

        float refraction = (float)Math.Clamp(config.RefractionStrength * scale, 0.0, 120.0);
        float dispersion = (float)Math.Clamp(config.ChromaticDispersion, 0.0, 1.5);
        Matrix5x4 gradeMatrix = LiquidGlassMath.BuildLiquidGlassColorMatrix(config.DarkTint, config.GlassOpacity, frost);

        if (refraction > 0.25f && dispersion > 0.04f)
        {
            float delta = 0.16f * dispersion;

            using var dispR = new DisplacementMapEffect { Source = blurEffect, Displacement = _normalMapBitmap!, Amount = refraction * (1f + delta), XChannelSelect = EffectChannelSelect.Red, YChannelSelect = EffectChannelSelect.Green };
            using var isoR = new ColorMatrixEffect { Source = dispR, AlphaMode = CanvasAlphaMode.Premultiplied, ClampOutput = true, ColorMatrix = new Matrix5x4 { M11 = 1f, M44 = 1f } };

            using var dispG = new DisplacementMapEffect { Source = blurEffect, Displacement = _normalMapBitmap!, Amount = refraction, XChannelSelect = EffectChannelSelect.Red, YChannelSelect = EffectChannelSelect.Green };
            using var isoG = new ColorMatrixEffect { Source = dispG, AlphaMode = CanvasAlphaMode.Premultiplied, ClampOutput = true, ColorMatrix = new Matrix5x4 { M22 = 1f, M44 = 1f } };

            using var dispB = new DisplacementMapEffect { Source = blurEffect, Displacement = _normalMapBitmap!, Amount = refraction * MathF.Max(0f, 1f - delta), XChannelSelect = EffectChannelSelect.Red, YChannelSelect = EffectChannelSelect.Green };
            using var isoB = new ColorMatrixEffect { Source = dispB, AlphaMode = CanvasAlphaMode.Premultiplied, ClampOutput = true, ColorMatrix = new Matrix5x4 { M33 = 1f, M44 = 1f } };

            using var blendRG = new BlendEffect { Background = isoR, Foreground = isoG, Mode = BlendEffectMode.LinearDodge };
            using var blendRGB = new BlendEffect { Background = blendRG, Foreground = isoB, Mode = BlendEffectMode.LinearDodge };
            using var graded = new ColorMatrixEffect { Source = blendRGB, AlphaMode = CanvasAlphaMode.Premultiplied, ClampOutput = true, ColorMatrix = gradeMatrix };

            ds.DrawImage(graded);
        }
        else
        {
            using var disp = new DisplacementMapEffect { Source = blurEffect, Displacement = _normalMapBitmap!, Amount = refraction, XChannelSelect = EffectChannelSelect.Red, YChannelSelect = EffectChannelSelect.Green };
            using var graded = new ColorMatrixEffect { Source = disp, AlphaMode = CanvasAlphaMode.Premultiplied, ClampOutput = true, ColorMatrix = gradeMatrix };
            ds.DrawImage(graded);
        }
    }

    private void EnsureOutputSurface(int physW, int physH)
    {
        if (_outputSurface is not null && _outPhysW == physW && _outPhysH == physH) return;

        var newSurface = _graphicsDevice.CreateDrawingSurface(
            new Size(physW, physH),
            Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized,
            Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);

        var newBrush = _compositor.CreateSurfaceBrush(newSurface);
        newBrush.Stretch = CompositionStretch.Fill;
        newBrush.BitmapInterpolationMode = CompositionBitmapInterpolationMode.Linear;

        _glassVisual.Brush = newBrush;
        _outputBrush?.Dispose();
        _outputSurface?.Dispose();

        _outputSurface = newSurface;
        _outputBrush = newBrush;
        _outPhysW = physW;
        _outPhysH = physH;
    }

    private void EnsureLensTextures(int physW, int physH, float radiusPx, float bevelPx, float scale, HudConfig config)
    {
        bool geomChanged = _normalMapBitmap is null
            || (int)_normalMapBitmap.SizeInPixels.Width != physW
            || (int)_normalMapBitmap.SizeInPixels.Height != physH
            || Math.Abs(_cachedCornerRadius - config.CornerRadius) > 0.1
            || Math.Abs(_cachedBevelWidth - config.BevelWidth) > 0.1
            || Math.Abs(_cachedScale - scale) > 0.01;

        bool specChanged = geomChanged
            || _specularBitmap is null
            || Math.Abs(_cachedSpecular - config.SpecularIntensity) > 0.01
            || Math.Abs(_cachedDispersion - config.ChromaticDispersion) > 0.01;

        if (geomChanged)
        {
            _cachedCornerRadius = config.CornerRadius;
            _cachedBevelWidth = config.BevelWidth;
            _cachedScale = scale;

            byte[] normalPixels = LiquidGlassMath.GenerateConvexLensNormalMapBytes(physW, physH, radiusPx, bevelPx);
            _normalMapBitmap?.Dispose();
            _normalMapBitmap = CanvasBitmap.CreateFromBytes(_canvasDevice, normalPixels, physW, physH, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f);

            byte[] grainPixels = LiquidGlassMath.GenerateFrostGrainBytes(physW, physH);
            _halfResTarget?.Dispose(); _halfResTarget = null;
        _frostGrainBitmap?.Dispose();
            _frostGrainBitmap = CanvasBitmap.CreateFromBytes(_canvasDevice, grainPixels, physW, physH, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f);
        }

        if (specChanged)
        {
            _cachedSpecular = config.SpecularIntensity;
            _cachedDispersion = config.ChromaticDispersion;

            byte[] specPixels = LiquidGlassMath.GenerateSpecularRimBytes(
                physW, physH, radiusPx, bevelPx,
                (float)Math.Clamp(config.SpecularIntensity, 0.0, 1.5),
                0f);

            _specularBitmap?.Dispose();
            _specularBitmap = CanvasBitmap.CreateFromBytes(_canvasDevice, specPixels, physW, physH, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ElementCompositionPreview.SetElementChildVisual(_hostElement, null);
        _glassVisual.Brush = null;
        _backdropBitmap?.Dispose(); _normalMapBitmap?.Dispose(); _specularBitmap?.Dispose(); _halfResTarget?.Dispose(); _halfResTarget = null;
        _frostGrainBitmap?.Dispose();
        _outputBrush?.Dispose(); _outputSurface?.Dispose(); _glassVisual.Dispose(); _graphicsDevice.Dispose(); _capturer.Dispose();
    }
}

internal sealed class HybridBackdropCapturer : IDisposable
{
    private readonly IntPtr _mainHwnd;
    private readonly Action<bool> _setExcludeFromCapture;
    private readonly ScreenRegionCapturer _bitBltCapturer = new();

    private MagnificationCapturer? _magCapturer;
    private bool _wantVisibleInCapture = true;
    private bool _magFailed;
    private int _magMissCount;
    private bool _disposed;

    public bool IsInDwmFallbackMode => _wantVisibleInCapture && _magFailed;

    public HybridBackdropCapturer(IntPtr mainHwnd, Action<bool> setExcludeFromCapture, string renderGpuMode = "Auto")
    {
        _mainHwnd = mainHwnd;
        _setExcludeFromCapture = setExcludeFromCapture;
    }

    public void SetVisibleInCapture(bool visibleInCapture)
    {
        _wantVisibleInCapture = visibleInCapture;
        _magFailed = false;
        _magMissCount = 0;

        if (_wantVisibleInCapture)
        {
            _setExcludeFromCapture(false);
        }
        else
        {
            _magCapturer?.Dispose();
            _magCapturer = null;
            _setExcludeFromCapture(true);
        }
    }

    public bool Capture(int x, int y, int width, int height, out byte[] pixels)
    {
        if (_wantVisibleInCapture)
        {
            if (_magFailed) { pixels = []; return false; }

            try
            {
                _magCapturer ??= new MagnificationCapturer(_mainHwnd);
                if (_magCapturer.Capture(x, y, width, height, out pixels))
                {
                    _magMissCount = 0;
                    return true;
                }
            }
            catch (Exception ex) { App.LogError("MagnifierInit", ex.Message); _magMissCount = 99; }

            _magMissCount++;
            if (_magMissCount >= 3)
            {
                _magFailed = true;
                _magCapturer?.Dispose();
                _magCapturer = null;
                _setExcludeFromCapture(false);
            }

            pixels = [];
            return false;
        }

        return _bitBltCapturer.Capture(x, y, width, height, out pixels);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _magCapturer?.Dispose();
        _bitBltCapturer.Dispose();
    }
}

internal sealed unsafe class MagnificationCapturer : IDisposable
{
    private const uint WsPopup = 0x80000000;
    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;
    private const uint LwaAlpha = 0x00000002;
    private const int SwShowNoActivate = 4;
    private const uint MwFilterModeExclude = 0;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool MagImageScalingCallback(
        IntPtr hwnd, IntPtr srcdata, MAGIMAGEHEADER srcheader,
        IntPtr destdata, MAGIMAGEHEADER destheader,
        RECT unclipped, RECT clipped, IntPtr dirty);

    private readonly IntPtr _mainHwnd;
    private readonly MagImageScalingCallback _callbackDelegate;

    private bool _magInitialized;
    private IntPtr _hostHwnd, _magHwnd;
    private int _width, _height;
    private byte[] _managedBuffer = [];
    private bool _gotFrameThisCall;
    private bool _disposed;

    public MagnificationCapturer(IntPtr mainHwnd)
    {
        _mainHwnd = mainHwnd;
        _callbackDelegate = OnMagImageScaling;
        _magInitialized = MagInitialize();
        if (!_magInitialized) throw new InvalidOperationException("MagInitialize failed.");
    }

    public bool Capture(int x, int y, int width, int height, out byte[] pixels)
    {
        pixels = _managedBuffer;
        if (_disposed || !_magInitialized || width <= 0 || height <= 0) return false;

        EnsureWindows(width, height);
        if (_magHwnd == IntPtr.Zero) return false;

        _gotFrameThisCall = false;
        var srcRect = new RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
        _ = MagSetWindowSource(_magHwnd, srcRect);
        _ = InvalidateRect(_magHwnd, IntPtr.Zero, false);
        _ = UpdateWindow(_magHwnd);

        pixels = _managedBuffer;
        return _gotFrameThisCall;
    }

    private void EnsureWindows(int width, int height)
    {
        if (_magHwnd != IntPtr.Zero && _width == width && _height == height) return;

        if (_hostHwnd == IntPtr.Zero)
        {
            _hostHwnd = CreateWindowExW(
                WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate,
                "STATIC", string.Empty, WsPopup | WsClipChildren,
                0, 0, width, height,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            if (_hostHwnd == IntPtr.Zero) return;

            _ = SetLayeredWindowAttributes(_hostHwnd, 0, 1, LwaAlpha);
            _ = ShowWindow(_hostHwnd, SwShowNoActivate);

            _magHwnd = CreateWindowExW(
                0, "Magnifier", string.Empty, WsChild | WsVisible,
                0, 0, width, height,
                _hostHwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            if (_magHwnd == IntPtr.Zero) return;

            IntPtr[] exclude = [_mainHwnd, _hostHwnd];
            _ = MagSetWindowFilterList(_magHwnd, MwFilterModeExclude, exclude.Length, exclude);
            _ = MagSetImageScalingCallback(_magHwnd, _callbackDelegate);
        }
        else
        {
            _ = SetWindowPos(_hostHwnd, IntPtr.Zero, 0, 0, width, height, 0x0014);
            _ = SetWindowPos(_magHwnd, IntPtr.Zero, 0, 0, width, height, 0x0014);
        }

        _width = width;
        _height = height;
        _managedBuffer = new byte[width * height * 4];
    }

    private bool OnMagImageScaling(
        IntPtr hwnd, IntPtr srcdata, MAGIMAGEHEADER srcheader,
        IntPtr destdata, MAGIMAGEHEADER destheader,
        RECT unclipped, RECT clipped, IntPtr dirty)
    {
        if (srcdata == IntPtr.Zero || srcheader.width == 0 || srcheader.height == 0 || _managedBuffer.Length == 0)
            return false;

        int copyW = Math.Min((int)srcheader.width, _width);
        int copyH = Math.Min((int)srcheader.height, _height);
        int srcStride = (int)srcheader.stride;
        if (srcStride < copyW * 4) return false;

        // Windows Magnification API ╨▓╤Б╨╡╨│╨┤╨░ ╨╛╤В╨┤╨░╤С╤В ╨┐╨╕╨║╤Б╨╡╨╗╨╕ ╨▓ ╨┐╨╛╤А╤П╨┤╨║╨╡ BGRA (╨╜╨╡╤Б╨╝╨╛╤В╤А╤П ╨╜╨░ GUID RGBA ╨▓ ╨╖╨░╨│╨╛╨╗╨╛╨▓╨║╨╡) тАФ ╨╜╨╡ ╨╝╨╡╨╜╤П╨╡╨╝ R ╨╕ B!
        fixed (byte* dstBase = _managedBuffer)
        {
            byte* srcBase = (byte*)srcdata + srcheader.offset;
            for (int y = 0; y < copyH; y++)
            {
                uint* srcRow = (uint*)(srcBase + y * srcStride);
                uint* dstRow = (uint*)(dstBase + y * _width * 4);
                for (int x = 0; x < copyW; x++)
                    dstRow[x] = srcRow[x] | 0xFF000000u;
            }
        }

        _gotFrameThisCall = true;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_magHwnd != IntPtr.Zero) { _ = MagSetImageScalingCallback(_magHwnd, null); _ = DestroyWindow(_magHwnd); _magHwnd = IntPtr.Zero; }
        if (_hostHwnd != IntPtr.Zero) { _ = DestroyWindow(_hostHwnd); _hostHwnd = IntPtr.Zero; }
        if (_magInitialized) { _ = MagUninitialize(); _magInitialized = false; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MAGIMAGEHEADER { public uint width, height; public Guid format; public uint stride, offset; public nuint cbSize; }

    [DllImport("Magnification.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool MagInitialize();
    [DllImport("Magnification.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool MagUninitialize();
    [DllImport("Magnification.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool MagSetWindowSource(IntPtr hwnd, RECT rect);
    [DllImport("Magnification.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool MagSetWindowFilterList(IntPtr hwnd, uint dwFilterMode, int count, IntPtr[] pHWND);
    [DllImport("Magnification.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool MagSetImageScalingCallback(IntPtr hwnd, MagImageScalingCallback? callback);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hWnd);
}

internal sealed unsafe class ScreenRegionCapturer : IDisposable
{
    private const uint SrcCopy = 0x00CC0020;
    private IntPtr _memDc, _hBitmap, _oldBitmap, _bitsPtr;
    private int _width, _height;
    private byte[] _managedBuffer = [];
    private bool _disposed;

    public bool Capture(int x, int y, int width, int height, out byte[] pixels)
    {
        pixels = _managedBuffer;
        if (_disposed || width <= 0 || height <= 0) return false;
        EnsureDib(width, height);
        if (_memDc == IntPtr.Zero || _bitsPtr == IntPtr.Zero) return false;

        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        try { if (!BitBlt(_memDc, 0, 0, width, height, screenDc, x, y, SrcCopy)) return false; }
        finally { _ = ReleaseDC(IntPtr.Zero, screenDc); }

        int count = width * height;
        fixed (byte* dstBytes = _managedBuffer)
        {
            uint* src = (uint*)_bitsPtr, dst = (uint*)dstBytes;
            for (int i = 0; i < count; i++) dst[i] = src[i] | 0xFF000000u;
        }
        pixels = _managedBuffer;
        return true;
    }

    private void EnsureDib(int width, int height)
    {
        if (_width == width && _height == height && _memDc != IntPtr.Zero) return;
        ReleaseGdi();
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        try
        {
            _memDc = CreateCompatibleDC(screenDc);
            if (_memDc == IntPtr.Zero) return;
            var bmi = new BITMAPINFO { bmiHeader = new BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 } };
            _hBitmap = CreateDIBSection(_memDc, ref bmi, 0, out _bitsPtr, IntPtr.Zero, 0);
            if (_hBitmap == IntPtr.Zero || _bitsPtr == IntPtr.Zero) { ReleaseGdi(); return; }
            _oldBitmap = SelectObject(_memDc, _hBitmap);
            _width = width; _height = height;
            _managedBuffer = new byte[width * height * 4];
        }
        finally { _ = ReleaseDC(IntPtr.Zero, screenDc); }
    }

    private void ReleaseGdi()
    {
        if (_memDc != IntPtr.Zero && _oldBitmap != IntPtr.Zero) { SelectObject(_memDc, _oldBitmap); _oldBitmap = IntPtr.Zero; }
        if (_hBitmap != IntPtr.Zero) { DeleteObject(_hBitmap); _hBitmap = IntPtr.Zero; }
        if (_memDc != IntPtr.Zero) { DeleteDC(_memDc); _memDc = IntPtr.Zero; }
        _bitsPtr = IntPtr.Zero; _width = _height = 0;
    }

    public void Dispose() { if (!_disposed) { _disposed = true; ReleaseGdi(); } }

    [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height, IntPtr hdcSrc, int xSrc, int ySrc, uint rop);
}

internal sealed unsafe class D3D11SurfaceUploader : IDisposable
{
    private static readonly Guid IidCompositorInterop = new("25297D5C-3AD4-4C9C-B5CF-E36A38512330");
    private static readonly Guid IidSurfaceInterop = new("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE");
    private static readonly Guid IidId3d11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    private IntPtr _d3dDevice, _d3dContext;
    private WinUIComp.CompositionGraphicsDevice _graphicsDevice;
    private bool _disposed;

    public D3D11SurfaceUploader(WinUIComp.Compositor compositor)
    {
        int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out _d3dDevice, out _, out _d3dContext);
        if (hr < 0)
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out _d3dDevice, out _, out _d3dContext));

        IntPtr compRaw = ((IWinRTObject)compositor).NativeObject.ThisPtr;
        Guid iidComp = IidCompositorInterop;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(compRaw, ref iidComp, out IntPtr compInterop));
        try
        {
            IntPtr* vtable = *(IntPtr**)compInterop;
            var createGfx = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, out IntPtr, int>)vtable[5];
            Marshal.ThrowExceptionForHR(createGfx(compInterop, _d3dDevice, out IntPtr gfxAbi));
            try { _graphicsDevice = MarshalInspectable<WinUIComp.CompositionGraphicsDevice>.FromAbi(gfxAbi); }
            finally { Marshal.Release(gfxAbi); }
        }
        finally { Marshal.Release(compInterop); }
    }

    public WinUIComp.CompositionDrawingSurface CreateSurfaceFromBgra(int width, int height, byte[] bgraPixels)
    {
        var surface = _graphicsDevice.CreateDrawingSurface(
            new Size(width, height),
            Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized,
            Windows.Graphics.DirectX.DirectXAlphaMode.Premultiplied);

        IntPtr surfRaw = ((IWinRTObject)surface).NativeObject.ThisPtr;
        Guid iidSurf = IidSurfaceInterop;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfRaw, ref iidSurf, out IntPtr surfInterop));
        try
        {
            IntPtr* vtable = *(IntPtr**)surfInterop;
            var beginDraw = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, out IntPtr, out POINT, int>)vtable[3];
            var endDraw = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtable[4];
            Guid iidTex = IidId3d11Texture2D;
            Marshal.ThrowExceptionForHR(beginDraw(surfInterop, IntPtr.Zero, &iidTex, out IntPtr texPtr, out POINT offset));
            try
            {
                var box = new D3D11_BOX { left = (uint)offset.X, top = (uint)offset.Y, front = 0, right = (uint)(offset.X + width), bottom = (uint)(offset.Y + height), back = 1 };
                IntPtr* ctxVt = *(IntPtr**)_d3dContext;
                var update = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, D3D11_BOX*, void*, uint, uint, void>)ctxVt[48];
                fixed (byte* p = bgraPixels) update(_d3dContext, texPtr, 0, &box, p, (uint)(width * 4), 0);
            }
            finally { Marshal.Release(texPtr); _ = endDraw(surfInterop); }
        }
        finally { Marshal.Release(surfInterop); }
        return surface;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _graphicsDevice.Dispose();
        if (_d3dContext != IntPtr.Zero) { Marshal.Release(_d3dContext); _d3dContext = IntPtr.Zero; }
        if (_d3dDevice != IntPtr.Zero) { Marshal.Release(_d3dDevice); _d3dDevice = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct D3D11_BOX { public uint left, top, front, right, bottom, back; }
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr pAdapter, int driverType, IntPtr software, uint flags, IntPtr pFeatureLevels, uint featureLevels, uint sdkVersion, out IntPtr ppDevice, out int pFeatureLevel, out IntPtr ppImmediateContext);
}

internal static class LiquidGlassMath
{
    public static Matrix5x4 BuildLiquidGlassColorMatrix(double darkTint, double glassOpacity, double frostAmount)
    {
        float sat = 1.24f - (float)Math.Clamp(frostAmount, 0.0, 1.0) * 0.28f;
        float lr = 0.2126f, lg = 0.7152f, lb = 0.0722f;
        float sr = (1f - sat) * lr, sg = (1f - sat) * lg, sb = (1f - sat) * lb;
        float scale = 1.0f - (float)Math.Clamp(darkTint, 0.0, 0.8) * 0.72f;
        float lift = (float)Math.Clamp(glassOpacity, 0.02, 0.7) * 0.22f + (float)Math.Clamp(frostAmount, 0.0, 1.0) * 0.06f;

        return new Matrix5x4
        {
            M11 = (sr + sat) * scale, M12 = sr * scale,         M13 = sr * scale,         M14 = 0f,
            M21 = sg * scale,         M22 = (sg + sat) * scale, M23 = sg * scale,         M24 = 0f,
            M31 = sb * scale,         M32 = sb * scale,         M33 = (sb + sat) * scale, M34 = 0f,
            M41 = 0f,                 M42 = 0f,                 M43 = 0f,                 M44 = 1f,
            M51 = lift,               M52 = lift,               M53 = lift,               M54 = 0f
        };
    }

    public static byte[] GenerateRoundedRectMaskBytes(int width, int height, float cornerRadius)
    {
        byte[] bgra = new byte[width * height * 4];
        float cx = width * 0.5f, cy = height * 0.5f, hx = width * 0.5f, hy = height * 0.5f;
        for (int y = 0; y < height; y++)
        {
            float py = (y + 0.5f) - cy;
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                float a = SmoothStep(0.6f, -0.8f, RoundedRectSdf((x + 0.5f) - cx, py, hx, hy, cornerRadius));
                byte b = (byte)MathF.Round(a * 255f);
                int idx = row + x * 4;
                bgra[idx + 0] = b; bgra[idx + 1] = b; bgra[idx + 2] = b; bgra[idx + 3] = b;
            }
        }
        return bgra;
    }

    public static byte[] GenerateFrostGrainBytes(int width, int height)
    {
        byte[] bgra = new byte[width * height * 4];
        uint state = 0xA341316Cu;
        for (int i = 0; i < width * height; i++)
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            byte n = (byte)(155 + (state & 0x5F));
            byte a = (byte)(40 + ((state >> 8) & 0x5F));
            byte premul = (byte)((n * a) / 255);
            int idx = i * 4;
            bgra[idx + 0] = premul; bgra[idx + 1] = premul; bgra[idx + 2] = premul; bgra[idx + 3] = a;
        }
        return bgra;
    }

    public static byte[] GenerateConvexLensNormalMapBytes(int width, int height, float cornerRadius, float bevelWidth)
    {
        byte[] bgra = new byte[width * height * 4];
        float cx = width * 0.5f, cy = height * 0.5f, hx = width * 0.5f, hy = height * 0.5f;
        const float eps = 1.25f;
        for (int y = 0; y < height; y++)
        {
            float py = (y + 0.5f) - cy;
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                float px = (x + 0.5f) - cx;
                float sdf = RoundedRectSdf(px, py, hx, hy, cornerRadius);
                float dist = MathF.Max(0f, -sdf);
                float t = Math.Clamp(dist / bevelWidth, 0f, 1f);
                float gx = RoundedRectSdf(px + eps, py, hx, hy, cornerRadius) - RoundedRectSdf(px - eps, py, hx, hy, cornerRadius);
                float gy = RoundedRectSdf(px, py + eps, hx, hy, cornerRadius) - RoundedRectSdf(px, py - eps, hx, hy, cornerRadius);
                float gLen = MathF.Sqrt(gx * gx + gy * gy);
                float nx = gLen > 1e-5f ? gx / gLen : 0f, ny = gLen > 1e-5f ? gy / gLen : 0f;
                float u = 1f - t;
                float rimCurve = u * u * (2.35f - 1.35f * u) * SmoothStep(0f, 1.2f, dist);
                float dispX = -(nx * rimCurve) - (px / MathF.Max(1f, hx)) * 0.08f;
                float dispY = -(ny * rimCurve) - (py / MathF.Max(1f, hy)) * 0.08f;
                int idx = row + x * 4;
                bgra[idx + 0] = 128;
                bgra[idx + 1] = (byte)MathF.Round(Math.Clamp(0.5f + dispY * 0.49f, 0f, 1f) * 255f);
                bgra[idx + 2] = (byte)MathF.Round(Math.Clamp(0.5f + dispX * 0.49f, 0f, 1f) * 255f);
                bgra[idx + 3] = 255;
            }
        }
        return bgra;
    }

    public static byte[] GenerateSpecularRimBytes(int width, int height, float cornerRadius, float bevelWidth, float specStrength, float dispersion)
    {
        byte[] bgra = new byte[width * height * 4];
        if (specStrength <= 0.001f) return bgra;
        float cx = width * 0.5f, cy = height * 0.5f, hx = width * 0.5f, hy = height * 0.5f;
        const float lightAngle = 34f * MathF.PI / 180f;
        float lx = -MathF.Cos(lightAngle), ly = -MathF.Sin(lightAngle);
        const float eps = 1.0f;
        for (int y = 0; y < height; y++)
        {
            float py = (y + 0.5f) - cy;
            float vNorm = (float)y / MathF.Max(1, height - 1);
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                float px = (x + 0.5f) - cx;
                float sdf = RoundedRectSdf(px, py, hx, hy, cornerRadius);
                if (sdf > 0.5f) continue;
                float insideMask = SmoothStep(0.5f, -0.75f, sdf);
                float d = MathF.Max(0f, -sdf);
                float gx = RoundedRectSdf(px + eps, py, hx, hy, cornerRadius) - RoundedRectSdf(px - eps, py, hx, hy, cornerRadius);
                float gy = RoundedRectSdf(px, py + eps, hx, hy, cornerRadius) - RoundedRectSdf(px, py - eps, hx, hy, cornerRadius);
                float gLen = MathF.Sqrt(gx * gx + gy * gy);
                float nx = gLen > 1e-5f ? gx / gLen : 0f, ny = gLen > 1e-5f ? gy / gLen : 0f;
                float dotMain = nx * lx + ny * ly;
                float directional = Math.Clamp(0.18f + MathF.Pow(MathF.Max(0f, dotMain * 0.65f + 0.35f), 2.1f) * 0.88f + MathF.Pow(MathF.Max(0f, -dotMain * 0.65f + 0.35f), 2.8f) * 0.52f, 0f, 1.25f);
                float baseWhite = (MathF.Exp(-MathF.Pow((d - 1.05f) / 0.95f, 2f)) * 0.78f * directional + MathF.Exp(-d / MathF.Max(3.5f, bevelWidth * 0.28f)) * 0.20f * directional + MathF.Pow(MathF.Max(0f, 1f - vNorm * 2.4f), 2.2f) * 0.055f) * specStrength;
                float dispScale = dispersion * 0.28f * directional;
                float prismOuter = MathF.Exp(-MathF.Pow((d - 1.9f) / 1.15f, 2f)) * dispScale;
                float prismInner = MathF.Exp(-MathF.Pow((d - 3.3f) / 1.45f, 2f)) * dispScale;
                float warmTint = dotMain >= 0f ? prismInner : prismOuter;
                float coolTint = dotMain >= 0f ? prismOuter : prismInner;
                float r = (baseWhite + warmTint * 0.95f + coolTint * 0.10f) * insideMask;
                float g = (baseWhite + warmTint * 0.55f + coolTint * 0.75f) * insideMask;
                float b = (baseWhite + warmTint * 0.15f + coolTint * 1.05f) * insideMask;
                float a = Math.Clamp(MathF.Max(r, MathF.Max(g, b)), 0f, 1f);
                int idx = row + x * 4;
                bgra[idx + 0] = (byte)MathF.Round(Math.Clamp(b, 0f, a) * 255f);
                bgra[idx + 1] = (byte)MathF.Round(Math.Clamp(g, 0f, a) * 255f);
                bgra[idx + 2] = (byte)MathF.Round(Math.Clamp(r, 0f, a) * 255f);
                bgra[idx + 3] = (byte)MathF.Round(a * 255f);
            }
        }
        return bgra;
    }

    private static float RoundedRectSdf(float px, float py, float hx, float hy, float r)
    {
        float qx = MathF.Abs(px) - (hx - r), qy = MathF.Abs(py) - (hy - r);
        return MathF.Sqrt(MathF.Max(qx, 0f) * MathF.Max(qx, 0f) + MathF.Max(qy, 0f) * MathF.Max(qy, 0f)) + MathF.Min(MathF.Max(qx, qy), 0f) - r;
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

internal static class WindowsSystemDispatcherQueueHelper
{
    private static object? _dispatcherQueueController;
    [StructLayout(LayoutKind.Sequential)] private struct DispatcherQueueOptions { internal int dwSize, threadType, apartmentType; }
    [DllImport("CoreMessaging.dll")] private static extern int CreateDispatcherQueueController([In] DispatcherQueueOptions options, [In, Out, MarshalAs(UnmanagedType.IUnknown)] ref object? dispatcherQueueController);

    public static void EnsureWindowsSystemDispatcherQueueController()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is not null) return;
        if (_dispatcherQueueController is null)
        {
            var options = new DispatcherQueueOptions { dwSize = Marshal.SizeOf<DispatcherQueueOptions>(), threadType = 2, apartmentType = 2 };
            _ = CreateDispatcherQueueController(options, ref _dispatcherQueueController);
        }
    }
}