using System.Text;
using System.Text.RegularExpressions;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.PostMortem;

/// <summary>
/// Pure-managed fallback parser for Windows Small Memory Dumps (.dmp) and MDMP files.
/// Parses the MDMP header, exception/bugcheck streams, and identifies suspicious third-party
/// kernel driver images (.sys) when native dbgeng.dll is unavailable or lacks symbols.
/// </summary>
public static partial class MinidumpBinaryParser
{
    private static readonly Dictionary<uint, string> KnownBugChecks = new()
    {
        [0x0000000A] = "IRQL_NOT_LESS_OR_EQUAL",
        [0x0000001A] = "MEMORY_MANAGEMENT",
        [0x0000001E] = "KMODE_EXCEPTION_NOT_HANDLED",
        [0x0000003B] = "SYSTEM_SERVICE_EXCEPTION",
        [0x00000050] = "PAGE_FAULT_IN_NONPAGED_AREA",
        [0x0000007E] = "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED",
        [0x0000009F] = "DRIVER_POWER_STATE_FAILURE",
        [0x000000D1] = "DRIVER_IRQL_NOT_LESS_OR_EQUAL",
        [0x00000101] = "CLOCK_WATCHDOG_TIMEOUT",
        [0x00000116] = "VIDEO_TDR_FAILURE",
        [0x00000119] = "VIDEO_SCHEDULER_INTERNAL_ERROR",
        [0x00000124] = "WHEA_UNCORRECTABLE_ERROR",
        [0x00000133] = "DPC_WATCHDOG_VIOLATION",
        [0x00000139] = "KERNEL_SECURITY_CHECK_FAILURE"
    };

    private static readonly HashSet<string> HighPriorityFaultDrivers = new(StringComparer.OrdinalIgnoreCase)
    {
        "nvlddmkm.sys",
        "amdkmdag.sys",
        "atikmpag.sys",
        "igdkmd64.sys",
        "igdkmdn64.sys",
        "dxgkrnl.sys",
        "dxgmms2.sys",
        "rt640x64.sys",
        "e1d68x64.sys",
        "stornvme.sys",
        "iaStorA.sys",
        "iaStorVD.sys",
        "vgk.sys",
        "EasyAntiCheat.sys",
        "BEDaisy.sys"
    };

    [GeneratedRegex(@"\b([A-Za-z0-9_\-]{3,40}\.sys)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SysDriverRegex();

    public static string ResolveBugCheckName(uint code) =>
        KnownBugChecks.TryGetValue(code, out var name) ? name : $"BUGCHECK_0x{code:X8}";

    public static MinidumpAnalysisResult? ParseFile(string filePath)
    {
        if (!File.Exists(filePath))
            return null;

        var info = new FileInfo(filePath);
        byte[] data = File.ReadAllBytes(filePath);
        if (data.Length < 32)
            return null;

        uint bugCheckCode = 0;
        var parameters = new ulong[4];

        // Check standard Windows Kernel Minidump signature: "PAGE" + "DU64" (64-bit kernel dump)
        // or User/MiniDump "MDMP"
        string sig4 = Encoding.ASCII.GetString(data, 0, 4);
        string sig8 = data.Length >= 8 ? Encoding.ASCII.GetString(data, 0, 8) : string.Empty;

        if (sig8 == "PAGEDU64" && data.Length >= 0x60)
        {
            // In 64-bit Windows Kernel Minidump (DUMP_HEADER64):
            // Offset 0x38 = BugCheckCode (uint32)
            // Offset 0x40..0x5F = BugCheckParameter1..4 (4 x uint64)
            bugCheckCode = BitConverter.ToUInt32(data, 0x38);
            parameters[0] = BitConverter.ToUInt64(data, 0x40);
            parameters[1] = BitConverter.ToUInt64(data, 0x48);
            parameters[2] = BitConverter.ToUInt64(data, 0x50);
            parameters[3] = BitConverter.ToUInt64(data, 0x58);
        }
        else if (sig4 == "MDMP" && data.Length >= 32)
        {
            // MDMP Header: NumberOfStreams at 0x08, StreamDirectoryRva at 0x0C
            uint streamCount = BitConverter.ToUInt32(data, 0x08);
            uint dirRva = BitConverter.ToUInt32(data, 0x0C);
            for (uint i = 0; i < streamCount && dirRva + (i + 1) * 12 <= data.Length; i++)
            {
                int entryOffset = (int)(dirRva + i * 12);
                uint streamType = BitConverter.ToUInt32(data, entryOffset);
                uint dataSize = BitConverter.ToUInt32(data, entryOffset + 4);
                uint dataRva = BitConverter.ToUInt32(data, entryOffset + 8);

                // StreamType 6 = ExceptionStream
                if (streamType == 6 && dataSize >= 48 && dataRva + 48 <= data.Length)
                {
                    // ThreadId (4) + __alignment (4) + ExceptionCode (4) at offset +8
                    bugCheckCode = BitConverter.ToUInt32(data, (int)dataRva + 8);
                }
            }
        }

        string? driver = ExtractMostLikelyDriver(data);
        string bugName = bugCheckCode != 0 ? ResolveBugCheckName(bugCheckCode) : "UNKNOWN_CRASH_DUMP";

        return new MinidumpAnalysisResult(
            filePath,
            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            bugCheckCode,
            bugName,
            parameters,
            driver,
            "Managed Minidump Binary Parser",
            $"Header={sig8.Trim('\0')}, BugCheck=0x{bugCheckCode:X8} ({bugName}), Driver={driver ?? "Not identified"}");
    }

    private static string? ExtractMostLikelyDriver(byte[] data)
    {
        // Scan both ASCII and UTF-16LE strings inside the minidump (typical Windows minidumps are ~256KB-2MB)
        int scanLen = Math.Min(data.Length, 4 * 1024 * 1024);
        var asciiText = Encoding.ASCII.GetString(data, 0, scanLen);
        var unicodeText = Encoding.Unicode.GetString(data, 0, scanLen);

        var candidates = new List<string>();
        CollectDrivers(asciiText, candidates);
        CollectDrivers(unicodeText, candidates);

        if (candidates.Count == 0)
            return null;

        // Prioritize known third-party GPU / storage / network / anti-cheat kernel drivers over ntoskrnl.exe
        var priorityHit = candidates.FirstOrDefault(c => HighPriorityFaultDrivers.Contains(c));
        if (priorityHit is not null)
            return priorityHit;

        // Otherwise return first non-core Windows OS driver
        return candidates.FirstOrDefault(c =>
            !c.Equals("ntoskrnl.sys", StringComparison.OrdinalIgnoreCase) &&
            !c.Equals("hal.sys", StringComparison.OrdinalIgnoreCase) &&
            !c.Equals("win32k.sys", StringComparison.OrdinalIgnoreCase)) ?? candidates[0];
    }

    private static void CollectDrivers(string text, List<string> target)
    {
        foreach (Match match in SysDriverRegex().Matches(text))
        {
            if (match.Success)
            {
                var driver = match.Groups[1].Value;
                if (!target.Contains(driver, StringComparer.OrdinalIgnoreCase))
                    target.Add(driver);
            }
        }
    }
}
