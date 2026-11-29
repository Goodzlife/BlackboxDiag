using BlackboxDiag.Core.Models;
using BlackboxDiag.Core.PostMortem;
using Xunit;

namespace BlackboxDiag.Tests;

/// <summary>
/// Validates all 4 rows of the SRS Section 3 Diagnostic Heuristics Matrix + Healthy baseline.
/// </summary>
public sealed class CrashCorrelationEngineTests
{
    private static TelemetrySnapshot MakeSnapshot(
        double cpuTemp = 55.0,
        double gpuTemp = 52.0,
        double rail12V = 12.02,
        long ramErrors = 0) =>
        new(
            DateTimeOffset.UtcNow.AddSeconds(-2),
            cpuTemp, gpuTemp, 80, 75,
            1.28, rail12V, 5.01, 3.31,
            1800, 1900, 14.0, 32.0, 43.7,
            ramErrors, "CPU+GPU");

    [Fact]
    public void MatrixRow1_Event41_WithCpuTempOver95C_DiagnosesThermalProtection()
    {
        var snap = MakeSnapshot(cpuTemp: 98.5, gpuTemp: 72.0, rail12V: 11.95);
        var events = new[]
        {
            new CrashEventEntry(41, "Microsoft-Windows-Kernel-Power", DateTimeOffset.UtcNow, "Critical", "Unexpected power loss")
        };

        var report = CrashCorrelationEngine.Correlate(snap, events, minidump: null);

        Assert.Equal(DiagnosisCategory.ThermalProtectionTriggered, report.Category);
        Assert.Equal(DiagnosisSeverity.Critical, report.Severity);
        Assert.Contains("98.5", report.SummaryTh);
    }

    [Fact]
    public void MatrixRow2_Event41_NormalTemp_And12VRailBelow1140V_DiagnosesPowerSupplyFailure()
    {
        var snap = MakeSnapshot(cpuTemp: 68.0, gpuTemp: 64.0, rail12V: 11.18);
        var events = new[]
        {
            new CrashEventEntry(41, "Microsoft-Windows-Kernel-Power", DateTimeOffset.UtcNow, "Critical", "Unexpected power loss")
        };

        var report = CrashCorrelationEngine.Correlate(snap, events, minidump: null);

        Assert.Equal(DiagnosisCategory.PowerSupplyFailure, report.Category);
        Assert.Equal(DiagnosisSeverity.Critical, report.Severity);
        Assert.Contains("11.18", report.SummaryTh);
    }

    [Fact]
    public void MatrixRow3_Whea18OrBitFlip_DiagnosesRamOrMemoryControllerFault()
    {
        var snap = MakeSnapshot(cpuTemp: 62.0, gpuTemp: 55.0, rail12V: 12.01, ramErrors: 3);
        var events = new[]
        {
            new CrashEventEntry(18, "Microsoft-Windows-WHEA-Logger", DateTimeOffset.UtcNow, "Error", "A fatal hardware error has occurred.")
        };

        var report = CrashCorrelationEngine.Correlate(snap, events, minidump: null);

        Assert.Equal(DiagnosisCategory.RamOrMemoryControllerFault, report.Category);
        Assert.Equal(DiagnosisSeverity.Critical, report.Severity);
        Assert.Contains("XMP/EXPO", report.RecommendationTh);
    }

    [Fact]
    public void MatrixRow4_BsodEvent1001_WithOffendingDriver_DiagnosesDriverConflict()
    {
        var snap = MakeSnapshot(cpuTemp: 66.0, gpuTemp: 70.0, rail12V: 11.98);
        var events = new[]
        {
            new CrashEventEntry(1001, "Microsoft-Windows-WER-SystemErrorReporting", DateTimeOffset.UtcNow, "Error", "The computer has rebooted from a bugcheck.")
        };
        var dump = new MinidumpAnalysisResult(
            @"C:\Windows\Minidump\112926-10234-01.dmp",
            DateTimeOffset.UtcNow,
            0x00000116,
            "VIDEO_TDR_FAILURE",
            [0, 0, 0, 0],
            "nvlddmkm.sys",
            "WinDbg SDK (dbgeng.dll)",
            "MODULE_NAME: nvlddmkm.sys");

        var report = CrashCorrelationEngine.Correlate(snap, events, dump);

        Assert.Equal(DiagnosisCategory.DriverConflictOrCorruption, report.Category);
        Assert.Contains("nvlddmkm.sys", report.SummaryTh);
        Assert.Contains("DDU", report.RecommendationTh);
    }

    [Fact]
    public void HealthyBaseline_NoCriticalEvents_ReturnsHealthy()
    {
        var snap = MakeSnapshot(cpuTemp: 46.0, gpuTemp: 42.0, rail12V: 12.04);

        var report = CrashCorrelationEngine.Correlate(snap, Array.Empty<CrashEventEntry>(), minidump: null);

        Assert.Equal(DiagnosisCategory.Healthy, report.Category);
        Assert.Equal(DiagnosisSeverity.Normal, report.Severity);
    }
}
