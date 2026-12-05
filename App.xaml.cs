using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using SD = System.Drawing;
using SD2D = System.Drawing.Drawing2D;

namespace LiquidHUD;

public partial class App : Application
{
    private HudConfig? _config;
    private HardwareMonitor? _monitor;
    private MainWindow? _mainWindow;
    private SettingsWindow? _settingsWindow;
    private TrayIconManager? _trayIcon;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            LogError("UNHANDLED", $"{e.Message}\r\n{e.Exception}");
            e.Handled = true;
        };
    }

    internal static void LogError(string tag, string details)
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "liquidhud_log.txt");
            File.AppendAllText(path, $"[{DateTime.Now:HH:mm:ss}] {tag}:\r\n{details}\r\n\r\n");
        }
        catch { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _config = HudConfig.Load();
            Localization.SetLanguage(_config.Language);

            _monitor = new HardwareMonitor(_config);
            _monitor.Start();

            _mainWindow = new MainWindow(_config, _monitor);
            _mainWindow.Activate();

            _trayIcon = new TrayIconManager(
                _mainWindow,
                _config,
                onToggleHud: () => _mainWindow.ToggleVisibility(),
                onOpenSettings: OpenSettingsWindow,
                onToggleDragMode: ToggleDragMode,
                onToggleDemoMode: ToggleDemoMode,
                onResetPosition: () => _mainWindow.ResetPosition(),
                onExit: ExitApplication);
        }
        catch (Exception ex) { LogError("OnLaunched", ex.ToString()); }
    }

    private void OpenSettingsWindow()
    {
        if (_config is null || _monitor is null || _mainWindow is null) return;

        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_config, _monitor, _mainWindow);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Activate();
    }

    private void ToggleDragMode()
    {
        if (_config is null || _mainWindow is null) return;

        _config.DragMode = !_config.DragMode;
        _config.Save();
        _mainWindow.ApplyConfigToUi(opticalOnly: false);

        if (!_config.IsVisible)
            _mainWindow.SetOverlayVisible(true);
    }

    private void ToggleDemoMode()
    {
        if (_config is null) return;
        _config.ForceDemoMode = !_config.ForceDemoMode;
        _config.Save();
    }

    private void ExitApplication()
    {
        _trayIcon?.Dispose();
        _trayIcon = null;

        _settingsWindow?.Close();
        _mainWindow?.Close();
        _monitor?.Dispose();
        Exit();
    }
}

internal sealed class TrayIconManager : IDisposable
{
    public const uint WmTrayIcon = 0x8000 + 0x4C;

