using System.Diagnostics;
using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.Stress;

/// <summary>
/// FR-03(2): RAM Buffer Pattern Inversion &amp; Bit-Flip Verification Engine.
/// Allocates test blocks and runs alternating bit-inversion patterns (0xAA/0x55, 0xFF/0x00,
/// and address-XOR walking inversions) to detect silent bit-flips and XMP/EXPO instability.
/// </summary>
public sealed class RamBitFlipStressEngine : IStressTestEngine
{
    private readonly int _bufferSizeMb;
    private readonly int _workerCount;
    private CancellationTokenSource? _cts;
    private Task[] _workers = Array.Empty<Task>();
    private readonly Stopwatch _stopwatch = new();
    private long _bytesVerified;
    private long _completedPasses;
    private long _bitFlipErrors;
    private volatile bool _isRunning;

    public StressModuleType ModuleType => StressModuleType.RamBitFlip;
    public string DisplayName => "RAM Bit-Flip Verify";
    public string TechnicalDescription => $"Pattern Inversion & Bit-Flip Verification ({_bufferSizeMb} MB, {_workerCount} workers)";
    public bool IsRunning => _isRunning;
    public long ErrorCount => Interlocked.Read(ref _bitFlipErrors);
    public long CompletedPasses => Interlocked.Read(ref _completedPasses);

    public RamBitFlipStressEngine(int bufferSizeMb = 512, int? workerCount = null)
    {
        _bufferSizeMb = Math.Clamp(bufferSizeMb, 16, 4096);
        _workerCount = Math.Clamp(workerCount ?? Math.Min(4, Environment.ProcessorCount), 1, 8);
    }

    public void Start()
    {
        if (_isRunning) return;

        Interlocked.Exchange(ref _bytesVerified, 0);
        Interlocked.Exchange(ref _completedPasses, 0);
        Interlocked.Exchange(ref _bitFlipErrors, 0);

        _cts = new CancellationTokenSource();
        _stopwatch.Restart();
        _isRunning = true;

        int perWorkerMb = Math.Max(4, _bufferSizeMb / _workerCount);
        var token = _cts.Token;
        _workers = new Task[_workerCount];

        for (int i = 0; i < _workerCount; i++)
        {
            int workerId = i;
            _workers[i] = Task.Factory.StartNew(
                () => RunPatternInversionWorker(workerId, perWorkerMb, token),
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
        double gbPerSec = Interlocked.Read(ref _bytesVerified) / (seconds * 1024.0 * 1024.0 * 1024.0);
        long errors = ErrorCount;
        long passes = CompletedPasses;

        var status = _isRunning
            ? (errors > 0 ? $"BIT-FLIP DETECTED ({errors} errors, {passes} passes)" : $"Verified {passes} passes • 0 bit errors")
            : (errors > 0 ? $"Completed with {errors} bit-flip errors" : "Standby");

        return new StressEngineMetrics(
            ModuleType,
            _isRunning,
            elapsed,
            _isRunning ? Math.Round(gbPerSec, 2) : 0,
            "GB/s",
            errors,
            status);
    }

    /// <summary>
    /// Runs a single deterministic pattern-inversion verification cycle on a provided buffer.
    /// Exposed internally for unit testing bit-flip detection.
    /// </summary>
    public static long RunSingleInversionPass(ulong[] buffer, ulong basePattern, CancellationToken token)
    {
        long errors = 0;
        ulong invertedPattern = ~basePattern;

        // Phase 1: Write base pattern
        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = basePattern;
        }

        if (token.IsCancellationRequested) return errors;

        // Phase 2: Verify base pattern and invert in place
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != basePattern)
                errors++;

            buffer[i] = invertedPattern;
        }

        if (token.IsCancellationRequested) return errors;

        // Phase 3: Verify inverted pattern
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != invertedPattern)
                errors++;
        }

        return errors;
    }

    private void RunPatternInversionWorker(int workerId, int sizeMb, CancellationToken token)
    {
        int elementCount = (sizeMb * 1024 * 1024) / sizeof(ulong);
        var buffer = new ulong[elementCount];
        long passBytes = (long)elementCount * sizeof(ulong) * 3L; // 3 full passes per cycle

        ulong[] patterns =
        [
            0xAAAAAAAAAAAAAAAAUL,
            0xFFFFFFFFFFFFFFFFUL,
            0x0F0F0F0F0F0F0F0FUL,
            0xA5A55A5AF0F00F0FUL ^ ((ulong)(workerId + 1) << 32)
        ];

        int patternIdx = 0;
        while (!token.IsCancellationRequested)
        {
            ulong pattern = patterns[patternIdx++ % patterns.Length];
            long errors = RunSingleInversionPass(buffer, pattern, token);

            if (errors > 0)
            {
                Interlocked.Add(ref _bitFlipErrors, errors);
            }

            Interlocked.Add(ref _bytesVerified, passBytes);
            Interlocked.Increment(ref _completedPasses);

            // Address-XOR walking bit test
            if (token.IsCancellationRequested) break;
            long walkingErrors = RunAddressXorPass(buffer, token);
            if (walkingErrors > 0)
            {
                Interlocked.Add(ref _bitFlipErrors, walkingErrors);
            }
            Interlocked.Add(ref _bytesVerified, passBytes);
        }
    }

    private static long RunAddressXorPass(ulong[] buffer, CancellationToken token)
    {
        const ulong salt = 0x9E3779B97F4A7C15UL;
        long errors = 0;

        for (int i = 0; i < buffer.Length; i++)
        {
            buffer[i] = ((ulong)i * salt) ^ 0x55AA55AA55AA55AAUL;
        }

        if (token.IsCancellationRequested) return errors;

        for (int i = 0; i < buffer.Length; i++)
        {
            ulong expected = ((ulong)i * salt) ^ 0x55AA55AA55AA55AAUL;
            if (buffer[i] != expected)
                errors++;
            buffer[i] = ~expected;
        }

        if (token.IsCancellationRequested) return errors;

        for (int i = 0; i < buffer.Length; i++)
        {
            ulong expected = ~(((ulong)i * salt) ^ 0x55AA55AA55AA55AAUL);
            if (buffer[i] != expected)
                errors++;
        }

        return errors;
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}
