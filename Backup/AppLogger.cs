using System.Globalization;
using System.Security;          // for SecurityException filter (available on net8.0-windows)
using System.Text;
using System;
using System.IO;

namespace BlackStarHydra360.Backup;

/// <summary><!-- scaffold -->Scaffold documentation for enum value Info.</summary>
/// <summary><!-- scaffold -->Scaffold documentation for enum value Info.</summary>
public enum LogLevel { Debug, Info, Warning, Error, Critical }

/// <summary><!-- scaffold -->Scaffold documentation for class LogEntry.</summary>
public sealed class LogEntry
{
    /// <summary><!-- scaffold -->Scaffold documentation for property Timestamp.</summary>
    public DateTime Timestamp { get; init; } = DateTime.Now;
    /// <summary><!-- scaffold -->Scaffold documentation for property Level.</summary>
    public LogLevel Level { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property Message.</summary>
    public string Message { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Exception.</summary>
    public Exception? Exception { get; init; }

    /// <inheritdoc/>
    public override string ToString()
    {
        string tag = Level switch
        {
            LogLevel.Debug => "DBG",
            LogLevel.Info => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "???"
        };

        // CA1305: route the DateTime interpolation through InvariantCulture.
        // Without this, the timestamp formatting follows CurrentCulture and
        // the log line is non-deterministic across machines.
        string line = string.Create(
            CultureInfo.InvariantCulture,
            $"[{Timestamp:HH:mm:ss.fff}] [{tag}] {Message}");

        if (Exception is not null)
        {
            // Pure string concatenation — no numeric/date format specifiers —
            // CA1305 does not fire. Kept idiomatic.
            line += $"\n    → {Exception.GetType().Name}: {Exception.Message}";
        }

        return line;
    }
}

/// <summary>
/// Thread-safe application logger. Writes to file and broadcasts to UI subscribers.
/// </summary>
public static class AppLogger
{
    private static readonly object _lock = new();
    private static readonly string? _logDir;
    private static string? _logFile;
    private static volatile bool _fileOk = true;
    private static long _fileSize;
    private const long MaxLogSize = 5 * 1024 * 1024;

    /// <summary>
    /// Subscribers receive every log entry as it is emitted.
    /// ⚠ Callers MUST unsubscribe on teardown — a long-lived subscriber that
    /// captures <c>this</c> (e.g. a WPF Window) keeps the window alive for the
    /// lifetime of the process. Subscribe with
    /// <c>WeakEventManager&lt;AppLogger, LogEntry&gt;.AddHandler(…)</c> if
    /// the subscriber does not have a natural teardown point.
    /// </summary>
    public static event Action<LogEntry>? LogEmitted;

    /// <summary><!-- scaffold -->Scaffold documentation for constructor AppLogger.</summary>
    static AppLogger()
    {
        try
        {
            _logDir = Path.Combine(Path.GetTempPath(), "BlackStarHydra", "logs");
            Directory.CreateDirectory(_logDir);
            _logFile = Path.Combine(
                _logDir,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"hydra_{DateTime.Now:yyyyMMdd}.log"));

            // Seed the size counter from any file already present for today —
            // otherwise the first run of the day could silently exceed
            // MaxLogSize before rotation triggers.
            var existing = new FileInfo(_logFile);
            if (existing.Exists)
            {
                if (existing.Length > MaxLogSize)
                {
                    // Rotate immediately rather than waiting for the first
                    // 5 MB write to overflow.
                    _logFile = Path.Combine(
                        _logDir,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"hydra_{DateTime.Now:yyyyMMdd_HHmmss}.log"));
                    _fileSize = 0;
                }
                else
                {
                    _fileSize = existing.Length;
                }
            }
        }
        catch (Exception setupEx) when (setupEx is IOException
                                            or UnauthorizedAccessException
                                            or ArgumentException
                                            or NotSupportedException
                                            or SecurityException)
        {
            // Type initializers must not throw — a failure here only disables
            // the file sink; the event broadcast still works.
            _fileOk = false;
            System.Diagnostics.Debug.WriteLine(
                $"AppLogger file sink disabled during initialization: {setupEx}");
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Log.</summary>
    /// <param name="level"><!-- scaffold -->Scaffold documentation for LogLevel parameter level.</param>
    /// <param name="message"><!-- scaffold -->Scaffold documentation for string parameter message.</param>
    /// <param name="ex"><!-- scaffold -->Scaffold documentation for Exception? parameter ex.</param>
    public static void Log(LogLevel level, string message, Exception? ex = null)
    {
        var entry = new LogEntry
        {
            Level = level,
            Message = message ?? string.Empty,
            Exception = ex
        };

        // File sink first — a subscriber exception must not prevent the
        // durable record of the entry.
        lock (_lock)
        {
            if (_fileOk && _logFile is not null && _logDir is not null)
            {
                WriteToFileLocked(entry);
            }
        }

        // Broadcast outside the lock so a slow subscriber does not block
        // concurrent writers.
        NotifySubscribers(entry);
    }

    private static void WriteToFileLocked(LogEntry entry)
    {
        string line = entry.ToString();
        try
        {
            // Byte count, not char count: the file is UTF-8 on disk, so a
            // message containing '★' or '→' consumes 3 bytes per char. Char
            // count would under-report and let the on-disk file exceed
            // MaxLogSize.
            int lineBytes = Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;

            if (_fileSize + lineBytes > MaxLogSize)
            {
                // Rotate: create a new file rather than rename. The old file
                // is left in place for post-mortem inspection.
                _logFile = Path.Combine(
                    _logDir!,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"hydra_{DateTime.Now:yyyyMMdd_HHmmss}.log"));
                _fileSize = 0;
            }

            // No explicit encoding: File.AppendAllText defaults to UTF-8
            // *without* BOM on .NET Core+ — preserving the original behavior.
            File.AppendAllText(_logFile!, line + Environment.NewLine);
            _fileSize += lineBytes;
        }
        catch (Exception ioEx) when (ioEx is IOException or UnauthorizedAccessException)
        {
            // Permanently disable the file sink — repeated failures would
            // flood the same exception on every log call. The event broadcast
            // is unaffected.
            _fileOk = false;
            System.Diagnostics.Debug.WriteLine($"AppLogger file sink disabled: {ioEx}");
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method NotifySubscribers.</summary>
    /// <param name="entry"><!-- scaffold -->Scaffold documentation for LogEntry parameter entry.</param>
    private static void NotifySubscribers(LogEntry entry)
    {
        // Read once — prevents re-reading the field and protects against a
        // subscriber that unsubscribes during invocation.
        Action<LogEntry>? handler = LogEmitted;
        if (handler is null) return;

        foreach (Action<LogEntry> subscriber in handler.GetInvocationList().Cast<Action<LogEntry>>())
        {
            try
            {
                subscriber(entry);
            }
            catch (Exception subscriberEx)
            {
                // A misbehaving UI subscriber must not silently drop the entry
                // from the other subscribers, nor propagate out of the log
                // call site. Best-effort diagnostic only.
                System.Diagnostics.Debug.WriteLine(
                    $"AppLogger subscriber threw: {subscriberEx}");
            }
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Debug.</summary>
    /// <param name="msg"><!-- scaffold -->Scaffold documentation for string parameter msg.</param>
    /// <param name="ex"><!-- scaffold -->Scaffold documentation for Exception? parameter ex.</param>
    public static void Debug(string msg, Exception? ex = null) => Log(LogLevel.Debug, msg, ex);
    /// <summary><!-- scaffold -->Scaffold documentation for method Info.</summary>
    /// <param name="msg"><!-- scaffold -->Scaffold documentation for string parameter msg.</param>
    public static void Info(string msg) => Log(LogLevel.Info, msg);
    /// <summary><!-- scaffold -->Scaffold documentation for method Warning.</summary>
    /// <param name="msg"><!-- scaffold -->Scaffold documentation for string parameter msg.</param>
    /// <param name="ex"><!-- scaffold -->Scaffold documentation for Exception? parameter ex.</param>
    public static void Warning(string msg, Exception? ex = null) => Log(LogLevel.Warning, msg, ex);
    /// <summary><!-- scaffold -->Scaffold documentation for method Error.</summary>
    /// <param name="msg"><!-- scaffold -->Scaffold documentation for string parameter msg.</param>
    /// <param name="ex"><!-- scaffold -->Scaffold documentation for Exception? parameter ex.</param>
    public static void Error(string msg, Exception? ex = null) => Log(LogLevel.Error, msg, ex);
    /// <summary><!-- scaffold -->Scaffold documentation for method Critical.</summary>
    /// <param name="msg"><!-- scaffold -->Scaffold documentation for string parameter msg.</param>
    /// <param name="ex"><!-- scaffold -->Scaffold documentation for Exception? parameter ex.</param>
    public static void Critical(string msg, Exception? ex = null) => Log(LogLevel.Critical, msg, ex);
}