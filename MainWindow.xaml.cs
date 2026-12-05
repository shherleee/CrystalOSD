using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using WinRT.Interop;

namespace LiquidHUD;

public sealed partial class MainWindow : Window
{
    private const double BaseCardWidth = 360.0;

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int GwlpWndProc = -4;

    private static readonly nint WsPopup = unchecked((nint)0x80000000);
    private const nint WsCaption = 0x00C00000;
    private const nint WsThickFrame = 0x00040000;
    private const nint WsBorder = 0x00800000;
    private const nint WsDlgFrame = 0x00400000;
    private const nint WsSysMenu = 0x00080000;
    private const nint WsMinimizeBox = 0x00020000;
    private const nint WsMaximizeBox = 0x00010000;

    private const nint WsExTopMost = 0x00000008;
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExLayered = 0x00080000;
    private const nint WsExNoActivate = 0x08000000;
    private const uint LwaAlpha = 0x00000002;

    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmNcCalcSize = 0x0083;
    private const uint WmHotKey = 0x0312;

    private const uint ModNoRepeat = 0x4000;
    private const int HotkeyId = 0x4C48;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private static readonly IntPtr HwndTopMost = new(-1);

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const uint DwmwaColorNone = 0xFFFFFFFE;
    private const int DwmwcpDoNotRound = 1;
    private const uint DwmBbEnable = 0x00000001;
    private const uint DwmBbBlurRegion = 0x00000002;

    private const uint WdaNone = 0x00000000;
    private const uint WdaExcludeFromCapture = 0x00000011;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

    private readonly HudConfig _config;
    private readonly HardwareMonitor _monitor;
    private readonly DispatcherTimer _uiTimer;
    private readonly LiquidAdaptiveSystemBackdrop _systemBackdrop;

    private IntPtr _hwnd;
    private WndProcDelegate? _wndProcDelegate;
    private IntPtr _oldWndProc;
    private LiquidGlassSurfaceEngine? _glassEngine;

    private bool _isDragging;
    private POINT _dragStartCursor;
    private PointInt32 _dragStartWindowPos;

    private int _physWidth = 360;
    private int _physHeight = 210;
    private double _effectiveScale = 1.0;
    private long _lastTopmostTickMs;
    private long _lastSensorUpdateTickMs;
    private long _lastIdleSparklineTickMs;

    private float[] _latestFrameHistory = [];
    private double _latestAvgFrameMs = 8.0;
    private int _lastSparklineCount;
    private float _lastSparklineTail = float.NaN;
    private bool _isGameOrDemoActive;
    private bool _isClosing;

    public IntPtr WindowHandle => _hwnd;
    public event Action<uint, IntPtr, IntPtr>? CustomWindowMessage;

    public MainWindow(HudConfig config, HardwareMonitor monitor)
    {
        InitializeComponent();

        _config = config;
        _monitor = monitor;

        _systemBackdrop = new LiquidAdaptiveSystemBackdrop();
        SystemBackdrop = _systemBackdrop;

        _hwnd = WindowNative.GetWindowHandle(this);

        ConfigureOverlayWindow();
        SubclassWindowProc();
        RegisterGlobalHotkey();

        _glassEngine = new LiquidGlassSurfaceEngine(GlassHostLayer, _hwnd, _systemBackdrop, SetExcludeFromCapture, _config.RenderGpuMode);
        _glassEngine.SetCaptureVisibilityPreference(_config.VisibleInCapture);

        CardGrid.Loaded += (_, _) =>
        {
            ApplyConfigToUi();
            SyncWindowBoundsToContent();
            AppWindow.Move(new PointInt32(_config.WindowX, _config.WindowY));
            EnforceTopMost();
            UpdateStaticGlass();

            if (!_config.IsVisible)
                AppWindow.Hide();
        };

        ContentStack.SizeChanged += (_, _) => SyncWindowBoundsToContent();

        // Таймер 33 мс (30 FPS) для графика (только при новых кадрах); опрос датчиков и текст — раз в 500 мс
        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _uiTimer.Tick += OnUiTimerTick;
        UpdateGlassRefreshRate();
        _uiTimer.Start();

        Closed += OnMainWindowClosed;
    }

