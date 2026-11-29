using System.Globalization;

namespace BlackboxDiag.Core.Models;

/// <summary>
/// Immutable 1,000 ms hardware sensor telemetry snapshot (FR-01).
/// Uses a readonly record struct to minimize GC allocations and meet the &lt;80MB RAM / &lt;1% CPU NFR.
/// </summary>
public readonly record struct TelemetrySnapshot(
    DateTimeOffset TimestampUtc,
    double CpuTempC,
    double GpuTempC,
    double CpuLoadPercent,
    double GpuLoadPercent,
    double VCoreVolts,
    double Rail12VVolts,
    double Rail5VVolts,
    double Rail33VVolts,
    int CpuFanRpm,
    int GpuFanRpm,
    double MemoryUsedGb,
    double MemoryTotalGb,
    double MemoryUsagePercent,
    long RamBitFlipErrors,
    string ActiveStressModules)
{
    public const string CsvHeader =
        "TimestampUtc,CpuTempC,GpuTempC,CpuLoadPct,GpuLoadPct,VCoreV,Rail12VV,Rail5VV,Rail33VV,CpuFanRpm,GpuFanRpm,MemUsedGb,MemTotalGb,MemUsagePct,RamBitFlipErrors,ActiveStress";

    public string ToCsvLine()
    {
        var inv = CultureInfo.InvariantCulture;
        return string.Create(inv,
            $"{TimestampUtc:O},{CpuTempC:F1},{GpuTempC:F1},{CpuLoadPercent:F1},{GpuLoadPercent:F1},{VCoreVolts:F3},{Rail12VVolts:F3},{Rail5VVolts:F3},{Rail33VVolts:F3},{CpuFanRpm},{GpuFanRpm},{MemoryUsedGb:F2},{MemoryTotalGb:F2},{MemoryUsagePercent:F1},{RamBitFlipErrors},{SanitizeCsv(ActiveStressModules)}");
    }

    public static bool TryParseCsvLine(string line, out TelemetrySnapshot snapshot)
    {
        snapshot = default;
        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("TimestampUtc", StringComparison.OrdinalIgnoreCase))
            return false;

        var parts = line.Split(',');
        if (parts.Length < 15)
            return false;

        var inv = CultureInfo.InvariantCulture;
        if (!DateTimeOffset.TryParse(parts[0], inv, DateTimeStyles.RoundtripKind, out var ts))
            return false;

        if (!double.TryParse(parts[1], NumberStyles.Float, inv, out var cpuTemp)) return false;
        if (!double.TryParse(parts[2], NumberStyles.Float, inv, out var gpuTemp)) return false;
        if (!double.TryParse(parts[3], NumberStyles.Float, inv, out var cpuLoad)) return false;
        if (!double.TryParse(parts[4], NumberStyles.Float, inv, out var gpuLoad)) return false;
        if (!double.TryParse(parts[5], NumberStyles.Float, inv, out var vcore)) return false;
        if (!double.TryParse(parts[6], NumberStyles.Float, inv, out var rail12)) return false;
        if (!double.TryParse(parts[7], NumberStyles.Float, inv, out var rail5)) return false;
        if (!double.TryParse(parts[8], NumberStyles.Float, inv, out var rail33)) return false;
        if (!int.TryParse(parts[9], NumberStyles.Integer, inv, out var cpuFan)) return false;
        if (!int.TryParse(parts[10], NumberStyles.Integer, inv, out var gpuFan)) return false;
        if (!double.TryParse(parts[11], NumberStyles.Float, inv, out var memUsed)) return false;
        if (!double.TryParse(parts[12], NumberStyles.Float, inv, out var memTotal)) return false;
        if (!double.TryParse(parts[13], NumberStyles.Float, inv, out var memPct)) return false;
        if (!long.TryParse(parts[14], NumberStyles.Integer, inv, out var bitFlips)) return false;

        var activeStress = parts.Length > 15 ? parts[15] : "None";

        snapshot = new TelemetrySnapshot(
            ts, cpuTemp, gpuTemp, cpuLoad, gpuLoad,
            vcore, rail12, rail5, rail33,
            cpuFan, gpuFan, memUsed, memTotal, memPct,
            bitFlips, activeStress);
        return true;
    }

    private static string SanitizeCsv(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "None";
        return value.Replace(',', ';').Replace('\r', ' ').Replace('\n', ' ');
    }
}
