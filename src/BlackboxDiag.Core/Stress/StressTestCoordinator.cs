using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.Stress;

/// <summary>
/// Coordinates independent stress modules (CPU, RAM, GPU, Storage) with safe lifecycle management.
/// </summary>
public sealed class StressTestCoordinator : IDisposable
{
    private readonly Dictionary<StressModuleType, IStressTestEngine> _engines = new();

    public StressTestCoordinator(IEnumerable<IStressTestEngine> engines)
    {
        foreach (var engine in engines)
        {
            _engines[engine.ModuleType] = engine;
        }
    }

    public IReadOnlyCollection<IStressTestEngine> Engines => _engines.Values;

    public bool IsAnyRunning => _engines.Values.Any(e => e.IsRunning);

    public long TotalRamBitFlipErrors =>
        _engines.TryGetValue(StressModuleType.RamBitFlip, out var ram) ? ram.ErrorCount : 0;

    public string GetActiveModulesSummary()
    {
        var active = _engines.Values
            .Where(e => e.IsRunning)
            .Select(e => e.ModuleType switch
            {
                StressModuleType.CpuAvxSimd => "CPU",
                StressModuleType.RamBitFlip => "RAM",
                StressModuleType.GpuDirectXCompute => "GPU",
                StressModuleType.StorageIoBurst => "STORAGE",
                _ => e.ModuleType.ToString()
            })
            .ToArray();

        return active.Length == 0 ? "None" : string.Join('+', active);
    }

    public bool IsModuleRunning(StressModuleType module) =>
        _engines.TryGetValue(module, out var engine) && engine.IsRunning;

    public void StartModule(StressModuleType module)
    {
        if (_engines.TryGetValue(module, out var engine))
        {
            engine.Start();
        }
    }

    public async Task StopModuleAsync(StressModuleType module)
    {
        if (_engines.TryGetValue(module, out var engine))
        {
            await engine.StopAsync().ConfigureAwait(false);
        }
    }

    public async Task ToggleModuleAsync(StressModuleType module)
    {
        if (!_engines.TryGetValue(module, out var engine))
            return;

        if (engine.IsRunning)
            await engine.StopAsync().ConfigureAwait(false);
        else
            engine.Start();
    }

    public void StartAll()
    {
        foreach (var engine in _engines.Values)
        {
            engine.Start();
        }
    }

    public async Task StopAllAsync()
    {
        var tasks = _engines.Values.Select(e => e.StopAsync());
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public StressEngineMetrics? GetMetrics(StressModuleType module) =>
        _engines.TryGetValue(module, out var engine) ? engine.GetMetrics() : null;

    public void Dispose()
    {
        foreach (var engine in _engines.Values)
        {
            engine.Dispose();
        }
    }
}
