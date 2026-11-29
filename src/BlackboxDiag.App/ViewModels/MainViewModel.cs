using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using BlackboxDiag.Core.Blackbox;
using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;
using BlackboxDiag.Core.PostMortem;
using BlackboxDiag.Core.Stress;
using BlackboxDiag.Core.Utilities;
using BlackboxDiag.Hardware;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;

namespace BlackboxDiag.App.ViewModels;

public sealed record BlackboxRowView(
    string TimeLocal,
    string CpuTemp,
    string GpuTemp,
    string CpuLoad,
    string Rail12V,
    string VCore,
    string MemoryPct,
    string StressTag);

public partial class MainViewModel : ObservableObject, IDisposable
{
    private const int RollingWindowSeconds = 60;

    private readonly ITelemetryProvider _telemetryProvider;
    private readonly IBlackboxLogger _blackboxLogger;
    private readonly StressTestCoordinator _stressCoordinator;
    private readonly CrashCorrelationEngine _correlationEngine;

    private readonly ObservableCollection<DateTimePoint> _cpuTempPoints = new();
    private readonly ObservableCollection<DateTimePoint> _gpuTempPoints = new();

    private readonly CancellationTokenSource _loopCts = new();
    private Task? _telemetryLoopTask;

    private readonly Process _currentProcess = Process.GetCurrentProcess();
    private TimeSpan _lastProcCpuTime;
    private DateTime _lastProcSampleUtc = DateTime.UtcNow;

    // Navigation & Theme
    [ObservableProperty] private int _selectedTabIndex;
    [ObservableProperty] private bool _isDarkTheme;
    [ObservableProperty] private string _themeButtonLabel = "โหมดมืด";

    // Top Status Strip
    [ObservableProperty] private string _telemetrySourceBadge = "Initializing...";
    [ObservableProperty] private bool _isAdminElevated;
    [ObservableProperty] private string _blackboxSizeLabel = "0.00 / 50 MB";
    [ObservableProperty] private double _blackboxSizePercent;
    [ObservableProperty] private string _blackboxLastFlushLabel = "Waiting...";
    [ObservableProperty] private long _blackboxLinesWritten;
    [ObservableProperty] private string _blackboxFilePath = string.Empty;

    // Live Telemetry KPIs (FR-01)
    [ObservableProperty] private double _cpuTempC;
    [ObservableProperty] private double _gpuTempC;
    [ObservableProperty] private double _cpuLoadPercent;
    [ObservableProperty] private double _gpuLoadPercent;
    [ObservableProperty] private double _vCoreVolts;
    [ObservableProperty] private double _rail12VVolts;
    [ObservableProperty] private double _rail5VVolts;
    [ObservableProperty] private double _rail33VVolts;
    [ObservableProperty] private int _cpuFanRpm;
    [ObservableProperty] private int _gpuFanRpm;
    [ObservableProperty] private double _memoryUsedGb;
    [ObservableProperty] private double _memoryTotalGb = 32.0;
    [ObservableProperty] private double _memoryUsagePercent;

    [ObservableProperty] private string _rail12VStatusText = "ปกติ (≥ 11.40V)";
    [ObservableProperty] private bool _isRail12VLow;
    [ObservableProperty] private bool _isThermalCritical;

    // Stress Test States (FR-03)
    [ObservableProperty] private bool _isAnyStressRunning;
    [ObservableProperty] private bool _isCpuStressRunning;
    [ObservableProperty] private bool _isRamStressRunning;
    [ObservableProperty] private bool _isGpuStressRunning;
    [ObservableProperty] private bool _isStorageStressRunning;

    [ObservableProperty] private string _cpuStressMetric = "Standby";
    [ObservableProperty] private string _ramStressMetric = "Standby";
    [ObservableProperty] private string _gpuStressMetric = "Standby";
    [ObservableProperty] private string _storageStressMetric = "Standby";
    [ObservableProperty] private long _ramBitFlipErrorCount;

    // Post-Mortem & Correlation (FR-04 & FR-05)
    [ObservableProperty] private string _diagnosisTitle = "กำลังตรวจสอบระบบ...";
    [ObservableProperty] private string _diagnosisSubtitle = string.Empty;
    [ObservableProperty] private string _diagnosisSummary = string.Empty;
    [ObservableProperty] private string _diagnosisRecommendation = string.Empty;
    [ObservableProperty] private DiagnosisSeverity _diagnosisSeverity = DiagnosisSeverity.Normal;
    [ObservableProperty] private string _diagnosisLastAnalyzed = "-";
    [ObservableProperty] private string _minidumpSummary = "ยังไม่พบไฟล์ Minidump (.dmp)";
    [ObservableProperty] private string _lastTelemetryBeforeCrashText = "ยังไม่มีข้อมูลวินาทีสุดท้ายก่อนดับ";

