using BlackStarHydra360.Backup;
using BlackStarHydra360.Core.Lifecycle;
using BlackStarHydra360.Model;
using Microsoft.Extensions.Caching.Memory;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlackStarHydra360.Core.Caching;

// ─────────────────────────────────────────────────────────────────────────────
// Cache key — composite identity of a cached analysis result.
//
//   RuleId      : which rule produced the findings (S4036, MOD001, ...)
//   FilePath    : canonical path of the analyzed file
//   ContentHash : SHA-256 of the file's content at analysis time
//   OptionsHash : SHA-256 of the effective hydra.json rule configuration
// ─────────────────────────────────────────────────────────────────────────────
/// <summary><!-- scaffold -->Scaffold documentation for record CacheKey.</summary>
public readonly record struct CacheKey(
    string RuleId,
    string FilePath,
    string ContentHash,
    string OptionsHash)
{
    private static readonly StringComparison OsPathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer OsPathComparer =
        StringComparer.FromComparison(OsPathComparison);

    /// <summary><!-- scaffold -->Scaffold documentation for method ToComposite.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public string ToComposite() => $"{RuleId}|{FilePath}|{ContentHash}|{OptionsHash}";

    /// <summary><!-- scaffold -->Scaffold documentation for method Equals.</summary>
    /// <param name="other"><!-- scaffold -->Scaffold documentation for CacheKey parameter other.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public bool Equals(CacheKey other) =>
        string.Equals(RuleId, other.RuleId, StringComparison.Ordinal) &&
        string.Equals(FilePath, other.FilePath, OsPathComparison) &&
        string.Equals(ContentHash, other.ContentHash, StringComparison.Ordinal) &&
        string.Equals(OptionsHash, other.OptionsHash, StringComparison.Ordinal);

    /// <summary><!-- scaffold -->Scaffold documentation for method GetHashCode.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the int result.</returns>
    public override int GetHashCode() =>
        HashCode.Combine(
            RuleId is null ? 0 : StringComparer.Ordinal.GetHashCode(RuleId),
            FilePath is null ? 0 : OsPathComparer.GetHashCode(FilePath),
            ContentHash is null ? 0 : StringComparer.Ordinal.GetHashCode(ContentHash),
            OptionsHash is null ? 0 : StringComparer.Ordinal.GetHashCode(OptionsHash));
}

/// <summary><!-- scaffold -->Scaffold documentation for record CachedFindings.</summary>
[method: JsonConstructor]
public sealed record CachedFindings(
    string RuleId,
    string ContentHash,
    string OptionsHash,
    IReadOnlyList<CachedFinding> Findings,
    DateTimeOffset ComputedAtUtc)
{
    /// <summary><!-- scaffold -->Scaffold documentation for constructor CachedFindings.</summary>
    /// <param name="ruleId"><!-- scaffold -->Scaffold documentation for string parameter ruleId.</param>
    /// <param name="contentHash"><!-- scaffold -->Scaffold documentation for string parameter contentHash.</param>
    /// <param name="findings"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;CachedFinding&gt; parameter findings.</param>
    /// <param name="computedAtUtc"><!-- scaffold -->Scaffold documentation for DateTimeOffset parameter computedAtUtc.</param>
    public CachedFindings(
        string ruleId,
        string contentHash,
        IReadOnlyList<CachedFinding> findings,
        DateTimeOffset computedAtUtc)
        : this(ruleId, contentHash, string.Empty, findings, computedAtUtc)
    {
    }
}

/// <summary><!-- scaffold -->Scaffold documentation for record CachedFinding.</summary>
public sealed record CachedFinding(
    int Line,
    int Column,
    string Message,
    string Severity,
    string? ProposedFixHash,
    string RuleId = "",
    string Category = "",
    string SuggestedFix = "",
    bool IsFixable = false,
    bool IsSuppressed = false,
    string IssueType = "Grep");

/// <summary><!-- scaffold -->Scaffold documentation for record FileAuditCacheLookup.</summary>
public readonly record struct FileAuditCacheLookup(
    string ContentHash,
    IReadOnlyList<IssueModel>? Issues);

