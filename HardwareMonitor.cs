using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace LiquidHUD;

public enum RtssStatus
{
    Running,
    InstalledNotRunning,
    NotInstalled
}

public sealed class TelemetrySnapshot
{
    public bool IsDemoMode { get; init; }
    public bool RtssConnected { get; init; }
    public RtssStatus RtssStatus { get; init; } = RtssStatus.NotInstalled;
    public string ActiveProcessName { get; init; } = "IDLE";

    public double AvgFps { get; init; }
    public double OnePercentLowFps { get; init; }
    public double PointOnePercentLowFps { get; init; }
    public double FrameTimeMs { get; init; }
    public float[] FrameTimeHistory { get; init; } = [];

    public bool GpuAvailable { get; init; }
    public string GpuName { get; init; } = "GPU";
    public int GpuUsagePercent { get; init; }
    public int GpuTempC { get; init; }
    public double GpuVramUsedGb { get; init; }
    public double GpuVramTotalGb { get; init; }
    public double GpuPowerWatts { get; init; }

    public int CpuUsagePercent { get; init; }
    public int CpuTempC { get; init; }
    public int RamUsagePercent { get; init; }
    public double RamUsedGb { get; init; }
    public double RamTotalGb { get; init; }
}

public sealed class HardwareMonitor : IDisposable
{
    private const string RtssMapName = "RTSSSharedMemoryV2";
    private const uint RtssSignature = 0x52545353;
    private const int MaxPathBytes = 260;
    private const int SparklineCapacity = 96;
    private const int PercentileWindowSize = 480;

    private readonly HudConfig _config;
    private readonly object _stateLock = new();
    private readonly CancellationTokenSource _cts = new();

    private HashSet<string> _blacklist = new(StringComparer.OrdinalIgnoreCase);

    private readonly float[] _sparklineRing = new float[SparklineCapacity];
    private int _sparklineHead, _sparklineCount;

    private readonly double[] _percentileRing = new double[PercentileWindowSize];
    private int _percentileHead, _percentileCount;
    private readonly double[] _sortScratch = new double[PercentileWindowSize];

    private MemoryMappedFile? _rtssMmf;
    private MemoryMappedViewAccessor? _rtssView;
    private readonly byte[] _nameBuffer = new byte[MaxPathBytes];
    private uint _trackedPid;
    private string _trackedCleanName = "IDLE";
    private uint _lastRtssFrameCount;
    private uint _lastRtssTime1;
    private double _smoothedFps;
    private double _smoothedFrameMs = 16.6;
    private bool _rtssInstalled;

    private MemoryMappedFile? _mahmMmf;
    private MemoryMappedViewAccessor? _mahmView;
    private int _cachedCpuTempC;

    private ulong _prevIdleTime, _prevKernelTime, _prevUserTime;
    private int _cachedCpuPercent;
    private int _cachedRamPercent;
    private double _cachedRamUsedGb, _cachedRamTotalGb;

    private readonly NvmlBridge _nvml = new();
    private bool _gpuAvailable;
    private string _gpuName = "GPU";
    private int _cachedGpuPercent, _cachedGpuTemp;
    private double _cachedVramUsedGb, _cachedVramTotalGb, _cachedGpuPowerW;

    private double _demoPhase;
    private readonly Random _rng = new();

    private TelemetrySnapshot _latestSnapshot = new();
    private Task? _workerTask;
    private bool _disposed;