    public static void RestartApplication()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true
                });
            }
        }
        catch { }
        Environment.Exit(0);
    }

    private const uint CmdRestart = 9999;
    private const uint WmLButtonDblClk = 0x0203;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmNull = 0x0000;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint MfString = 0x00000000;
    private const uint MfChecked = 0x00000008;
    private const uint MfSeparator = 0x00000800;
    private const uint TpmReturnCmd = 0x0100;
    private const uint TpmRightButton = 0x0002;

    private const uint CmdToggleHud = 1001;
    private const uint CmdSettings = 1002;
    private const uint CmdToggleDrag = 1003;
    private const uint CmdToggleDemo = 1004;
    private const uint CmdResetPos = 1005;
    private const uint CmdExit = 1099;

    private readonly MainWindow _window;
    private readonly HudConfig _config;
    private readonly Action _onToggleHud;
    private readonly Action _onOpenSettings;
    private readonly Action _onToggleDragMode;
    private readonly Action _onToggleDemoMode;
    private readonly Action _onResetPosition;
    private readonly Action _onExit;

    private IntPtr _hIcon;
    private NOTIFYICONDATA _nid;
    private bool _added;
    private bool _disposed;

    public TrayIconManager(
        MainWindow window, HudConfig config,
        Action onToggleHud, Action onOpenSettings,
        Action onToggleDragMode, Action onToggleDemoMode,
        Action onResetPosition, Action onExit)
    {
        _window = window; _config = config;
        _onToggleHud = onToggleHud; _onOpenSettings = onOpenSettings;
        _onToggleDragMode = onToggleDragMode; _onToggleDemoMode = onToggleDemoMode;
        _onResetPosition = onResetPosition; _onExit = onExit;

        _hIcon = CreateLiquidGlassIconHandle();
        _nid = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _window.WindowHandle,
            uID = 1,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = WmTrayIcon,
            hIcon = _hIcon,
            szTip = $"LiquidHUD ({_config.GetHotkeyDisplayString()})"
        };

        _added = Shell_NotifyIconW(NimAdd, ref _nid);
        _window.CustomWindowMessage += OnWindowMessage;
        Localization.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged()
    {
        if (!_added || _disposed) return;
        _nid.szTip = $"LiquidHUD ({_config.GetHotkeyDisplayString()})";
        _ = Shell_NotifyIconW(NimModify, ref _nid);
    }

    private void OnWindowMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != WmTrayIcon) return;

        uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
        if (mouseMsg == WmLButtonDblClk) _window.DispatcherQueue.TryEnqueue(() => _onOpenSettings());
        else if (mouseMsg == WmRButtonUp) _window.DispatcherQueue.TryEnqueue(ShowContextMenu);
    }

    private void ShowContextMenu()
    {
        IntPtr hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero) return;

        try
        {
            string hk = _config.GetHotkeyDisplayString();
            string hudLabel = _config.IsVisible ? Localization.Format("TrayHide", hk) : Localization.Format("TrayShow", hk);

            AppendMenuW(hMenu, MfString, CmdToggleHud, hudLabel);
            AppendMenuW(hMenu, MfString, CmdSettings, Localization.Get("TraySettings"));
            AppendMenuW(hMenu, MfSeparator, 0, string.Empty);

            AppendMenuW(hMenu, MfString | (_config.DragMode ? MfChecked : 0), CmdToggleDrag, Localization.Get("TrayDragMode"));
            AppendMenuW(hMenu, MfString | (_config.ForceDemoMode ? MfChecked : 0), CmdToggleDemo, Localization.Get("TrayDemoMode"));
            AppendMenuW(hMenu, MfString, CmdResetPos, Localization.Get("TrayResetPos"));

            AppendMenuW(hMenu, MfSeparator, 0, string.Empty);
            AppendMenuW(hMenu, MfString, CmdRestart, Localization.Get("On") == "On" ? "Restart" : "Перезапустить");
            AppendMenuW(hMenu, MfString, CmdExit, Localization.Get("TrayExit"));

            GetCursorPos(out var pt);
            SetForegroundWindow(_window.WindowHandle);
            uint selected = TrackPopupMenuEx(hMenu, TpmReturnCmd | TpmRightButton, pt.X, pt.Y, _window.WindowHandle, IntPtr.Zero);
            PostMessageW(_window.WindowHandle, WmNull, IntPtr.Zero, IntPtr.Zero);

            switch (selected)
            {
                case CmdToggleHud: _onToggleHud(); break;
                case CmdSettings: _onOpenSettings(); break;
                case CmdToggleDrag: _onToggleDragMode(); break;
                case CmdToggleDemo: _onToggleDemoMode(); break;
                case CmdResetPos: _onResetPosition(); break;
                case CmdRestart: RestartApplication(); break;
                case CmdExit: _onExit(); break;
            }
        }
        finally { DestroyMenu(hMenu); }
    }

    private static IntPtr CreateLiquidGlassIconHandle()
    {
        using var bmp = new SD.Bitmap(32, 32, SD.Imaging.PixelFormat.Format32bppArgb);
        using var g = SD.Graphics.FromImage(bmp);
        g.SmoothingMode = SD2D.SmoothingMode.AntiAlias;
        g.Clear(SD.Color.Transparent);

        using (var path = new SD2D.GraphicsPath())
        {
            path.AddEllipse(2, 2, 28, 28);
            using var grad = new SD2D.PathGradientBrush(path)
            {
                CenterPoint = new SD.PointF(11f, 10f),
                CenterColor = SD.Color.FromArgb(245, 240, 250, 255),
                SurroundColors = [SD.Color.FromArgb(235, 36, 118, 232)]
            };
            g.FillEllipse(grad, 2, 2, 28, 28);
        }

        using (var rimPen = new SD.Pen(SD.Color.FromArgb(225, 255, 255, 255), 1.6f))
            g.DrawEllipse(rimPen, 2.8f, 2.8f, 26.4f, 26.4f);

        using (var glareBrush = new SD.SolidBrush(SD.Color.FromArgb(190, 255, 255, 255)))
            g.FillEllipse(glareBrush, 8, 7, 9, 6);

        return bmp.GetHicon();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _window.CustomWindowMessage -= OnWindowMessage;
        Localization.LanguageChanged -= OnLanguageChanged;
        if (_added) { Shell_NotifyIconW(NimDelete, ref _nid); _added = false; }
        if (_hIcon != IntPtr.Zero) { DestroyIcon(_hIcon); _hIcon = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize; public IntPtr hWnd; public uint uID; public uint uFlags; public uint uCallbackMessage; public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATA lpData);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, uint uIDNewItem, string lpNewItem);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
}