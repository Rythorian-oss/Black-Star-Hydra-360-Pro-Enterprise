using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace BlackStarHydra360.Backup;

/// <summary>
/// Creates timestamped backups of files before any modifications.
/// Supports full directory backup and per-file backup with rollback.
/// </summary>
/// <remarks>
/// <para><b>Concurrency:</b> all mutable state is guarded by a single lock; file
/// I/O and directory walks run outside the lock so concurrent backups do not
/// serialise on disk latency.</para>
/// <para><b>Deadlock:</b> <see cref="AppLogger"/> broadcasts synchronously to
/// subscribers; calling it while holding <c>_lock</c> would let a subscriber
/// re-enter the manager and deadlock. All logging is done outside the lock.</para>
/// <para><b>Disposal:</b> backup files are deliberately preserved on disk; only
/// in-memory bookkeeping stops accepting new work. Capture <see cref="BackupRoot"/>
/// before disposal if you need it afterwards.</para>
/// </remarks>
public sealed class BackupManager : IDisposable
{
    private const string BackupRootPrefix = "backup_";

    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private readonly string _backupRoot;
    private readonly List<FileBackup> _backups = [];
    private readonly List<DirectoryBackup> _directoryBackups = [];
    private readonly object _lock = new();
    private long _nextSequence;
    private volatile bool _disposed;

    /// <summary><!-- scaffold -->Scaffold documentation for property BackupRoot.</summary>
    public string BackupRoot => _backupRoot;

