namespace BlackboxDiag.Core.Models;

public sealed record CrashEventEntry(
    int EventId,
    string ProviderName,
    DateTimeOffset TimeCreatedUtc,
    string Level,
    string Message);

public sealed record MinidumpAnalysisResult(
    string FilePath,
    DateTimeOffset DumpTimestampUtc,
    uint BugCheckCode,
    string BugCheckName,
    ulong[] BugCheckParameters,
    string? OffendingDriver,
    string AnalyzerEngine,
    string RawSummary);

public enum DiagnosisCategory
{
    Healthy,
    ThermalProtectionTriggered,
    PowerSupplyFailure,
    RamOrMemoryControllerFault,
    DriverConflictOrCorruption,
    UnknownUnexpectedShutdown
}

public enum DiagnosisSeverity
{
    Normal,
    Warning,
    Critical
}

public sealed record DiagnosticCorrelationReport(
    DateTimeOffset AnalyzedAtUtc,
    DiagnosisCategory Category,
    DiagnosisSeverity Severity,
    string TitleTh,
    string TitleEn,
    string SummaryTh,
    string RecommendationTh,
    TelemetrySnapshot? LastTelemetryBeforeCrash,
    IReadOnlyList<CrashEventEntry> RelevantEvents,
    MinidumpAnalysisResult? LatestMinidump,
    IReadOnlyList<string> EmpiricalEvidence);