    private static readonly string[] BuiltInIgnoredProcesses =
    [
        // Браузеры
        "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "operagx.exe", "brave.exe",
        "vivaldi.exe", "yandex.exe", "browser.exe", "arc.exe", "zen.exe", "waterfox.exe", "librewolf.exe",
        // Мессенджеры и лаунчеры
        "discord.exe", "discordptb.exe", "discordcanary.exe", "telegram.exe", "spotify.exe",
        "steam.exe", "steamwebhelper.exe", "steamservice.exe", "epicgameslauncher.exe", "epicwebhelper.exe",
        "battle.net.exe", "eadesktop.exe", "ubisoftconnect.exe", "upc.exe", "gogalaxy.exe", "riotclientux.exe",
        // Проводник и системные окна Windows
        "explorer.exe", "dwm.exe", "shellexperiencehost.exe", "startmenuexperiencehost.exe",
        "searchhost.exe", "searchapp.exe", "applicationframehost.exe", "textinputhost.exe",
        "lockapp.exe", "systemsettings.exe", "taskmgr.exe", "windowsterminal.exe",
        // Оверлеи и утилиты захвата
        "rtss.exe", "rtsshooksloader64.exe", "rtsshooksloader.exe", "msi afterburner.exe", "msiafterburner.exe",
        "nvidia overlay.exe", "nvidia share.exe", "nvcontainer.exe", "geforceexperience.exe",
        "radeonsoftware.exe", "amddvr.exe", "gamebar.exe", "xboxgamebar.exe", "gamebarpresencewriter.exe",
        "overwolf.exe", "overwolfbrowser.exe", "obs64.exe", "obs32.exe", "streamlabs obs.exe",
        "medal.exe", "medalencoder.exe", "wallpaper32.exe", "wallpaper64.exe", "lively.exe",
        "liquidhud.exe", "crystalosd.exe"
    ];

    public HardwareMonitor(HudConfig config)
    {
        _config = config;
        RebuildBlacklist();
        _rtssInstalled = FindRtssExecutablePath() is not null;
        InitializeSensors();
    }

    public TelemetrySnapshot GetSnapshot() => Volatile.Read(ref _latestSnapshot);
    public RtssStatus CurrentRtssStatus => GetSnapshot().RtssStatus;
    public bool IsRtssInstalled => _rtssInstalled;

    public void RebuildBlacklist()
    {
        var set = new HashSet<string>(BuiltInIgnoredProcesses, StringComparer.OrdinalIgnoreCase);
        foreach (var item in _config.BlacklistedProcesses)
            if (!string.IsNullOrWhiteSpace(item)) set.Add(item.Trim());
        lock (_stateLock) _blacklist = set;
    }

    public void Start()
    {
        if (_workerTask is not null) return;

        if (_config.AutoStartRtss && _rtssInstalled && !IsRtssMemoryLive())
            _ = Task.Run(TryStartRtssBackground);

        _workerTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public bool TryStartRtssBackground()
    {
        try
        {
            if (IsRtssMemoryLive() || Process.GetProcessesByName("RTSS").Length > 0)
                return true;

            string? rtssPath = FindRtssExecutablePath();
            if (string.IsNullOrWhiteSpace(rtssPath) || !File.Exists(rtssPath))
                return false;

            var psi = new ProcessStartInfo(rtssPath)
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Minimized,
                WorkingDirectory = Path.GetDirectoryName(rtssPath) ?? string.Empty
            };
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            App.LogError("RTSS.AutoStart", ex.Message);
            return false;
        }
    }

    private static string? FindRtssExecutablePath()
    {
        try
        {
            string[] candidates =
            [
                @"C:\Program Files (x86)\RivaTuner Statistics Server\RTSS.exe",
                @"C:\Program Files\RivaTuner Statistics Server\RTSS.exe"
            ];

            foreach (string c in candidates)
                if (File.Exists(c)) return c;

            foreach (string path in new[] { @"SOFTWARE\WOW6432Node\Unwinder\RTSS", @"SOFTWARE\Unwinder\RTSS" })
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);
                if (key is null) continue;
                string? installPath = key.GetValue("InstallPath") as string ?? key.GetValue("InstallDir") as string;
                if (string.IsNullOrWhiteSpace(installPath)) continue;

                if (installPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(installPath))
                    return installPath;

                string exe = Path.Combine(installPath, "RTSS.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        catch { }
        return null;
    }

    private static bool CheckRtssInstalled() => FindRtssExecutablePath() is not null;

    private void InitializeSensors()
    {
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            _prevIdleTime = FileTimeToUInt64(idle);
            _prevKernelTime = FileTimeToUInt64(kernel);
            _prevUserTime = FileTimeToUInt64(user);
        }

        _gpuAvailable = _nvml.TryInitialize(out _gpuName);
        PollHardwareSensors();
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        int tick = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(16));

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                tick++;
                if (tick % 30 == 0) PollHardwareSensors();
                if (tick % 180 == 0 && !_rtssInstalled) _rtssInstalled = CheckRtssInstalled();

