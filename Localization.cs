using System.Globalization;

namespace LiquidHUD;

public static class Localization
{
    private static readonly Dictionary<string, string> En = new()
    {
        ["SettingsTitle"] = "CrystalOSD — Settings",
        ["Subtitle"] = "Apple Liquid Glass optical overlay & RTSS telemetry",

        ["SecRtss"] = "RTSS STATUS",
        ["RtssRunning"] = "RTSS is running and active",
        ["RtssNotRunning"] = "RTSS is not running — launch RTSS or MSI Afterburner",
        ["RtssNotInstalled"] = "RTSS is not installed on this PC",
        ["DownloadAfterburner"] = "Download MSI Afterburner",

        ["SecGeneral"] = "GENERAL & CONTROLS",
        ["Language"] = "Language",
        ["CustomTitle"] = "Custom header title (empty = auto from game)",
        ["CustomTitlePlaceholder"] = "Auto (e.g. FORTNITE)",
        ["Reset"] = "Reset",
        ["HotkeyLabel"] = "Toggle HUD global hotkey",
        ["Apply"] = "Apply",
        ["HotkeyActive"] = "Active hotkey: {0}",
        ["HotkeyBusy"] = "Hotkey {0} is already used by another app",
        ["DragMode"] = "Mouse drag mode (unlock overlay)",
        ["DragModeOn"] = "Unlocked (drag with mouse)",
        ["DragModeOff"] = "Locked (click-through)",
        ["VisibleInCapture"] = "Visible on screenshots & OBS recording",
        ["VisibleInCaptureOn"] = "Visible (Magnifier / DWM)",
        ["VisibleInCaptureOff"] = "Hidden from capture (BitBlt)",
        ["DemoMode"] = "Demo mode (test without a game)",
        ["AutoDemo"] = "Auto-demo when no game is active",
        ["ResetPosition"] = "Reset position",

        ["SecStyle"] = "LIQUID GLASS STYLE",
        ["Preset"] = "Theme preset",
        ["PresetClear"] = "Clear Crystal",
        ["PresetFrost"] = "Apple Frost",
        ["PresetCobalt"] = "Cobalt Glass",
        ["PresetAmethyst"] = "Amethyst",
        ["PresetObsidian"] = "Obsidian Dark",
        ["GlassOpacity"] = "Glass opacity",
        ["DarkTint"] = "Dark tint",
        ["FrostAmount"] = "Glass frost (matte)",
        ["BlurAmount"] = "Blur strength",
        ["Refraction"] = "Refraction strength",
        ["SpecularRim"] = "Specular rim",
        ["Chromatic"] = "Chromatic dispersion (RGB)",
        ["TintColor"] = "Glass tint color",
        ["TintStrength"] = "Tint strength",
        ["HudScale"] = "HUD scale",

        ["SecMetrics"] = "METRICS & SENSORS",
        ["MetricAvgFps"] = "AVG FPS",
        ["Metric1Low"] = "1% LOW FPS",
        ["Metric01Low"] = "0.1% LOW FPS",
        ["MetricFrametime"] = "Frametime (MS)",
        ["MetricSparkline"] = "Frametime graph",
        ["MetricGpu"] = "GPU (load / temp / VRAM)",
        ["MetricCpu"] = "CPU (load / temp)",
        ["MetricRam"] = "RAM usage",
        ["MetricHeader"] = "Game title header",

        ["ResetStyle"] = "Reset style",
        ["Done"] = "Done",
        ["On"] = "On",
        ["Off"] = "Off",

        ["TrayShow"] = "Show HUD  ({0})",
        ["TrayHide"] = "Hide HUD  ({0})",
        ["TraySettings"] = "Settings...",
        ["TrayDragMode"] = "Mouse drag mode",
        ["TrayDemoMode"] = "Demo mode",
        ["TrayResetPos"] = "Reset HUD position",
        ["TrayExit"] = "Exit"
    };

