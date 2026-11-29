using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.PostMortem;

/// <summary>
/// FR-05: Correlation Engine implementing the Diagnostic Heuristics Matrix (SRS Section 3).
/// Correlates last-second Flush-Safe Blackbox telemetry with Windows Event Logs (41, 1001, 18, 19)
/// and Minidump BugCheck/Driver findings to classify hardware vs. driver root causes automatically.
/// </summary>
public sealed class CrashCorrelationEngine
{
    public const double ThermalCutoffThresholdC = 95.0;
    public const double Psu12VRailDropThresholdV = 11.40;

    private readonly IBlackboxLogger _blackboxLogger;
    private readonly IEventLogScanner _eventLogScanner;
    private readonly IMinidumpAnalyzer _minidumpAnalyzer;

    public CrashCorrelationEngine(
        IBlackboxLogger blackboxLogger,
        IEventLogScanner eventLogScanner,
        IMinidumpAnalyzer minidumpAnalyzer)
    {
        _blackboxLogger = blackboxLogger;
        _eventLogScanner = eventLogScanner;
        _minidumpAnalyzer = minidumpAnalyzer;
    }

    public DiagnosticCorrelationReport RunPostMortemCorrelation(
        TimeSpan? lookbackWindow = null,
        long liveRamBitFlipErrors = 0,
        string? minidumpDirectory = null)
    {
        var window = lookbackWindow ?? TimeSpan.FromDays(7);
        var events = _eventLogScanner.ScanCriticalEvents(window);
        var minidump = _minidumpAnalyzer.AnalyzeLatestMinidump(minidumpDirectory);

        // Anchor telemetry lookup to the most recent crash event timestamp if available
        var latestCrashTime = events.Count > 0 ? events[0].TimeCreatedUtc : minidump?.DumpTimestampUtc;
        var lastSnapshot = _blackboxLogger.ReadLastSnapshotBefore(latestCrashTime)
                           ?? _blackboxLogger.ReadLastSnapshotBefore(null);

        return Correlate(lastSnapshot, events, minidump, liveRamBitFlipErrors);
    }

