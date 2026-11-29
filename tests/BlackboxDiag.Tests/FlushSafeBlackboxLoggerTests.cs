using BlackboxDiag.Core.Blackbox;
using BlackboxDiag.Core.Models;
using Xunit;

namespace BlackboxDiag.Tests;

public sealed class FlushSafeBlackboxLoggerTests
{
    [Fact]
    public void AppendAndFlush_WritesAndReadsBackSnapshotAccurately()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"bb_test_{Guid.NewGuid():N}");
        try
        {
            using var logger = new FlushSafeBlackboxLogger(tempDir, maxFileSizeBytes: 1024 * 1024);
            var sample = new TelemetrySnapshot(
                DateTimeOffset.UtcNow,
                CpuTempC: 72.4,
                GpuTempC: 66.8,
                CpuLoadPercent: 85.2,
                GpuLoadPercent: 60.1,
                VCoreVolts: 1.285,
                Rail12VVolts: 11.982,
                Rail5VVolts: 5.012,
                Rail33VVolts: 3.310,
                CpuFanRpm: 1650,
                GpuFanRpm: 1800,
                MemoryUsedGb: 14.25,
                MemoryTotalGb: 32.0,
                MemoryUsagePercent: 44.5,
                RamBitFlipErrors: 0,
                ActiveStressModules: "CPU+GPU");

            logger.AppendAndFlush(in sample);

            var recent = logger.ReadRecentSnapshots(10);
            Assert.Single(recent);
            Assert.Equal(72.4, recent[0].CpuTempC);
            Assert.Equal(11.982, recent[0].Rail12VVolts);
            Assert.Equal("CPU+GPU", recent[0].ActiveStressModules);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AppendAndFlush_RollsOverWhenExceedingMaxFileSize()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"bb_roll_{Guid.NewGuid():N}");
        try
        {
            // Use a small 4 KB rolling cap to verify rotation logic
            using var logger = new FlushSafeBlackboxLogger(tempDir, maxFileSizeBytes: 4096, maxArchiveFiles: 2);
            var baseTime = DateTimeOffset.UtcNow.AddMinutes(-5);

            for (int i = 0; i < 80; i++)
            {
                var snap = new TelemetrySnapshot(
                    baseTime.AddSeconds(i),
                    50 + (i % 30), 45, 50, 30,
                    1.200, 12.010, 5.000, 3.300,
                    1200, 1100, 10.0, 32.0, 31.2, 0, "CPU");
                logger.AppendAndFlush(in snap);
            }

            Assert.True(File.Exists(Path.Combine(tempDir, "telemetry_blackbox.csv")));
            Assert.True(File.Exists(Path.Combine(tempDir, "telemetry_blackbox.1.csv")));
            Assert.True(logger.CurrentFileSizeBytes <= 4096);

            var last = logger.ReadLastSnapshotBefore(null);
            Assert.NotNull(last);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
