namespace BlackboxDiag.Core.Models;

public enum StressModuleType
{
    CpuAvxSimd,
    RamBitFlip,
    GpuDirectXCompute,
    StorageIoBurst
}

public sealed record StressEngineMetrics(
    StressModuleType Module,
    bool IsRunning,
    TimeSpan Elapsed,
    double ThroughputValue,
    string ThroughputUnit,
    long ErrorCount,
    string StatusMessage);