    /// <summary>
    /// Pure deterministic heuristic classification function (SRS Section 3 Matrix).
    /// </summary>
    public static DiagnosticCorrelationReport Correlate(
        TelemetrySnapshot? lastSnapshot,
        IReadOnlyList<CrashEventEntry> events,
        MinidumpAnalysisResult? minidump,
        long liveRamBitFlipErrors = 0)
    {
        var now = DateTimeOffset.UtcNow;
        var evidence = new List<string>();

        bool hasEvent41 = events.Any(e => e.EventId == 41);
        bool hasEvent1001 = events.Any(e => e.EventId == 1001);
        bool hasWhea18Or19 = events.Any(e => e.EventId is 18 or 19);

        long totalBitFlips = Math.Max(liveRamBitFlipErrors, lastSnapshot?.RamBitFlipErrors ?? 0);
        bool hasThermalSpike = lastSnapshot.HasValue &&
            (lastSnapshot.Value.CpuTempC >= ThermalCutoffThresholdC ||
             lastSnapshot.Value.GpuTempC >= ThermalCutoffThresholdC);
        bool hasPsuRailDrop = lastSnapshot.HasValue &&
            lastSnapshot.Value.Rail12VVolts > 0.5 &&
            lastSnapshot.Value.Rail12VVolts < Psu12VRailDropThresholdV;
        bool hasOffendingDriver = minidump is not null && !string.IsNullOrWhiteSpace(minidump.OffendingDriver);

        if (lastSnapshot.HasValue)
        {
            var s = lastSnapshot.Value;
            evidence.Add($"Blackbox Last Telemetry ({s.TimestampUtc.ToLocalTime():HH:mm:ss}): CPU {s.CpuTempC:F1}°C, GPU {s.GpuTempC:F1}°C, +12V {s.Rail12VVolts:F2}V, VCore {s.VCoreVolts:F3}V, Bit-Flips={totalBitFlips}");
        }
        else
        {
            evidence.Add("ยังไม่พบประวัติ Telemetry ใน Blackbox CSV ก่อนหน้า");
        }

        foreach (var ev in events.Take(5))
        {
            evidence.Add($"Windows Event ID {ev.EventId} ({ev.ProviderName}) @ {ev.TimeCreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        }

        if (minidump is not null)
        {
            evidence.Add($"Minidump ({Path.GetFileName(minidump.FilePath)}): BugCheck 0x{minidump.BugCheckCode:X8} ({minidump.BugCheckName}), Driver: {minidump.OffendingDriver ?? "Unknown"}");
        }

        // Rule 1: BSOD (Event ID 1001) + Minidump identifies offending driver (e.g. nvlddmkm.sys)
        if ((hasEvent1001 || (minidump is not null && minidump.BugCheckCode != 0)) && hasOffendingDriver)
        {
            var driver = minidump!.OffendingDriver!;
            return new DiagnosticCorrelationReport(
                now,
                DiagnosisCategory.DriverConflictOrCorruption,
                DiagnosisSeverity.Critical,
                "Driver Conflict / Corruption — ไดรเวอร์ขัดแย้งหรือเสียหาย",
                "Driver Conflict / Corruption",
                $"ตรวจพบจอฟ้า BSOD (Event ID 1001) ร่วมกับไฟล์ Minidump ที่ชี้เป้าไปยังไดรเวอร์ {driver} (BugCheck 0x{minidump.BugCheckCode:X8} — {minidump.BugCheckName})",
                $"ตัวไดรเวอร์ {driver} ประมวลผลผิดพลาด แนะนำให้ใช้เครื่องมือ DDU (Display Driver Uninstaller) ลบไดรเวอร์เดิมใน Safe Mode ให้สะอาด แล้วติดตั้งเวอร์ชันเสถียร (WHQL) ใหม่",
                lastSnapshot,
                events,
                minidump,
                evidence);
        }

        // Rule 2: Freeze / Memory Exception — RAM Worker Buffer Bit-Flip OR WHEA Event ID 18/19
        if (totalBitFlips > 0 || hasWhea18Or19)
        {
            var detail = totalBitFlips > 0 && hasWhea18Or19
                ? $"ตรวจพบ Bit-Flip ในหน่วยความจำ ({totalBitFlips} errors) ร่วมกับ Windows WHEA Hardware Error (Event ID 18/19)"
                : totalBitFlips > 0
                    ? $"ตรวจพบข้อผิดพลาดบิตพลิก (Bit-Flip) ใน RAM Stress Worker Buffer จำนวน {totalBitFlips} ครั้ง"
                    : "ตรวจพบ Windows WHEA Hardware Error (Event ID 18/19) จาก Memory Controller / CPU Cache";

            return new DiagnosticCorrelationReport(
                now,
                DiagnosisCategory.RamOrMemoryControllerFault,
                DiagnosisSeverity.Critical,
                "RAM / Memory Controller Fault — ความผิดปกติของแรมหรือคอนโทรลเลอร์",
                "RAM / Memory Controller Fault",
                detail,
                "มีอาการบิตพลิก (Bit-Flip) แนะนำให้ตรวจสอบความเข้ากันได้ของโปรไฟล์ XMP/EXPO ลดความเร็วบัสแรมกลับเป็นค่า JEDEC มาตรฐาน และทดสอบถอดสลับแถวแรมทีละแถว",
                lastSnapshot,
                events,
                minidump,
                evidence);
        }

        // Rule 3: Sudden Power Cutoff (Event ID 41) + Thermal Protection (>= 95.0°C)
        if (hasEvent41 && hasThermalSpike)
        {
            var s = lastSnapshot!.Value;
            var hottest = s.CpuTempC >= s.GpuTempC
                ? $"CPU สูงถึง {s.CpuTempC:F1}°C"
                : $"GPU สูงถึง {s.GpuTempC:F1}°C";

            return new DiagnosticCorrelationReport(
                now,
                DiagnosisCategory.ThermalProtectionTriggered,
                DiagnosisSeverity.Critical,
                "Thermal Protection Triggered — ระบบตัดไฟฉุกเฉินจากความร้อนสูง",
                "Thermal Protection Triggered",
                $"เครื่องดับวูบทันที (Event ID 41) โดยข้อมูล Blackbox วินาทีสุดท้ายพบอุณหภูมิ {hottest} (เกินเกณฑ์วิกฤต ≥ 95.0°C)",
                "ระบบตัดไฟฉุกเฉินเพื่อป้องกันฮาร์ดแวร์เสียหาย แนะนำให้ตรวจสอบซิลิโคนระบายความร้อน การหมุนของพัดลม การอุดตันของฝุ่น หรือการทำงานของปั๊มน้ำ AIO",
                lastSnapshot,
                events,
                minidump,
                evidence);
        }

        // Rule 4: Sudden Power Cutoff (Event ID 41) + Normal Temperature + 12V Rail Drop (< 11.40V)
        if (hasEvent41 && !hasThermalSpike && hasPsuRailDrop)
        {
            var s = lastSnapshot!.Value;
            return new DiagnosticCorrelationReport(
                now,
                DiagnosisCategory.PowerSupplyFailure,
                DiagnosisSeverity.Critical,
                "Power Supply Failure / Transient Drop — แรงดันไฟราง +12V ตกต่ำ",
                "Power Supply Failure / Transient Drop",
                $"เครื่องดับวูบทันที (Event ID 41) แม้อุณหภูมิอยู่ในเกณฑ์ปกติ (CPU {s.CpuTempC:F1}°C / GPU {s.GpuTempC:F1}°C) แต่แรงดันราง +12V ตกต่ำเหลือ {s.Rail12VVolts:F2}V (ต่ำกว่ามาตรฐาน 11.40V)",
                "PSU จ่ายกระแสไฟไม่ไหวเมื่อมีการดึงโหลดสูง (Transient Spike) หรือขั้วต่อสายไฟ 24-pin / 8-pin EPS / PCIe หลวม แนะนำให้ตรวจสอบสายไฟและทดสอบเปลี่ยน Power Supply ที่มีกำลังวัตต์และมาตรฐานสูงขึ้น",
                lastSnapshot,
                events,
                minidump,
                evidence);
        }

        // Unclassified Event 41 or 1001 without specific telemetry signature
        if (hasEvent41 || hasEvent1001)
        {
            return new DiagnosticCorrelationReport(
                now,
                DiagnosisCategory.UnknownUnexpectedShutdown,
                DiagnosisSeverity.Warning,
                "Unexpected Shutdown Detected — พบการดับผิดปกติ (ต้องทดสอบภาระงานเพิ่มเติม)",
                "Unexpected Shutdown Detected",
                "ตรวจพบประวัติการรีสตาร์ทหรือดับกะทันหันใน Windows Event Log แต่ยังไม่พบค่าเซนเซอร์เกินเกณฑ์วิกฤตในวินาทีสุดท้าย",
                "แนะนำให้เปิดโหมด Stress Test (CPU + GPU + RAM) พร้อมระบบบันทึก Blackbox เพื่อจำลองภาระงานและดักจับหลักฐานความผิดปกติในรอบถัดไป",
                lastSnapshot,
                events,
                minidump,
                evidence);
        }

        // Healthy system state
        return new DiagnosticCorrelationReport(
            now,
            DiagnosisCategory.Healthy,
            DiagnosisSeverity.Normal,
            "System Stable — ไม่พบความผิดปกติหรือประวัติเครื่องดับวิกฤต",
            "System Stable",
            "ไม่พบเหตุการณ์เครื่องดับกะทันหัน (Event ID 41), จอฟ้า BSOD (1001), WHEA (18/19) หรืออาการ RAM Bit-Flip ในช่วงเวลาที่ตรวจสอบ",
            "ระบบฮาร์ดแวร์ทำงานปกติ คุณสามารถสั่งรัน Stress Test จากหน้า Dashboard เพื่อทดสอบเสถียรภาพภายใต้ภาระงานสูงสุดได้ทันที",
            lastSnapshot,
            events,
            minidump,
            evidence);
    }
}