    // NFR & System Readiness
    [ObservableProperty] private string _crashDumpModeText = "-";
    [ObservableProperty] private string _autoRebootStatusText = "-";
    [ObservableProperty] private bool _isCrashControlCompliant;
    [ObservableProperty] private string _actionFeedbackMessage = string.Empty;
    [ObservableProperty] private string _appCpuOverheadText = "0.2%";
    [ObservableProperty] private string _appRamOverheadText = "42 MB";

    public ObservableCollection<CrashEventEntry> RecentCrashEvents { get; } = new();
    public ObservableCollection<string> EmpiricalEvidenceItems { get; } = new();
    public ObservableCollection<BlackboxRowView> RecentBlackboxRows { get; } = new();

    // LiveCharts2 Rolling 60s Chart (FR-06)
    public ISeries[] TemperatureSeries { get; }
    public Axis[] XAxes { get; }
    public Axis[] YAxes { get; }
    public RectangularSection[] ThresholdSections { get; }

    public MainViewModel()
    {
        IsAdminElevated = CheckIsAdministrator();

        // 1. Initialize Ring-0 Telemetry Provider (with graceful dev fallback)
        _telemetryProvider = CreateTelemetryProvider();
        TelemetrySourceBadge = _telemetryProvider.IsRing0HardwareAccess
            ? "Ring-0 LibreHardwareMonitor"
            : "Simulation Fallback Mode";

        // 2. Initialize FR-02 Flush-Safe Rolling CSV Blackbox Logger (50 MB cap)
        _blackboxLogger = new FlushSafeBlackboxLogger();
        BlackboxFilePath = _blackboxLogger.ActiveFilePath;

        // 3. Initialize FR-03 Modular Stress Test Engines
        _stressCoordinator = new StressTestCoordinator(
        [
            new CpuAvxStressEngine(),
            new RamBitFlipStressEngine(bufferSizeMb: 512),
            new DirectXComputeGpuStressEngine(),
            new StorageIoBurstStressEngine()
        ]);

        // 4. Initialize FR-04 & FR-05 Post-Mortem + Correlation Engine
        _correlationEngine = new CrashCorrelationEngine(
            _blackboxLogger,
            new WindowsEventLogScanner(),
            new WinDbgEngineAnalyzer());

        // 5. Configure LiveCharts2 Rolling 60-Second Temperature Graph
        TemperatureSeries =
        [
            new LineSeries<DateTimePoint>
            {
                Name = "CPU Temp (°C)",
                Values = _cpuTempPoints,
                Stroke = new SolidColorPaint(new SKColor(59, 99, 246), 2.5f),
                Fill = new LinearGradientPaint(
                    [new SKColor(59, 99, 246, 52), new SKColor(59, 99, 246, 0)],
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                GeometrySize = 0,
                LineSmoothness = 0.55
            },
            new LineSeries<DateTimePoint>
            {
                Name = "GPU Temp (°C)",
                Values = _gpuTempPoints,
                Stroke = new SolidColorPaint(new SKColor(13, 148, 136), 2.5f),
                Fill = new LinearGradientPaint(
                    [new SKColor(13, 148, 136, 44), new SKColor(13, 148, 136, 0)],
                    new SKPoint(0.5f, 0),
                    new SKPoint(0.5f, 1)),
                GeometrySize = 0,
                LineSmoothness = 0.55
            }
        ];

        XAxes =
        [
            new DateTimeAxis(TimeSpan.FromSeconds(10), d => d.ToString("HH:mm:ss"))
            {
                LabelsPaint = new SolidColorPaint(new SKColor(120, 132, 152)),
                SeparatorsPaint = new SolidColorPaint(new SKColor(148, 163, 184, 35)) { StrokeThickness = 1 },
                TextSize = 11
            }
        ];

        YAxes =
        [
            new Axis
            {
                MinLimit = 20,
                MaxLimit = 110,
                Labeler = v => $"{v:F0}°C",
                LabelsPaint = new SolidColorPaint(new SKColor(120, 132, 152)),
                SeparatorsPaint = new SolidColorPaint(new SKColor(148, 163, 184, 35)) { StrokeThickness = 1 },
                TextSize = 11
            }
        ];

        ThresholdSections =
        [
            new RectangularSection
            {
                Yi = CrashCorrelationEngine.ThermalCutoffThresholdC,
                Yj = CrashCorrelationEngine.ThermalCutoffThresholdC,
                Stroke = new SolidColorPaint(new SKColor(220, 38, 38, 160))
                {
                    StrokeThickness = 1.5f,
                    PathEffect = new DashEffect([6, 4])
                }
            }
        ];

        _lastProcCpuTime = _currentProcess.TotalProcessorTime;

        // Pre-load recent Blackbox history and execute boot Post-Mortem scan (FR-04)
        LoadInitialBlackboxHistory();
        RefreshCrashControlStatus();
        _ = RunPostMortemScanAsync();

        // Start 1,000 ms non-blocking background telemetry & blackbox flush loop (FR-01 + FR-02)
        _telemetryLoopTask = Task.Run(() => RunTelemetryLoopAsync(_loopCts.Token));
    }

    private static ITelemetryProvider CreateTelemetryProvider()
    {
        try
        {
            var provider = new LibreHardwareTelemetryProvider();
            provider.Initialize();
            return provider;
        }
        catch
        {
            var fallback = new SimulatedTelemetryProvider();
            fallback.Initialize();
            return fallback;
        }
    }

    private void LoadInitialBlackboxHistory()
    {
        var recent = _blackboxLogger.ReadRecentSnapshots(RollingWindowSeconds);
        foreach (var snap in recent)
        {
            var localDt = snap.TimestampUtc.ToLocalTime().DateTime;
            _cpuTempPoints.Add(new DateTimePoint(localDt, snap.CpuTempC));
            _gpuTempPoints.Add(new DateTimePoint(localDt, snap.GpuTempC));
            AddBlackboxRowUi(snap);
        }
    }

    private async Task RunTelemetryLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(1000));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                var activeStress = _stressCoordinator.GetActiveModulesSummary();
                var ramErrors = _stressCoordinator.TotalRamBitFlipErrors;

