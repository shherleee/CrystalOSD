using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiquidHUD;

public sealed class GlassPreset
{
    public string Name { get; set; } = "Custom";
    public double RefractionStrength { get; set; } = 32.0;
    public double BlurAmount { get; set; } = 10.0;
    public double FrostAmount { get; set; } = 0.22;
    public double GlassOpacity { get; set; } = 0.22;
    public double DarkTint { get; set; } = 0.32;
    public double SpecularIntensity { get; set; } = 0.90;
    public double ChromaticDispersion { get; set; } = 0.65;
    public double CornerRadius { get; set; } = 24.0;
    public double BevelWidth { get; set; } = 22.0;
    public string TintColorHex { get; set; } = "#2F7BFF";
    public double TintStrength { get; set; } = 0.0;
    public double UiScale { get; set; } = 1.0;

    public void Sanitize()
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Custom" : Name.Trim();
        if (Name.Length > 40) Name = Name[..40];

        RefractionStrength = Math.Clamp(RefractionStrength, 0.0, 80.0);
        BlurAmount = Math.Clamp(BlurAmount, 0.0, 36.0);
        FrostAmount = Math.Clamp(FrostAmount, 0.0, 1.0);
        GlassOpacity = Math.Clamp(GlassOpacity, 0.02, 0.70);
        DarkTint = Math.Clamp(DarkTint, 0.0, 0.80);
        TintStrength = Math.Clamp(TintStrength, 0.0, 1.0);
        SpecularIntensity = Math.Clamp(SpecularIntensity, 0.0, 1.5);
        ChromaticDispersion = Math.Clamp(ChromaticDispersion, 0.0, 1.5);
        CornerRadius = Math.Clamp(CornerRadius, 8.0, 40.0);
        BevelWidth = Math.Clamp(BevelWidth, 6.0, 48.0);
        UiScale = Math.Clamp(UiScale, 0.70, 1.50);
        if (string.IsNullOrWhiteSpace(TintColorHex)) TintColorHex = "#2F7BFF";
    }
}

public sealed class HudConfig
{
    private const string PresetCodePrefix = "COSD1:";

