using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.Interfaces;

public interface ITelemetryProvider : IDisposable
{
    string ProviderName { get; }
    bool IsRing0HardwareAccess { get; }
    void Initialize();
    TelemetrySnapshot CaptureSnapshot(long ramBitFlipErrors = 0, string activeStressModules = "None");
}

public interface IBlackboxLogger : IDisposable
{
    string ActiveFilePath { get; }
    string LogDirectory { get; }
    long CurrentFileSizeBytes { get; }
    long MaxFileSizeBytes { get; }
    long TotalLinesWritten { get; }
    DateTimeOffset? LastFlushUtc { get; }

    void AppendAndFlush(in TelemetrySnapshot snapshot);
    IReadOnlyList<TelemetrySnapshot> ReadRecentSnapshots(int maxCount = 60);
    TelemetrySnapshot? ReadLastSnapshotBefore(DateTimeOffset? cutoffUtc = null);
}

public interface IStressTestEngine : IDisposable
{
    StressModuleType ModuleType { get; }
    string DisplayName { get; }
    string TechnicalDescription { get; }
    bool IsRunning { get; }
    long ErrorCount { get; }

    void Start();
    Task StopAsync();
    StressEngineMetrics GetMetrics();
}

public interface IEventLogScanner
{
    IReadOnlyList<CrashEventEntry> ScanCriticalEvents(TimeSpan lookbackWindow);
}

public interface IMinidumpAnalyzer
{
    MinidumpAnalysisResult? AnalyzeLatestMinidump(string? minidumpDirectory = null);
    MinidumpAnalysisResult? AnalyzeMinidumpFile(string filePath);
}