                // FR-01: Read sensors off UI thread
                var snapshot = _telemetryProvider.CaptureSnapshot(ramErrors, activeStress);

                // FR-02: Commit to Flush-Safe Rolling CSV (WriteThrough + Flush(true))
                _blackboxLogger.AppendAndFlush(in snapshot);

                // Snapshot stress metrics & process overhead
                var cpuM = _stressCoordinator.GetMetrics(StressModuleType.CpuAvxSimd);
                var ramM = _stressCoordinator.GetMetrics(StressModuleType.RamBitFlip);
                var gpuM = _stressCoordinator.GetMetrics(StressModuleType.GpuDirectXCompute);
                var ioM = _stressCoordinator.GetMetrics(StressModuleType.StorageIoBurst);
                var (procCpuPct, procRamMb) = SampleProcessOverhead();

                long sizeBytes = _blackboxLogger.CurrentFileSizeBytes;
                long maxBytes = _blackboxLogger.MaxFileSizeBytes;
                long lines = _blackboxLogger.TotalLinesWritten;
                var flushUtc = _blackboxLogger.LastFlushUtc;

                // Non-blocking dispatch to WPF UI thread (FR-06)
                await Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    ApplyTelemetryToUi(
                        snapshot, sizeBytes, maxBytes, lines, flushUtc,
                        cpuM, ramM, gpuM, ioM, procCpuPct, procRamMb);
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    private void ApplyTelemetryToUi(
        TelemetrySnapshot s,
        long sizeBytes,
        long maxBytes,
        long lines,
        DateTimeOffset? flushUtc,
        StressEngineMetrics? cpuM,
        StressEngineMetrics? ramM,
        StressEngineMetrics? gpuM,
        StressEngineMetrics? ioM,
        double procCpuPct,
        double procRamMb)
    {
        CpuTempC = s.CpuTempC;
        GpuTempC = s.GpuTempC;
        CpuLoadPercent = s.CpuLoadPercent;
        GpuLoadPercent = s.GpuLoadPercent;
        VCoreVolts = s.VCoreVolts;
        Rail12VVolts = s.Rail12VVolts;
        Rail5VVolts = s.Rail5VVolts;
        Rail33VVolts = s.Rail33VVolts;
        CpuFanRpm = s.CpuFanRpm;
        GpuFanRpm = s.GpuFanRpm;
        MemoryUsedGb = s.MemoryUsedGb;
        MemoryTotalGb = s.MemoryTotalGb > 0 ? s.MemoryTotalGb : 32.0;
        MemoryUsagePercent = s.MemoryUsagePercent;

        IsThermalCritical = s.CpuTempC >= CrashCorrelationEngine.ThermalCutoffThresholdC ||
                            s.GpuTempC >= CrashCorrelationEngine.ThermalCutoffThresholdC;
        IsRail12VLow = s.Rail12VVolts > 0.5 && s.Rail12VVolts < CrashCorrelationEngine.Psu12VRailDropThresholdV;
        Rail12VStatusText = IsRail12VLow ? "แรงดันตกต่ำ (< 11.40V)!" : "เสถียร (≥ 11.40V)";

        // Rolling 60-second chart update
        var localTime = s.TimestampUtc.ToLocalTime().DateTime;
        _cpuTempPoints.Add(new DateTimePoint(localTime, s.CpuTempC));
        _gpuTempPoints.Add(new DateTimePoint(localTime, s.GpuTempC));
        while (_cpuTempPoints.Count > RollingWindowSeconds) _cpuTempPoints.RemoveAt(0);
        while (_gpuTempPoints.Count > RollingWindowSeconds) _gpuTempPoints.RemoveAt(0);

        // Blackbox status
        double sizeMb = sizeBytes / (1024.0 * 1024.0);
        double maxMb = maxBytes / (1024.0 * 1024.0);
        BlackboxSizeLabel = $"{sizeMb:F2} / {maxMb:F0} MB";
        BlackboxSizePercent = Math.Clamp((sizeBytes / (double)maxBytes) * 100.0, 0, 100);
        BlackboxLinesWritten = lines;
        BlackboxLastFlushLabel = flushUtc.HasValue
            ? $"Flushed {flushUtc.Value.ToLocalTime():HH:mm:ss}"
            : "Waiting...";

        AddBlackboxRowUi(s);

        // Stress module telemetry
        IsCpuStressRunning = cpuM?.IsRunning ?? false;
        IsRamStressRunning = ramM?.IsRunning ?? false;
        IsGpuStressRunning = gpuM?.IsRunning ?? false;
        IsStorageStressRunning = ioM?.IsRunning ?? false;
        IsAnyStressRunning = IsCpuStressRunning || IsRamStressRunning || IsGpuStressRunning || IsStorageStressRunning;

        CpuStressMetric = FormatStressMetric(cpuM);
        RamStressMetric = FormatStressMetric(ramM);
        GpuStressMetric = FormatStressMetric(gpuM);
        StorageStressMetric = FormatStressMetric(ioM);
        RamBitFlipErrorCount = ramM?.ErrorCount ?? 0;

        AppCpuOverheadText = $"{procCpuPct:F2}%";
        AppRamOverheadText = $"{procRamMb:F1} MB";
    }