    private void SetExcludeFromCapture(bool exclude)
    {
        if (_hwnd == IntPtr.Zero) return;
        _ = SetWindowDisplayAffinity(_hwnd, exclude ? WdaExcludeFromCapture : WdaNone);
    }

    private void EnforceTopMost()
    {
        if (_hwnd == IntPtr.Zero || !_config.IsVisible) return;
        _ = SetWindowPos(_hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void ConfigureOverlayWindow()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        AppWindow.IsShownInSwitchers = false;

        nint style = GetWindowLongPtr(_hwnd, GwlStyle);
        style &= ~(WsCaption | WsThickFrame | WsBorder | WsDlgFrame | WsSysMenu | WsMinimizeBox | WsMaximizeBox);
        style |= WsPopup;
        SetWindowLongPtr(_hwnd, GwlStyle, style);

        // Включаем DWM-композицию на всю клиентскую область (hRgnBlur = IntPtr.Zero), чтобы CreateHostBackdropBrush просвечивал сквозь рабочий стол
        var blurBehind = new DWM_BLURBEHIND
        {
            dwFlags = DwmBbEnable,
            fEnable = true,
            hRgnBlur = IntPtr.Zero
        };
        _ = DwmEnableBlurBehindWindow(_hwnd, ref blurBehind);

        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        _ = DwmExtendFrameIntoClientArea(_hwnd, ref margins);

        uint borderColorNone = DwmwaColorNone;
        _ = DwmSetWindowAttribute(_hwnd, DwmwaBorderColor, ref borderColorNone, sizeof(uint));

        int cornerPref = DwmwcpDoNotRound;
        _ = DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

        ApplyClickThroughStyle();
    }

    public void ApplyClickThroughStyle()
    {
        if (_hwnd == IntPtr.Zero) return;

        bool clickThrough = _config.ClickThrough && !_config.DragMode;

        nint exStyle = GetWindowLongPtr(_hwnd, GwlExStyle);
        exStyle |= WsExTopMost | WsExToolWindow;

        if (clickThrough)
            exStyle |= WsExLayered | WsExTransparent | WsExNoActivate;
        else
            exStyle &= ~(WsExLayered | WsExTransparent | WsExNoActivate);

        SetWindowLongPtr(_hwnd, GwlExStyle, exStyle);
        _ = SetWindowPos(_hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChanged);

        // В WinUI 3 для полного пропуска кликов на WS_POPUP нужен WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
        // на главном _hwnd и на всех дочерних окнах (включая DesktopChildSiteBridge), без SetLayeredWindowAttributes
        EnumChildWindows(_hwnd, (childHwnd, lParam) =>
        {
            nint childEx = GetWindowLongPtr(childHwnd, GwlExStyle);
            if (clickThrough)
                childEx |= WsExLayered | WsExTransparent | WsExNoActivate;
            else
                childEx &= ~(WsExLayered | WsExTransparent | WsExNoActivate);

            SetWindowLongPtr(childHwnd, GwlExStyle, childEx);
            _ = SetWindowPos(childHwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpFrameChanged | 0x0004);
            return true;
        }, IntPtr.Zero);

        ViewportGrid.IsHitTestVisible = !clickThrough;
        DragHintPill.Visibility = _config.DragMode ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ResetPosition()
    {
        _config.WindowX = 28;
        _config.WindowY = 28;
        _config.Save();
        AppWindow.Move(new PointInt32(_config.WindowX, _config.WindowY));
    }

    public void ToggleVisibility()
    {
        _config.IsVisible = !_config.IsVisible;
        _config.Save();

        if (_config.IsVisible)
        {
            AppWindow.Show(activateWindow: false);
            EnforceTopMost();
            UpdateStaticGlass();
        }
        else
        {
            AppWindow.Hide();
        }
    }

    public void SetOverlayVisible(bool visible)
    {
        if (_config.IsVisible != visible) ToggleVisibility();
    }

    private void SubclassWindowProc()
    {
        _wndProcDelegate = CustomWndProc;
        IntPtr newProcPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
        _oldWndProc = SetWindowLongPtr(_hwnd, GwlpWndProc, newProcPtr);
    }

    public bool RegisterGlobalHotkey()
    {
        if (_hwnd == IntPtr.Zero) return false;
        UnregisterHotKey(_hwnd, HotkeyId);
        return RegisterHotKey(_hwnd, HotkeyId, _config.HotkeyModifiers | ModNoRepeat, _config.HotkeyVirtualKey);
    }

    private IntPtr CustomWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmNcCalcSize && wParam != IntPtr.Zero) return IntPtr.Zero;
        if (msg == WmEraseBkgnd) return new IntPtr(1);

        if (msg == WmHotKey && wParam.ToInt32() == HotkeyId)
        {
            DispatcherQueue.TryEnqueue(ToggleVisibility);
            return IntPtr.Zero;
        }

        if (msg == TrayIconManager.WmTrayIcon)
        {
            CustomWindowMessage?.Invoke(msg, wParam, lParam);
            return IntPtr.Zero;
        }

        return CallWindowProc(_oldWndProc, hWnd, msg, wParam, lParam);
    }

