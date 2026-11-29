using Microsoft.Win32;

namespace BlackboxDiag.Core.Utilities;

public sealed record CrashControlStatus(
    bool IsSupportedOnOs,
    int? CrashDumpEnabled,
    int? AutoReboot,
    string? MinidumpDir,
    bool IsFullyCompliant)
{
    public string CrashDumpModeLabel => CrashDumpEnabled switch
    {
        3 => "Small Memory Dump (Minidump 256 KB) ✓",
        2 => "Kernel Memory Dump",
        1 => "Complete Memory Dump",
        7 => "Automatic Memory Dump",
        0 => "Disabled",
        _ => "Unknown"
    };

    public string AutoRebootLabel => AutoReboot switch
    {
        0 => "Disabled (Commit-Safe) ✓",
        1 => "Enabled (Auto-reboot on BSOD)",
        _ => "Unknown"
    };
}

/// <summary>
/// NFR Installer &amp; Runtime Helper for Windows CrashControl Registry keys.
/// Verifies and configures Small Memory Dump (CrashDumpEnabled = 3) and disables automatic reboot (AutoReboot = 0).
/// </summary>
public static class CrashControlRegistryHelper
{
    private const string CrashControlKeyPath = @"SYSTEM\CurrentControlSet\Control\CrashControl";

    public static CrashControlStatus ReadStatus()
    {
        if (!OperatingSystem.IsWindows())
            return new CrashControlStatus(false, null, null, null, false);

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(CrashControlKeyPath, writable: false);
            if (key is null)
                return new CrashControlStatus(true, null, null, null, false);

            int? dumpEnabled = key.GetValue("CrashDumpEnabled") is int d ? d : null;
            int? autoReboot = key.GetValue("AutoReboot") is int r ? r : null;
            string? dumpDir = key.GetValue("MinidumpDir")?.ToString();

            bool compliant = dumpEnabled == 3 && autoReboot == 0;
            return new CrashControlStatus(true, dumpEnabled, autoReboot, dumpDir, compliant);
        }
        catch
        {
            return new CrashControlStatus(true, null, null, null, false);
        }
    }

    public static bool ApplyMinidumpSafeDefaults(out string message)
    {
        if (!OperatingSystem.IsWindows())
        {
            message = "Registry configuration is only supported on Windows 10/11.";
            return false;
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(CrashControlKeyPath, writable: true);
            if (key is null)
            {
                message = "Unable to open HKLM\\SYSTEM\\CurrentControlSet\\Control\\CrashControl.";
                return false;
            }

            key.SetValue("CrashDumpEnabled", 3, RegistryValueKind.DWord);
            key.SetValue("AutoReboot", 0, RegistryValueKind.DWord);
            key.SetValue("MinidumpDir", @"%SystemRoot%\Minidump", RegistryValueKind.ExpandString);
            key.SetValue("LogEvent", 1, RegistryValueKind.DWord);
            key.SetValue("Overwrite", 1, RegistryValueKind.DWord);

            message = "ตั้งค่า CrashControl เรียบร้อยแล้ว (Small Memory Dump + ปิดรีบูตอัตโนมัติ)";
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            message = "ต้องรันโปรแกรมด้วยสิทธิ์ Administrator เพื่อแก้ไข Registry CrashControl";
            return false;
        }
        catch (Exception ex)
        {
            message = $"ไม่สามารถบันทึก Registry ได้: {ex.Message}";
            return false;
        }
    }
}
