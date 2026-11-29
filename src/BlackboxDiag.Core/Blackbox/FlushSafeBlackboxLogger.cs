using System.Text;
using BlackboxDiag.Core.Interfaces;
using BlackboxDiag.Core.Models;

namespace BlackboxDiag.Core.Blackbox;

/// <summary>
/// FR-02: Flush-Safe Blackbox Rolling CSV Logger.
/// Opens the file stream with <see cref="FileOptions.WriteThrough"/> and explicitly calls
/// <see cref="FileStream.Flush(bool)"/> with flushToDisk: true on every 1,000 ms write
/// to guarantee telemetry survival across sudden power cutoffs.
/// Enforces a strict 50 MB rolling cap per active log file.
/// </summary>
public sealed class FlushSafeBlackboxLogger : IBlackboxLogger
{
    public const long DefaultMaxFileSizeBytes = 50L * 1024L * 1024L; // 50 MB
    private const int DefaultMaxArchiveFiles = 3;

    private readonly object _sync = new();
    private readonly int _maxArchiveFiles;
    private FileStream? _stream;
    private bool _disposed;

    public string LogDirectory { get; }
    public string ActiveFilePath { get; }
    public long MaxFileSizeBytes { get; }
    public long CurrentFileSizeBytes { get; private set; }
    public long TotalLinesWritten { get; private set; }
    public DateTimeOffset? LastFlushUtc { get; private set; }

    public FlushSafeBlackboxLogger(
        string? logDirectory = null,
        long maxFileSizeBytes = DefaultMaxFileSizeBytes,
        int maxArchiveFiles = DefaultMaxArchiveFiles)
    {
        if (maxFileSizeBytes < 4096)
            throw new ArgumentOutOfRangeException(nameof(maxFileSizeBytes), "Max file size must be at least 4 KB.");

        LogDirectory = string.IsNullOrWhiteSpace(logDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "BlackboxDiag",
                "BlackboxLogs")
            : logDirectory;

        Directory.CreateDirectory(LogDirectory);

        ActiveFilePath = Path.Combine(LogDirectory, "telemetry_blackbox.csv");
        MaxFileSizeBytes = maxFileSizeBytes;
        _maxArchiveFiles = Math.Max(1, maxArchiveFiles);

        OpenOrCreateActiveStream();
    }

    public void AppendAndFlush(in TelemetrySnapshot snapshot)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_stream is null)
                OpenOrCreateActiveStream();

            var line = snapshot.ToCsvLine() + "\r\n";
            var bytes = Encoding.UTF8.GetBytes(line);

            if (CurrentFileSizeBytes + bytes.Length > MaxFileSizeBytes)
            {
                RollOverLogFile();
            }

            _stream!.Write(bytes, 0, bytes.Length);
            // Force OS + drive write cache commit to physical storage (FR-02)
            _stream.Flush(flushToDisk: true);

            CurrentFileSizeBytes = _stream.Length;
            TotalLinesWritten++;
            LastFlushUtc = DateTimeOffset.UtcNow;
        }
    }

    public IReadOnlyList<TelemetrySnapshot> ReadRecentSnapshots(int maxCount = 60)
    {
        if (maxCount <= 0)
            return Array.Empty<TelemetrySnapshot>();

        var filesToInspect = GetOrderedLogFilesNewestFirst();
        var collected = new List<TelemetrySnapshot>(Math.Min(maxCount, 256));

        foreach (var file in filesToInspect)
        {
            if (collected.Count >= maxCount)
                break;

            var tailLines = ReadTailLinesShared(file, maxCount - collected.Count + 8);
            for (int i = tailLines.Count - 1; i >= 0 && collected.Count < maxCount; i--)
            {
                if (TelemetrySnapshot.TryParseCsvLine(tailLines[i], out var snap))
                {
                    collected.Add(snap);
                }
            }
        }

        collected.Reverse();
        return collected;
    }

    public TelemetrySnapshot? ReadLastSnapshotBefore(DateTimeOffset? cutoffUtc = null)
    {
        var filesToInspect = GetOrderedLogFilesNewestFirst();

        foreach (var file in filesToInspect)
        {
            var tailLines = ReadTailLinesShared(file, 300);
            for (int i = tailLines.Count - 1; i >= 0; i--)
            {
                if (!TelemetrySnapshot.TryParseCsvLine(tailLines[i], out var snap))
                    continue;

                if (cutoffUtc is null || snap.TimestampUtc <= cutoffUtc.Value)
                    return snap;
            }
        }

        return null;
    }

    private void OpenOrCreateActiveStream()
    {
        var exists = File.Exists(ActiveFilePath);

        // Open unbuffered write-through stream with FileShare.ReadWrite so post-mortem readers
        // can inspect live telemetry without lock contention.
        _stream = new FileStream(
            ActiveFilePath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.ReadWrite,
            bufferSize: 4096,
            options: FileOptions.WriteThrough);

        _stream.Seek(0, SeekOrigin.End);

        if (!exists || _stream.Length == 0)
        {
            var headerBytes = Encoding.UTF8.GetBytes(TelemetrySnapshot.CsvHeader + "\r\n");
            _stream.Write(headerBytes, 0, headerBytes.Length);
            _stream.Flush(flushToDisk: true);
        }

        CurrentFileSizeBytes = _stream.Length;
    }

    private void RollOverLogFile()
    {
        if (_stream is not null)
        {
            _stream.Flush(flushToDisk: true);
            _stream.Dispose();
            _stream = null;
        }

        // Rotate: .3 deleted, .2 -> .3, .1 -> .2, active -> .1
        for (int i = _maxArchiveFiles; i >= 1; i--)
        {
            var targetPath = GetArchivePath(i);
            if (i == _maxArchiveFiles && File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }

            var sourcePath = i == 1 ? ActiveFilePath : GetArchivePath(i - 1);
            if (File.Exists(sourcePath))
            {
                File.Move(sourcePath, targetPath, overwrite: true);
            }
        }

        OpenOrCreateActiveStream();
    }

    private string GetArchivePath(int index) =>
        Path.Combine(LogDirectory, $"telemetry_blackbox.{index}.csv");

    private List<string> GetOrderedLogFilesNewestFirst()
    {
        var list = new List<string>();
        if (File.Exists(ActiveFilePath))
            list.Add(ActiveFilePath);

        for (int i = 1; i <= _maxArchiveFiles; i++)
        {
            var archive = GetArchivePath(i);
            if (File.Exists(archive))
                list.Add(archive);
        }

        return list;
    }

    private static List<string> ReadTailLinesShared(string path, int maxLines)
    {
        var result = new List<string>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length == 0)
                return result;

            // Read only up to the last 256 KB so reading a 50 MB CSV stays instant and low-memory.
            const long maxScanBytes = 256 * 1024;
            long startPos = Math.Max(0, fs.Length - maxScanBytes);
            fs.Seek(startPos, SeekOrigin.Begin);

            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            if (startPos > 0)
            {
                // Discard potentially partial first line when seeking into the middle of the file.
                _ = reader.ReadLine();
            }

            var queue = new Queue<string>(maxLines + 1);
            while (reader.ReadLine() is { } line)
            {
                if (queue.Count >= maxLines)
                    queue.Dequeue();
                queue.Enqueue(line);
            }

            result.AddRange(queue);
        }
        catch (IOException)
        {
            // Ignore transient IO errors on read
        }

        return result;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;

            if (_stream is not null)
            {
                try { _stream.Flush(flushToDisk: true); } catch { /* best-effort on dispose */ }
                _stream.Dispose();
                _stream = null;
            }
        }
    }
}