    private static readonly string PortableConfigPath = Path.Combine(AppContext.BaseDirectory, "hud_config.json");
    private static readonly string FallbackConfigDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiquidHUD");
    private static readonly string FallbackConfigPath = Path.Combine(FallbackConfigDir, "hud_config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string Language { get; set; } = string.Empty;
    public string AppTheme { get; set; } = "Dark";
    public string RenderGpuMode { get; set; } = "Auto";
    public bool AutoStartRtss { get; set; } = false;

    public string ActivePresetName { get; set; } = "Clear Crystal";
    public List<GlassPreset> UserPresets { get; set; } = CreateDefaultPresets();

    public double RefractionStrength { get; set; } = 32.0;
    public double BlurAmount { get; set; } = 10.0;
    public double FrostAmount { get; set; } = 0.22;
    public double GlassOpacity { get; set; } = 0.22;
    public double DarkTint { get; set; } = 0.32;
    public double SpecularIntensity { get; set; } = 0.90;
    public double ChromaticDispersion { get; set; } = 0.65;
    public double CornerRadius { get; set; } = 24.0;
    public double BevelWidth { get; set; } = 22.0;

    public string TintColorHex { get; set; } = "#2F7BFF";
    public double TintStrength { get; set; } = 0.0;

    public string CustomHeaderTitle { get; set; } = string.Empty;
    public int WindowX { get; set; } = 28;
    public int WindowY { get; set; } = 28;
    public int? SettingsWindowX { get; set; }
    public int? SettingsWindowY { get; set; }
    public double UiScale { get; set; } = 1.0;
    public bool IsVisible { get; set; } = true;
    public bool DragMode { get; set; } = false;
    public bool ClickThrough { get; set; } = true;
    public bool PowerSavingGlass { get; set; } = false;
    public int GlassRefreshFps { get; set; } = 30;
    public bool HalfResRefraction { get; set; } = false;

    public bool VisibleInCapture { get; set; } = true;

    public uint HotkeyModifiers { get; set; } = 0x0001 | 0x0004;
    public uint HotkeyVirtualKey { get; set; } = 0x48;

    public bool ShowAvgFps { get; set; } = true;
    public bool ShowOnePercentLow { get; set; } = true;
    public bool ShowPointOnePercentLow { get; set; } = true;
    public bool ShowFrameTimeMs { get; set; } = true;
    public bool ShowSparkline { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowCpu { get; set; } = true;
    public bool ShowRam { get; set; } = true;
    public bool ShowProcessName { get; set; } = true;

    public bool ForceDemoMode { get; set; } = false;
    public bool AutoDemoWhenIdle { get; set; } = false;

    public List<string> BlacklistedProcesses { get; set; } =
    [
        "hiddify.exe", "hiddifycli.exe", "clash-verge.exe", "nekoray.exe", "v2rayn.exe",
        "discord.exe", "discordptb.exe", "discordcanary.exe", "telegram.exe", "spotify.exe",
        "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "brave.exe", "vivaldi.exe", "yandex.exe",
        "steam.exe", "steamwebhelper.exe", "epicgameslauncher.exe", "epicwebhelper.exe",
        "battle.net.exe", "eadesktop.exe", "ubisoftconnect.exe",
        "explorer.exe", "dwm.exe", "shellexperiencehost.exe", "startmenuexperiencehost.exe",
        "searchhost.exe", "applicationframehost.exe", "textinputhost.exe", "lockapp.exe",
        "systemsettings.exe", "windowsterminal.exe", "devenv.exe", "code.exe",
        "obs64.exe", "streamlabs obs.exe", "nvcontainer.exe", "nvidia overlay.exe",
        "rtss.exe", "rtsshooksloader64.exe", "msi afterburner.exe",
        "wallpaper32.exe", "wallpaper64.exe", "lively.exe", "liquidhud.exe"
    ];

    public static HudConfig Load()
    {
        foreach (string path in new[] { PortableConfigPath, FallbackConfigPath })
        {
            try
            {
                if (File.Exists(path))
                {
                    var cfg = JsonSerializer.Deserialize<HudConfig>(File.ReadAllText(path), JsonOptions);
                    if (cfg is not null)
                    {
                        cfg.Sanitize();
                        return cfg;
                    }
                }
            }
            catch { }
        }

        var defaults = new HudConfig { Language = Localization.DetectSystemLanguage() };
        defaults.Sanitize();
        defaults.Save();
        return defaults;
    }

    public void Save()
    {
        string json = JsonSerializer.Serialize(this, JsonOptions);
        try { File.WriteAllText(PortableConfigPath, json); return; } catch { }
        try { Directory.CreateDirectory(FallbackConfigDir); File.WriteAllText(FallbackConfigPath, json); } catch { }
    }

    public void Sanitize()
    {
        if (string.IsNullOrWhiteSpace(Language))
            Language = Localization.DetectSystemLanguage();
        else
            Language = Language.Equals("ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";

        AppTheme = string.Equals(AppTheme, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";

        RenderGpuMode = RenderGpuMode?.Trim().ToLowerInvariant() switch
        {
            "igpu" => "iGPU",
            "dgpu" => "dGPU",
            _ => "Auto"
        };

        RefractionStrength = Math.Clamp(RefractionStrength, 0.0, 80.0);
        BlurAmount = Math.Clamp(BlurAmount, 0.0, 36.0);
        FrostAmount = Math.Clamp(FrostAmount, 0.0, 1.0);
        GlassOpacity = Math.Clamp(GlassOpacity, 0.02, 0.70);
        DarkTint = Math.Clamp(DarkTint, 0.0, 0.80);
        TintStrength = Math.Clamp(TintStrength, 0.0, 1.0);
        SpecularIntensity = Math.Clamp(SpecularIntensity, 0.0, 1.5);
        ChromaticDispersion = Math.Clamp(ChromaticDispersion, 0.0, 1.5);
        CornerRadius = Math.Clamp(CornerRadius, 8.0, 40.0);
        BevelWidth = Math.Clamp(BevelWidth, 6.0, 48.0);
        UiScale = Math.Clamp(UiScale, 0.70, 1.50);

        if (string.IsNullOrWhiteSpace(TintColorHex)) TintColorHex = "#2F7BFF";
        CustomHeaderTitle ??= string.Empty;
        BlacklistedProcesses ??= [];

        if (UserPresets is null || UserPresets.Count == 0)
            UserPresets = CreateDefaultPresets();
        else
        {
            foreach (var p in UserPresets)
                p.Sanitize();
        }

        if (string.IsNullOrWhiteSpace(ActivePresetName))
            ActivePresetName = UserPresets[0].Name;
    }

    public static List<GlassPreset> CreateDefaultPresets() =>
    [
        new GlassPreset
        {
            Name = "Clear Crystal",
            RefractionStrength = 32, BlurAmount = 10, FrostAmount = 0.22,
            GlassOpacity = 0.22, DarkTint = 0.32, SpecularIntensity = 0.90,
            ChromaticDispersion = 0.65, TintColorHex = "#2F7BFF", TintStrength = 0.0, UiScale = 1.0
        },
        new GlassPreset
        {
            Name = "Apple Frost",
            RefractionStrength = 24, BlurAmount = 14, FrostAmount = 0.52,
            GlassOpacity = 0.30, DarkTint = 0.28, SpecularIntensity = 0.95,
            ChromaticDispersion = 0.45, TintColorHex = "#2F7BFF", TintStrength = 0.0, UiScale = 1.0
        },
        new GlassPreset
        {
            Name = "Obsidian Dark",
            RefractionStrength = 28, BlurAmount = 14, FrostAmount = 0.16,
            GlassOpacity = 0.14, DarkTint = 0.62, SpecularIntensity = 0.80,
            ChromaticDispersion = 0.35, TintColorHex = "#141820", TintStrength = 0.30, UiScale = 1.0
        }
    ];

    public GlassPreset CreatePresetFromCurrent(string name)
    {
        var preset = new GlassPreset
        {
            Name = string.IsNullOrWhiteSpace(name) ? "Custom" : name.Trim(),
            RefractionStrength = RefractionStrength,
            BlurAmount = BlurAmount,
            FrostAmount = FrostAmount,
            GlassOpacity = GlassOpacity,
            DarkTint = DarkTint,
            SpecularIntensity = SpecularIntensity,
            ChromaticDispersion = ChromaticDispersion,
            CornerRadius = CornerRadius,
            BevelWidth = BevelWidth,
            TintColorHex = TintColorHex,
            TintStrength = TintStrength,
            UiScale = UiScale
        };
        preset.Sanitize();
        return preset;
    }

    public void ApplyPreset(GlassPreset preset)
    {
        preset.Sanitize();
        ActivePresetName = preset.Name;
        RefractionStrength = preset.RefractionStrength;
        BlurAmount = preset.BlurAmount;
        FrostAmount = preset.FrostAmount;
        GlassOpacity = preset.GlassOpacity;
        DarkTint = preset.DarkTint;
        SpecularIntensity = preset.SpecularIntensity;
        ChromaticDispersion = preset.ChromaticDispersion;
        CornerRadius = preset.CornerRadius;
        BevelWidth = preset.BevelWidth;
        TintColorHex = preset.TintColorHex;
        TintStrength = preset.TintStrength;
        UiScale = preset.UiScale;
        Sanitize();
    }

    public void ResetOpticsToDefault()
    {
        RefractionStrength = 32.0;
        BlurAmount = 10.0;
        FrostAmount = 0.22;
        GlassOpacity = 0.22;
        DarkTint = 0.32;
        SpecularIntensity = 0.90;
        ChromaticDispersion = 0.65;
        CornerRadius = 24.0;
        BevelWidth = 22.0;
        TintColorHex = "#2F7BFF";
        TintStrength = 0.0;
        UiScale = 1.0;
    }

    public static string ExportPresetCode(GlassPreset preset)
    {
        preset.Sanitize();
        string json = JsonSerializer.Serialize(preset, CompactJsonOptions);
        return PresetCodePrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    public static bool TryImportPresetCode(string? raw, out GlassPreset? preset)
    {
        preset = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string trimmed = raw.Trim();
        try
        {
            string json;
            if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
            {
                json = trimmed;
            }
            else
            {
                string b64 = trimmed.StartsWith(PresetCodePrefix, StringComparison.OrdinalIgnoreCase)
                    ? trimmed[PresetCodePrefix.Length..]
                    : trimmed;
                byte[] bytes = Convert.FromBase64String(b64);
                json = Encoding.UTF8.GetString(bytes);
            }

            var parsed = JsonSerializer.Deserialize<GlassPreset>(json, CompactJsonOptions);
            if (parsed is null) return false;
            parsed.Sanitize();
            preset = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public (byte R, byte G, byte B) GetTintRgb()
    {
        string s = (TintColorHex ?? string.Empty).Trim().TrimStart('#');
        if (s.Length == 6
            && byte.TryParse(s[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
            && byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
            && byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
        {
            return (r, g, b);
        }

        return (47, 123, 255);
    }

    public string GetHotkeyDisplayString()
    {
        var parts = new List<string>(4);
        if ((HotkeyModifiers & 0x0002) != 0) parts.Add("Ctrl");
        if ((HotkeyModifiers & 0x0001) != 0) parts.Add("Alt");
        if ((HotkeyModifiers & 0x0004) != 0) parts.Add("Shift");
        if ((HotkeyModifiers & 0x0008) != 0) parts.Add("Win");

        string keyName = HotkeyVirtualKey switch
        {
            >= 0x70 and <= 0x7B => $"F{HotkeyVirtualKey - 0x6F}",
            >= 0x30 and <= 0x39 => ((char)HotkeyVirtualKey).ToString(),
            >= 0x41 and <= 0x5A => ((char)HotkeyVirtualKey).ToString(),
            0x2D => "Insert",
            0x24 => "Home",
            0x23 => "End",
            0xC0 => "~",
            _ => $"0x{HotkeyVirtualKey:X2}"
        };

        parts.Add(keyName);
        return string.Join(" + ", parts);
    }
}