                bool rtssServiceRunning = false;
                bool rtssGameActive = false;
                string processName = "IDLE";
                double currentFps = 0, currentFrameMs = 0;

                if (!_config.ForceDemoMode)
                    rtssGameActive = TryPollRtss(out rtssServiceRunning, out processName, out currentFps, out currentFrameMs);
                else
                    rtssServiceRunning = IsRtssMemoryLive();

                if (rtssServiceRunning) _rtssInstalled = true;

                RtssStatus status = rtssServiceRunning
                    ? RtssStatus.Running
                    : (_rtssInstalled ? RtssStatus.InstalledNotRunning : RtssStatus.NotInstalled);

                bool useDemo = _config.ForceDemoMode || (!rtssGameActive && _config.AutoDemoWhenIdle);
                if (useDemo) GenerateDemoSample(out processName, out currentFps, out currentFrameMs);
                if (rtssGameActive || useDemo) PushFrameSample(currentFrameMs);

                ComputePercentiles(out double onePercentLow, out double pointOnePercentLow);
                bool showDemoGpu = useDemo && !_gpuAvailable;

                var snapshot = new TelemetrySnapshot
                {
                    IsDemoMode = useDemo,
                    RtssConnected = rtssGameActive,
                    RtssStatus = status,
                    ActiveProcessName = rtssGameActive || useDemo ? processName : "IDLE",
                    AvgFps = currentFps,
                    OnePercentLowFps = rtssGameActive || useDemo ? onePercentLow : 0,
                    PointOnePercentLowFps = rtssGameActive || useDemo ? pointOnePercentLow : 0,
                    FrameTimeMs = currentFrameMs,
                    FrameTimeHistory = rtssGameActive || useDemo ? CopySparklineOrdered() : [],

                    GpuAvailable = _gpuAvailable || showDemoGpu,
                    GpuName = showDemoGpu ? "NVIDIA GPU (Demo)" : _gpuName,
                    GpuUsagePercent = showDemoGpu ? (int)(84 + 6 * Math.Sin(_demoPhase * 0.4)) : _cachedGpuPercent,
                    GpuTempC = showDemoGpu ? 64 : _cachedGpuTemp,
                    GpuVramUsedGb = showDemoGpu ? 9.4 : _cachedVramUsedGb,
                    GpuVramTotalGb = showDemoGpu ? 16.0 : _cachedVramTotalGb,
                    GpuPowerWatts = showDemoGpu ? 215.0 : _cachedGpuPowerW,

                    CpuUsagePercent = _cachedCpuPercent,
                    CpuTempC = _cachedCpuTempC > 0 ? _cachedCpuTempC : (useDemo ? 54 : 0),
                    RamUsagePercent = _cachedRamPercent,
                    RamUsedGb = _cachedRamUsedGb,
                    RamTotalGb = _cachedRamTotalGb
                };

