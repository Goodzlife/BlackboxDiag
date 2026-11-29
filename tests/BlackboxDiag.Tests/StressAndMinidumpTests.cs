using BlackboxDiag.Core.PostMortem;
using BlackboxDiag.Core.Stress;
using Xunit;

namespace BlackboxDiag.Tests;

public sealed class StressAndMinidumpTests
{
    [Fact]
    public void RamPatternInversion_CleanBuffer_ReportsZeroBitFlips()
    {
        var buffer = new ulong[4096];
        long errors = RamBitFlipStressEngine.RunSingleInversionPass(
            buffer,
            0xAAAAAAAAAAAAAAAAUL,
            CancellationToken.None);

        Assert.Equal(0, errors);
        Assert.All(buffer, v => Assert.Equal(0x5555555555555555UL, v));
    }

    [Fact]
    public void WinDbgAnalyzeParser_ExtractsBugCheckAndDriverName()
    {
        const string sampleOutput = """
            *******************************************************************************
            *                        Bugcheck Analysis                                    *
            *******************************************************************************
            BugCheck 116, {ffffc90123456010, fffff80577665544, ffffffffc000009a, 4}
            BUGCHECK_CODE:  116
            IMAGE_NAME:  nvlddmkm.sys
            MODULE_NAME: nvlddmkm
            """;

        var result = WinDbgEngineAnalyzer.ParseWinDbgAnalyzeOutput(
            "test.dmp",
            DateTimeOffset.UtcNow,
            sampleOutput);

        Assert.Equal(0x116u, result.BugCheckCode);
        Assert.Equal("VIDEO_TDR_FAILURE", result.BugCheckName);
        Assert.Equal("nvlddmkm.sys", result.OffendingDriver);
    }
}
