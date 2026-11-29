using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Hardware;

/// <summary>
/// Safe fallback telemetry provider when Ring-0 driver access is unavailable
/// (e.g., running inside a VM or un-elevated developer workstation).
/// Reacts realistically to active Stress Test modules so operators can validate the full pipeline.
/// </summary>
public sealed class SimulatedTelemetryProvider : ITelemetryProvider
{
    private double _cpuTemp = 44.0;
    private double _gpuTemp = 41.0;
    private readonly Random _rng = new();

    public string ProviderName => "Simulated Telemetry (Fallback)";
    public bool IsRing0HardwareAccess => false;

    public void Initialize() { }

    public TelemetrySnapshot CaptureSnapshot(long ramBitFlipErrors = 0, string activeStressModules = "None")
    {
        bool cpuStress = activeStressModules.Contains("CPU", StringComparison.OrdinalIgnoreCase);
        bool gpuStress = activeStressModules.Contains("GPU", StringComparison.OrdinalIgnoreCase);
        bool ramStress = activeStressModules.Contains("RAM", StringComparison.OrdinalIgnoreCase);

        double targetCpuTemp = cpuStress ? 83.5 : 44.5;
        double targetGpuTemp = gpuStress ? 79.0 : 41.0;

        _cpuTemp += (targetCpuTemp - _cpuTemp) * 0.22 + (_rng.NextDouble() - 0.5) * 1.2;
        _gpuTemp += (targetGpuTemp - _gpuTemp) * 0.20 + (_rng.NextDouble() - 0.5) * 1.0;

        double cpuLoad = cpuStress ? 97.5 + _rng.NextDouble() * 2.4 : 8.0 + _rng.NextDouble() * 9.0;
        double gpuLoad = gpuStress ? 96.0 + _rng.NextDouble() * 3.8 : 4.0 + _rng.NextDouble() * 7.0;

        double vcore = cpuStress ? 1.325 + (_rng.NextDouble() - 0.5) * 0.018 : 0.945 + (_rng.NextDouble() - 0.5) * 0.02;
        double loadFactor = (cpuStress ? 0.14 : 0) + (gpuStress ? 0.18 : 0);
        double rail12v = 12.06 - loadFactor + (_rng.NextDouble() - 0.5) * 0.03;
        double rail5v = 5.02 - loadFactor * 0.05 + (_rng.NextDouble() - 0.5) * 0.015;
        double rail33v = 3.31 - loadFactor * 0.03 + (_rng.NextDouble() - 0.5) * 0.01;

        int cpuFan = (int)Math.Round(950 + Math.Max(0, _cpuTemp - 40) * 32 + _rng.Next(-25, 26));
        int gpuFan = (int)Math.Round(gpuStress ? 2150 + _rng.Next(-40, 41) : 1050 + _rng.Next(-20, 21));

        const double memTotal = 32.0;
        double memUsed = (ramStress ? 18.6 : 9.4) + (_rng.NextDouble() - 0.5) * 0.3;
        double memPct = (memUsed / memTotal) * 100.0;

        return new TelemetrySnapshot(
            DateTimeOffset.UtcNow,
            Math.Round(_cpuTemp, 1),
            Math.Round(_gpuTemp, 1),
            Math.Round(Math.Clamp(cpuLoad, 0, 100), 1),
            Math.Round(Math.Clamp(gpuLoad, 0, 100), 1),
            Math.Round(vcore, 3),
            Math.Round(rail12v, 3),
            Math.Round(rail5v, 3),
            Math.Round(rail33v, 3),
            cpuFan,
            gpuFan,
            Math.Round(memUsed, 2),
            memTotal,
            Math.Round(memPct, 1),
            ramBitFlipErrors,
            activeStressModules);
    }

    public void Dispose() { }
}
