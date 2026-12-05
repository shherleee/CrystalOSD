using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace LiquidHUD;

public sealed partial class SettingsWindow : Window
{
    private readonly record struct HotkeyKeyItem(string Label, uint Vk);

    private static readonly HotkeyKeyItem[] AvailableKeys =
    [
        new("H", 0x48), new("O", 0x4F),
        new("F8", 0x77), new("F9", 0x78), new("F10", 0x79), new("F11", 0x7A), new("F12", 0x7B),
        new("Insert", 0x2D), new("Home", 0x24), new("End", 0x23), new("~", 0xC0)
    ];

    private static readonly string[] PresetIds = ["Clear", "Frost", "Cobalt", "Amethyst", "Obsidian"];

    private readonly HudConfig _config;
    private readonly HardwareMonitor _monitor;
    private readonly MainWindow _mainWindow;
    private readonly DispatcherTimer _statusTimer;
    private bool _isLoading = true;

    public SettingsWindow(HudConfig config, HardwareMonitor monitor, MainWindow mainWindow)
    {
        InitializeComponent();

        _config = config;
        _monitor = monitor;
        _mainWindow = mainWindow;

        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(520, 800));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
            presenter.IsMaximizable = false;

        HotkeyKeyCombo.ItemsSource = AvailableKeys.Select(k => k.Label).ToList();

        ApplyLocalization();
        LoadValuesFromConfig();
        RefreshRtssStatusBanner();

        Localization.LanguageChanged += OnGlobalLanguageChanged;

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => RefreshRtssStatusBanner();
        _statusTimer.Start();

        Closed += (_, _) =>
        {
            _statusTimer.Stop();
            Localization.LanguageChanged -= OnGlobalLanguageChanged;
        };

        _isLoading = false;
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
        bool prevLoading = _isLoading;
        _isLoading = true;

        Title = Localization.Get("SettingsTitle");
        SubtitleText.Text = Localization.Get("Subtitle");

        SecRtssTitle.Text = Localization.Get("SecRtss");
        DownloadAfterburnerBtn.Content = Localization.Get("DownloadAfterburner");

        SecGeneralTitle.Text = Localization.Get("SecGeneral");
        LanguageLabel.Text = Localization.Get("Language");
        CustomTitleLabel.Text = Localization.Get("CustomTitle");
        CustomTitleBox.PlaceholderText = Localization.Get("CustomTitlePlaceholder");
        ResetTitleBtn.Content = Localization.Get("Reset");
        HotkeyLabel.Text = Localization.Get("HotkeyLabel");
        ApplyHotkeyBtn.Content = Localization.Get("Apply");
        HotkeyStatusText.Text = Localization.Format("HotkeyActive", _config.GetHotkeyDisplayString());

        DragModeToggle.Header = Localization.Get("DragMode");
        DragModeToggle.OnContent = Localization.Get("DragModeOn");
        DragModeToggle.OffContent = Localization.Get("DragModeOff");

        VisibleInCaptureToggle.Header = Localization.Get("VisibleInCapture");
        VisibleInCaptureToggle.OnContent = Localization.Get("VisibleInCaptureOn");
        VisibleInCaptureToggle.OffContent = Localization.Get("VisibleInCaptureOff");

        string onStr = Localization.Get("On");
        string offStr = Localization.Get("Off");

        ForceDemoToggle.Header = Localization.Get("DemoMode");
        ForceDemoToggle.OnContent = onStr;
        ForceDemoToggle.OffContent = offStr;

        AutoDemoToggle.Header = Localization.Get("AutoDemo");
        AutoDemoToggle.OnContent = onStr;
        AutoDemoToggle.OffContent = offStr;

        ResetPosBtn.Content = Localization.Get("ResetPosition");

        SecStyleTitle.Text = Localization.Get("SecStyle");
        PresetLabel.Text = Localization.Get("Preset");

        int selectedPresetIdx = Math.Max(0, Array.IndexOf(PresetIds, _config.ThemePreset));
        PresetCombo.ItemsSource = new[]
        {
            Localization.Get("PresetClear"),
            Localization.Get("PresetFrost"),
            Localization.Get("PresetCobalt"),
            Localization.Get("PresetAmethyst"),
            Localization.Get("PresetObsidian")
        };
        PresetCombo.SelectedIndex = selectedPresetIdx;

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

        _isLoading = prevLoading;
    }

    private static void ConfigureMetricToggle(ToggleSwitch toggle, string key, string onStr, string offStr)
    {
        toggle.Header = Localization.Get(key);
        toggle.OnContent = onStr;
        toggle.OffContent = offStr;
    }

    private void RefreshRtssStatusBanner()
    {
        switch (_monitor.CurrentRtssStatus)
        {
            case RtssStatus.Running:
                RtssStatusDot.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 34, 197, 94));
                RtssStatusText.Text = Localization.Get("RtssRunning");
                DownloadAfterburnerBtn.Visibility = Visibility.Collapsed;
                break;

            case RtssStatus.InstalledNotRunning:
                RtssStatusDot.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 68, 68));
                RtssStatusText.Text = Localization.Get("RtssNotRunning");
                DownloadAfterburnerBtn.Visibility = Visibility.Collapsed;
                break;

            default:
                RtssStatusDot.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 239, 68, 68));
                RtssStatusText.Text = Localization.Get("RtssNotInstalled");
                DownloadAfterburnerBtn.Visibility = Visibility.Visible;
                break;
        }
    }

    private void LoadValuesFromConfig()
    {
        _isLoading = true;

        LanguageCombo.SelectedIndex = _config.Language == "ru" ? 1 : 0;

        int presetIdx = Array.IndexOf(PresetIds, _config.ThemePreset);
        PresetCombo.SelectedIndex = presetIdx >= 0 ? presetIdx : 0;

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

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading) return;
        int idx = PresetCombo.SelectedIndex;
        if (idx < 0 || idx >= PresetIds.Length) return;

        _config.ApplyPreset(PresetIds[idx]);
        _config.Save();
        LoadValuesFromConfig();
        _mainWindow.ApplyConfigToUi(opticalOnly: true);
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

    private void OnBehaviorToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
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
        _config.ApplyPreset("Clear");
        _config.UiScale = 1.0;
        _config.Save();

        LoadValuesFromConfig();
        _mainWindow.ApplyConfigToUi(opticalOnly: false);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}