    private void AddBlackboxRowUi(TelemetrySnapshot s)
    {
        RecentBlackboxRows.Insert(0, new BlackboxRowView(
            s.TimestampUtc.ToLocalTime().ToString("HH:mm:ss"),
            $"{s.CpuTempC:F1}°C",
            $"{s.GpuTempC:F1}°C",
            $"{s.CpuLoadPercent:F0}%",
            $"{s.Rail12VVolts:F2}V",
            $"{s.VCoreVolts:F3}V",
            $"{s.MemoryUsagePercent:F0}%",
            s.ActiveStressModules));

        while (RecentBlackboxRows.Count > 30)
        {
            RecentBlackboxRows.RemoveAt(RecentBlackboxRows.Count - 1);
        }
    }

    private static string FormatStressMetric(StressEngineMetrics? m)
    {
        if (m is null) return "Unavailable";
        return m.IsRunning
            ? $"{m.ThroughputValue:F1} {m.ThroughputUnit} • {m.Elapsed:mm\\:ss}"
            : m.StatusMessage;
    }

    private (double CpuPercent, double RamMb) SampleProcessOverhead()
    {
        try
        {
            _currentProcess.Refresh();
            var now = DateTime.UtcNow;
            var currentCpu = _currentProcess.TotalProcessorTime;
            double wallMs = Math.Max(1.0, (now - _lastProcSampleUtc).TotalMilliseconds);
            double cpuDeltaMs = (currentCpu - _lastProcCpuTime).TotalMilliseconds;
            double cpuPct = (cpuDeltaMs / (wallMs * Environment.ProcessorCount)) * 100.0;

            _lastProcCpuTime = currentCpu;
            _lastProcSampleUtc = now;

            double ramMb = _currentProcess.WorkingSet64 / (1024.0 * 1024.0);
            return (Math.Clamp(cpuPct, 0, 100), ramMb);
        }
        catch
        {
            return (0.0, 0.0);
        }
    }

    [RelayCommand]
    private void SelectTab(string tabIndexStr)
    {
        if (int.TryParse(tabIndexStr, out int index))
            SelectedTabIndex = index;
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
        App.ApplyTheme(IsDarkTheme);
        ThemeButtonLabel = IsDarkTheme ? "โหมดสว่าง" : "โหมดมืด";
    }