    private static readonly Dictionary<string, string> Ru = new()
    {
        ["SettingsTitle"] = "CrystalOSD — Настройки",
        ["Subtitle"] = "Оптический оверлей Apple Liquid Glass и телеметрия RTSS",

        ["SecRtss"] = "СТАТУС RTSS",
        ["RtssRunning"] = "RTSS подключён и активен",
        ["RtssNotRunning"] = "RTSS не запущен — запустите RTSS или MSI Afterburner",
        ["RtssNotInstalled"] = "RTSS не установлен на ПК",
        ["DownloadAfterburner"] = "Скачать MSI Afterburner",

        ["SecGeneral"] = "ОБЩИЕ И УПРАВЛЕНИЕ",
        ["Language"] = "Язык интерфейса",
        ["CustomTitle"] = "Своё название в шапке (пусто = авто из игры)",
        ["CustomTitlePlaceholder"] = "Авто (например, FORTNITE)",
        ["Reset"] = "Сброс",
        ["HotkeyLabel"] = "Глобальный хоткей скрытия / показа HUD",
        ["Apply"] = "Применить",
        ["HotkeyActive"] = "Активный хоткей: {0}",
        ["HotkeyBusy"] = "Комбинация {0} уже занята другим приложением",
        ["DragMode"] = "Режим перетаскивания мышкой",
        ["DragModeOn"] = "Вкл (можно двигать мышью)",
        ["DragModeOff"] = "Выкл (клики проходят насквозь)",
        ["VisibleInCapture"] = "Виден на скриншотах и записи (OBS / PrintScreen)",
        ["VisibleInCaptureOn"] = "Виден (Magnifier / DWM)",
        ["VisibleInCaptureOff"] = "Скрыт от записи (BitBlt)",
        ["DemoMode"] = "Демо-режим (тест без игры)",
        ["AutoDemo"] = "Авто-демо без запущенной игры",
        ["ResetPosition"] = "Сбросить позицию",

        ["SecStyle"] = "СТИЛЬ LIQUID GLASS",
        ["Preset"] = "Пресет темы",
        ["PresetClear"] = "Чистый хрусталь",
        ["PresetFrost"] = "Матовый Apple Frost",
        ["PresetCobalt"] = "Кобальтовое стекло",
        ["PresetAmethyst"] = "Аметист",
        ["PresetObsidian"] = "Тёмный обсидиан",
        ["GlassOpacity"] = "Плотность / прозрачность стекла",
        ["DarkTint"] = "Затемнение стекла",
        ["FrostAmount"] = "Матовость стекла (Frost)",
        ["BlurAmount"] = "Сила размытия (Blur)",
        ["Refraction"] = "Сила преломления (Refraction)",
        ["SpecularRim"] = "Глянцевая фаска (Specular Rim)",
        ["Chromatic"] = "Хроматическая дисперсия (RGB)",
        ["TintColor"] = "Цвет тонирования стекла",
        ["TintStrength"] = "Насыщенность цвета",
        ["HudScale"] = "Масштаб HUD",

        ["SecMetrics"] = "МЕТРИКИ И ДАТЧИКИ",
        ["MetricAvgFps"] = "AVG FPS",
        ["Metric1Low"] = "1% LOW",
        ["Metric01Low"] = "0.1% LOW",
        ["MetricFrametime"] = "Фреймтайм (MS)",
        ["MetricSparkline"] = "График фреймтайма",
        ["MetricGpu"] = "GPU (нагрузка / °C / VRAM)",
        ["MetricCpu"] = "CPU (нагрузка / °C)",
        ["MetricRam"] = "Оперативная память (RAM)",
        ["MetricHeader"] = "Название игры в шапке",

        ["ResetStyle"] = "Сбросить стиль",
        ["Done"] = "Готово",
        ["On"] = "Вкл",
        ["Off"] = "Выкл",

        ["TrayShow"] = "Показать HUD  ({0})",
        ["TrayHide"] = "Скрыть HUD  ({0})",
        ["TraySettings"] = "Настройки...",
        ["TrayDragMode"] = "Режим перетаскивания мышкой",
        ["TrayDemoMode"] = "Демо-режим",
        ["TrayResetPos"] = "Сбросить позицию HUD",
        ["TrayExit"] = "Выход"
    };

    public static string CurrentLanguage { get; private set; } = DetectSystemLanguage();

    public static event Action? LanguageChanged;

    public static string DetectSystemLanguage()
        => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase)
            ? "ru"
            : "en";

    public static void SetLanguage(string? lang)
    {
        string normalized = string.Equals(lang, "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
        if (CurrentLanguage == normalized) return;
        CurrentLanguage = normalized;
        LanguageChanged?.Invoke();
    }

    public static string Get(string key)
    {
        var dict = CurrentLanguage == "ru" ? Ru : En;
        if (dict.TryGetValue(key, out string? value)) return value;
        return En.TryGetValue(key, out string? fallback) ? fallback : key;
    }

    public static string Format(string key, params object[] args)
        => string.Format(CultureInfo.InvariantCulture, Get(key), args);
}