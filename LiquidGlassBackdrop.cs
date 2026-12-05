using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics.DirectX.Direct3D11;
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

            // Чистый DWM HostBackdrop -> GaussianBlur (20-30 px по умолчанию) без тёмной заливки
            float blur = ComputeBackdropBlur(effectiveScale, config);
            var blurEffect = new GaussianBlurEffect
            {
                Name = "Blur",
                BlurAmount = blur,
                BorderMode = EffectBorderMode.Hard,
                Optimization = EffectOptimization.Balanced,
                Source = new WinUIComp.CompositionEffectSourceParameter("Backdrop")
            };

            var newFactory = _compositor.CreateEffectFactory(blurEffect, ["Blur.BlurAmount"]);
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
            _effectBrush.Properties.InsertScalar("Blur.BlurAmount", ComputeBackdropBlur(effectiveScale, config));
        }
        catch { }
    }

    private static float ComputeBackdropBlur(double effectiveScale, HudConfig config)
    {
        float scale = (float)Math.Clamp(effectiveScale, 0.5, 4.0);
        // При дефолтных BlurAmount=10, FrostAmount=0.22 даёт ~22 px живого размытия; 0 при выключенном слайдере
        double baseBlur = config.BlurAmount > 0.05 ? (config.BlurAmount * 2.0 + config.FrostAmount * 8.0) : (config.FrostAmount * 10.0);
        return (float)Math.Clamp(baseBlur * scale, 0.0, 64.0);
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
    private readonly FrameworkElement _hostElement;
    private readonly LiquidAdaptiveSystemBackdrop _systemBackdrop;
    private readonly Action<bool> _setExcludeFromCapture;
    private readonly Compositor _compositor;
    private readonly SpriteVisual _glassVisual;

    private CanvasDevice _canvasDevice = null!;
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private bool _ownsCanvasDevice;
    private CompositionGraphicsDevice _graphicsDevice = null!;
    private string _currentGpuMode = "Auto";

    private CompositionDrawingSurface? _outputSurface;
    private CompositionSurfaceBrush? _outputBrush;
    private int _outPhysW, _outPhysH;

    private CanvasBitmap? _specularBitmap;
    private CanvasBitmap? _frostGrainBitmap;

    private double _cachedCornerRadius = -1, _cachedBevelWidth = -1, _cachedScale = -1;
    private double _cachedSpecular = -1, _cachedDispersion = -1;
    private bool _disposed;

    public LiquidGlassSurfaceEngine(
        FrameworkElement hostElement,
        IntPtr mainWindowHwnd,
        LiquidAdaptiveSystemBackdrop systemBackdrop,
        Action<bool> setExcludeFromCapture,
        string renderGpuMode = "Auto")
    {
        _ = mainWindowHwnd;
        _hostElement = hostElement;
        _systemBackdrop = systemBackdrop;
        _setExcludeFromCapture = setExcludeFromCapture;

        Visual hostVisual = ElementCompositionPreview.GetElementVisual(_hostElement);
        _compositor = hostVisual.Compositor;

        _glassVisual = _compositor.CreateSpriteVisual();
        ElementCompositionPreview.SetElementChildVisual(_hostElement, _glassVisual);

        InitializeDeviceResources(renderGpuMode);
    }

    private void InitializeDeviceResources(string gpuMode)
    {
        DisposeDeviceResources();

        _currentGpuMode = gpuMode;
        _canvasDevice = GpuAdapterEnumerator.CreateCanvasDeviceForMode(
            gpuMode, out _d3dDevice, out _d3dContext, out _);
        _ownsCanvasDevice = _d3dDevice != IntPtr.Zero;
        _graphicsDevice = CanvasComposition.CreateCompositionGraphicsDevice(_compositor, _canvasDevice);

        _outPhysW = _outPhysH = 0;
        _cachedCornerRadius = _cachedBevelWidth = _cachedScale = -1;
        _cachedSpecular = _cachedDispersion = -1;
    }

    private void DisposeDeviceResources()
    {
        _glassVisual.Brush = null;
        _specularBitmap?.Dispose(); _specularBitmap = null;
        _frostGrainBitmap?.Dispose(); _frostGrainBitmap = null;
        _outputBrush?.Dispose(); _outputBrush = null;
        _outputSurface?.Dispose(); _outputSurface = null;
        _graphicsDevice?.Dispose(); _graphicsDevice = null!;

        if (_ownsCanvasDevice && _canvasDevice is not null)
        {
            try { _canvasDevice.Dispose(); } catch { }
        }
        _canvasDevice = null!;
        _ownsCanvasDevice = false;

        if (_d3dContext != IntPtr.Zero) { Marshal.Release(_d3dContext); _d3dContext = IntPtr.Zero; }
        if (_d3dDevice != IntPtr.Zero) { Marshal.Release(_d3dDevice); _d3dDevice = IntPtr.Zero; }
    }

    public void SetRenderGpuMode(string gpuMode)
    {
        if (_disposed) return;
        string normalized = string.IsNullOrWhiteSpace(gpuMode) ? "Auto" : gpuMode;
        if (string.Equals(_currentGpuMode, normalized, StringComparison.OrdinalIgnoreCase)) return;

        InitializeDeviceResources(normalized);
    }

    public void SetCaptureVisibilityPreference(bool visibleInCapture)
    {
        _setExcludeFromCapture(!visibleInCapture);
    }

    /// <summary>
    /// Быстрое обновление параметров DWM-размытия без перерисовки статичной 1.0x-текстуры фаски.
    /// </summary>
    public void UpdateFastBlur(double effectiveScale, HudConfig config)
    {
        if (_disposed) return;
        _systemBackdrop.UpdateFastDwmBlur(effectiveScale, config);
    }

    /// <summary>
    /// Обновляет нативный DWM HostBackdropBlur и статичный 1.0x-оверлей (фаска, радужная дисперсия, Frost, тонирование).
    /// Вызывается ТОЛЬКО при старте, изменении размера или настроек (0 вызовов в секунду во время игры).
    /// </summary>
    public void UpdateStaticGlass(int physWidth, int physHeight, double effectiveScale, HudConfig config)
    {
        if (_disposed || physWidth < 8 || physHeight < 8) return;

        float logicalW = (float)_hostElement.ActualWidth;
        float logicalH = (float)_hostElement.ActualHeight;
        if (logicalW < 4f || logicalH < 4f) return;

        _glassVisual.Size = new Vector2(logicalW, logicalH);

        // 1. Нативный DWM-композитор: живое размытие фона на 144/240 Гц силами Windows 11
        _systemBackdrop.UpdateDwmBlur(physWidth, physHeight, effectiveScale, config);

        // 2. Статичная текстура в полном разрешении 1.0x (physW x physH) поверх размытия
        EnsureOutputSurface(physWidth, physHeight);
        if (_outputSurface is null) return;

        float scale = (float)Math.Clamp(effectiveScale, 0.5, 4.0);
        float radiusPx = MathF.Min((float)config.CornerRadius * scale, MathF.Min(physWidth, physHeight) * 0.5f);
        float bevelPx = Math.Clamp((float)config.BevelWidth * scale, 6f, MathF.Min(physWidth, physHeight) * 0.45f);

        EnsureOverlayTextures(physWidth, physHeight, radiusPx, bevelPx, scale, config);

        using var ds = CanvasComposition.CreateDrawingSession(_outputSurface);
        ds.Clear(Colors.Transparent);

        using var clipGeo = CanvasGeometry.CreateRoundedRectangle(
            _canvasDevice, new Rect(0, 0, physWidth, physHeight), radiusPx, radiusPx);

        float frost = (float)Math.Clamp(config.FrostAmount, 0.0, 1.0);
        float darkTint = (float)Math.Clamp(config.DarkTint, 0.0, 0.80);
        float glassOpacity = (float)Math.Clamp(config.GlassOpacity, 0.02, 0.70);
        float tintStrength = (float)Math.Clamp(config.TintStrength, 0.0, 1.0);

        using (ds.CreateLayer(1f, clipGeo))
        {
            // Мягкое регулируемое затемнение (не перекрывает прозрачность фона)
            if (darkTint > 0.01f)
            {
                byte darkAlpha = (byte)Math.Clamp(MathF.Round(darkTint * 105f), 0, 115);
                ds.FillRectangle(0, 0, physWidth, physHeight, Windows.UI.Color.FromArgb(darkAlpha, 10, 14, 22));
            }

            // Мягкий стеклянный градиент заливки (~35°) от 8–18% (сверху-слева) к 2–5% (снизу-справа)
            var (tr, tg, tb) = config.GetTintRgb();
            float tintMix = tintStrength > 0.01f ? Math.Clamp(tintStrength * 0.78f, 0f, 0.78f) : 0f;
            byte gr = (byte)MathF.Round(255f * (1f - tintMix) + tr * tintMix);
            byte gg = (byte)MathF.Round(255f * (1f - tintMix) + tg * tintMix);
            byte gb = (byte)MathF.Round(255f * (1f - tintMix) + tb * tintMix);

            float densityFactor = Math.Clamp((glassOpacity - 0.02f) / 0.68f * 0.65f + frost * 0.35f, 0f, 1f);
            float topAlphaF = Math.Clamp(0.08f + densityFactor * 0.14f + tintStrength * 0.08f, 0.04f, 0.34f);
            float midAlphaF = topAlphaF * 0.52f;
            float botAlphaF = Math.Clamp(0.02f + densityFactor * 0.04f + tintStrength * 0.03f, 0.015f, 0.14f);

            var gradStops = new CanvasGradientStop[]
            {
                new() { Position = 0.0f, Color = Windows.UI.Color.FromArgb((byte)MathF.Round(topAlphaF * 255f), gr, gg, gb) },
                new() { Position = 0.45f, Color = Windows.UI.Color.FromArgb((byte)MathF.Round(midAlphaF * 255f), gr, gg, gb) },
                new() { Position = 1.0f, Color = Windows.UI.Color.FromArgb((byte)MathF.Round(botAlphaF * 255f), gr, gg, gb) }
            };

            // Направление ~35° от левого верхнего угла к правому нижнему
            float dx = physWidth;
            float dy = physWidth * MathF.Tan(35f * MathF.PI / 180f);
            using var glassGrad = new CanvasLinearGradientBrush(_canvasDevice, gradStops)
            {
                StartPoint = new Vector2(0f, 0f),
                EndPoint = new Vector2(dx, MathF.Min(physHeight * 1.15f, dy))
            };
            ds.FillRectangle(0, 0, physWidth, physHeight, glassGrad);

            // Лёгкое матовое зерно (Frost)
            if (frost > 0.01f && _frostGrainBitmap is not null)
            {
                ds.DrawImage(
                    _frostGrainBitmap,
                    new Rect(0, 0, physWidth, physHeight),
                    new Rect(0, 0, _frostGrainBitmap.SizeInPixels.Width, _frostGrainBitmap.SizeInPixels.Height),
                    frost * 0.24f);
            }
        }

        // Объёмная двойная стеклянная фаска (тонкий внешний блик 1.2 px + мягкое внутреннее свечение 3–4 px)
        if (_specularBitmap is not null && config.SpecularIntensity > 0.005)
            ds.DrawImage(_specularBitmap, new Rect(0, 0, physWidth, physHeight));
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

    private void EnsureOverlayTextures(int physW, int physH, float radiusPx, float bevelPx, float scale, HudConfig config)
    {
        bool geomChanged = _frostGrainBitmap is null
            || (int)_frostGrainBitmap.SizeInPixels.Width != physW
            || (int)_frostGrainBitmap.SizeInPixels.Height != physH
            || Math.Abs(_cachedCornerRadius - config.CornerRadius) > 0.1
            || Math.Abs(_cachedBevelWidth - config.BevelWidth) > 0.1
            || Math.Abs(_cachedScale - scale) > 0.005;

        bool specChanged = geomChanged
            || _specularBitmap is null
            || Math.Abs(_cachedSpecular - config.SpecularIntensity) > 0.01
            || Math.Abs(_cachedDispersion - config.ChromaticDispersion) > 0.01;

        if (geomChanged)
        {
            _cachedCornerRadius = config.CornerRadius;
            _cachedBevelWidth = config.BevelWidth;
            _cachedScale = scale;

            byte[] grainPixels = LiquidGlassMath.GenerateFrostGrainBytes(physW, physH);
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
                (float)Math.Clamp(config.ChromaticDispersion, 0.0, 1.5));

            _specularBitmap?.Dispose();
            _specularBitmap = CanvasBitmap.CreateFromBytes(_canvasDevice, specPixels, physW, physH, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, 96f);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ElementCompositionPreview.SetElementChildVisual(_hostElement, null);
        DisposeDeviceResources();
        _glassVisual.Dispose();
    }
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
                // Яркий хрустальный блик сверху-слева и мягкий встречный отблеск снизу-справа (как на референсе Glass Morphism)
                float topLeftLight = MathF.Pow(MathF.Max(0f, dotMain * 0.65f + 0.35f), 2.0f);
                float botRightLight = MathF.Pow(MathF.Max(0f, -dotMain * 0.65f + 0.35f), 2.4f);
                float directional = Math.Clamp(0.24f + topLeftLight * 0.90f + botRightLight * 0.52f, 0f, 1.25f);

                // 1) Тонкий чёткий внешний блик по периметру (~1.2 px)
                float outerRim = MathF.Exp(-MathF.Pow((d - 0.65f) / 0.44f, 2f)) * 0.92f * directional;
                // 2) Вторая полированная внутренняя кромка + мягкое внутреннее свечение (3–4 px) для объёма толстого стекла
                float innerBevel = MathF.Exp(-MathF.Pow((d - 3.2f) / 1.15f, 2f)) * 0.34f * directional;
                float innerGlow = MathF.Exp(-MathF.Pow((d - 4.2f) / 2.2f, 2f)) * 0.14f * directional;
                float topSheen = MathF.Pow(MathF.Max(0f, 1f - vNorm * 2.8f), 2.6f) * 0.03f;

                float baseWhite = (outerRim + innerBevel + innerGlow + topSheen) * specStrength;
                float r = baseWhite * insideMask;
                float g = baseWhite * insideMask;
                float b = MathF.Min(1f, baseWhite * 1.03f) * insideMask;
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
