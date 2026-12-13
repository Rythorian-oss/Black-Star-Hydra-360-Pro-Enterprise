using BlackStarHydra360.Auditors;
using BlackStarHydra360.Backup;
using BlackStarHydra360.Cache;
using BlackStarHydra360.Core.IO;
using BlackStarHydra360.Core.Lifecycle;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BlackStarHydra360.Engine;

/// <summary>Options controlling a post-generation using-placement sweep.</summary>
public sealed record UsingSweepOptions
{
    /// <summary>When enabled, reports changes without writing files.</summary>
    public bool DryRun { get; init; }

    /// <summary>Honor the effective analyzer configuration for each source file.</summary>
    public bool RespectEditorConfig { get; init; } = true;

    /// <summary>Optional mirror output root; null updates source files in place.</summary>
    public string? OutputDirectory { get; init; }

    /// <summary>Maximum number of files processed concurrently.</summary>
    public int MaxDegreeOfParallelism { get; init; } = Environment.ProcessorCount;
}

/// <summary>Outcome classification for a file processed by a using sweep.</summary>
public enum UsingSweepFileStatus
{
    Unchanged,
    Modified,
    WouldModify,
    SkippedByPolicy,
    SkippedSyntaxError,
    SkippedGuardRejected,
    Failed
}

/// <summary>Outcome and content hashes for one source file.</summary>
public sealed record UsingSweepFileResult(
    string SourceFile,
    string DestinationFile,
    UsingSweepFileStatus Status,
    int HoistedDirectiveCount,
    string BeforeSha256,
    string AfterSha256,
    string Reason);

/// <summary>Progress reported while files are processed.</summary>
public sealed record UsingSweepProgress(
    int ProcessedFiles,
    int TotalFiles,
    int ModifiedFiles,
    string CurrentFile);

/// <summary>Summary of a completed using-placement sweep.</summary>
public sealed record UsingSweepReport(
    DateTime StartedUtc,
    DateTime CompletedUtc,
    TimeSpan Duration,
    bool DryRun,
    int TotalFilesScanned,
    int ModifiedFileCount,
    int UnchangedFileCount,
    int SkippedFileCount,
    int FailedFileCount,
    int TotalHoistedDirectives,
    IReadOnlyList<UsingSweepFileResult> FileResults);