/// <summary>
/// Two-tier analysis cache for the audit pipeline.
/// <para>
///   L1 — in-memory <see cref="MemoryCache"/>, bounded by estimated byte size,
///        process-local, keyed directly by <see cref="CacheKey"/> struct (zero string allocation).
/// </para>
/// <para>
///   L2 — on-disk gzip-compressed JSON, sharded by the first two hex chars
///        of the content hash and keyed by the hash of the complete CacheKey.
/// </para>
/// </summary>
public sealed class HydraLayeredCache : AsyncDisposableBase
{
    private const long DefaultL1MemoryLimitBytes = 32L * 1024 * 1024;
    private const long MaxL2CompressedFileBytes = 8L * 1024 * 1024;
    private const long MaxL2DecompressedBytes = 32L * 1024 * 1024;
    private const long EstimatedFindingOverheadBytes = 64;
    private const long EstimatedStringOverheadBytes = 24;
    private const int MaxTrackedFilesInIndex = 16384;
    private const int L2WriteStripeCount = 32;

    private static readonly TimeSpan DefaultL1Ttl = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DefaultL2Ttl = TimeSpan.FromDays(7);
    private static readonly TimeSpan L2DrainTimeout = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 32
    };

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    // ─── L1: concrete type per CA1859 ─────────────────────────────────────
    private readonly MemoryCache _l1;
    private readonly long _l1MemoryLimitBytes;

    // ─── L2: disk storage ─────────────────────────────────────────────────
    private readonly string _l2Root;
    private readonly SemaphoreSlim[] _l2WriteStripes = CreateWriteStripes();
    private readonly TimeSpan _l2Ttl;

    // ─── Bounded invalidation index ───────────────────────────────────────
    // filePath -> { CacheKey -> L2 path }. Bounded so long-running sessions
    // never leak memory across extended runs.
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<CacheKey, string>> _l2ByFile =
        new(PathComparer);

    // ─── Metrics (Interlocked-read) ───────────────────────────────────────
    private long _l1Hits;
    private long _l2Hits;
    private long _misses;
    private long _corruptEntriesPurged;
    private long _expiredEntriesPurged;
    private int _managedReleased;

    /// <summary><!-- scaffold -->Scaffold documentation for property L1Hits.</summary>
    public long L1Hits => Interlocked.Read(ref _l1Hits);
    /// <summary><!-- scaffold -->Scaffold documentation for property L2Hits.</summary>
    public long L2Hits => Interlocked.Read(ref _l2Hits);
    /// <summary><!-- scaffold -->Scaffold documentation for property Misses.</summary>
    public long Misses => Interlocked.Read(ref _misses);
    /// <summary><!-- scaffold -->Scaffold documentation for property CorruptEntriesPurged.</summary>
    public long CorruptEntriesPurged => Interlocked.Read(ref _corruptEntriesPurged);
    /// <summary><!-- scaffold -->Scaffold documentation for property ExpiredEntriesPurged.</summary>
    public long ExpiredEntriesPurged => Interlocked.Read(ref _expiredEntriesPurged);
    /// <summary><!-- scaffold -->Scaffold documentation for property ApproximateL1EntryCount.</summary>
    public int ApproximateL1EntryCount => _l1.Count;

    /// <summary><!-- scaffold -->Scaffold documentation for property ApproximateL2FileCount.</summary>
    public int ApproximateL2FileCount
    {
        get
        {
            int indexed = 0;
            foreach (ConcurrentDictionary<CacheKey, string> bucket in _l2ByFile.Values)
                indexed += bucket.Count;

            if (indexed > 0)
                return indexed;

            try
            {
                return Directory.Exists(_l2Root)
                    ? Directory.EnumerateFiles(_l2Root, "*.json.gz", SearchOption.AllDirectories).Count()
                    : 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property HitRatio.</summary>
    public double HitRatio
    {
        get
        {
            long total = L1Hits + L2Hits + Misses;
            return total == 0 ? 0 : (double)(L1Hits + L2Hits) / total;
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for constructor HydraLayeredCache.</summary>
    public HydraLayeredCache()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BlackStarHydra360",
            "analysis-cache"))
    {
    }

    /// <summary><!-- scaffold -->Scaffold documentation for constructor HydraLayeredCache.</summary>
    /// <param name="l2Root"><!-- scaffold -->Scaffold documentation for string parameter l2Root.</param>
    /// <param name="l2Ttl"><!-- scaffold -->Scaffold documentation for TimeSpan? parameter l2Ttl.</param>
    public HydraLayeredCache(string l2Root, TimeSpan? l2Ttl = null)
        : this(l2Root, l2Ttl, DefaultL1MemoryLimitBytes)
    {
    }

    /// <summary><!-- scaffold -->Scaffold documentation for constructor HydraLayeredCache.</summary>
    /// <param name="l2Root"><!-- scaffold -->Scaffold documentation for string parameter l2Root.</param>
    /// <param name="l2Ttl"><!-- scaffold -->Scaffold documentation for TimeSpan? parameter l2Ttl.</param>
    /// <param name="l1MemoryLimitBytes"><!-- scaffold -->Scaffold documentation for long parameter l1MemoryLimitBytes.</param>
    public HydraLayeredCache(string l2Root, TimeSpan? l2Ttl, long l1MemoryLimitBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(l2Root);

        _l2Root = l2Root;
        _l2Ttl = l2Ttl ?? DefaultL2Ttl;
        _l1MemoryLimitBytes = Math.Max(1024L * 1024, l1MemoryLimitBytes);

        _l1 = new MemoryCache(new MemoryCacheOptions
        {
            SizeLimit = _l1MemoryLimitBytes,
            ExpirationScanFrequency = TimeSpan.FromMinutes(2),
            CompactionPercentage = 0.10,
        });

        Directory.CreateDirectory(_l2Root);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method GetMetricsSnapshot.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the CacheMetricsSnapshot result.</returns>
    public CacheMetricsSnapshot GetMetricsSnapshot() =>
        new(
            L1Hits: L1Hits,
            L2Hits: L2Hits,
            Misses: Misses,
            HitRatio: HitRatio,
            ApproximateL1Entries: ApproximateL1EntryCount,
            TrackedL2Files: _l2ByFile.Count,
            CorruptEntriesPurged: CorruptEntriesPurged,
            ExpiredEntriesPurged: ExpiredEntriesPurged);

    /// <summary>
    /// SHA-256 of a file using an explicit <see cref="FileStream"/> with sequential scan hints.
    /// </summary>
    public static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ct.ThrowIfCancellationRequested();

        await using FileStream stream = new(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 16384,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method TryGetFileIssuesAsync.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <param name="auditorTag"><!-- scaffold -->Scaffold documentation for string parameter auditorTag.</param>
    /// <param name="optionsHash"><!-- scaffold -->Scaffold documentation for string parameter optionsHash.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the ValueTask&lt;FileAuditCacheLookup&gt; result.</returns>
    public async ValueTask<FileAuditCacheLookup> TryGetFileIssuesAsync(
        string filePath,
        string auditorTag,
        string optionsHash,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(auditorTag);
        ArgumentException.ThrowIfNullOrWhiteSpace(optionsHash);
        ThrowIfDisposed();

        string fullPath = Path.GetFullPath(filePath);
        string contentHash;
        try
        {
            contentHash = await ComputeFileSha256Async(fullPath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AppLogger.Warning($"Persistent audit cache could not fingerprint '{fullPath}'.", ex);
            return new FileAuditCacheLookup(string.Empty, null);
        }

        CacheKey key = new(auditorTag, fullPath, contentHash, optionsHash);
        CachedFindings? cached = await TryGetAsync(key, ct).ConfigureAwait(false);
        if (cached is null)
            return new FileAuditCacheLookup(contentHash, null);

        try
        {
            string[] lines = await File.ReadAllLinesAsync(fullPath, ct).ConfigureAwait(false);
            IssueModel[] issues = cached.Findings
                .Select(finding => new IssueModel
                {
                    RuleId = finding.RuleId,
                    FilePath = fullPath,
                    LineNumber = finding.Line,
                    Column = finding.Column,
                    Category = finding.Category,
                    Description = finding.Message,
                    Severity = IssueModel.ParseSeverity(finding.Severity),
                    IsSuppressed = finding.IsSuppressed,
                    CodeSnippet = GetSourceSnippet(lines, finding.Line),
                    SuggestedFix = finding.SuggestedFix,
                    IsFixable = finding.IsFixable,
                    IssueType = finding.IssueType
                })
                .ToArray();

            return new FileAuditCacheLookup(contentHash, issues);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AppLogger.Warning($"Persistent audit cache could not hydrate findings for '{fullPath}'.", ex);
            return new FileAuditCacheLookup(contentHash, null);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method SetFileIssuesAsync.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <param name="auditorTag"><!-- scaffold -->Scaffold documentation for string parameter auditorTag.</param>
    /// <param name="optionsHash"><!-- scaffold -->Scaffold documentation for string parameter optionsHash.</param>
    /// <param name="expectedContentHash"><!-- scaffold -->Scaffold documentation for string parameter expectedContentHash.</param>
    /// <param name="issues"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;IssueModel&gt; parameter issues.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the ValueTask result.</returns>
    public async ValueTask SetFileIssuesAsync(
        string filePath,
        string auditorTag,
        string optionsHash,
        string expectedContentHash,
        IReadOnlyList<IssueModel> issues,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(auditorTag);
        ArgumentException.ThrowIfNullOrWhiteSpace(optionsHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedContentHash);
        ArgumentNullException.ThrowIfNull(issues);
        ThrowIfDisposed();

        string fullPath = Path.GetFullPath(filePath);
        string currentHash;
        try
        {
            currentHash = await ComputeFileSha256Async(fullPath, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            AppLogger.Warning($"Persistent audit cache could not validate '{fullPath}' after scanning.", ex);
            return;
        }

        if (!string.Equals(currentHash, expectedContentHash, StringComparison.Ordinal))
        {
            AppLogger.Warning($"Persistent audit cache skipped '{fullPath}' because the file changed during analysis.");
            return;
        }

        CachedFinding[] findings = issues
            .Select(static issue => new CachedFinding(
                issue.LineNumber,
                issue.Column,
                issue.Description,
                issue.Severity.ToLabel(),
                null,
                issue.RuleId,
                issue.Category,
                issue.SuggestedFix,
                issue.IsFixable,
                issue.IsSuppressed,
                issue.IssueType))
            .ToArray();
        CachedFindings cached = new(
            auditorTag,
            currentHash,
            optionsHash,
            findings,
            DateTimeOffset.UtcNow);

        await SetAsync(new CacheKey(auditorTag, fullPath, currentHash, optionsHash), cached, ct)
            .ConfigureAwait(false);
    }

    private static string GetSourceSnippet(string[] lines, int lineNumber)
    {
        if (lineNumber <= 0 || lineNumber > lines.Length)
            return string.Empty;

        string line = lines[lineNumber - 1].Trim();
        return line.Length <= 120 ? line : line[..120];
    }

    // ─── Read path ────────────────────────────────────────────────────────
    /// <summary><!-- scaffold -->Scaffold documentation for method TryGetAsync.</summary>
    /// <param name="key"><!-- scaffold -->Scaffold documentation for CacheKey parameter key.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the ValueTask&lt;CachedFindings?&gt; result.</returns>
    public async ValueTask<CachedFindings?> TryGetAsync(CacheKey key, CancellationToken ct)
    {
        ThrowIfDisposed();

        // L1 fast path — struct key avoids string allocation on every lookup.
        if (_l1.TryGetValue<CachedFindings>(key, out var hit) && hit is not null)
        {
            Interlocked.Increment(ref _l1Hits);
            return hit;
        }

        // L2 slow path — does NOT call Directory.CreateDirectory on read misses.
        string path = L2PathFor(key, createShardDirectory: false);
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

        try
        {
            FileInfo fileInfo = new(path);
            if (!fileInfo.Exists)
            {
                Interlocked.Increment(ref _misses);
                return null;
            }

            if (fileInfo.Length is 0 or > MaxL2CompressedFileBytes)
            {
                PurgeCorruptL2Entry(key, path);
                Interlocked.Increment(ref _misses);
                return null;
            }

            if (IsExpiredTimestamp(fileInfo.LastWriteTimeUtc, nowUtc))
            {
                PurgeExpiredL2Entry(key, path);
                Interlocked.Increment(ref _misses);
                return null;
            }

            await using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var gz = new GZipStream(fs, CompressionMode.Decompress);
            await using var bounded = new BoundedReadStream(gz, MaxL2DecompressedBytes);

            var cached = await JsonSerializer
                .DeserializeAsync<CachedFindings>(bounded, SerializerOptions, ct)
                .ConfigureAwait(false);

            string expectedOptionsHash = key.OptionsHash ?? string.Empty;
            string actualOptionsHash = cached?.OptionsHash ?? string.Empty;

            if (cached is null ||
                !string.Equals(cached.RuleId, key.RuleId, StringComparison.Ordinal) ||
                !string.Equals(cached.ContentHash, key.ContentHash, StringComparison.Ordinal) ||
                !string.Equals(actualOptionsHash, expectedOptionsHash, StringComparison.Ordinal))
            {
                PurgeCorruptL2Entry(key, path);
                Interlocked.Increment(ref _misses);
                return null;
            }

            if (IsExpiredTimestamp(cached.ComputedAtUtc, nowUtc))
            {
                PurgeExpiredL2Entry(key, path);
                Interlocked.Increment(ref _misses);
                return null;
            }

            SetL1Entry(key, cached);
            TrackL2Index(key, path);

            Interlocked.Increment(ref _l2Hits);
            return cached;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            // Corrupt, locked, or partially-written entry — drop and treat as miss.
            PurgeCorruptL2Entry(key, path);
            Interlocked.Increment(ref _misses);
            return null;
        }
    }

    // ─── Write path ───────────────────────────────────────────────────────
    /// <summary><!-- scaffold -->Scaffold documentation for method SetAsync.</summary>
    /// <param name="key"><!-- scaffold -->Scaffold documentation for CacheKey parameter key.</param>
    /// <param name="value"><!-- scaffold -->Scaffold documentation for CachedFindings parameter value.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the ValueTask result.</returns>
    public async ValueTask SetAsync(CacheKey key, CachedFindings value, CancellationToken ct)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(value);

        SetL1Entry(key, value);

        string finalPath = L2PathFor(key, createShardDirectory: false);
        SemaphoreSlim stripeGate = GetStripeGateForPath(finalPath);

        await stripeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _managedReleased) != 0)
                return;

            string? shardDir = Path.GetDirectoryName(finalPath);
            if (!string.IsNullOrEmpty(shardDir))
                Directory.CreateDirectory(shardDir);

            string tempPath = string.Create(
                CultureInfo.InvariantCulture,
                $"{finalPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

            try
            {
                await using (var fs = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
                {
                    await JsonSerializer
                        .SerializeAsync(gz, value, SerializerOptions, ct)
                        .ConfigureAwait(false);
                }

                // Atomic promote — never leave a half-written file at finalPath.
                File.Move(tempPath, finalPath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }

            TrackL2Index(key, finalPath);
        }
        finally
        {
            stripeGate.Release();
        }
    }

    // ─── Invalidation ─────────────────────────────────────────────────────
    /// <summary>
    /// Evicts every cached entry for <paramref name="filePath"/> from both tiers.
    /// </summary>
    public ValueTask InvalidateFileAsync(string filePath, CancellationToken ct)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ct.ThrowIfCancellationRequested();

        if (!_l2ByFile.TryRemove(filePath, out var entries))
        {
            return ValueTask.CompletedTask;
        }

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            _l1.Remove(entry.Key);
            TryDeleteFile(entry.Value);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ClearL1.</summary>
    public void ClearL1()
    {
        ThrowIfDisposed();
        _l1.Compact(1.0);
    }

    /// <summary>
    /// Best-effort background sweep of L2 entries older than the configured TTL and orphaned temp files.
    /// </summary>
    public Task SweepExpiredAsync(CancellationToken ct)
    {
        ThrowIfDisposed();
        return Task.Run(() => SweepExpiredCore(ct), ct);
    }

    private void SweepExpiredCore(CancellationToken ct)
    {
        if (Volatile.Read(ref _managedReleased) != 0 || !Directory.Exists(_l2Root))
            return;

        DateTime cutoffUtc = (DateTimeOffset.UtcNow - _l2Ttl).UtcDateTime;
        DateTime orphanTempCutoffUtc = DateTime.UtcNow.AddMinutes(-15);

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        HashSet<string>? deletedPaths = null;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(_l2Root, "*", options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (string file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _managedReleased) != 0)
                return;

            try
            {
                if (file.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase))
                {
                    if (_l2Ttl > TimeSpan.Zero && File.GetLastWriteTimeUtc(file) < cutoffUtc)
                    {
                        File.Delete(file);
                        Interlocked.Increment(ref _expiredEntriesPurged);
                        deletedPaths ??= new HashSet<string>(PathComparer);
                        deletedPaths.Add(file);
                    }
                }
                else if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    if (File.GetLastWriteTimeUtc(file) < orphanTempCutoffUtc)
                        File.Delete(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort — another process may hold the file.
            }
        }

        if (deletedPaths is not null)
        {
            foreach (var (trackedFile, bucket) in _l2ByFile)
            {
                foreach (var (key, l2Path) in bucket)
                {
                    if (deletedPaths.Contains(l2Path))
                    {
                        bucket.TryRemove(key, out _);
                        _l1.Remove(key);
                    }
                }

                if (bucket.IsEmpty)
                    _l2ByFile.TryRemove(trackedFile, out _);
            }
        }

        PruneEmptyShardDirectories(ct);
    }

    private void PruneEmptyShardDirectories(CancellationToken ct)
    {
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(_l2Root, "*", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir, recursive: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Directory may have received a concurrent write.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore root enumeration races during shutdown.
        }
    }

    // ─── L1 & Index Helpers ───────────────────────────────────────────────
    private bool IsExpiredTimestamp(DateTimeOffset entryTimestampUtc, DateTimeOffset nowUtc) =>
        _l2Ttl > TimeSpan.Zero && (nowUtc - entryTimestampUtc) > _l2Ttl;

    private void PurgeExpiredL2Entry(CacheKey key, string path)
    {
        _l1.Remove(key);
        UntrackL2Index(key);
        TryDeleteFile(path);
        Interlocked.Increment(ref _expiredEntriesPurged);
    }

    private void PurgeCorruptL2Entry(CacheKey key, string path)
    {
        _l1.Remove(key);
        UntrackL2Index(key);
        TryDeleteFile(path);
        Interlocked.Increment(ref _corruptEntriesPurged);
    }

    private void UntrackL2Index(CacheKey key)
    {
        if (string.IsNullOrEmpty(key.FilePath))
            return;

        if (_l2ByFile.TryGetValue(key.FilePath, out var bucket))
        {
            bucket.TryRemove(key, out _);
            if (bucket.IsEmpty)
                _l2ByFile.TryRemove(key.FilePath, out _);
        }
    }

    private void SetL1Entry(CacheKey key, CachedFindings value)
    {
        if (Volatile.Read(ref _managedReleased) != 0)
            return;

        long estimatedBytes = EstimateCachedFindingsBytes(value);
        if (estimatedBytes > _l1MemoryLimitBytes)
        {
            _l1.Remove(key);
            return;
        }

        var options = new MemoryCacheEntryOptions
        {
            Size = estimatedBytes,
            AbsoluteExpirationRelativeToNow = DefaultL1Ttl,
        };
        _l1.Set(key, value, options);
    }

    private static long EstimateCachedFindingsBytes(CachedFindings value)
    {
        long estimatedBytes = 256 + EstimateStringBytes(value.RuleId) +
                              EstimateStringBytes(value.ContentHash) + EstimateStringBytes(value.OptionsHash);
        foreach (CachedFinding finding in value.Findings)
        {
            if (finding is null)
                continue;

            estimatedBytes += EstimatedFindingOverheadBytes +
                              EstimateStringBytes(finding.Message) +
                              EstimateStringBytes(finding.Severity) +
                              EstimateStringBytes(finding.ProposedFixHash);
        }
        return estimatedBytes;
    }

    private static long EstimateStringBytes(string? value) =>
        value is null ? 0 : EstimatedStringOverheadBytes + ((long)value.Length * sizeof(char));

    private void TrackL2Index(CacheKey key, string finalPath)
    {
        if (Volatile.Read(ref _managedReleased) != 0 || string.IsNullOrEmpty(key.FilePath))
            return;

        if (_l2ByFile.Count >= MaxTrackedFilesInIndex && !_l2ByFile.ContainsKey(key.FilePath))
        {
            // Shed ~10% of tracked file buckets so the index remains strictly bounded.
            int toDrop = Math.Max(1, MaxTrackedFilesInIndex / 10);
            foreach (string existingFile in _l2ByFile.Keys)
            {
                if (toDrop-- <= 0)
                    break;
                _l2ByFile.TryRemove(existingFile, out _);
            }
        }

        var fileIndex = _l2ByFile.GetOrAdd(
            key.FilePath,
            static _ => new ConcurrentDictionary<CacheKey, string>());
        fileIndex[key] = finalPath;

        if (Volatile.Read(ref _managedReleased) != 0)
            _l2ByFile.Clear();
    }

    // ─── Path helpers ─────────────────────────────────────────────────────
    private string L2PathFor(CacheKey key, bool createShardDirectory)
    {
        string contentHash = SanitizeHex(key.ContentHash, fallback: "00000000");
        string ruleSlug = SanitizeRuleId(key.RuleId);

        string shard = contentHash.Length >= 2 ? contentHash[..2] : "00";
        string shardDir = Path.Combine(_l2Root, shard);

        if (createShardDirectory)
            Directory.CreateDirectory(shardDir);

        string keyHash = ComputeCacheKeyHash(key);
        string fileName = $"{ruleSlug}_{keyHash}.json.gz";
        return Path.Combine(shardDir, fileName);
    }

    private static string ComputeCacheKeyHash(CacheKey key)
    {
        string ruleId = key.RuleId ?? string.Empty;
        string rawPath = key.FilePath ?? string.Empty;
        string normalizedPath = PathComparison == StringComparison.OrdinalIgnoreCase
            ? rawPath.ToUpperInvariant()
            : rawPath;
        string contentHash = key.ContentHash ?? string.Empty;
        string optionsHash = key.OptionsHash ?? string.Empty;

        string identity = string.Concat(
            ruleId.Length.ToString(CultureInfo.InvariantCulture), ":", ruleId,
            normalizedPath.Length.ToString(CultureInfo.InvariantCulture), ":", normalizedPath,
            contentHash.Length.ToString(CultureInfo.InvariantCulture), ":", contentHash,
            optionsHash.Length.ToString(CultureInfo.InvariantCulture), ":", optionsHash);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static string SanitizeRuleId(string s)
    {
        if (string.IsNullOrEmpty(s))
            return "RULE";

        Span<char> buffer = s.Length <= 64 ? stackalloc char[s.Length] : new char[s.Length];
        int written = 0;
        foreach (char c in s)
        {
            buffer[written++] = char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_';
        }
        return new string(buffer[..written]);
    }

    private static string SanitizeHex(string s, string fallback)
    {
        if (string.IsNullOrEmpty(s))
            return fallback;

        int len = Math.Min(s.Length, 64);
        Span<char> buffer = stackalloc char[len];
        int written = 0;
        for (int i = 0; i < len; i++)
        {
            char c = s[i];
            if (char.IsAsciiHexDigit(c))
                buffer[written++] = char.ToLowerInvariant(c);
        }
        return written > 0 ? new string(buffer[..written]) : fallback;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Another process holds the file — TTL sweep will retry.
        }
        catch (UnauthorizedAccessException)
        {
            // Read-only media or ACL denial — nothing actionable here.
        }
    }

    private static SemaphoreSlim[] CreateWriteStripes()
    {
        SemaphoreSlim[] stripes = new SemaphoreSlim[L2WriteStripeCount];
        for (int i = 0; i < stripes.Length; i++)
            stripes[i] = new SemaphoreSlim(1, 1);
        return stripes;
    }

    private SemaphoreSlim GetStripeGateForPath(string path)
    {
        int index = (PathComparer.GetHashCode(path) & int.MaxValue) % L2WriteStripeCount;
        return _l2WriteStripes[index];
    }

    // ─── Disposal — both paths release cache resources exactly once ───────
    private void ReleaseManaged()
    {
        if (Interlocked.Exchange(ref _managedReleased, 1) != 0)
            return;

        _l2ByFile.Clear();
        _l1.Dispose();
        // Keep stripe semaphores alive so in-flight writers can always release safely after disposal.
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    /// <param name="disposing"><!-- scaffold -->Scaffold documentation for bool parameter disposing.</param>
    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing && Volatile.Read(ref _managedReleased) == 0)
            {
                int acquiredCount = 0;
                long deadlineTicks = Environment.TickCount64 + (long)L2DrainTimeout.TotalMilliseconds;

                try
                {
                    for (int i = 0; i < _l2WriteStripes.Length; i++)
                    {
                        int remainingMs = (int)Math.Max(0, deadlineTicks - Environment.TickCount64);
                        if (!_l2WriteStripes[i].Wait(remainingMs))
                            break;
                        acquiredCount++;
                    }

                    ReleaseManaged();
                }
                finally
                {
                    for (int i = 0; i < acquiredCount; i++)
                        _l2WriteStripes[i].Release();
                }
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method DisposeAsyncCore.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the ValueTask result.</returns>
    protected override async ValueTask DisposeAsyncCore()
    {
        int acquiredCount = 0;
        long deadlineTicks = Environment.TickCount64 + (long)L2DrainTimeout.TotalMilliseconds;

        try
        {
            if (Volatile.Read(ref _managedReleased) == 0)
            {
                for (int i = 0; i < _l2WriteStripes.Length; i++)
                {
                    int remainingMs = (int)Math.Max(0, deadlineTicks - Environment.TickCount64);
                    if (!await _l2WriteStripes[i].WaitAsync(remainingMs).ConfigureAwait(false))
                        break;
                    acquiredCount++;
                }
            }

            ReleaseManaged();
        }
        finally
        {
            for (int i = 0; i < acquiredCount; i++)
                _l2WriteStripes[i].Release();

            await base.DisposeAsyncCore().ConfigureAwait(false);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for record CacheMetricsSnapshot.</summary>
    public readonly record struct CacheMetricsSnapshot(
        long L1Hits,
        long L2Hits,
        long Misses,
        double HitRatio,
        int ApproximateL1Entries,
        int TrackedL2Files,
        long CorruptEntriesPurged,
        long ExpiredEntriesPurged);

    private sealed class BoundedReadStream(Stream inner, long maxBytes) : Stream
    {
        private long _bytesRead;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _bytesRead;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            AdvanceAndValidate(read);
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            AdvanceAndValidate(read);
            return read;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            int read = await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            AdvanceAndValidate(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            AdvanceAndValidate(read);
            return read;
        }

        private void AdvanceAndValidate(int bytesRead)
        {
            if (bytesRead <= 0)
                return;

            _bytesRead += bytesRead;
            if (_bytesRead > maxBytes)
                throw new InvalidDataException($"Decompressed L2 cache entry exceeded maximum allowed size of {maxBytes} bytes.");
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}