    /// <summary><!-- scaffold -->Scaffold documentation for property BackupCount.</summary>
    public int BackupCount
    {
        get { lock (_lock) return _backups.Count; }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for constructor BackupManager.</summary>
    public BackupManager()
    {
        // CA1305: route the timestamp through InvariantCulture so non-Gregorian
        // calendars (th-TH, ar-SA) produce consistent filenames. Append an 8-char
        // nonce so concurrent instances created within the same second never collide.
        string sessionStamp = string.Create(
            CultureInfo.InvariantCulture,
            $"{BackupRootPrefix}{DateTimeOffset.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..8]}");

        _backupRoot = Path.Combine(
            Path.GetTempPath(),
            "BlackStarHydra",
            "backups",
            sessionStamp);

        Directory.CreateDirectory(_backupRoot);
        AppLogger.Info($"BackupManager initialized: {_backupRoot}");
    }

    /// <summary>Backs up a single file before modification. Returns the backup path.</summary>
    public string BackupFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ThrowIfDisposed();

        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Cannot backup — file not found: {filePath}", fullPath);

        long seq;
        string backupPath;
        lock (_lock)
        {
            ThrowIfDisposed();
            seq = ++_nextSequence;
            string safeName = SanitizeFileName(Path.GetFileName(fullPath));
            backupPath = Path.Combine(_backupRoot, string.Create(
                CultureInfo.InvariantCulture, $"{seq:D6}_{safeName}"));
        }

        try
        {
            string? dir = Path.GetDirectoryName(backupPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            // I/O outside the lock — a 100 MB file must not block other backups.
            File.Copy(fullPath, backupPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(backupPath);
            throw;
        }

        lock (_lock)
        {
            // Enforce disposal contract if Dispose() ran while copying on disk.
            if (_disposed)
            {
                TryDeleteFile(backupPath);
                throw new ObjectDisposedException(nameof(BackupManager));
            }

            _backups.Add(new FileBackup
            {
                Sequence = seq,
                OriginalPath = fullPath,
                BackupPath = backupPath,
                Timestamp = DateTimeOffset.UtcNow
            });
        }

        AppLogger.Info($"Backed up: {Path.GetFileName(filePath)} → {backupPath}");
        return backupPath;
    }

    /// <summary>Backs up an entire directory tree before bulk modifications.</summary>
    public void BackupDirectory(string sourceDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDir);
        ThrowIfDisposed();

        string fullSourceDir = Path.GetFullPath(sourceDir);
        if (!Directory.Exists(fullSourceDir))
            throw new DirectoryNotFoundException($"Cannot backup — directory not found: {sourceDir}");

        long seq;
        string dest;
        lock (_lock)
        {
            ThrowIfDisposed();
            seq = ++_nextSequence;

            // Collision-proof: same-named source directories from different
            // parents get distinct sequence-prefixed destinations.
            // Traversal-proof: after Path.GetFullPath the last segment can
            // only be "." for a volume root; "." and ".." are explicitly handled.
            string dirName = Path.GetFileName(
                fullSourceDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(dirName) || dirName == "." || dirName == "..")
                dirName = "root";
            dirName = SanitizeFileName(dirName);

            dest = Path.Combine(_backupRoot, string.Create(
                CultureInfo.InvariantCulture, $"{seq:D6}_{dirName}"));
        }

        try
        {
            // Copy outside the lock; a large tree must not serialise other backups.
            CopyDirectory(fullSourceDir, dest);
        }
        catch
        {
            // Never leave a partial tree behind — the caller got an exception,
            // so the backup is not registered and must not linger in %TEMP%.
            TryDeleteDirectory(dest);
            throw;
        }

        lock (_lock)
        {
            // Enforce disposal contract if Dispose() ran while copying on disk.
            if (_disposed)
            {
                TryDeleteDirectory(dest);
                throw new ObjectDisposedException(nameof(BackupManager));
            }

            _directoryBackups.Add(new DirectoryBackup
            {
                Sequence = seq,
                OriginalPath = fullSourceDir,
                BackupPath = dest,
                Timestamp = DateTimeOffset.UtcNow
            });
        }

        AppLogger.Info($"Directory backed up: {sourceDir} → {dest}");
    }

    /// <summary>Rolls back a single file to its most recent backup.</summary>
    public bool RollbackFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ThrowIfDisposed();

        string fullPath = Path.GetFullPath(filePath);

        FileBackup? backup;
        lock (_lock)
        {
            ThrowIfDisposed();
            // Order by monotonic Sequence rather than wall-clock Timestamp so
            // concurrent backups finishing within the same clock tick are deterministic.
            backup = _backups
                .Where(b => string.Equals(b.OriginalPath, fullPath, PathComparison))
                .OrderByDescending(b => b.Sequence)
                .FirstOrDefault();
        }

        if (backup is null || !File.Exists(backup.BackupPath))
        {
            AppLogger.Warning($"No backup found for rollback: {filePath}");
            return false;
        }

        string? directory = Path.GetDirectoryName(backup.OriginalPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.Copy(backup.BackupPath, backup.OriginalPath, overwrite: true);
        AppLogger.Info($"Rolled back: {Path.GetFileName(filePath)}");
        return true;
    }

    /// <summary>Rolls back all files and directories that were backed up.</summary>
    public int RollbackAll() => RollbackAll(null, CancellationToken.None);

    /// <summary>Runs rollback away from the calling thread and reports each restored target.</summary>
    public Task<int> RollbackAllAsync(
        IProgress<(int completed, int total, string current)>? progress,
        CancellationToken ct = default) =>
        Task.Run(() => RollbackAll(progress, ct), ct);

    /// <summary>Rolls back all backed-up targets and reports progress after each target.</summary>
    public int RollbackAll(
        IProgress<(int completed, int total, string current)>? progress,
        CancellationToken ct)
    {
        ThrowIfDisposed();

        // Snapshot under lock, restore outside it. Any backup added after the
        // snapshot is simply not part of this rollback pass — this is a session-teardown operation.
        FileBackup[] fileSnapshot;
        DirectoryBackup[] dirSnapshot;
        lock (_lock)
        {
            ThrowIfDisposed();
            fileSnapshot = _backups.ToArray();
            dirSnapshot = _directoryBackups.ToArray();
        }

        // Deduplicate per-file backups to the latest entry per path so we do not
        // perform redundant disk writes, then replay all restores newest-first.
        var latestFiles = fileSnapshot
            .GroupBy(b => b.OriginalPath, StringComparer.FromComparison(PathComparison))
            .Select(g => g.OrderByDescending(b => b.Sequence).First());

        var operations = latestFiles
            .Select(f => (Seq: f.Sequence, File: (FileBackup?)f, Dir: (DirectoryBackup?)null))
            .Concat(dirSnapshot.Select(d => (Seq: d.Sequence, File: (FileBackup?)null, Dir: (DirectoryBackup?)d)))
            .OrderByDescending(op => op.Seq)
            .ToArray();

        int rolledBack = 0;
        long lastProgressTimestamp = 0;

        for (int operationIndex = 0; operationIndex < operations.Length; operationIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var op = operations[operationIndex];
            string currentTarget = op.File is { } targetFile
                ? targetFile.OriginalPath
                : op.Dir!.OriginalPath;

            if (op.File is { } fileBackup)
            {
                try
                {
                    if (File.Exists(fileBackup.BackupPath))
                    {
                        string? directory = Path.GetDirectoryName(fileBackup.OriginalPath);
                        if (!string.IsNullOrEmpty(directory))
                            Directory.CreateDirectory(directory);
                        File.Copy(fileBackup.BackupPath, fileBackup.OriginalPath, overwrite: true);
                        rolledBack++;
                    }
                }
                catch (Exception ex) when (ex is IOException
                                            or UnauthorizedAccessException
                                            or ArgumentException
                                            or NotSupportedException)
                {
                    AppLogger.Warning($"Failed to rollback {fileBackup.OriginalPath}", ex);
                }
            }
            else if (op.Dir is { } dirBackup)
            {
                try
                {
                    if (Directory.Exists(dirBackup.BackupPath))
                    {
                        RestoreDirectoryAtomic(dirBackup.BackupPath, dirBackup.OriginalPath);
                        rolledBack++;
                    }
                }
                catch (Exception ex) when (ex is IOException
                                            or UnauthorizedAccessException
                                            or ArgumentException
                                            or NotSupportedException)
                {
                    AppLogger.Warning($"Failed to rollback directory {dirBackup.OriginalPath}", ex);
                }
            }

            long now = Stopwatch.GetTimestamp();
            long previousProgressTimestamp = Volatile.Read(ref lastProgressTimestamp);
            if (operationIndex == 0 || operationIndex + 1 == operations.Length ||
                Stopwatch.GetElapsedTime(previousProgressTimestamp, now) >= TimeSpan.FromMilliseconds(100))
            {
                Interlocked.Exchange(ref lastProgressTimestamp, now);
                progress?.Report((operationIndex + 1, operations.Length, currentTarget));
            }
        }

        AppLogger.Info(string.Create(
            CultureInfo.InvariantCulture,
            $"Rolled back {rolledBack}/{operations.Length} targets " +
            $"({fileSnapshot.Length} file backups, {dirSnapshot.Length} directory backups)."));
        return rolledBack;
    }

    /// <summary>Returns a snapshot of all file backups.</summary>
    public IReadOnlyList<FileBackup> GetBackups()
    {
        // Snapshot, not ReadOnlyCollection-over-live-list. The latter throws
        // InvalidOperationException if a concurrent BackupFile runs between
        // the return and the caller's foreach.
        lock (_lock) return _backups.ToArray();
    }

    /// <summary>
    /// Deletes <c>%TEMP%\BlackStarHydra\backups\backup_*</c> directories whose
    /// last-write time is older than <paramref name="olderThan"/>. Returns the
    /// number of roots removed. Best-effort; inaccessible directories are skipped.
    /// </summary>
    public static int CleanupOldBackupRoots(TimeSpan olderThan)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(olderThan, TimeSpan.Zero);

        string baseDir = Path.Combine(Path.GetTempPath(), "BlackStarHydra", "backups");
        if (!Directory.Exists(baseDir)) return 0;

        DateTime cutoff = DateTime.UtcNow - olderThan;
        int removed = 0;

        foreach (string dir in Directory.EnumerateDirectories(baseDir, BackupRootPrefix + "*"))
        {
            try
            {
                var info = new DirectoryInfo(dir);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;

                if (info.LastWriteTimeUtc < cutoff)
                {
                    Directory.Delete(dir, recursive: true);
                    removed++;
                }
            }
            catch (Exception ex) when (ex is IOException
                                        or UnauthorizedAccessException
                                        or DirectoryNotFoundException)
            {
                AppLogger.Warning($"Could not remove stale backup root '{dir}'.", ex);
            }
        }

        return removed;
    }

