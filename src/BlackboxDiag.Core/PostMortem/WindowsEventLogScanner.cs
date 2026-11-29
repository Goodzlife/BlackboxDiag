using System.Diagnostics.Eventing.Reader;
using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.PostMortem;

/// <summary>
/// FR-04: Scans Windows System Event Log for critical hardware &amp; crash Event IDs:
/// - Event ID 41:   Kernel-Power (Sudden power loss / reboot without clean shutdown)
/// - Event ID 1001: BugCheck / Windows Error Reporting (BSOD)
/// - Event ID 18:   WHEA-Logger (Fatal Hardware Error / Machine Check Exception)
/// - Event ID 19:   WHEA-Logger (Corrected Hardware Error / Cache or Memory ECC/Bus)
/// </summary>
public sealed class WindowsEventLogScanner : IEventLogScanner
{
    public static readonly int[] TargetEventIds = [41, 1001, 18, 19];

    public IReadOnlyList<CrashEventEntry> ScanCriticalEvents(TimeSpan lookbackWindow)
    {
        if (!OperatingSystem.IsWindows())
            return Array.Empty<CrashEventEntry>();

        var results = new List<CrashEventEntry>();
        long lookbackMs = Math.Max(60_000L, (long)lookbackWindow.TotalMilliseconds);

        // XPath query filtering only the exact 4 diagnostic Event IDs within the lookback window
        string queryString =
            $"*[System[(EventID=41 or EventID=1001 or EventID=18 or EventID=19) and TimeCreated[timediff(@SystemTime) <= {lookbackMs}]]]";

        try
        {
            var query = new EventLogQuery("System", PathType.LogName, queryString)
            {
                ReverseDirection = true // Newest first
            };

            using var reader = new EventLogReader(query);
            int maxEntries = 50;
            while (results.Count < maxEntries && reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    var timeUtc = record.TimeCreated.HasValue
                        ? new DateTimeOffset(record.TimeCreated.Value.ToUniversalTime(), TimeSpan.Zero)
                        : DateTimeOffset.UtcNow;

                    string message;
                    try
                    {
                        message = record.FormatDescription() ?? $"Event ID {record.Id} ({record.ProviderName})";
                    }
                    catch
                    {
                        message = $"Event ID {record.Id} from {record.ProviderName}";
                    }

                    results.Add(new CrashEventEntry(
                        record.Id,
                        record.ProviderName ?? "System",
                        timeUtc,
                        record.LevelDisplayName ?? "Critical",
                        message));
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Requires Administrator privileges (covered by UAC app.manifest)
        }
        catch (EventLogNotFoundException)
        {
            // System log unavailable
        }
        catch (PlatformNotSupportedException)
        {
            // Non-Windows host
        }

        return results;
    }
}