                Volatile.Write(ref _latestSnapshot, snapshot);
            }
        }
        catch (OperationCanceledException) { }
    }

    private bool EnsureRtssMapped()
    {
        if (_rtssView is not null) return true;
        try
        {
            _rtssMmf = MemoryMappedFile.OpenExisting(RtssMapName, MemoryMappedFileRights.Read);
            _rtssView = _rtssMmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            return true;
        }
        catch { ReleaseRtssMapping(); return false; }
    }

    private bool IsRtssMemoryLive()
    {
        if (!EnsureRtssMapped() || _rtssView is null) return false;
        try
        {
            if (_rtssView.ReadUInt32(0) == RtssSignature) return true;
            ReleaseRtssMapping();
            return false;
        }
        catch { ReleaseRtssMapping(); return false; }
    }

    private void ReleaseRtssMapping()
    {
        try { _rtssView?.Dispose(); } catch { }
        try { _rtssMmf?.Dispose(); } catch { }
        _rtssView = null; _rtssMmf = null;
    }

    private void ReleaseMahmMapping()
    {
        try { _mahmView?.Dispose(); } catch { }
        try { _mahmMmf?.Dispose(); } catch { }
        _mahmView = null; _mahmMmf = null;
    }

    private bool TryPollRtss(out bool rtssServiceRunning, out string activeProcess, out double avgFps, out double frameTimeMs)
    {
        rtssServiceRunning = false;
        activeProcess = "IDLE"; avgFps = 0; frameTimeMs = 0;
        if (!EnsureRtssMapped() || _rtssView is null) return false;

        try
        {
            if (_rtssView.ReadUInt32(0) != RtssSignature) { ReleaseRtssMapping(); return false; }
            rtssServiceRunning = true;
            if (_rtssView.ReadUInt32(4) < 0x00020000) return false;

            uint appEntrySize = _rtssView.ReadUInt32(8);
            uint appArrOffset = _rtssView.ReadUInt32(12);
            uint appArrSize = _rtssView.ReadUInt32(16);
            if (appEntrySize < 284 || appArrSize == 0 || appArrSize > 512) return false;

            uint foregroundPid = GetForegroundProcessId();
            uint nowTick = unchecked((uint)Environment.TickCount);
            HashSet<string> blacklist;
            lock (_stateLock) blacklist = _blacklist;

            bool hasFgGame = false;
            uint fgPid = 0, fgTime0 = 0, fgTime1 = 0, fgFrames = 0, fgFtUs = 0;
            string fgRawPath = string.Empty;

            bool hasTrackedEntry = false, trackedEntryFresh = false;
            uint trTime0 = 0, trTime1 = 0, trFrames = 0, trFtUs = 0;

            bool hasBestActive = false;
            uint bestDelta = uint.MaxValue, bestPid = 0, bestTime0 = 0, bestTime1 = 0, bestFrames = 0, bestFtUs = 0;
            string bestRawPath = string.Empty;

            for (uint i = 0; i < appArrSize; i++)
            {
                long entryOffset = appArrOffset + (long)i * appEntrySize;
                uint pid = _rtssView.ReadUInt32(entryOffset);
                if (pid == 0) continue;

                _rtssView.ReadArray(entryOffset + 4, _nameBuffer, 0, MaxPathBytes);
                int nullIdx = Array.IndexOf(_nameBuffer, (byte)0);
                int strLen = nullIdx >= 0 ? nullIdx : MaxPathBytes;
                if (strLen == 0) continue;

                string rawPath = Encoding.ASCII.GetString(_nameBuffer, 0, strLen);
                string exeName = Path.GetFileName(rawPath);
                if (string.IsNullOrWhiteSpace(exeName) || blacklist.Contains(exeName)) continue;

                uint time0 = _rtssView.ReadUInt32(entryOffset + 268);
                uint time1 = _rtssView.ReadUInt32(entryOffset + 272);
                uint frames = _rtssView.ReadUInt32(entryOffset + 276);
                uint ftUs = _rtssView.ReadUInt32(entryOffset + 280);

                uint ageMs = unchecked(nowTick - time1);
                bool isFresh = ageMs <= 2500 && (frames > 0 || ftUs > 0);

                if (pid == _trackedPid)
                {
                    hasTrackedEntry = true;
                    trackedEntryFresh = isFresh;
                    trTime0 = time0; trTime1 = time1; trFrames = frames; trFtUs = ftUs;
                }

                if (!isFresh) continue;

                if (pid == foregroundPid)
                {
                    hasFgGame = true;
                    fgPid = pid; fgRawPath = rawPath;
                    fgTime0 = time0; fgTime1 = time1; fgFrames = frames; fgFtUs = ftUs;
                }

                if (!hasBestActive || ageMs < bestDelta)
                {
                    hasBestActive = true; bestDelta = ageMs;
                    bestPid = pid; bestRawPath = rawPath;
                    bestTime0 = time0; bestTime1 = time1; bestFrames = frames; bestFtUs = ftUs;
                }
            }

            // Приоритет:
            // 1) Другая активная игра в фокусе (не в чёрном списке)
            // 2) Удержание текущей игры при Alt-Tab, пока её процесс запущен
            // 3) Любая активная игра в RTSS
            uint chosenPid;
            string chosenPath = string.Empty;
            uint chosenTime0, chosenTime1, chosenFrames, chosenFtUs;
            bool chosenFresh = true;

            if (hasFgGame)
            {
                chosenPid = fgPid; chosenPath = fgRawPath;
                chosenTime0 = fgTime0; chosenTime1 = fgTime1; chosenFrames = fgFrames; chosenFtUs = fgFtUs;
            }
            else if (_trackedPid != 0 && IsProcessAlive(_trackedPid))
            {
                chosenPid = _trackedPid;
                chosenFresh = hasTrackedEntry && trackedEntryFresh;
                chosenTime0 = trTime0; chosenTime1 = trTime1; chosenFrames = trFrames; chosenFtUs = trFtUs;
            }
            else if (hasBestActive)
            {
                chosenPid = bestPid; chosenPath = bestRawPath;
                chosenTime0 = bestTime0; chosenTime1 = bestTime1; chosenFrames = bestFrames; chosenFtUs = bestFtUs;
            }
            else
            {
                _trackedPid = 0;
                return false;
            }

            if (chosenPid != _trackedPid)
            {
                _trackedPid = chosenPid;
                _trackedCleanName = ResolveCleanGameName(chosenPath);
                _lastRtssFrameCount = 0;
                _lastRtssTime1 = 0;
                ResetFrameBuffers();
            }

            if (!chosenFresh)
            {
                // Игра свёрнута (Alt-Tab), но процесс ещё жив — удерживаем название игры и последние данные
                activeProcess = _trackedCleanName;
                avgFps = _smoothedFps;
                frameTimeMs = _smoothedFrameMs;
                return true;
            }

            double measuredFrameMs = chosenFtUs > 0 ? chosenFtUs / 1000.0 : 0.0;
            double measuredFps = 0.0;
            uint elapsedMs = unchecked(chosenTime1 - chosenTime0);
            if (elapsedMs > 0 && chosenFrames > 0) measuredFps = 1000.0 * chosenFrames / elapsedMs;
            else if (measuredFrameMs > 0.05) measuredFps = 1000.0 / measuredFrameMs;
            if (measuredFrameMs <= 0.05 && measuredFps > 0.1) measuredFrameMs = 1000.0 / measuredFps;

            measuredFrameMs = Math.Clamp(measuredFrameMs, 0.25, 250.0);
            measuredFps = Math.Clamp(measuredFps, 1.0, 2000.0);

            bool isNew = chosenFrames != _lastRtssFrameCount || chosenTime1 != _lastRtssTime1;
            _lastRtssFrameCount = chosenFrames; _lastRtssTime1 = chosenTime1;

            if (_smoothedFps <= 0.1) { _smoothedFps = measuredFps; _smoothedFrameMs = measuredFrameMs; }
            else if (isNew) { _smoothedFps = _smoothedFps * 0.72 + measuredFps * 0.28; _smoothedFrameMs = _smoothedFrameMs * 0.65 + measuredFrameMs * 0.35; }

            activeProcess = _trackedCleanName;
            avgFps = _smoothedFps;
            frameTimeMs = _smoothedFrameMs;
            return true;
        }
        catch { ReleaseRtssMapping(); return false; }
    }

    private static string ResolveCleanGameName(string rawPath)
    {
        try
        {
            if (File.Exists(rawPath))
            {
                var info = FileVersionInfo.GetVersionInfo(rawPath);
                string? candidate = !string.IsNullOrWhiteSpace(info.ProductName)
                    ? info.ProductName.Trim()
                    : info.FileDescription?.Trim();

                if (!string.IsNullOrWhiteSpace(candidate)
                    && !candidate.Contains("UnrealEngine", StringComparison.OrdinalIgnoreCase)
                    && !candidate.Contains("BootstrapPackagedGame", StringComparison.OrdinalIgnoreCase)
                    && !candidate.Contains("Unity", StringComparison.OrdinalIgnoreCase)
                    && candidate.Length <= 28)
                    return candidate.ToUpperInvariant();
            }
        }
        catch { }

        string name = Path.GetFileNameWithoutExtension(rawPath);
        string[] suffixes =
        [
            "Client-Win64-Shipping", "-Win64-Shipping", "-WinGDK-Shipping", "-Win32-Shipping",
            "_Win64_Shipping", "-Shipping", "_Shipping", "_Win64", "_x64", "_BE", "_EAC", "Client"
        ];

        foreach (string sfx in suffixes)
            if (name.EndsWith(sfx, StringComparison.OrdinalIgnoreCase) && name.Length > sfx.Length + 1)
                name = name[..^sfx.Length];

        return name.Replace('_', ' ').Replace('-', ' ').Trim().ToUpperInvariant();
    }

    private void PollAfterburnerCpuTemp()
    {
        const uint mahmSignature = 0x4D41484D;
        const uint cpuTempSourceId = 0x00000080;

        try
        {
            if (_mahmView is null)
            {
                _mahmMmf = MemoryMappedFile.OpenExisting("MAHMSharedMemory", MemoryMappedFileRights.Read);
                _mahmView = _mahmMmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            }

            if (_mahmView.ReadUInt32(0) != mahmSignature) { ReleaseMahmMapping(); _cachedCpuTempC = 0; return; }

            uint headerSize = _mahmView.ReadUInt32(8);
            uint numEntries = _mahmView.ReadUInt32(12);
            uint entrySize = _mahmView.ReadUInt32(16);
            if (entrySize < 1324 || numEntries == 0 || numEntries > 512) return;

            float bestTemp = 0f, coreSum = 0f;
            int coreCount = 0;

            for (uint i = 0; i < numEntries; i++)
            {
                long offset = headerSize + (long)i * entrySize;
                uint srcId = _mahmView.ReadUInt32(offset + 1320);

                _mahmView.ReadArray(offset, _nameBuffer, 0, MaxPathBytes);
                int nullIdx = Array.IndexOf(_nameBuffer, (byte)0);
                string srcName = Encoding.ASCII.GetString(_nameBuffer, 0, nullIdx >= 0 ? nullIdx : MaxPathBytes);

                bool isCpuTemp = srcId == cpuTempSourceId
                    || (srcName.Contains("CPU", StringComparison.OrdinalIgnoreCase)
                        && srcName.Contains("temp", StringComparison.OrdinalIgnoreCase));
                if (!isCpuTemp) continue;

                float val = _mahmView.ReadSingle(offset + 1300);
                if (val <= 1f || val >= 130f || float.IsNaN(val)) continue;

                if (srcName.Equals("CPU temperature", StringComparison.OrdinalIgnoreCase)) { bestTemp = val; break; }
                coreSum += val; coreCount++;
            }

            _cachedCpuTempC = bestTemp > 1f
                ? (int)MathF.Round(bestTemp)
                : (coreCount > 0 ? (int)MathF.Round(coreSum / coreCount) : 0);
        }
        catch { ReleaseMahmMapping(); _cachedCpuTempC = 0; }
    }

    private void ResetFrameBuffers()
    {
        _sparklineHead = _sparklineCount = _percentileHead = _percentileCount = 0;
        _smoothedFps = 0; _smoothedFrameMs = 16.6;
        Array.Clear(_sparklineRing); Array.Clear(_percentileRing);
    }

    private void PushFrameSample(double frameMs)
    {
        if (frameMs <= 0.1 || double.IsNaN(frameMs) || double.IsInfinity(frameMs)) return;
        _sparklineRing[_sparklineHead] = (float)frameMs;
        _sparklineHead = (_sparklineHead + 1) % SparklineCapacity;
        if (_sparklineCount < SparklineCapacity) _sparklineCount++;

        _percentileRing[_percentileHead] = frameMs;
        _percentileHead = (_percentileHead + 1) % PercentileWindowSize;
        if (_percentileCount < PercentileWindowSize) _percentileCount++;
    }

    private float[] CopySparklineOrdered()
    {
        if (_sparklineCount == 0) return [];
        var result = new float[_sparklineCount];
        int start = (_sparklineHead - _sparklineCount + SparklineCapacity) % SparklineCapacity;
        for (int i = 0; i < _sparklineCount; i++) result[i] = _sparklineRing[(start + i) % SparklineCapacity];
        return result;
    }

    private void ComputePercentiles(out double onePercentLow, out double pointOnePercentLow)
    {
        int count = _percentileCount;
        if (count < 4) { onePercentLow = pointOnePercentLow = _smoothedFps; return; }

        Array.Copy(_percentileRing, _sortScratch, count);
        Array.Sort(_sortScratch, 0, count);

        int w1 = Math.Max(1, (int)Math.Ceiling(count * 0.01));
        double sum1 = 0;
        for (int i = count - w1; i < count; i++) sum1 += _sortScratch[i];

        int w01 = Math.Max(1, (int)Math.Ceiling(count * 0.001));
        double sum01 = 0;
        for (int i = count - w01; i < count; i++) sum01 += _sortScratch[i];

        onePercentLow = (sum1 / w1) > 0.05 ? 1000.0 / (sum1 / w1) : 0;
        pointOnePercentLow = (sum01 / w01) > 0.05 ? 1000.0 / (sum01 / w01) : 0;
    }

    private void GenerateDemoSample(out string processName, out double avgFps, out double frameTimeMs)
    {
        _demoPhase += 0.065;
        double baseMs = 7.4 + Math.Sin(_demoPhase * 0.65) * 0.85 + Math.Cos(_demoPhase * 1.9) * 0.35 + (_rng.NextDouble() - 0.5) * 0.45;
        if (_rng.NextDouble() < 0.015) baseMs += 3.5 + _rng.NextDouble() * 4.5;
        baseMs = Math.Clamp(baseMs, 4.2, 22.0);
        double fps = 1000.0 / baseMs;

        if (_smoothedFps <= 0.1) { _smoothedFps = fps; _smoothedFrameMs = baseMs; }
        else { _smoothedFps = _smoothedFps * 0.85 + fps * 0.15; _smoothedFrameMs = _smoothedFrameMs * 0.55 + baseMs * 0.45; }

        processName = "DEMO"; avgFps = _smoothedFps; frameTimeMs = baseMs;
    }

    private void PollHardwareSensors()
    {
        if (GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            ulong idle = FileTimeToUInt64(idleFt), kernel = FileTimeToUInt64(kernelFt), user = FileTimeToUInt64(userFt);
            ulong total = (kernel - _prevKernelTime) + (user - _prevUserTime);
            ulong idleDiff = idle - _prevIdleTime;
            _prevIdleTime = idle; _prevKernelTime = kernel; _prevUserTime = user;
            if (total > 0) _cachedCpuPercent = (int)Math.Clamp(Math.Round(100.0 * (total >= idleDiff ? total - idleDiff : 0) / total), 0, 100);
        }

        var memStatus = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref memStatus))
        {
            const double gb = 1024.0 * 1024.0 * 1024.0;
            _cachedRamPercent = (int)memStatus.dwMemoryLoad;
            _cachedRamTotalGb = memStatus.ullTotalPhys / gb;
            _cachedRamUsedGb = (memStatus.ullTotalPhys - memStatus.ullAvailPhys) / gb;
        }

        if (_gpuAvailable && _nvml.TryPoll(out int load, out int temp, out double vUsed, out double vTotal, out double pW))
        {
            _cachedGpuPercent = load; _cachedGpuTemp = temp; _cachedVramUsedGb = vUsed; _cachedVramTotalGb = vTotal; _cachedGpuPowerW = pW;
        }

        PollAfterburnerCpuTemp();
    }

    private static ulong FileTimeToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    private static uint GetForegroundProcessId()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return 0;
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    private static bool IsProcessAlive(uint pid)
    {
        if (pid == 0) return false;
        const uint processQueryLimitedInformation = 0x1000;
        const uint stillActive = 259;

        IntPtr handle = OpenProcess(processQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            return GetExitCodeProcess(handle, out uint exitCode) && exitCode == stillActive;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        try { _workerTask?.Wait(500); } catch { }
        _cts.Dispose();
        ReleaseRtssMapping();
        ReleaseMahmMapping();
        _nvml.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)] private struct FILETIME { public uint dwLowDateTime, dwHighDateTime; }
    [StructLayout(LayoutKind.Sequential)] private struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private sealed class NvmlBridge : IDisposable
    {
        private IntPtr _libHandle, _deviceHandle;
        private bool _initialized;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlInitV2Delegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlShutdownDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetHandleByIndexV2Delegate(uint index, out IntPtr device);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetNameDelegate(IntPtr device, byte[] name, uint length);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetUtilizationRatesDelegate(IntPtr device, out NvmlUtilization utilization);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetTemperatureDelegate(IntPtr device, uint sensorType, out uint temp);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetMemoryInfoDelegate(IntPtr device, out NvmlMemory memory);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int NvmlDeviceGetPowerUsageDelegate(IntPtr device, out uint powerMw);

        [StructLayout(LayoutKind.Sequential)] private struct NvmlUtilization { public uint Gpu, Memory; }
        [StructLayout(LayoutKind.Sequential)] private struct NvmlMemory { public ulong Total, Free, Used; }

        private NvmlShutdownDelegate? _shutdown;
        private NvmlDeviceGetUtilizationRatesDelegate? _getUtil;
        private NvmlDeviceGetTemperatureDelegate? _getTemp;
        private NvmlDeviceGetMemoryInfoDelegate? _getMem;
        private NvmlDeviceGetPowerUsageDelegate? _getPower;

        public bool TryInitialize(out string gpuName)
        {
            gpuName = "GPU";
            string[] paths = ["nvml.dll", Path.Combine(Environment.SystemDirectory, "nvml.dll"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll")];
            foreach (string p in paths) if (NativeLibrary.TryLoad(p, out _libHandle)) break;
            if (_libHandle == IntPtr.Zero) return false;

            try
            {
                var init = GetExport<NvmlInitV2Delegate>("nvmlInit_v2");
                _shutdown = GetExport<NvmlShutdownDelegate>("nvmlShutdown");
                var getDev = GetExport<NvmlDeviceGetHandleByIndexV2Delegate>("nvmlDeviceGetHandleByIndex_v2");
                var getName = GetExport<NvmlDeviceGetNameDelegate>("nvmlDeviceGetName");
                _getUtil = GetExport<NvmlDeviceGetUtilizationRatesDelegate>("nvmlDeviceGetUtilizationRates");
                _getTemp = GetExport<NvmlDeviceGetTemperatureDelegate>("nvmlDeviceGetTemperature");
                _getMem = GetExport<NvmlDeviceGetMemoryInfoDelegate>("nvmlDeviceGetMemoryInfo");
                _getPower = GetExport<NvmlDeviceGetPowerUsageDelegate>("nvmlDeviceGetPowerUsage");

                if (init is null || getDev is null || init() != 0) return false;
                _initialized = true;
                if (getDev(0, out _deviceHandle) != 0 || _deviceHandle == IntPtr.Zero) return false;

                if (getName is not null)
                {
                    byte[] buf = new byte[96];
                    if (getName(_deviceHandle, buf, (uint)buf.Length) == 0)
                    {
                        int len = Array.IndexOf(buf, (byte)0);
                        string raw = Encoding.ASCII.GetString(buf, 0, len >= 0 ? len : buf.Length).Trim();
                        if (!string.IsNullOrEmpty(raw)) gpuName = raw;
                    }
                }
                return true;
            }
            catch { Dispose(); return false; }
        }

        public bool TryPoll(out int gpuPercent, out int tempC, out double vramUsedGb, out double vramTotalGb, out double powerWatts)
        {
            gpuPercent = tempC = 0; vramUsedGb = vramTotalGb = powerWatts = 0;
            if (!_initialized || _deviceHandle == IntPtr.Zero) return false;
            try
            {
                if (_getUtil is not null && _getUtil(_deviceHandle, out var u) == 0) gpuPercent = (int)Math.Clamp(u.Gpu, 0, 100);
                if (_getTemp is not null && _getTemp(_deviceHandle, 0, out uint t) == 0) tempC = (int)t;
                if (_getMem is not null && _getMem(_deviceHandle, out var m) == 0)
                {
                    const double gb = 1024.0 * 1024.0 * 1024.0;
                    vramUsedGb = m.Used / gb; vramTotalGb = m.Total / gb;
                }
                if (_getPower is not null && _getPower(_deviceHandle, out uint mw) == 0) powerWatts = mw / 1000.0;
                return true;
            }
            catch { return false; }
        }

        private T? GetExport<T>(string symbol) where T : Delegate
            => NativeLibrary.TryGetExport(_libHandle, symbol, out IntPtr addr) ? Marshal.GetDelegateForFunctionPointer<T>(addr) : null;

        public void Dispose()
        {
            if (_initialized) { try { _shutdown?.Invoke(); } catch { } _initialized = false; }
            if (_libHandle != IntPtr.Zero) { try { NativeLibrary.Free(_libHandle); } catch { } _libHandle = IntPtr.Zero; }
        }
    }
}