    public void ApplyConfigToUi(bool opticalOnly = false)
    {
        _config.Sanitize();

        if (!opticalOnly)
        {
            CardGrid.CornerRadius = new CornerRadius(_config.CornerRadius);

            HeaderRow.Visibility = (_config.ShowProcessName || _config.DragMode) ? Visibility.Visible : Visibility.Collapsed;
            ProcessNameText.Visibility = _config.ShowProcessName ? Visibility.Visible : Visibility.Collapsed;

            AvgFpsBlock.Visibility = _config.ShowAvgFps ? Visibility.Visible : Visibility.Collapsed;
            OnePercentBlock.Visibility = _config.ShowOnePercentLow ? Visibility.Visible : Visibility.Collapsed;
            PointOnePercentBlock.Visibility = _config.ShowPointOnePercentLow ? Visibility.Visible : Visibility.Collapsed;
            FrameTimeBlock.Visibility = _config.ShowFrameTimeMs ? Visibility.Visible : Visibility.Collapsed;

            FpsPrimaryRow.Visibility = (_config.ShowAvgFps || _config.ShowOnePercentLow || _config.ShowPointOnePercentLow || _config.ShowFrameTimeMs)
                ? Visibility.Visible : Visibility.Collapsed;
            SparklineContainer.Visibility = _config.ShowSparkline ? Visibility.Visible : Visibility.Collapsed;

            GpuCapsule.Visibility = _config.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
            CpuCapsule.Visibility = _config.ShowCpu ? Visibility.Visible : Visibility.Collapsed;
            RamCapsule.Visibility = _config.ShowRam ? Visibility.Visible : Visibility.Collapsed;

            GpuCol.Width = _config.ShowGpu ? new GridLength(1.3, GridUnitType.Star) : new GridLength(0);
            CpuCol.Width = _config.ShowCpu ? new GridLength(0.95, GridUnitType.Star) : new GridLength(0);
            RamCol.Width = _config.ShowRam ? new GridLength(0.95, GridUnitType.Star) : new GridLength(0);

            HardwareCapsulesRow.Visibility = (_config.ShowGpu || _config.ShowCpu || _config.ShowRam)
                ? Visibility.Visible : Visibility.Collapsed;

            _glassEngine?.SetRenderGpuMode(_config.RenderGpuMode);
            _glassEngine?.SetCaptureVisibilityPreference(_config.VisibleInCapture);
            ApplyClickThroughStyle();
            SyncWindowBoundsToContent();
        }

        UpdateStaticGlass();
    }

    public void UpdateFastOptics() => UpdateStaticGlass();

