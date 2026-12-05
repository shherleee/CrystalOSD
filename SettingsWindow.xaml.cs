using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using WinRT.Interop;

namespace LiquidHUD;

public sealed partial class SettingsWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private readonly record struct HotkeyKeyItem(string Label, uint Vk);

    private static readonly HotkeyKeyItem[] AvailableKeys =
    [
        new("H", 0x48), new("O", 0x4F),
        new("F8", 0x77), new("F9", 0x78), new("F10", 0x79), new("F11", 0x7A), new("F12", 0x7B),
        new("Insert", 0x2D), new("Home", 0x24), new("End", 0x23), new("~", 0xC0)
    ];

    private static readonly string[] GpuModeIds = ["Auto", "iGPU", "dGPU"];

    private readonly HudConfig _config;
    private readonly HardwareMonitor _monitor;
    private readonly MainWindow _mainWindow;
    private readonly DispatcherTimer _statusTimer;
    private readonly List<GpuAdapterInfo> _gpuAdapters;
    private readonly IntPtr _hwnd;
    private PointInt32? _lastKnownPos;
    private bool _isLoading = true;

    public SettingsWindow(HudConfig config, HardwareMonitor monitor, MainWindow mainWindow)
    {
        InitializeComponent();

        _config = config;
        _monitor = monitor;
        _mainWindow = mainWindow;
        _hwnd = WindowNative.GetWindowHandle(this);
        _gpuAdapters = GpuAdapterEnumerator.EnumerateAdapters();

        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(540, 820));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsMaximizable = false;

        RestoreWindowPosition();

        HotkeyKeyCombo.ItemsSource = AvailableKeys.Select(k => k.Label).ToList();

        ApplyThemeToWindow();
        ApplyLocalization();
        LoadValuesFromConfig();
        RefreshRtssStatusBanner();

        Localization.LanguageChanged += OnGlobalLanguageChanged;

        AppWindow.Changed += (_, args) =>
        {
            if (args.DidPositionChange)
                _lastKnownPos = AppWindow.Position;
        };

        AppWindow.Closing += (_, _) => SaveWindowPosition();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => RefreshRtssStatusBanner();
        _statusTimer.Start();

        Closed += (_, _) =>
        {
            SaveWindowPosition();
            _statusTimer.Stop();
            Localization.LanguageChanged -= OnGlobalLanguageChanged;
        };

        _isLoading = false;
    }

    private void RestoreWindowPosition()
    {
        if (!_config.SettingsWindowX.HasValue || !_config.SettingsWindowY.HasValue) return;

        int vx = GetSystemMetrics(SmXVirtualScreen);
        int vy = GetSystemMetrics(SmYVirtualScreen);
        int vw = Math.Max(800, GetSystemMetrics(SmCxVirtualScreen));
        int vh = Math.Max(600, GetSystemMetrics(SmCyVirtualScreen));

        int x = Math.Clamp(_config.SettingsWindowX.Value, vx, vx + vw - 160);
        int y = Math.Clamp(_config.SettingsWindowY.Value, vy, vy + vh - 120);

        AppWindow.Move(new PointInt32(x, y));
        _lastKnownPos = new PointInt32(x, y);
    }

    private void SaveWindowPosition()
    {
        try
        {
            PointInt32 pos = _lastKnownPos ?? AppWindow.Position;
            if (pos.X > -10000 && pos.Y > -10000)
            {
                _config.SettingsWindowX = pos.X;
                _config.SettingsWindowY = pos.Y;
                _config.Save();
            }
        }
        catch { }
    }

    private void ApplyThemeToWindow()
    {
        bool isDark = !string.Equals(_config.AppTheme, "Light", StringComparison.OrdinalIgnoreCase);
        RootGrid.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;

        int darkAttr = isDark ? 1 : 0;
        if (_hwnd != IntPtr.Zero)
            _ = DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, ref darkAttr, sizeof(int));

        UpdateThemeToggleButtonText();
    }

    private void UpdateThemeToggleButtonText()
    {
        bool isDark = !string.Equals(_config.AppTheme, "Light", StringComparison.OrdinalIgnoreCase);
        ThemeToggleBtn.Content = isDark
            ? $"☀  {Localization.Get("ThemeLight")}"
            : $"🌙  {Localization.Get("ThemeDark")}";
    }

    private void OnGlobalLanguageChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyLocalization();
            RefreshRtssStatusBanner();
        });
    }

    private void ApplyLocalization()
    {
        _isLoading = true;
        _isLoading = true;

        Title = Localization.Get("SettingsTitle");
        SubtitleText.Text = Localization.Get("Subtitle");

        SecRtssTitle.Text = Localization.Get("SecRtss");
        LaunchRtssBtn.Content = Localization.Get("RtssLaunchBtn");
        DownloadAfterburnerBtn.Content = Localization.Get("DownloadAfterburner");

        string onStr = Localization.Get("On");
        string offStr = Localization.Get("Off");

        AutoStartRtssToggle.Header = Localization.Get("AutoStartRtss");
        AutoStartRtssToggle.OnContent = onStr;
        AutoStartRtssToggle.OffContent = offStr;

        UpdateThemeToggleButtonText();

        SecGeneralTitle.Text = Localization.Get("SecGeneral");
        LanguageLabel.Text = Localization.Get("Language");
        RenderGpuLabel.Text = Localization.Get("RenderGpu");
        PopulateRenderGpuCombo();

        CustomTitleLabel.Text = Localization.Get("CustomTitle");
        CustomTitleBox.PlaceholderText = Localization.Get("CustomTitlePlaceholder");
        ResetTitleBtn.Content = Localization.Get("Reset");
        HotkeyLabel.Text = Localization.Get("HotkeyLabel");
        ApplyHotkeyBtn.Content = Localization.Get("Apply");
        HotkeyStatusText.Text = Localization.Format("HotkeyActive", _config.GetHotkeyDisplayString());

        PowerSavingToggle.Header = Localization.Get("PowerSaving");
        PowerSavingToggle.OnContent = Localization.Get("On");
        PowerSavingToggle.OffContent = Localization.Get("Off");

        bool isEnLoc = Localization.Get("On") == "On";
        GlassRefreshFpsLabel.Text = isEnLoc ? "Liquid Glass refresh rate (FPS)" : "Частота обновления Liquid Glass (FPS)";
        GlassScaleLabel.Text = isEnLoc ? "Refraction render scale" : "Масштаб рендера преломления";
        GlassScaleDescText.Text = isEnLoc
            ? "0.5x renders blurred background refraction at half resolution (4x lower GPU load) while keeping the 1.0x glossy rim razor-sharp. 1.0x provides full native lens sharpness."
            : "0.5x рендерит размытие и преломление фона в половинном разрешении (в 4 раза меньше нагрузка на GPU), сохраняя чёткую глянцевую фаску 1.0x. 1.0x — максимальная чёткость деталей сквозь линзу.";

        _isLoading = true;
        _isLoading = true;
        int savedScaleIdx = _config.HalfResRefraction ? 1 : 0;
        GlassScaleComboBox.Items.Clear();
        GlassScaleComboBox.Items.Add(isEnLoc ? "1.0x (Quality)" : "1.0x (Качество)");
        GlassScaleComboBox.Items.Add(isEnLoc ? "0.5x (Performance)" : "0.5x (Производительность)");
        GlassScaleComboBox.SelectedIndex = savedScaleIdx;
        _isLoading = false;

        ClickThroughToggle.Header = Localization.Get("ClickThrough");
        ClickThroughToggle.OnContent = Localization.Get("ClickThroughOn");
        ClickThroughToggle.OffContent = Localization.Get("ClickThroughOff");

        DragModeToggle.Header = Localization.Get("DragMode");
        DragModeToggle.OnContent = Localization.Get("DragModeOn");
        DragModeToggle.OffContent = Localization.Get("DragModeOff");

        VisibleInCaptureToggle.Header = Localization.Get("VisibleInCapture");
        VisibleInCaptureToggle.OnContent = Localization.Get("VisibleInCaptureOn");
        VisibleInCaptureToggle.OffContent = Localization.Get("VisibleInCaptureOff");

        ForceDemoToggle.Header = Localization.Get("DemoMode");
        ForceDemoToggle.OnContent = onStr;
        ForceDemoToggle.OffContent = offStr;

        AutoDemoToggle.Header = Localization.Get("AutoDemo");
        AutoDemoToggle.OnContent = onStr;
        AutoDemoToggle.OffContent = offStr;

        ResetPosBtn.Content = Localization.Get("ResetPosition");

        SecStyleTitle.Text = Localization.Get("SecStyle");
        PresetLabel.Text = Localization.Get("Preset");
        PresetNameBox.PlaceholderText = Localization.Get("PresetNamePlaceholder");
        SavePresetBtn.Content = Localization.Get("PresetSave");
        DeletePresetBtn.Content = Localization.Get("PresetDelete");
        CopyPresetBtn.Content = Localization.Get("PresetCopyCode");
        PastePresetBtn.Content = Localization.Get("PresetPasteCode");
        RefreshPresetCombo();

        OpacityLabel.Text = Localization.Get("GlassOpacity");
        DarkTintLabel.Text = Localization.Get("DarkTint");
        FrostLabel.Text = Localization.Get("FrostAmount");
        BlurLabel.Text = Localization.Get("BlurAmount");
        RefractionLabel.Text = Localization.Get("Refraction");
        SpecularLabel.Text = Localization.Get("SpecularRim");
        ChromaticLabel.Text = Localization.Get("Chromatic");
        TintColorLabel.Text = Localization.Get("TintColor");
        TintStrengthLabel.Text = Localization.Get("TintStrength");
        ScaleLabel.Text = Localization.Get("HudScale");

        SecMetricsTitle.Text = Localization.Get("SecMetrics");
        ConfigureMetricToggle(ShowAvgFpsToggle, "MetricAvgFps", onStr, offStr);
        ConfigureMetricToggle(ShowOnePercentToggle, "Metric1Low", onStr, offStr);
        ConfigureMetricToggle(ShowPointOneToggle, "Metric01Low", onStr, offStr);
        ConfigureMetricToggle(ShowMsToggle, "MetricFrametime", onStr, offStr);
        ConfigureMetricToggle(ShowSparklineToggle, "MetricSparkline", onStr, offStr);
        ConfigureMetricToggle(ShowGpuToggle, "MetricGpu", onStr, offStr);
        ConfigureMetricToggle(ShowCpuToggle, "MetricCpu", onStr, offStr);
        ConfigureMetricToggle(ShowRamToggle, "MetricRam", onStr, offStr);
        ConfigureMetricToggle(ShowProcessToggle, "MetricHeader", onStr, offStr);

        ResetStyleBtn.Content = Localization.Get("ResetStyle");
        DoneBtn.Content = Localization.Get("Done");

        _isLoading = false;
    }

    private static void ConfigureMetricToggle(ToggleSwitch toggle, string key, string onStr, string offStr)
    {
        toggle.Header = Localization.Get(key);
        toggle.OnContent = onStr;
        toggle.OffContent = offStr;
    }

    private void PopulateRenderGpuCombo()
    {
        var iGpu = _gpuAdapters.FirstOrDefault(a => a.IsIntegrated);
        var dGpu = _gpuAdapters.FirstOrDefault(a => !a.IsIntegrated);
        string unavail = Localization.Get("GpuUnavailable");

        string autoLabel = Localization.Get("GpuAuto");
        string iGpuLabel = iGpu is not null
            ? $"{Localization.Get("GpuIntegrated")} ({iGpu.Name})"
            : $"{Localization.Get("GpuIntegrated")} ({unavail})";
        string dGpuLabel = dGpu is not null
            ? $"{Localization.Get("GpuDiscrete")} ({dGpu.Name})"
            : $"{Localization.Get("GpuDiscrete")} ({unavail})";

        RenderGpuCombo.ItemsSource = null;
        RenderGpuCombo.Items.Clear();
        RenderGpuCombo.Items.Add(new ComboBoxItem { Content = autoLabel, IsEnabled = true });
        RenderGpuCombo.Items.Add(new ComboBoxItem { Content = iGpuLabel, IsEnabled = iGpu is not null });
        RenderGpuCombo.Items.Add(new ComboBoxItem { Content = dGpuLabel, IsEnabled = dGpu is not null });
        int idx = Array.FindIndex(GpuModeIds, m => string.Equals(m, _config.RenderGpuMode, StringComparison.OrdinalIgnoreCase));
        RenderGpuCombo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void RefreshPresetCombo()
    {
        bool prev = _isLoading;
        _isLoading = true;

        PresetCombo.ItemsSource = _config.UserPresets.Select(p => p.Name).ToList();
        int idx = _config.UserPresets.FindIndex(p => string.Equals(p.Name, _config.ActivePresetName, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 && _config.UserPresets.Count > 0) idx = 0;
        PresetCombo.SelectedIndex = idx;

        if (idx >= 0 && idx < _config.UserPresets.Count)
            PresetNameBox.Text = _config.UserPresets[idx].Name;

        DeletePresetBtn.IsEnabled = _config.UserPresets.Count > 1;
        _isLoading = prev;
    }

    private void RefreshRtssStatusBanner()
    {
        switch (_monitor.CurrentRtssStatus)
        {
            case RtssStatus.Running:
                RtssStatusDot.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 197, 94));
                RtssStatusText.Text = Localization.Get("RtssRunning");
                LaunchRtssBtn.Visibility = Visibility.Collapsed;
                AutoStartRtssToggle.Visibility = Visibility.Visible;
                DownloadAfterburnerBtn.Visibility = Visibility.Collapsed;
                break;

            case RtssStatus.InstalledNotRunning:
                RtssStatusDot.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 68, 68));
                RtssStatusText.Text = Localization.Get("RtssNotRunning");
                LaunchRtssBtn.Visibility = Visibility.Visible;
                AutoStartRtssToggle.Visibility = Visibility.Visible;
                DownloadAfterburnerBtn.Visibility = Visibility.Collapsed;
                break;

            default:
                RtssStatusDot.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 68, 68));
                RtssStatusText.Text = Localization.Get("RtssNotInstalled");
                LaunchRtssBtn.Visibility = Visibility.Collapsed;
                AutoStartRtssToggle.Visibility = Visibility.Collapsed;
                DownloadAfterburnerBtn.Visibility = Visibility.Visible;
                break;
        }
    }

    private void LoadValuesFromConfig()
    {
        _isLoading = true;

        LanguageCombo.SelectedIndex = _config.Language == "ru" ? 1 : 0;
        AutoStartRtssToggle.IsOn = _config.AutoStartRtss;

        int gpuIdx = Array.FindIndex(GpuModeIds, m => string.Equals(m, _config.RenderGpuMode, StringComparison.OrdinalIgnoreCase));
        RenderGpuCombo.SelectedIndex = gpuIdx >= 0 ? gpuIdx : 0;

        RefreshPresetCombo();

        RefractionSlider.Value = _config.RefractionStrength;
        BlurSlider.Value = _config.BlurAmount;
        FrostSlider.Value = Math.Round(_config.FrostAmount * 100.0);
        DarkTintSlider.Value = Math.Round(_config.DarkTint * 100.0);
        OpacitySlider.Value = Math.Round(_config.GlassOpacity * 100.0);
        SpecularSlider.Value = Math.Round(_config.SpecularIntensity * 100.0);
        DispersionSlider.Value = Math.Round(_config.ChromaticDispersion * 100.0);
        TintStrengthSlider.Value = Math.Round(_config.TintStrength * 100.0);
        TintHexBox.Text = _config.TintColorHex;
        ScaleSlider.Value = _config.UiScale;

        CustomTitleBox.Text = _config.CustomHeaderTitle;
        PowerSavingToggle.IsOn = _config.PowerSavingGlass;
        GlassRefreshFpsLabel.Text = _config.Language == "en" ? "Liquid Glass refresh rate (FPS)" : "Частота обновления Liquid Glass (FPS)";
        GlassRefreshFpsBox.Value = Math.Clamp(_config.GlassRefreshFps, 1, 360);
        GlassRefreshFpsBox.IsEnabled = !_config.PowerSavingGlass;
        GlassScaleComboBox.IsEnabled = !_config.PowerSavingGlass;
        ClickThroughToggle.IsOn = _config.ClickThrough;
        DragModeToggle.IsOn = _config.DragMode;
        VisibleInCaptureToggle.IsOn = _config.VisibleInCapture;
        ForceDemoToggle.IsOn = _config.ForceDemoMode;
        AutoDemoToggle.IsOn = _config.AutoDemoWhenIdle;

        ModAltCheck.IsChecked = (_config.HotkeyModifiers & 0x0001) != 0;
        ModCtrlCheck.IsChecked = (_config.HotkeyModifiers & 0x0002) != 0;
        ModShiftCheck.IsChecked = (_config.HotkeyModifiers & 0x0004) != 0;

        int keyIdx = Array.FindIndex(AvailableKeys, k => k.Vk == _config.HotkeyVirtualKey);
        HotkeyKeyCombo.SelectedIndex = keyIdx >= 0 ? keyIdx : 0;
        HotkeyStatusText.Text = Localization.Format("HotkeyActive", _config.GetHotkeyDisplayString());

        ShowAvgFpsToggle.IsOn = _config.ShowAvgFps;
        ShowOnePercentToggle.IsOn = _config.ShowOnePercentLow;
        ShowPointOneToggle.IsOn = _config.ShowPointOnePercentLow;
        ShowMsToggle.IsOn = _config.ShowFrameTimeMs;
        ShowSparklineToggle.IsOn = _config.ShowSparkline;
        ShowGpuToggle.IsOn = _config.ShowGpu;
        ShowCpuToggle.IsOn = _config.ShowCpu;
        ShowRamToggle.IsOn = _config.ShowRam;
        ShowProcessToggle.IsOn = _config.ShowProcessName;

        UpdateValueLabels();
        UpdateTintPreview();
        _isLoading = false;
    }

    private void UpdateValueLabels()
    {
        RefractionVal.Text = $"{_config.RefractionStrength:0} px";
        BlurVal.Text = $"{_config.BlurAmount:0.0} px";
        FrostVal.Text = $"{Math.Round(_config.FrostAmount * 100)}%";
        DarkTintVal.Text = $"{Math.Round(_config.DarkTint * 100)}%";
        OpacityVal.Text = $"{Math.Round(_config.GlassOpacity * 100)}%";
        SpecularVal.Text = $"{Math.Round(_config.SpecularIntensity * 100)}%";
        DispersionVal.Text = $"{Math.Round(_config.ChromaticDispersion * 100)}%";
        TintStrengthVal.Text = $"{Math.Round(_config.TintStrength * 100)}%";
        ScaleVal.Text = $"{_config.UiScale.ToString("0.00", CultureInfo.InvariantCulture)}×";
    }

    private void UpdateTintPreview()
    {
        var (r, g, b) = _config.GetTintRgb();
        TintPreviewDot.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, b));
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        string lang = LanguageCombo.SelectedIndex == 1 ? "ru" : "en";
        _config.Language = lang;
        _config.Save();
        Localization.SetLanguage(lang);
    }

    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        bool isDark = !string.Equals(_config.AppTheme, "Light", StringComparison.OrdinalIgnoreCase);
        _config.AppTheme = isDark ? "Light" : "Dark";
        _config.Save();
        ApplyThemeToWindow();
    }

    private void OnLaunchRtssClick(object sender, RoutedEventArgs e)
    {
        _monitor.TryStartRtssBackground();
    }

    private void OnAutoStartRtssToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.AutoStartRtss = AutoStartRtssToggle.IsOn;
        _config.Save();
    }

    private void OnRenderGpuChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        int idx = RenderGpuCombo.SelectedIndex;
        if (idx < 0 || idx >= GpuModeIds.Length) return;

        _config.RenderGpuMode = GpuModeIds[idx];
        _config.Save();
        _mainWindow.ApplyConfigToUi(opticalOnly: false);
    }

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        int idx = PresetCombo.SelectedIndex;
        if (idx < 0 || idx >= _config.UserPresets.Count) return;

        var preset = _config.UserPresets[idx];
        _config.ApplyPreset(preset);
        _config.Save();
        LoadValuesFromConfig();
        _mainWindow.ApplyConfigToUi(opticalOnly: false);
    }

    private void OnSavePresetClick(object sender, RoutedEventArgs e)
    {
        string name = PresetNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = $"Preset {_config.UserPresets.Count + 1}";

        var newPreset = _config.CreatePresetFromCurrent(name);
        int existingIdx = _config.UserPresets.FindIndex(p => string.Equals(p.Name, newPreset.Name, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
            _config.UserPresets[existingIdx] = newPreset;
        else
            _config.UserPresets.Add(newPreset);

        _config.ActivePresetName = newPreset.Name;
        _config.Save();
        RefreshPresetCombo();
        ShowPresetStatus(Localization.Format("PresetSaved", newPreset.Name));
    }

    private void OnDeletePresetClick(object sender, RoutedEventArgs e)
    {
        int idx = PresetCombo.SelectedIndex;
        if (idx < 0 || idx >= _config.UserPresets.Count || _config.UserPresets.Count <= 1) return;

        string removedName = _config.UserPresets[idx].Name;
        _config.UserPresets.RemoveAt(idx);

        int nextIdx = Math.Clamp(idx, 0, _config.UserPresets.Count - 1);
        var nextPreset = _config.UserPresets[nextIdx];
        _config.ApplyPreset(nextPreset);
        _config.Save();

        LoadValuesFromConfig();
        _mainWindow.ApplyConfigToUi(opticalOnly: false);
        ShowPresetStatus(Localization.Format("PresetDeleted", removedName));
    }

    private void OnCopyPresetCodeClick(object sender, RoutedEventArgs e)
    {
        string name = string.IsNullOrWhiteSpace(PresetNameBox.Text) ? _config.ActivePresetName : PresetNameBox.Text.Trim();
        var current = _config.CreatePresetFromCurrent(name);
        string code = HudConfig.ExportPresetCode(current);

        var pkg = new DataPackage();
        pkg.SetText(code);
        Clipboard.SetContent(pkg);
        Clipboard.Flush();

        ShowPresetStatus(Localization.Get("PresetCopied"));
    }

    private async void OnPastePresetCodeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text))
            {
                ShowPresetStatus(Localization.Get("PresetImportError"));
                return;
            }

            string text = await content.GetTextAsync();
            if (!HudConfig.TryImportPresetCode(text, out var imported) || imported is null)
            {
                ShowPresetStatus(Localization.Get("PresetImportError"));
                return;
            }

            int existingIdx = _config.UserPresets.FindIndex(p => string.Equals(p.Name, imported.Name, StringComparison.OrdinalIgnoreCase));
            if (existingIdx >= 0)
                _config.UserPresets[existingIdx] = imported;
            else
                _config.UserPresets.Add(imported);

            _config.ApplyPreset(imported);
            _config.Save();

            LoadValuesFromConfig();
            _mainWindow.ApplyConfigToUi(opticalOnly: false);
            ShowPresetStatus(Localization.Format("PresetImported", imported.Name));
        }
        catch
        {
            ShowPresetStatus(Localization.Get("PresetImportError"));
        }
    }

    private void ShowPresetStatus(string message)
    {
        PresetStatusText.Text = message;
        PresetStatusText.Visibility = Visibility.Visible;
    }

    private void OnDownloadAfterburnerClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://www.msi.com/Landing/afterburner") { UseShellExecute = true }); }
        catch { }
    }

    private void OnResetPositionClick(object sender, RoutedEventArgs e) => _mainWindow.ResetPosition();

    private void OnFastOpticSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading) return;
        _config.RefractionStrength = RefractionSlider.Value;
        _config.BlurAmount = BlurSlider.Value;
        UpdateValueLabels();
        _mainWindow.UpdateFastOptics();
        _config.Save();
    }

    private void OnFullOpticSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading) return;
        _config.FrostAmount = FrostSlider.Value / 100.0;
        _config.DarkTint = DarkTintSlider.Value / 100.0;
        _config.GlassOpacity = OpacitySlider.Value / 100.0;
        _config.SpecularIntensity = SpecularSlider.Value / 100.0;
        _config.ChromaticDispersion = DispersionSlider.Value / 100.0;
        _config.TintStrength = TintStrengthSlider.Value / 100.0;
        UpdateValueLabels();
        _mainWindow.ApplyConfigToUi(opticalOnly: true);
        _config.Save();
    }

    private void OnTintPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;

        _isLoading = true;
        if (tag == "CLEAR")
        {
            _config.TintStrength = 0.0;
            TintStrengthSlider.Value = 0;
        }
        else
        {
            _config.TintColorHex = tag;
            TintHexBox.Text = tag;
            if (_config.TintStrength < 0.08)
            {
                _config.TintStrength = 0.35;
                TintStrengthSlider.Value = 35;
            }
        }
        _isLoading = false;

        UpdateValueLabels();
        UpdateTintPreview();
        _mainWindow.ApplyConfigToUi(opticalOnly: true);
        _config.Save();
    }

    private void OnTintHexChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;

        string hex = TintHexBox.Text.Trim().TrimStart('#');
        if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            _config.TintColorHex = "#" + hex.ToUpperInvariant();
            UpdateTintPreview();
            _mainWindow.ApplyConfigToUi(opticalOnly: true);
            _config.Save();
        }
    }

    private void OnCustomTitleChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _config.CustomHeaderTitle = CustomTitleBox.Text;
        _config.Save();
    }

    private void OnClearCustomTitleClick(object sender, RoutedEventArgs e)
    {
        CustomTitleBox.Text = string.Empty;
        _config.CustomHeaderTitle = string.Empty;
        _config.Save();
    }

    private void OnLayoutOptionChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isLoading) return;
        _config.UiScale = Math.Round(ScaleSlider.Value, 2);
        UpdateValueLabels();
        _mainWindow.ApplyConfigToUi(opticalOnly: false);
        _config.Save();
    }

    private void OnGlassRefreshFpsChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isLoading || double.IsNaN(args.NewValue)) return;
        int fps = Math.Clamp((int)Math.Round(args.NewValue), 1, 360);
        _config.GlassRefreshFps = fps;
        GlassScaleComboBox.IsEnabled = !_config.PowerSavingGlass;
        _mainWindow.UpdateGlassRefreshRate();
        _config.Save();
    }

    private void OnGlassScaleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || GlassScaleComboBox.SelectedIndex < 0) return;
        _config.HalfResRefraction = GlassScaleComboBox.SelectedIndex == 1;
        _mainWindow.ApplyConfigToUi(opticalOnly: true);
        _config.Save();
    }

    private void OnBehaviorToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.PowerSavingGlass = PowerSavingToggle.IsOn;
        GlassRefreshFpsBox.IsEnabled = !_config.PowerSavingGlass;
        GlassScaleComboBox.IsEnabled = !_config.PowerSavingGlass;
        GlassScaleComboBox.IsEnabled = !_config.PowerSavingGlass;
        _mainWindow.UpdateGlassRefreshRate();
        _config.ClickThrough = ClickThroughToggle.IsOn;
        _config.DragMode = DragModeToggle.IsOn;
        _config.VisibleInCapture = VisibleInCaptureToggle.IsOn;
        _config.ForceDemoMode = ForceDemoToggle.IsOn;
        _config.AutoDemoWhenIdle = AutoDemoToggle.IsOn;
        _mainWindow.ApplyConfigToUi(opticalOnly: false);
        _config.Save();
    }

    private void OnMetricToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _config.ShowAvgFps = ShowAvgFpsToggle.IsOn;
        _config.ShowOnePercentLow = ShowOnePercentToggle.IsOn;
        _config.ShowPointOnePercentLow = ShowPointOneToggle.IsOn;
        _config.ShowFrameTimeMs = ShowMsToggle.IsOn;
        _config.ShowSparkline = ShowSparklineToggle.IsOn;
        _config.ShowGpu = ShowGpuToggle.IsOn;
        _config.ShowCpu = ShowCpuToggle.IsOn;
        _config.ShowRam = ShowRamToggle.IsOn;
        _config.ShowProcessName = ShowProcessToggle.IsOn;
        _mainWindow.ApplyConfigToUi(opticalOnly: false);
        _config.Save();
    }

    private void OnApplyHotkeyClick(object sender, RoutedEventArgs e)
    {
        uint mods = 0;
        if (ModAltCheck.IsChecked == true) mods |= 0x0001;
        if (ModCtrlCheck.IsChecked == true) mods |= 0x0002;
        if (ModShiftCheck.IsChecked == true) mods |= 0x0004;

        int idx = HotkeyKeyCombo.SelectedIndex;
        if (idx < 0 || idx >= AvailableKeys.Length) idx = 0;

        _config.HotkeyModifiers = mods;
        _config.HotkeyVirtualKey = AvailableKeys[idx].Vk;
        _config.Save();

        bool ok = _mainWindow.RegisterGlobalHotkey();
        HotkeyStatusText.Text = ok
            ? Localization.Format("HotkeyActive", _config.GetHotkeyDisplayString())
            : Localization.Format("HotkeyBusy", _config.GetHotkeyDisplayString());
    }

    private void OnResetOpticsClick(object sender, RoutedEventArgs e)
    {
        _config.ResetOpticsToDefault();
        _config.Save();

        LoadValuesFromConfig();
        _mainWindow.ApplyConfigToUi(opticalOnly: false);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
}