/// <summary>
/// Runs a bounded, per-file safety pass that hoists namespace-scoped usings,
/// preserves source encodings, and backs up each destination before writing.
/// </summary>
public sealed class UsingPlacementSweepEngine : AsyncDisposableBase
{
    private static readonly TimeSpan DisposeDrainTimeout = TimeSpan.FromSeconds(10);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
    private static readonly StringComparer PathComparer = StringComparer.FromComparison(PathComparison);
    private static readonly FrozenSet<string> ExcludedDirectoryNames = new[]
    {
        "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages", "TestResults"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly BackupManager _backupManager;
    private readonly bool _ownsBackupManager;
    private readonly AuditCacheManager? _cache;
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _backedUpDestinations = new(PathComparer);
    private readonly ConcurrentDictionary<string, byte> _createdDestinations = new(PathComparer);
    private int _managedReleased;

    /// <summary>Gets the backup manager used to protect sweep writes.</summary>
    public BackupManager Backups => _backupManager;

    /// <summary>Gets the latest completed sweep report.</summary>
    public UsingSweepReport? LastReport { get; private set; }

    /// <summary>Creates a sweep engine, optionally sharing repair backups and audit cache.</summary>
    public UsingPlacementSweepEngine(
        BackupManager? sharedBackupManager = null,
        AuditCacheManager? sharedCache = null)
    {
        _backupManager = sharedBackupManager ?? new BackupManager();
        _ownsBackupManager = sharedBackupManager is null;
        _cache = sharedCache;
    }

    /// <summary>Sweeps one C# file or recursively processes a directory.</summary>
    public Task<UsingSweepReport> SweepAsync(
        string targetPath,
        UsingSweepOptions? options = null,
        IProgress<UsingSweepProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        return SweepManyAsync([targetPath], options, progress, ct);
    }

    /// <summary>Captures existing eligible C# paths for later new-file detection.</summary>
    public static IReadOnlySet<string> CaptureCSharpFilePaths(string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        return DiscoverTargetFiles([targetPath], outputRoot: null)
            .Select(static entry => entry.SourceFile)
            .ToHashSet(PathComparer);
    }

    /// <summary>Sweeps only eligible C# files that were created after the supplied snapshot.</summary>
    public Task<UsingSweepReport> SweepNewlyCreatedFilesAsync(
        string targetPath,
        IReadOnlySet<string> previouslyExistingFiles,
        UsingSweepOptions? options = null,
        IProgress<UsingSweepProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(previouslyExistingFiles);

        HashSet<string> existing = previouslyExistingFiles
            .Select(Path.GetFullPath)
            .ToHashSet(PathComparer);
        string[] newlyCreatedFiles = DiscoverTargetFiles([targetPath], outputRoot: null)
            .Select(static entry => entry.SourceFile)
            .Where(file => !existing.Contains(file))
            .ToArray();

        return SweepManyAsync(newlyCreatedFiles, options, progress, ct);
    }

    /// <summary>Sweeps multiple file and directory targets independently.</summary>
    public async Task<UsingSweepReport> SweepManyAsync(
        IEnumerable<string> targetPaths,
        UsingSweepOptions? options = null,
        IProgress<UsingSweepProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(targetPaths);
        ThrowIfDisposed();

        UsingSweepOptions effectiveOptions = options ?? new();
        int parallelism = Math.Clamp(effectiveOptions.MaxDegreeOfParallelism, 1, 64);
        await _runGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            DateTime startedUtc = DateTime.UtcNow;
            Stopwatch stopwatch = Stopwatch.StartNew();
            string? outputRoot = GetOutputRoot(effectiveOptions.OutputDirectory);
            List<(string SourceFile, string BaseRoot)> files = DiscoverTargetFiles(targetPaths, outputRoot);
            Dictionary<string, string> destinations = ResolveDestinations(files, outputRoot);

            if (outputRoot is not null && !effectiveOptions.DryRun)
                Directory.CreateDirectory(outputRoot);

            ConcurrentBag<UsingSweepFileResult> results = [];
            int processed = 0;
            int modified = 0;
            ProgressThrottle progressThrottle = new();
            ParallelOptions parallelOptions = new()
            {
                MaxDegreeOfParallelism = parallelism,
                CancellationToken = ct
            };

            await Parallel.ForEachAsync(files, parallelOptions, async (entry, token) =>
            {
                string destination = destinations[entry.SourceFile];
                UsingSweepFileResult result = await ProcessSingleFileAsync(
                    entry.SourceFile,
                    destination,
                    effectiveOptions,
                    token).ConfigureAwait(false);
                results.Add(result);

                int currentProcessed = Interlocked.Increment(ref processed);
                int currentModified = result.Status is UsingSweepFileStatus.Modified or UsingSweepFileStatus.WouldModify
                    ? Interlocked.Increment(ref modified)
                    : Volatile.Read(ref modified);
                ReportProgress(progress, currentProcessed, files.Count, currentModified, entry.SourceFile, progressThrottle);
            }).ConfigureAwait(false);

            stopwatch.Stop();
            List<UsingSweepFileResult> orderedResults = [.. results.OrderBy(static result => result.SourceFile, PathComparer)];
            UsingSweepReport report = new(
                startedUtc,
                DateTime.UtcNow,
                stopwatch.Elapsed,
                effectiveOptions.DryRun,
                files.Count,
                orderedResults.Count(static result => result.Status is UsingSweepFileStatus.Modified or UsingSweepFileStatus.WouldModify),
                orderedResults.Count(static result => result.Status is UsingSweepFileStatus.Unchanged),
                orderedResults.Count(static result => result.Status is UsingSweepFileStatus.SkippedByPolicy or
                    UsingSweepFileStatus.SkippedSyntaxError or UsingSweepFileStatus.SkippedGuardRejected),
                orderedResults.Count(static result => result.Status is UsingSweepFileStatus.Failed),
                orderedResults.Sum(static result => result.HoistedDirectiveCount),
                orderedResults);

            LastReport = report;
            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"Using placement sweep scanned {report.TotalFilesScanned} file(s), modified {report.ModifiedFileCount}, and hoisted {report.TotalHoistedDirectives} directive(s) in {report.Duration.TotalMilliseconds:F0} ms."));
            return report;
        }
        finally
        {
            _runGate.Release();
            if (IsDisposed)
                ReleaseManaged();
        }
    }

    /// <summary>Restores destinations changed by this sweep engine instance.</summary>
    public async Task<int> RollbackAllAsync(
        IProgress<(int completed, int total, string current)>? progress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        await _runGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            string[] backups = [.. _backedUpDestinations.Keys.OrderBy(static path => path, PathComparer)];
            string[] created = [.. _createdDestinations.Keys.OrderBy(static path => path, PathComparer)];
            HashSet<string> createdSet = new(created, PathComparer);
            string[] destinations = [.. backups.Concat(created).Distinct(PathComparer)];
            int restored = 0;

            for (int index = 0; index < destinations.Length; index++)
            {
                ct.ThrowIfCancellationRequested();
                string destination = destinations[index];
                try
                {
                    bool rolledBack;
                    if (createdSet.Contains(destination))
                    {
                        rolledBack = !File.Exists(destination);
                        if (File.Exists(destination))
                        {
                            File.Delete(destination);
                            rolledBack = true;
                        }
                    }
                    else
                    {
                        rolledBack = _backupManager.RollbackFile(destination);
                    }

                    if (rolledBack)
                    {
                        restored++;
                        _cache?.InvalidateFile(destination);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    AppLogger.Error($"Using sweep rollback failed for '{destination}'.", ex);
                }

                try
                {
                    progress?.Report((index + 1, destinations.Length, destination));
                }
                catch (Exception ex)
                {
                    AppLogger.Warning("Using sweep rollback progress callback failed.", ex);
                }
            }

            return restored;
        }
        finally
        {
            _runGate.Release();
            if (IsDisposed)
                ReleaseManaged();
        }
    }

    /// <summary>Uses the shared Roslyn normalizer and returns the number of unique usings hoisted.</summary>
    public static (string NormalizedCode, int HoistedCount) HoistUsingsOneBlankLineAboveNamespace(
        string sourceCode)
    {
        if (string.IsNullOrWhiteSpace(sourceCode))
            return (sourceCode, 0);

        SyntaxTree beforeTree = CSharpSyntaxTree.ParseText(
            sourceCode,
            new CSharpParseOptions(LanguageVersion.Preview));
        if (beforeTree.GetRoot() is not CompilationUnitSyntax beforeRoot ||
            !beforeRoot.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().Any())
        {
            return (sourceCode, 0);
        }

        int originalTopLevelUsings = beforeRoot.Usings.Count;
        string normalized = UsingDirectiveHoister.Normalize(
            sourceCode,
            UsingDirectivePlacement.OutsideNamespace);
        SyntaxTree afterTree = CSharpSyntaxTree.ParseText(
            normalized,
            new CSharpParseOptions(LanguageVersion.Preview));
        int normalizedTopLevelUsings = afterTree.GetRoot() is CompilationUnitSyntax afterRoot
            ? afterRoot.Usings.Count
            : originalTopLevelUsings;

        return (normalized, Math.Max(0, normalizedTopLevelUsings - originalTopLevelUsings));
    }

    private async Task<UsingSweepFileResult> ProcessSingleFileAsync(
        string sourceFile,
        string destinationFile,
        UsingSweepOptions options,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(sourceFile))
                return CreateResult(UsingSweepFileStatus.Failed, "Source file not found on disk.");

            string original = await File.ReadAllTextAsync(sourceFile, ct).ConfigureAwait(false);
            string beforeHash = ComputeSha256(original);
            UsingDirectivePlacement placement = options.RespectEditorConfig
                ? await UsingDirectiveHoister.GetPlacementForFileAsync(sourceFile, original, ct).ConfigureAwait(false)
                : UsingDirectivePlacement.OutsideNamespace;

            if (placement is not UsingDirectivePlacement.OutsideNamespace)
            {
                return CreateResult(
                    UsingSweepFileStatus.SkippedByPolicy,
                    $"Effective analyzer configuration specifies {placement.ToString().ToLowerInvariant().Replace("namespace", "_namespace", StringComparison.Ordinal)}.");
            }

            if (HasSyntaxErrors(original))
                return CreateResult(UsingSweepFileStatus.SkippedSyntaxError, "Source contains pre-existing syntax errors.");

            (string normalized, int hoistedCount) = HoistUsingsOneBlankLineAboveNamespace(original);
            if (string.Equals(normalized, original, StringComparison.Ordinal))
            {
                return new UsingSweepFileResult(
                    sourceFile,
                    destinationFile,
                    UsingSweepFileStatus.Unchanged,
                    0,
                    beforeHash,
                    beforeHash,
                    "Using placement is already normalized.");
            }

            if (!SyntaxRegressionGuard.HasNoNewErrors(original, normalized, out string rejectReason))
            {
                return new UsingSweepFileResult(
                    sourceFile,
                    destinationFile,
                    UsingSweepFileStatus.SkippedGuardRejected,
                    0,
                    beforeHash,
                    beforeHash,
                    $"Syntax regression guard rejected the rewrite: {rejectReason}");
            }

            string afterHash = ComputeSha256(normalized);
            string reason = hoistedCount > 0
                ? $"Hoisted {hoistedCount} unique using directive(s) and normalized namespace spacing."
                : "Normalized spacing between using directives and namespace.";
            if (options.DryRun)
            {
                return new UsingSweepFileResult(
                    sourceFile,
                    destinationFile,
                    UsingSweepFileStatus.WouldModify,
                    hoistedCount,
                    beforeHash,
                    afterHash,
                    reason);
            }

            bool destinationExisted = File.Exists(destinationFile);
            bool inPlace = PathComparer.Equals(sourceFile, destinationFile);
            if (destinationExisted && !_createdDestinations.ContainsKey(destinationFile))
                BackupBeforeWrite(destinationFile);

            await WriteTextAtomicAsync(destinationFile, normalized, sourceFile, ct).ConfigureAwait(false);
            if (!destinationExisted)
                _createdDestinations.TryAdd(destinationFile, 0);
            if (inPlace)
                _cache?.InvalidateFile(sourceFile);

            return new UsingSweepFileResult(
                sourceFile,
                destinationFile,
                UsingSweepFileStatus.Modified,
                hoistedCount,
                beforeHash,
                afterHash,
                reason);

            UsingSweepFileResult CreateResult(UsingSweepFileStatus status, string message) =>
                new(sourceFile, destinationFile, status, 0, string.Empty, string.Empty, message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                   ArgumentException or FormatException or NotSupportedException or JsonException)
        {
            AppLogger.Error($"Using placement sweep failed for '{sourceFile}'.", ex);
            return new UsingSweepFileResult(
                sourceFile,
                destinationFile,
                UsingSweepFileStatus.Failed,
                0,
                string.Empty,
                string.Empty,
                $"Exception: {ex.Message}");
        }
    }

    private void BackupBeforeWrite(string destinationFile)
    {
        if (!_backedUpDestinations.TryAdd(destinationFile, 0))
            return;

        try
        {
            _backupManager.BackupFile(destinationFile);
        }
        catch
        {
            _backedUpDestinations.TryRemove(destinationFile, out _);
            throw;
        }
    }

    private static string? GetOutputRoot(string? outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
            return null;

        string? cleanRoot = PathHelper.SanitizePath(outputDirectory);
        if (string.IsNullOrWhiteSpace(cleanRoot))
            throw new ArgumentException("Output directory is not a valid path.", nameof(outputDirectory));
        return Path.GetFullPath(cleanRoot);
    }

    private static List<(string SourceFile, string BaseRoot)> DiscoverTargetFiles(
        IEnumerable<string> targetPaths,
        string? outputRoot)
    {
        Dictionary<string, string> uniqueFiles = new(PathComparer);
        foreach (string rawTarget in targetPaths)
        {
            string? cleanTarget = PathHelper.SanitizePath(rawTarget);
            if (string.IsNullOrWhiteSpace(cleanTarget) || !Path.Exists(cleanTarget))
                continue;

            string fullTarget = Path.GetFullPath(cleanTarget);
            if (File.Exists(fullTarget))
            {
                if (IsEligibleSourceFile(fullTarget))
                    uniqueFiles.TryAdd(fullTarget, Path.GetDirectoryName(fullTarget) ?? fullTarget);
                continue;
            }

            if (!Directory.Exists(fullTarget))
                continue;

            foreach (string file in EnumerateCSharpFiles(fullTarget, outputRoot))
                uniqueFiles.TryAdd(file, fullTarget);
        }

        return [.. uniqueFiles.OrderBy(static pair => pair.Key, PathComparer)
            .Select(static pair => (pair.Key, pair.Value))];
    }

    private static IEnumerable<string> EnumerateCSharpFiles(string rootDirectory, string? outputRoot)
    {
        Stack<string> directories = new();
        directories.Push(rootDirectory);
        while (directories.Count > 0)
        {
            string current = directories.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(
                    current,
                    "*",
                    new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = false,
                        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
                    });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                AppLogger.Debug($"Skipped inaccessible sweep directory '{current}': {ex.Message}");
                continue;
            }

            foreach (string entry in entries)
            {
                string name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!ExcludedDirectoryNames.Contains(name) &&
                        (outputRoot is null ||
                         PathComparer.Equals(Path.GetFullPath(outputRoot), Path.GetFullPath(rootDirectory)) ||
                         !IsSameOrDescendant(entry, outputRoot)))
                    {
                        directories.Push(entry);
                    }
                }
                else if (IsEligibleSourceFile(entry))
                {
                    yield return Path.GetFullPath(entry);
                }
            }
        }
    }

    private static Dictionary<string, string> ResolveDestinations(
        IReadOnlyList<(string SourceFile, string BaseRoot)> files,
        string? outputRoot)
    {
        Dictionary<string, string> destinations = new(PathComparer);
        if (outputRoot is null)
        {
            foreach ((string sourceFile, _) in files)
                destinations.Add(sourceFile, sourceFile);
            return destinations;
        }

        HashSet<string> usedDestinations = new(PathComparer);
        foreach ((string sourceFile, string baseRoot) in files)
        {
            string destination = ResolveMirrorDestination(sourceFile, baseRoot, outputRoot);
            if (!usedDestinations.Add(destination))
            {
                string extension = Path.GetExtension(destination);
                string stem = Path.GetFileNameWithoutExtension(destination);
                string identity = ComputeSha256(sourceFile)[..8];
                destination = Path.Combine(
                    Path.GetDirectoryName(destination) ?? outputRoot,
                    $"{stem}_{identity}{extension}");
                int suffix = 2;
                while (!usedDestinations.Add(destination))
                {
                    destination = Path.Combine(
                        Path.GetDirectoryName(destination) ?? outputRoot,
                        $"{stem}_{identity}_{suffix++}{extension}");
                }
            }

            destinations.Add(sourceFile, destination);
        }

        return destinations;
    }

    private static string ResolveMirrorDestination(string sourceFile, string baseRoot, string outputRoot)
    {
        string relative = Path.GetRelativePath(baseRoot, sourceFile);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
        {
            relative = Path.GetFileName(sourceFile);
        }

        return Path.GetFullPath(Path.Combine(outputRoot, relative));
    }

    private static bool IsSameOrDescendant(string candidate, string parent)
    {
        string fullCandidate = Path.GetFullPath(candidate)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullParent = Path.GetFullPath(parent)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return PathComparer.Equals(fullCandidate, fullParent) ||
            fullCandidate.StartsWith(fullParent + Path.DirectorySeparatorChar, PathComparison) ||
            fullCandidate.StartsWith(fullParent + Path.AltDirectorySeparatorChar, PathComparison);
    }

    private static bool IsEligibleSourceFile(string path)
    {
        string fileName = Path.GetFileName(path);
        return fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
            !fileName.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) &&
            !fileName.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase) &&
            !fileName.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasSyntaxErrors(string source) =>
        CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))
            .GetDiagnostics()
            .Any(static diagnostic => diagnostic.Severity is DiagnosticSeverity.Error);

    private static string ComputeSha256(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static void ReportProgress(
        IProgress<UsingSweepProgress>? progress,
        int processed,
        int total,
        int modified,
        string currentFile,
        ProgressThrottle throttle)
    {
        if (progress is null)
            return;

        long now = Stopwatch.GetTimestamp();
        long previous = Volatile.Read(ref throttle.LastTimestamp);
        if (processed != 1 && processed != total &&
            Stopwatch.GetElapsedTime(previous, now) < TimeSpan.FromMilliseconds(100))
        {
            return;
        }

        if (Interlocked.CompareExchange(ref throttle.LastTimestamp, now, previous) != previous &&
            processed != total)
        {
            return;
        }

        try
        {
            progress.Report(new UsingSweepProgress(processed, total, modified, currentFile));
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Using sweep progress callback failed.", ex);
        }
    }

    private sealed class ProgressThrottle
    {
        public long LastTimestamp;
    }

    private static async Task WriteTextAtomicAsync(
        string destinationPath,
        string content,
        string encodingSourcePath,
        CancellationToken ct)
    {
        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tempPath = Path.Combine(
            directory ?? Environment.CurrentDirectory,
            $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
        Encoding encoding = DetectTextEncoding(encodingSourcePath);
        try
        {
            await using (FileStream stream = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 65_536,
                FileOptions.Asynchronous))
            {
                await using StreamWriter writer = new(stream, encoding, 65_536, leaveOpen: true);
                await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            if (File.Exists(destinationPath))
                File.Replace(tempPath, destinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            else
                File.Move(tempPath, destinationPath);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception cleanupException) when (cleanupException is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning($"Could not remove staged sweep file '{tempPath}'.", cleanupException);
            }

            throw;
        }
    }

    private static Encoding DetectTextEncoding(string sourcePath)
    {
        if (!File.Exists(sourcePath))
            return Utf8NoBom;

        Span<byte> preamble = stackalloc byte[4];
        using FileStream stream = new(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 4,
            FileOptions.SequentialScan);
        int bytesRead = stream.Read(preamble);
        if (bytesRead >= 4 && preamble[0] == 0x00 && preamble[1] == 0x00 &&
            preamble[2] == 0xFE && preamble[3] == 0xFF)
            return new UTF32Encoding(bigEndian: true, byteOrderMark: true);
        if (bytesRead >= 4 && preamble[0] == 0xFF && preamble[1] == 0xFE &&
            preamble[2] == 0x00 && preamble[3] == 0x00)
            return new UTF32Encoding(bigEndian: false, byteOrderMark: true);
        if (bytesRead >= 3 && preamble[0] == 0xEF && preamble[1] == 0xBB && preamble[2] == 0xBF)
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        if (bytesRead >= 2 && preamble[0] == 0xFE && preamble[1] == 0xFF)
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        if (bytesRead >= 2 && preamble[0] == 0xFF && preamble[1] == 0xFE)
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        return Utf8NoBom;
    }

    private void ReleaseManaged()
    {
        if (Interlocked.Exchange(ref _managedReleased, 1) != 0)
            return;
        if (_ownsBackupManager)
            _backupManager.Dispose();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing && Volatile.Read(ref _managedReleased) == 0)
            {
                if (!_runGate.Wait(DisposeDrainTimeout))
                {
                    AppLogger.Warning("Using placement sweep is still active; deferred resource release until its run exits.");
                    return;
                }

                try
                {
                    ReleaseManaged();
                }
                finally
                {
                    _runGate.Release();
                }
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore()
    {
        await _runGate.WaitAsync().ConfigureAwait(false);
        try
        {
            ReleaseManaged();
        }
        finally
        {
            _runGate.Release();
            await base.DisposeAsyncCore().ConfigureAwait(false);
        }
    }
}