    [RelayCommand]
    private async Task ToggleStressModuleAsync(string moduleName)
    {
        if (Enum.TryParse<StressModuleType>(moduleName, out var module))
        {
            await _stressCoordinator.ToggleModuleAsync(module);
        }
    }

    [RelayCommand]
    private async Task ToggleAllStressAsync()
    {
        if (_stressCoordinator.IsAnyRunning)
            await _stressCoordinator.StopAllAsync();
        else
            _stressCoordinator.StartAll();
    }

    [RelayCommand]
    private async Task RunPostMortemScanAsync()
    {
        var report = await Task.Run(() =>
            _correlationEngine.RunPostMortemCorrelation(
                lookbackWindow: TimeSpan.FromDays(7),
                liveRamBitFlipErrors: _stressCoordinator.TotalRamBitFlipErrors));

        DiagnosisTitle = report.TitleTh;
        DiagnosisSubtitle = report.TitleEn;
        DiagnosisSummary = report.SummaryTh;
        DiagnosisRecommendation = report.RecommendationTh;
        DiagnosisSeverity = report.Severity;
        DiagnosisLastAnalyzed = $"วิเคราะห์ล่าสุด: {report.AnalyzedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}";

        MinidumpSummary = report.LatestMinidump is { } dmp
            ? $"{Path.GetFileName(dmp.FilePath)} • BugCheck 0x{dmp.BugCheckCode:X8} ({dmp.BugCheckName}) • Driver: {dmp.OffendingDriver ?? "Unknown"} [{dmp.AnalyzerEngine}]"
            : "ไม่พบไฟล์ Minidump (.dmp) ใน C:\\Windows\\Minidump";

        LastTelemetryBeforeCrashText = report.LastTelemetryBeforeCrash is { } snap
            ? $"เวลา {snap.TimestampUtc.ToLocalTime():HH:mm:ss} • CPU {snap.CpuTempC:F1}°C • GPU {snap.GpuTempC:F1}°C • +12V {snap.Rail12VVolts:F2}V • VCore {snap.VCoreVolts:F3}V • Bit-Flips: {snap.RamBitFlipErrors}"
            : "ยังไม่พบข้อมูล Telemetry วินาทีสุดท้ายใน Blackbox CSV";

        RecentCrashEvents.Clear();
        foreach (var ev in report.RelevantEvents)
            RecentCrashEvents.Add(ev);

        EmpiricalEvidenceItems.Clear();
        foreach (var item in report.EmpiricalEvidence)
            EmpiricalEvidenceItems.Add(item);
    }

    [RelayCommand]
    private void ApplyCrashControlSettings()
    {
        CrashControlRegistryHelper.ApplyMinidumpSafeDefaults(out string msg);
        ActionFeedbackMessage = msg;
        RefreshCrashControlStatus();
    }

    [RelayCommand]
    private void OpenBlackboxFolder()
    {
        try
        {
            if (Directory.Exists(_blackboxLogger.LogDirectory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _blackboxLogger.LogDirectory,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            ActionFeedbackMessage = $"ไม่สามารถเปิดโฟลเดอร์ได้: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ExportDiagnosticReport()
    {
        try
        {
            var report = _correlationEngine.RunPostMortemCorrelation(
                TimeSpan.FromDays(7),
                _stressCoordinator.TotalRamBitFlipErrors);

            var outPath = Path.Combine(
                _blackboxLogger.LogDirectory,
                $"diagnostic_report_{DateTime.Now:yyyyMMdd_HHmmss}.json");

            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(outPath, json);
            ActionFeedbackMessage = $"ส่งออกรายงานสำเร็จ: {Path.GetFileName(outPath)}";
        }
        catch (Exception ex)
        {
            ActionFeedbackMessage = $"ส่งออกรายงานไม่สำเร็จ: {ex.Message}";
        }
    }

    private void RefreshCrashControlStatus()
    {
        var status = CrashControlRegistryHelper.ReadStatus();
        CrashDumpModeText = status.CrashDumpModeLabel;
        AutoRebootStatusText = status.AutoRebootLabel;
        IsCrashControlCompliant = status.IsFullyCompliant;
    }

    private static bool CheckIsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _loopCts.Cancel();
        try { _telemetryLoopTask?.Wait(1500); } catch { /* ignore */ }
        _loopCts.Dispose();
        _stressCoordinator.Dispose();
        _blackboxLogger.Dispose();
        _telemetryProvider.Dispose();
        _currentProcess.Dispose();
    }
}