    private void SyncWindowBoundsToContent()
    {
        if (_hwnd == IntPtr.Zero) return;

        CardGrid.Measure(new Size(BaseCardWidth, double.PositiveInfinity));
        double baseW = BaseCardWidth;
        double baseH = Math.Max(48.0, Math.Ceiling(CardGrid.DesiredSize.Height));

        double scale = Math.Clamp(_config.UiScale, 0.70, 1.50);
        double dpi = CardGrid.XamlRoot?.RasterizationScale ?? (GetDpiForWindow(_hwnd) / 96.0);
        _effectiveScale = scale * dpi;

        RootViewbox.Width = baseW * scale;
        RootViewbox.Height = baseH * scale;

        _physWidth = Math.Max(64, (int)Math.Ceiling(baseW * _effectiveScale));
        _physHeight = Math.Max(48, (int)Math.Ceiling(baseH * _effectiveScale));

        AppWindow.Resize(new SizeInt32(_physWidth, _physHeight));

        // Обрезаем окно по скруглённому прямоугольнику, чтобы DesktopAcrylicController не оставлял острых углов
        int cornerDiam = Math.Max(4, (int)Math.Round(_config.CornerRadius * _effectiveScale * 2.0));
        IntPtr roundRgn = CreateRoundRectRgn(0, 0, _physWidth + 1, _physHeight + 1, cornerDiam, cornerDiam);
        if (roundRgn != IntPtr.Zero)
        {
            // При успешном SetWindowRgn система забирает владение регионом
            if (SetWindowRgn(_hwnd, roundRgn, true) == 0)
                DeleteObject(roundRgn);
        }

        UpdateStaticGlass();
    }

    private void UpdateStaticGlass()
    {
        if (_isClosing || !_config.IsVisible || _glassEngine is null) return;
        PointInt32 p = AppWindow.Position;
        _glassEngine.UpdateAndRender(p.X, p.Y, _physWidth, _physHeight, _effectiveScale, _config, recaptureBackdrop: true, opticalConfigChanged: true);
    }

    public void UpdateGlassRefreshRate()
    {
        _lastGlassRenderTickMs = 0;
        if (_uiTimer is null) return;
        if (_config.PowerSavingGlass)
        {
            _uiTimer.Interval = TimeSpan.FromMilliseconds(33);
        }
        else
        {
            int fps = Math.Clamp(_config.GlassRefreshFps, 1, 360);
            double ms = Math.Clamp(1000.0 / fps, 4.0, 1000.0);
            _uiTimer.Interval = TimeSpan.FromMilliseconds(ms);
        }
    }

