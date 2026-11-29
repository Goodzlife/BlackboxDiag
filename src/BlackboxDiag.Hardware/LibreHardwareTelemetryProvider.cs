using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;
using LibreHardwareMonitor.Hardware;

namespace BlackboxDiag.Hardware;

/// <summary>
/// FR-01: Ring-0 Low-Level Hardware Telemetry Provider powered by LibreHardwareMonitorLib.
/// Reads CPU/GPU Temp, Load %, Voltages (VCore, +12V, +5V, +3.3V), Fan RPM, and Memory Usage
/// on a 1,000 ms cadence with minimal allocations to stay below &lt;1% CPU and &lt;80MB RAM NFR.
/// </summary>
public sealed class LibreHardwareTelemetryProvider : ITelemetryProvider
{
    private readonly UpdateVisitor _visitor = new();
    private Computer? _computer;
    private bool _initialized;
    private bool _disposed;

    public string ProviderName => "LibreHardwareMonitor (Ring-0)";
    public bool IsRing0HardwareAccess => _initialized;

    public void Initialize()
    {
        if (_initialized) return;

        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsControllerEnabled = true,
            IsStorageEnabled = false,
            IsNetworkEnabled = false,
            IsPsuEnabled = true
        };

        _computer.Open();
        _computer.Accept(_visitor);
        _initialized = true;
    }

    public TelemetrySnapshot CaptureSnapshot(long ramBitFlipErrors = 0, string activeStressModules = "None")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized || _computer is null)
            Initialize();

        _computer!.Accept(_visitor);

        double cpuTemp = 0;
        double gpuTemp = 0;
        double cpuLoad = 0;
        double gpuLoad = 0;
        double vcore = 0;
        double rail12v = 0;
        double rail5v = 0;
        double rail33v = 0;
        int cpuFanRpm = 0;
        int gpuFanRpm = 0;
        double memUsedGb = 0;
        double memAvailGb = 0;
        double memLoadPct = 0;

        foreach (var hardware in _computer.Hardware)
        {
            ExtractFromHardware(
                hardware,
                ref cpuTemp, ref gpuTemp,
                ref cpuLoad, ref gpuLoad,
                ref vcore, ref rail12v, ref rail5v, ref rail33v,
                ref cpuFanRpm, ref gpuFanRpm,
                ref memUsedGb, ref memAvailGb, ref memLoadPct);

            foreach (var sub in hardware.SubHardware)
            {
                ExtractFromHardware(
                    sub,
                    ref cpuTemp, ref gpuTemp,
                    ref cpuLoad, ref gpuLoad,
                    ref vcore, ref rail12v, ref rail5v, ref rail33v,
                    ref cpuFanRpm, ref gpuFanRpm,
                    ref memUsedGb, ref memAvailGb, ref memLoadPct);
            }
        }

        double memTotalGb = memUsedGb + memAvailGb;
        if (memTotalGb > 0 && memLoadPct <= 0)
        {
            memLoadPct = (memUsedGb / memTotalGb) * 100.0;
        }

        return new TelemetrySnapshot(
            DateTimeOffset.UtcNow,
            Math.Round(cpuTemp, 1),
            Math.Round(gpuTemp, 1),
            Math.Round(cpuLoad, 1),
            Math.Round(gpuLoad, 1),
            Math.Round(vcore, 3),
            Math.Round(rail12v, 3),
            Math.Round(rail5v, 3),
            Math.Round(rail33v, 3),
            cpuFanRpm,
            gpuFanRpm,
            Math.Round(memUsedGb, 2),
            Math.Round(memTotalGb, 2),
            Math.Round(memLoadPct, 1),
            ramBitFlipErrors,
            activeStressModules);
    }

    private static void ExtractFromHardware(
        IHardware hw,
        ref double cpuTemp, ref double gpuTemp,
        ref double cpuLoad, ref double gpuLoad,
        ref double vcore, ref double rail12v, ref double rail5v, ref double rail33v,
        ref int cpuFanRpm, ref int gpuFanRpm,
        ref double memUsedGb, ref double memAvailGb, ref double memLoadPct)
    {
        foreach (var sensor in hw.Sensors)
        {
            if (sensor.Value is null) continue;
            float val = sensor.Value.Value;
            string name = sensor.Name ?? string.Empty;

            switch (hw.HardwareType)
            {
                case HardwareType.Cpu:
                    if (sensor.SensorType == SensorType.Temperature)
                    {
                        if (name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Tdie", StringComparison.OrdinalIgnoreCase))
                        {
                            cpuTemp = val;
                        }
                        else if (cpuTemp <= 0)
                        {
                            cpuTemp = Math.Max(cpuTemp, val);
                        }
                    }
                    else if (sensor.SensorType == SensorType.Load &&
                             name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                    {
                        cpuLoad = val;
                    }
                    else if (sensor.SensorType == SensorType.Voltage &&
                             (name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
                              name.Contains("VID", StringComparison.OrdinalIgnoreCase)) &&
                             val is > 0.3f and < 2.2f)
                    {
                        if (vcore <= 0) vcore = val;
                    }
                    break;

                case HardwareType.GpuNvidia:
                case HardwareType.GpuAmd:
                case HardwareType.GpuIntel:
                    if (sensor.SensorType == SensorType.Temperature)
                    {
                        if (name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) || gpuTemp <= 0)
                            gpuTemp = val;
                    }
                    else if (sensor.SensorType == SensorType.Load &&
                             name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase))
                    {
                        gpuLoad = val;
                    }
                    else if (sensor.SensorType == SensorType.Fan && val > gpuFanRpm)
                    {
                        gpuFanRpm = (int)Math.Round(val);
                    }
                    break;

                case HardwareType.Motherboard:
                case HardwareType.SuperIO:
                case HardwareType.Cooler:
                case HardwareType.Psu:
                    if (sensor.SensorType == SensorType.Voltage)
                    {
                        if ((name.Contains("VCore", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("CPU Core", StringComparison.OrdinalIgnoreCase)) &&
                            val is > 0.4f and < 2.0f)
                        {
                            vcore = val;
                        }
                        else if ((name.Contains("+12V", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("12V", StringComparison.OrdinalIgnoreCase)) &&
                                 val is > 9.0f and < 14.0f)
                        {
                            rail12v = val;
                        }
                        else if ((name.Contains("+5V", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("5V", StringComparison.OrdinalIgnoreCase)) &&
                                 val is > 4.0f and < 6.0f)
                        {
                            rail5v = val;
                        }
                        else if ((name.Contains("+3.3V", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("3.3V", StringComparison.OrdinalIgnoreCase) ||
                                  name.Contains("3VCC", StringComparison.OrdinalIgnoreCase)) &&
                                 val is > 2.5f and < 4.0f)
                        {
                            rail33v = val;
                        }
                    }
                    else if (sensor.SensorType == SensorType.Fan && val > 0)
                    {
                        if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase) || cpuFanRpm == 0)
                        {
                            cpuFanRpm = (int)Math.Round(val);
                        }
                    }
                    break;

                case HardwareType.Memory:
                    if (sensor.SensorType == SensorType.Data)
                    {
                        if (name.Equals("Memory Used", StringComparison.OrdinalIgnoreCase))
                            memUsedGb = val;
                        else if (name.Equals("Memory Available", StringComparison.OrdinalIgnoreCase))
                            memAvailGb = val;
                    }
                    else if (sensor.SensorType == SensorType.Load &&
                             name.Equals("Memory", StringComparison.OrdinalIgnoreCase))
                    {
                        memLoadPct = val;
                    }
                    break;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _computer?.Close();
        _computer = null;
        _initialized = false;
    }

    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var subHardware in hardware.SubHardware)
            {
                subHardware.Accept(this);
            }
        }

        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}
