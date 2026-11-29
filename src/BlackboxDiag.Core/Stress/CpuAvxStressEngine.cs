using System.Diagnostics;
using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.Stress;

/// <summary>
/// FR-03(1): CPU AVX/SIMD Floating-Point Stress Worker.
/// Saturates floating-point FMA/AVX2 pipelines across all logical processors.
/// </summary>
public sealed class CpuAvxStressEngine : IStressTestEngine
{
    private readonly int _workerCount;
    private CancellationTokenSource? _cts;
    private Task[] _workers = Array.Empty<Task>();
    private readonly Stopwatch _stopwatch = new();
    private long _totalFlops;
    private volatile bool _isRunning;

    public StressModuleType ModuleType => StressModuleType.CpuAvxSimd;
    public string DisplayName => "CPU AVX/SIMD";
    public string TechnicalDescription => Avx2.IsSupported && Fma.IsSupported
        ? $"AVX2 + FMA 256-bit Floating-Point ({_workerCount} threads)"
        : $"SIMD Vector<{Vector<double>.Count}x64-bit> Floating-Point ({_workerCount} threads)";
    public bool IsRunning => _isRunning;
    public long ErrorCount => 0;

    public CpuAvxStressEngine(int? workerCount = null)
    {
        _workerCount = Math.Max(1, workerCount ?? Environment.ProcessorCount);
    }

    public void Start()
    {
        if (_isRunning) return;

        Interlocked.Exchange(ref _totalFlops, 0);
        _cts = new CancellationTokenSource();
        _stopwatch.Restart();
        _isRunning = true;

        var token = _cts.Token;
        _workers = new Task[_workerCount];
        for (int i = 0; i < _workerCount; i++)
        {
            int threadIndex = i;
            _workers[i] = Task.Factory.StartNew(
                () => RunWorker(threadIndex, token),
                token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
    }

    public async Task StopAsync()
    {
        if (!_isRunning) return;
        _isRunning = false;
        _stopwatch.Stop();

        if (_cts is not null)
        {
            await _cts.CancelAsync();
            try
            {
                await Task.WhenAll(_workers).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected cancellation
            }
            finally
            {
                _cts.Dispose();
                _cts = null;
                _workers = Array.Empty<Task>();
            }
        }
    }

    public StressEngineMetrics GetMetrics()
    {
        var elapsed = _stopwatch.Elapsed;
        double seconds = Math.Max(0.1, elapsed.TotalSeconds);
        double gflops = Interlocked.Read(ref _totalFlops) / (seconds * 1_000_000_000.0);

        return new StressEngineMetrics(
            ModuleType,
            _isRunning,
            elapsed,
            _isRunning ? Math.Round(gflops, 2) : 0,
            "GFLOPS",
            0,
            _isRunning ? $"Running on {_workerCount} logical cores" : "Standby");
    }

    private void RunWorker(int seed, CancellationToken token)
    {
        if (Avx2.IsSupported && Fma.IsSupported)
        {
            RunAvx2FmaLoop(seed, token);
        }
        else
        {
            RunPortableSimdLoop(seed, token);
        }
    }

    private void RunAvx2FmaLoop(int seed, CancellationToken token)
    {
        var a = Vector256.Create(1.000001 + seed * 0.0001, 1.000002, 1.000003, 1.000004);
        var b = Vector256.Create(0.999999, 0.999998, 0.999997, 0.999996);
        var c = Vector256.Create(0.5, 0.25, 0.75, 0.125);
        var acc1 = a;
        var acc2 = b;
        var acc3 = c;
        var acc4 = Vector256.Create(1.1, 1.2, 1.3, 1.4);

        const int innerIterations = 50_000;
        // 4 FMA ops * 2 FLOPs (mul+add) * 4 doubles per Vector256 = 32 FLOPs per loop step
        const long flopsPerBatch = innerIterations * 32L;

        while (!token.IsCancellationRequested)
        {
            for (int i = 0; i < innerIterations; i++)
            {
                acc1 = Fma.MultiplyAdd(acc1, b, c);
                acc2 = Fma.MultiplyAdd(acc2, a, c);
                acc3 = Fma.MultiplyAdd(acc3, b, a);
                acc4 = Fma.MultiplyAdd(acc4, c, b);
            }

            // Prevent NaN/Infinity runaway while keeping compiler from eliminating loop
            if (double.IsNaN(acc1.GetElement(0)) || Math.Abs(acc1.GetElement(0)) > 1e100)
            {
                acc1 = a;
                acc2 = b;
                acc3 = c;
                acc4 = a;
            }

            Interlocked.Add(ref _totalFlops, flopsPerBatch);
        }

        GC.KeepAlive(acc1);
        GC.KeepAlive(acc2);
        GC.KeepAlive(acc3);
        GC.KeepAlive(acc4);
    }

    private void RunPortableSimdLoop(int seed, CancellationToken token)
    {
        var a = new Vector<double>(1.000001 + seed * 0.0001);
        var b = new Vector<double>(0.999999);
        var c = new Vector<double>(0.25);
        var acc1 = a;
        var acc2 = b;

        const int innerIterations = 50_000;
        long flopsPerBatch = innerIterations * 4L * Vector<double>.Count;

        while (!token.IsCancellationRequested)
        {
            for (int i = 0; i < innerIterations; i++)
            {
                acc1 = acc1 * b + c;
                acc2 = acc2 * a + c;
            }

            if (double.IsNaN(acc1[0]) || Math.Abs(acc1[0]) > 1e100)
            {
                acc1 = a;
                acc2 = b;
            }

            Interlocked.Add(ref _totalFlops, flopsPerBatch);
        }

        GC.KeepAlive(acc1);
        GC.KeepAlive(acc2);
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}