    private long _lastGlassRenderTickMs;
    private void OnUiTimerTick(object? sender, object e)
    {
        if (_config.IsVisible && !_config.PowerSavingGlass && _glassEngine is not null)
        {
            long tickNow = Environment.TickCount64;
            int targetFps = Math.Clamp(_config.GlassRefreshFps, 1, 360);
            long glassIntervalMs = Math.Max(4, (long)Math.Round(1000.0 / targetFps));
            if (_isDragging || (tickNow - _lastGlassRenderTickMs) >= glassIntervalMs)
            {
                _lastGlassRenderTickMs = tickNow;
                PointInt32 pos = AppWindow.Position;
                _glassEngine.UpdateAndRender(pos.X, pos.Y, _physWidth, _physHeight, _effectiveScale, _config, recaptureBackdrop: true);
            }
        }
        if (_isClosing || !_config.IsVisible) return;

        long nowMs = Environment.TickCount64;
        bool needSensorPoll = (nowMs - _lastSensorUpdateTickMs) >= 500 || _lastSensorUpdateTickMs == 0;

        // В режиме IDLE не дёргаем GetSnapshot() и SparklineCanvas каждые 33 мс — ждём интервал 500 мс (или 250 мс для графика)
        if (!needSensorPoll && (!_config.ShowSparkline || !_isGameOrDemoActive))
        {
            if (_config.ShowSparkline && _latestFrameHistory.Length > 0 && (nowMs - _lastIdleSparklineTickMs) >= 250)
            {
                _lastIdleSparklineTickMs = nowMs;
                _latestFrameHistory = [];
                _lastSparklineCount = 0;
                _lastSparklineTail = float.NaN;
                SparklineCanvas?.Invalidate();
            }
            return;
        }

        TelemetrySnapshot snap = _monitor.GetSnapshot();
        _isGameOrDemoActive = snap.RtssConnected || snap.IsDemoMode;

        // График перерисовываем ТОЛЬКО когда в буфер действительно пришёл новый кадр (или раз в 250 мс в IDLE)
        if (_config.ShowSparkline)
        {
            float[] history = snap.FrameTimeHistory;
            int count = history.Length;
            float tail = count > 0 ? history[count - 1] : float.NaN;
            bool hasNewFrame = count != _lastSparklineCount
                || (count > 0 && MathF.Abs(tail - _lastSparklineTail) > 0.001f)
                || Math.Abs(snap.FrameTimeMs - _latestAvgFrameMs) > 0.05;

            if (hasNewFrame && (_isGameOrDemoActive || (nowMs - _lastIdleSparklineTickMs) >= 250))
            {
                if (!_isGameOrDemoActive) _lastIdleSparklineTickMs = nowMs;
                _latestFrameHistory = history;
                _latestAvgFrameMs = snap.FrameTimeMs > 0.1 ? snap.FrameTimeMs : 8.0;
                _lastSparklineCount = count;
                _lastSparklineTail = tail;
                SparklineCanvas?.Invalidate();
            }
        }

        if (!needSensorPoll) return;
        _lastSensorUpdateTickMs = nowMs;

        if (nowMs - _lastTopmostTickMs >= 500 && !_isDragging)
        {
            _lastTopmostTickMs = nowMs;
            EnforceTopMost();
        }

        RtssAlertDot.Visibility = (_config.ShowProcessName && snap.RtssStatus != RtssStatus.Running)
            ? Visibility.Visible
            : Visibility.Collapsed;

        ProcessNameText.Text = !string.IsNullOrWhiteSpace(_config.CustomHeaderTitle)
            ? _config.CustomHeaderTitle.Trim().ToUpperInvariant()
            : snap.ActiveProcessName;

        string avgStr = snap.AvgFps > 0.5 ? Math.Round(snap.AvgFps).ToString("0", CultureInfo.InvariantCulture) : "--";
        AvgFpsText.Text = avgStr;
        AvgFpsShadowText.Text = avgStr;

        OnePercentText.Text = snap.OnePercentLowFps > 0.5 ? Math.Round(snap.OnePercentLowFps).ToString("0", CultureInfo.InvariantCulture) : "--";
        PointOnePercentText.Text = snap.PointOnePercentLowFps > 0.5 ? Math.Round(snap.PointOnePercentLowFps).ToString("0", CultureInfo.InvariantCulture) : "--";
        FrameTimeText.Text = snap.FrameTimeMs > 0.05 ? snap.FrameTimeMs.ToString("0.0", CultureInfo.InvariantCulture) : "--";

        if (snap.GpuAvailable)
        {
            GpuLoadText.Text = $"{snap.GpuUsagePercent}%";
            GpuTempText.Text = $"{snap.GpuTempC}°";
            GpuVramText.Text = snap.GpuVramUsedGb > 0.05 ? $"{snap.GpuVramUsedGb.ToString("0.0", CultureInfo.InvariantCulture)}G" : string.Empty;
        }
        else
        {
            GpuLoadText.Text = "N/A";
            GpuTempText.Text = string.Empty;
            GpuVramText.Text = string.Empty;
        }

        CpuLoadText.Text = $"{snap.CpuUsagePercent}%";
        CpuTempText.Text = snap.CpuTempC > 0 ? $"{snap.CpuTempC}°" : string.Empty;
        RamUsedText.Text = snap.RamUsedGb.ToString("0.0", CultureInfo.InvariantCulture);
    }

    private void OnSparklineDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        float w = (float)sender.ActualWidth, h = (float)sender.ActualHeight;
        if (w < 8f || h < 6f) return;

        float[] data = _latestFrameHistory;
        if (data.Length < 2) return;

