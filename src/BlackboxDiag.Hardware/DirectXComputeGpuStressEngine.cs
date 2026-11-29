using System.Diagnostics;
using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace BlackboxDiag.Hardware;

/// <summary>
/// FR-03(3): GPU DirectX 11 Compute Shader Stress Engine.
/// Dynamically compiles an intensive HLSL cs_5_0 shader via Vortice.D3DCompiler and continuously
/// dispatches compute threadgroups on the hardware GPU using Vortice.Direct3D11.
/// </summary>
public sealed class DirectXComputeGpuStressEngine : IStressTestEngine
{
    private const string ComputeShaderHlsl = @"
RWStructuredBuffer<float4> OutputBuffer : register(u0);

[numthreads(256, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    float4 v = float4(
        (float)(id.x & 255) * 0.00390625f + 0.1234f,
        0.5678f,
        0.9101f,
        1.1213f);
    float4 c = float4(1.00013f, 0.99987f, 1.00029f, 0.99971f);

    [loop]
    for (uint i = 0; i < 512; ++i)
    {
        v = mad(v, c, float4(0.001f, -0.001f, 0.002f, -0.002f));
        v = sin(v) * cos(v) + v * 0.5f;
    }

    OutputBuffer[id.x] = v;
}
";

    private const int ThreadGroupsX = 1024;
    private const int ThreadsPerGroup = 256;
    private const int ElementCount = ThreadGroupsX * ThreadsPerGroup; // 262,144 float4 elements (4 MB)

    private CancellationTokenSource? _cts;
    private Task? _worker;
    private readonly Stopwatch _stopwatch = new();
    private long _dispatchCount;
    private long _gpuErrors;
    private volatile bool _isRunning;
    private string _statusMessage = "Standby";

    public StressModuleType ModuleType => StressModuleType.GpuDirectXCompute;
    public string DisplayName => "GPU DirectX Compute";
    public string TechnicalDescription => "DirectX 11 HLSL Compute Shaders (cs_5_0, 262K threads/dispatch)";
    public bool IsRunning => _isRunning;
    public long ErrorCount => Interlocked.Read(ref _gpuErrors);

    public void Start()
    {
        if (_isRunning) return;

        Interlocked.Exchange(ref _dispatchCount, 0);
        Interlocked.Exchange(ref _gpuErrors, 0);
        _statusMessage = "Initializing Direct3D 11 device...";

        _cts = new CancellationTokenSource();
        _stopwatch.Restart();
        _isRunning = true;

        var token = _cts.Token;
        _worker = Task.Factory.StartNew(
            () => RunComputeLoop(token),
            token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    public async Task StopAsync()
    {
        if (!_isRunning) return;
        _isRunning = false;
        _stopwatch.Stop();

        if (_cts is not null)
        {
            await _cts.CancelAsync();
            if (_worker is not null)
            {
                try
                {
                    await _worker.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected
                }
            }

            _cts.Dispose();
            _cts = null;
            _worker = null;
        }

        _statusMessage = "Standby";
    }

    public StressEngineMetrics GetMetrics()
    {
        var elapsed = _stopwatch.Elapsed;
        double seconds = Math.Max(0.1, elapsed.TotalSeconds);
        double dispatchesPerSec = Interlocked.Read(ref _dispatchCount) / seconds;

        return new StressEngineMetrics(
            ModuleType,
            _isRunning,
            elapsed,
            _isRunning ? Math.Round(dispatchesPerSec, 1) : 0,
            "disp/s",
            ErrorCount,
            _statusMessage);
    }

    private void RunComputeLoop(CancellationToken token)
    {
        try
        {
            FeatureLevel[] levels =
            [
                FeatureLevel.Level_11_1,
                FeatureLevel.Level_11_0
            ];

            var createResult = D3D11.D3D11CreateDevice(
                adapter: null,
                driverType: DriverType.Hardware,
                flags: DeviceCreationFlags.None,
                featureLevels: levels,
                out ID3D11Device? device,
                out ID3D11DeviceContext? context);

            if (createResult.Failure || device is null || context is null)
            {
                _statusMessage = $"Direct3D 11 hardware unavailable (HRESULT 0x{createResult.Code:X8})";
                Interlocked.Increment(ref _gpuErrors);
                _isRunning = false;
                return;
            }

            using (device)
            using (context)
            {
                var compileResult = Compiler.Compile(
                    ComputeShaderHlsl,
                    entryPoint: "CSMain",
                    sourceName: "GpuStressCompute.hlsl",
                    profile: "cs_5_0",
                    out Blob shaderBlob,
                    out Blob errorBlob);

                using (shaderBlob)
                using (errorBlob)
                {
                    if (compileResult.Failure || shaderBlob is null)
                    {
                        _statusMessage = "HLSL cs_5_0 shader compilation failed";
                        Interlocked.Increment(ref _gpuErrors);
                        _isRunning = false;
                        return;
                    }

                    using var computeShader = device.CreateComputeShader(shaderBlob.AsBytes());
                    var bufferDesc = new BufferDescription
                    {
                        ByteWidth = (uint)(ElementCount * 16), // sizeof(float4) = 16
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.UnorderedAccess,
                        MiscFlags = ResourceOptionFlags.BufferStructured,
                        StructureByteStride = 16
                    };

                    using var gpuBuffer = device.CreateBuffer(bufferDesc);
                    var uavDesc = new UnorderedAccessViewDescription
                    {
                        ViewDimension = UnorderedAccessViewDimension.Buffer,
                        Format = Vortice.DXGI.Format.Unknown,
                        Buffer = new BufferUnorderedAccessView
                        {
                            FirstElement = 0,
                            NumElements = ElementCount
                        }
                    };

                    using var uav = device.CreateUnorderedAccessView(gpuBuffer, uavDesc);

                    context.CSSetShader(computeShader);
                    context.CSSetUnorderedAccessView(0, uav);

                    _statusMessage = $"DirectX 11 Compute active ({device.FeatureLevel})";

                    while (!token.IsCancellationRequested)
                    {
                        context.Dispatch(ThreadGroupsX, 1, 1);
                        context.Flush();
                        Interlocked.Increment(ref _dispatchCount);

                        // Check if GPU suffered TDR / Device Removal during stress
                        if (device.DeviceRemovedReason.Failure)
                        {
                            _statusMessage = $"GPU TDR / Device Removed (0x{device.DeviceRemovedReason.Code:X8})";
                            Interlocked.Increment(ref _gpuErrors);
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _statusMessage = $"GPU Compute fault: {ex.Message}";
            Interlocked.Increment(ref _gpuErrors);
        }
        finally
        {
            _isRunning = false;
        }
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}