    private static void CopyDirectory(string source, string dest)
    {
        // Refuse to recurse into reparse points (symlinks, junctions).
        // Following them can loop forever or escape the source subtree.
        if (new DirectoryInfo(source).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            AppLogger.Warning($"Skipping reparse-point directory during backup: {source}");
            return;
        }

        Directory.CreateDirectory(dest);

        // Enumerate* instead of GetFiles — lazy, no eager T[] allocation.
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
        {
            if (new FileInfo(file).Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                AppLogger.Warning($"Skipping reparse-point file during backup: {file}");
                continue;
            }
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string subDir in Directory.EnumerateDirectories(source, "*", SearchOption.TopDirectoryOnly))
        {
            CopyDirectory(subDir, Path.Combine(dest, Path.GetFileName(subDir)));
        }
    }

    private static void RestoreDirectoryAtomic(string backupPath, string originalPath)
    {
        string trimmedOriginal = originalPath.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? parent = Path.GetDirectoryName(trimmedOriginal);

        if (string.IsNullOrEmpty(parent))
            throw new InvalidOperationException($"Cannot atomically restore volume root: {originalPath}");

        Directory.CreateDirectory(parent);

        if (!Directory.Exists(trimmedOriginal))
        {
            CopyDirectory(backupPath, trimmedOriginal);
            return;
        }

        // Move-aside / copy / delete. If the copy fails midway we restore the
        // original tree instead of leaving the caller with neither version.
        string staging = trimmedOriginal + ".hydra_rollback_" + Guid.NewGuid().ToString("N");

        Directory.Move(trimmedOriginal, staging);
        try
        {
            CopyDirectory(backupPath, trimmedOriginal);
            Directory.Delete(staging, recursive: true);
        }
        catch (Exception restoreException)
        {
            TryDeleteDirectory(trimmedOriginal);
            try
            {
                Directory.Move(staging, trimmedOriginal);
            }
            catch (Exception rollbackException) when (rollbackException is IOException or UnauthorizedAccessException)
            {
                throw new AggregateException(
                    $"Restoring '{originalPath}' failed, and moving the staged original back also failed. The staged data remains at '{staging}'.",
                    restoreException,
                    rollbackException);
            }

            throw;
        }
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "unnamed";

        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(Array.IndexOf(InvalidFileNameChars, c) >= 0 ? '_' : c);
        return sb.Length == 0 ? "unnamed" : sb.ToString();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warning($"Could not remove temporary file '{path}'.", ex);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warning($"Could not remove temporary directory '{path}'.", ex);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    public void Dispose()
    {
        int fileCount;
        int dirCount;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            fileCount = _backups.Count;
            dirCount = _directoryBackups.Count;
        }

        // No finalizer ⇒ no GC.SuppressFinalize needed.
        try
        {
            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"BackupManager disposed. {fileCount} file backups, " +
                $"{dirCount} directory backups at {_backupRoot}"));
        }
        catch (Exception ex)
        {
            // Disposal must not throw (IDisposable contract), but retain a diagnostic.
            AppLogger.Debug("BackupManager disposal logging failed.", ex);
        }
    }
}

/// <summary><!-- scaffold -->Scaffold documentation for class FileBackup.</summary>
public sealed class FileBackup
{
    /// <summary><!-- scaffold -->Scaffold documentation for property Sequence.</summary>
    public long Sequence { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property OriginalPath.</summary>
    public string OriginalPath { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property BackupPath.</summary>
    public string BackupPath { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Timestamp.</summary>
    public DateTimeOffset Timestamp { get; init; }
}

/// <summary><!-- scaffold -->Scaffold documentation for class DirectoryBackup.</summary>
public sealed class DirectoryBackup
{
    /// <summary><!-- scaffold -->Scaffold documentation for property Sequence.</summary>
    public long Sequence { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property OriginalPath.</summary>
    public string OriginalPath { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property BackupPath.</summary>
    public string BackupPath { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Timestamp.</summary>
    public DateTimeOffset Timestamp { get; init; }
}