        float minVal = float.MaxValue, maxVal = float.MinValue;
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] < minVal) minVal = data[i];
            if (data[i] > maxVal) maxVal = data[i];
        }

        float yMin = MathF.Max(0f, minVal - 1.4f);
        float yMax = MathF.Max(yMin + 6.5f, maxVal + 1.8f);
        float yRange = MathF.Max(1f, yMax - yMin);

        float drawW = w - 5f, drawH = h - 6f;
        int n = data.Length;
        var pts = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            float x = (float)i / (n - 1) * drawW;
            float norm = Math.Clamp((data[i] - yMin) / yRange, 0f, 1f);
            pts[i] = new Vector2(x, 3f + drawH * (1f - norm));
        }

        float avgY = 3f + drawH * (1f - Math.Clamp(((float)_latestAvgFrameMs - yMin) / yRange, 0f, 1f));
        ds.DrawLine(0f, avgY, drawW, avgY, Windows.UI.Color.FromArgb(36, 255, 255, 255), 1f);

        using var lineBuilder = new CanvasPathBuilder(sender);
        using var fillBuilder = new CanvasPathBuilder(sender);
        lineBuilder.BeginFigure(pts[0]);
        fillBuilder.BeginFigure(new Vector2(pts[0].X, h));
        fillBuilder.AddLine(pts[0]);

        for (int i = 1; i < n - 1; i++)
        {
            Vector2 mid = (pts[i] + pts[i + 1]) * 0.5f;
            lineBuilder.AddQuadraticBezier(pts[i], mid);
            fillBuilder.AddQuadraticBezier(pts[i], mid);
        }

        lineBuilder.AddLine(pts[n - 1]);
        lineBuilder.EndFigure(CanvasFigureLoop.Open);
        fillBuilder.AddLine(pts[n - 1]);
        fillBuilder.AddLine(new Vector2(pts[n - 1].X, h));
        fillBuilder.EndFigure(CanvasFigureLoop.Closed);

        using var lineGeo = CanvasGeometry.CreatePath(lineBuilder);
        using var fillGeo = CanvasGeometry.CreatePath(fillBuilder);

        var stops = new CanvasGradientStop[]
        {
            new() { Position = 0f, Color = Windows.UI.Color.FromArgb(62, 255, 255, 255) },
            new() { Position = 1f, Color = Windows.UI.Color.FromArgb(0, 255, 255, 255) }
        };
        using var fillBrush = new CanvasLinearGradientBrush(sender, stops) { StartPoint = new Vector2(0f, 3f), EndPoint = new Vector2(0f, h) };
        ds.FillGeometry(fillGeo, fillBrush);

        using var strokeStyle = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };
        ds.DrawGeometry(lineGeo, Windows.UI.Color.FromArgb(232, 255, 255, 255), 1.55f, strokeStyle);

        Vector2 head = pts[n - 1];
        ds.FillCircle(head, 4.2f, Windows.UI.Color.FromArgb(65, 255, 255, 255));
        ds.FillCircle(head, 2.0f, Windows.UI.Color.FromArgb(255, 255, 255, 255));
    }

    private void OnCardPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_config.DragMode || !e.GetCurrentPoint(CardGrid).Properties.IsLeftButtonPressed) return;
        if (GetCursorPos(out _dragStartCursor))
        {
            _dragStartWindowPos = AppWindow.Position;
            _isDragging = true;
            CardGrid.CapturePointer(e.Pointer);
            e.Handled = true;
        }
    }

    private void OnCardPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        if (GetCursorPos(out var current))
        {
            AppWindow.Move(new PointInt32(_dragStartWindowPos.X + (current.X - _dragStartCursor.X),
                                          _dragStartWindowPos.Y + (current.Y - _dragStartCursor.Y)));
        }
    }

    private void OnCardPointerReleased(object sender, PointerRoutedEventArgs e) { if (_isDragging) FinishDrag(e.Pointer); }
    private void OnCardPointerCaptureLost(object sender, PointerRoutedEventArgs e) { if (_isDragging) FinishDrag(null); }

    private void FinishDrag(Pointer? pointer)
    {
        _isDragging = false;
        if (pointer is not null) CardGrid.ReleasePointerCapture(pointer);
        _config.WindowX = AppWindow.Position.X;
        _config.WindowY = AppWindow.Position.Y;
        _config.Save();
    }

    private void OnMainWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosing = true;
        _uiTimer.Stop();

        if (_hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, HotkeyId);
            if (_oldWndProc != IntPtr.Zero) { SetWindowLongPtr(_hwnd, GwlpWndProc, _oldWndProc); _oldWndProc = IntPtr.Zero; }
        }

        _glassEngine?.Dispose();
        _glassEngine = null;
        _systemBackdrop.Dispose();

        if (SparklineCanvas is not null) { SparklineCanvas.Draw -= OnSparklineDraw; SparklineCanvas.RemoveFromVisualTree(); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct DWM_BLURBEHIND { public uint dwFlags; [MarshalAs(UnmanagedType.Bool)] public bool fEnable; public IntPtr hRgnBlur; [MarshalAs(UnmanagedType.Bool)] public bool fTransitionOnMaximized; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);
    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(IntPtr hWnd, ref DWM_BLURBEHIND pBlurBehind);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);
}