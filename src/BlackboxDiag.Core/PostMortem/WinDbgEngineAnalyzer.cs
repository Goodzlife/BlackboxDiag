using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.PostMortem;

/// <summary>
/// FR-04: WinDbg Engine (dbgeng.dll) Minidump Analyzer.
/// Loads Windows Minidump (.dmp) files via the native WinDbg Engine COM API (DebugCreate -> IDebugClient/IDebugControl)
/// to extract BugCheck Code and Offending Driver (e.g., nvlddmkm.sys), with automatic fallback to
/// <see cref="MinidumpBinaryParser"/> when dbgeng.dll is unavailable on the host system.
/// </summary>
public sealed partial class WinDbgEngineAnalyzer : IMinidumpAnalyzer
{
    public static string DefaultMinidumpDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");

    [GeneratedRegex(@"BUGCHECK_CODE:\s*([0-9a-fA-F]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BugCheckCodeRegex();

    [GeneratedRegex(@"(?:IMAGE_NAME|MODULE_NAME|FAILURE_BUCKET_ID.*?)[:\s]+([A-Za-z0-9_\-]+\.(?:sys|dll|exe))", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DriverNameRegex();

    [GeneratedRegex(@"BugCheck\s+([0-9a-fA-F]+)\s*,\s*\{([0-9a-fA-F`]+),\s*([0-9a-fA-F`]+),\s*([0-9a-fA-F`]+),\s*([0-9a-fA-F`]+)\}", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BugCheckLineRegex();

    public MinidumpAnalysisResult? AnalyzeLatestMinidump(string? minidumpDirectory = null)
    {
        var dir = string.IsNullOrWhiteSpace(minidumpDirectory) ? DefaultMinidumpDirectory : minidumpDirectory;
        if (!Directory.Exists(dir))
            return null;

        var latestDump = new DirectoryInfo(dir)
            .GetFiles("*.dmp")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();

        return latestDump is null ? null : AnalyzeMinidumpFile(latestDump.FullName);
    }

    public MinidumpAnalysisResult? AnalyzeMinidumpFile(string filePath)
    {
        if (!File.Exists(filePath))
            return null;

        // First attempt native WinDbg Engine (dbgeng.dll) on Windows
        if (OperatingSystem.IsWindows())
        {
            var winDbgResult = TryAnalyzeWithNativeDbgEng(filePath);
            if (winDbgResult is not null)
                return winDbgResult;
        }

        // Deterministic binary parser fallback
        return MinidumpBinaryParser.ParseFile(filePath);
    }

    /// <summary>
    /// Parses standard WinDbg `!analyze -v` text output into a structured result.
    /// Also unit-testable without requiring native dbgeng.dll.
    /// </summary>
    public static MinidumpAnalysisResult ParseWinDbgAnalyzeOutput(
        string filePath,
        DateTimeOffset timestampUtc,
        string analyzeOutput)
    {
        uint bugCheckCode = 0;
        var parameters = new ulong[4];

        var bugLine = BugCheckLineRegex().Match(analyzeOutput);
        if (bugLine.Success)
        {
            uint.TryParse(bugLine.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out bugCheckCode);
            for (int i = 0; i < 4; i++)
            {
                var hex = bugLine.Groups[i + 2].Value.Replace("`", string.Empty);
                ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out parameters[i]);
            }
        }

        if (bugCheckCode == 0)
        {
            var codeMatch = BugCheckCodeRegex().Match(analyzeOutput);
            if (codeMatch.Success)
            {
                uint.TryParse(codeMatch.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, null, out bugCheckCode);
            }
        }

        string? driver = null;
        var driverMatch = DriverNameRegex().Match(analyzeOutput);
        if (driverMatch.Success)
        {
            driver = driverMatch.Groups[1].Value;
        }

        var bugName = MinidumpBinaryParser.ResolveBugCheckName(bugCheckCode);
        return new MinidumpAnalysisResult(
            filePath,
            timestampUtc,
            bugCheckCode,
            bugName,
            parameters,
            driver,
            "WinDbg SDK (dbgeng.dll)",
            analyzeOutput.Length > 1200 ? analyzeOutput[..1200] : analyzeOutput);
    }

    private static MinidumpAnalysisResult? TryAnalyzeWithNativeDbgEng(string filePath)
    {
        try
        {
            var iidDebugClient = new Guid("27fe5639-8407-4f47-8364-ee118fb08ac8");
            int hr = DebugCreate(ref iidDebugClient, out var clientObj);
            if (hr != 0 || clientObj is not IDebugClient client)
                return null;

            try
            {
                var control = (IDebugControl)client;
                var capture = new OutputCaptureCallbacks();
                client.SetOutputCallbacks(capture);

                if (client.OpenDumpFile(filePath) != 0)
                    return null;

                control.WaitForEvent(0, 15_000);
                control.Execute(0, "!analyze -v", 0);

                var output = capture.GetCapturedText();
                if (string.IsNullOrWhiteSpace(output))
                    return null;

                var info = new FileInfo(filePath);
                var parsed = ParseWinDbgAnalyzeOutput(
                    filePath,
                    new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                    output);

                if (parsed.BugCheckCode == 0 && string.IsNullOrWhiteSpace(parsed.OffendingDriver))
                    return null;

                return parsed;
            }
            finally
            {
                client.EndSession(2); // DEBUG_END_PASSIVE
                Marshal.ReleaseComObject(client);
            }
        }
        catch
        {
            // Native dbgeng.dll not present or symbol engine unavailable; fall back cleanly.
            return null;
        }
    }

    [DllImport("dbgeng.dll", PreserveSig = true)]
    private static extern int DebugCreate(ref Guid interfaceId, [MarshalAs(UnmanagedType.IUnknown)] out object interfaceObject);

    [ComImport]
    [Guid("4bf58045-d654-4c40-b0af-683090f356dc")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDebugOutputCallbacks
    {
        [PreserveSig]
        int Output(uint mask, [MarshalAs(UnmanagedType.LPStr)] string text);
    }

    [ComImport]
    [Guid("27fe5639-8407-4f47-8364-ee118fb08ac8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDebugClient
    {
        // Minimal vtable padding up to OpenDumpFile / SetOutputCallbacks / EndSession
        void _VtblGap0_17();
        [PreserveSig]
        int OpenDumpFile([MarshalAs(UnmanagedType.LPStr)] string dumpFile);
        void _VtblGap1_4();
        [PreserveSig]
        int EndSession(uint flags);
        void _VtblGap2_21();
        [PreserveSig]
        int SetOutputCallbacks(IDebugOutputCallbacks callbacks);
    }

    [ComImport]
    [Guid("5182e668-105e-416e-ad92-24ef800424ba")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDebugControl
    {
        void _VtblGap0_3();
        [PreserveSig]
        int WaitForEvent(uint flags, uint timeoutMs);
        void _VtblGap1_58();
        [PreserveSig]
        int Execute(uint outputControl, [MarshalAs(UnmanagedType.LPStr)] string command, uint flags);
    }

    private sealed class OutputCaptureCallbacks : IDebugOutputCallbacks
    {
        private readonly StringBuilder _sb = new(4096);

        public int Output(uint mask, string text)
        {
            if (!string.IsNullOrEmpty(text))
                _sb.Append(text);
            return 0;
        }

        public string GetCapturedText() => _sb.ToString();
    }
}
