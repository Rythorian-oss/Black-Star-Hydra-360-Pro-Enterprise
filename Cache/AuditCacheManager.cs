using BlackStarHydra360.Backup;
using BlackStarHydra360.Core.IO;
using BlackStarHydra360.Model;
using Microsoft.CodeAnalysis;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BlackStarHydra360.Cache;

/// <summary>
/// Thread-safe, bounded LRU + content-fingerprint-validated cache for audit results,
/// compiled Regex patterns, and Roslyn MetadataReferences.
/// </summary>
public sealed class AuditCacheManager(int maxEntries = 4000, long maxHeapBytes = 128L * 1024 * 1024)
    : IDisposable, IAsyncDisposable
{
    private const int MaxRegexPoolEntries = 1024;
    private const long EstimatedIssueBytes = 320;
    private const long EstimatedEntryOverheadBytes = 256;
    private const long EstimatedStringOverheadBytes = 24;

    private static readonly TimeSpan DefaultRegexTimeout = TimeSpan.FromMilliseconds(500);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    private readonly ConcurrentDictionary<CacheKey, CacheEntry> _issueCache = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<CacheKey, byte>> _keysByFile = new(PathComparer);
    private readonly ConcurrentDictionary<RegexKey, Regex> _regexPool = new();
    private readonly object _cacheSync = new();

    private readonly Lazy<ImmutableArray<MetadataReference>> _sharedMetadataReferences = new(
        LoadDefaultContextReferences,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly int _maxEntries = Math.Max(100, maxEntries);
    private readonly long _maxCacheBytes = Math.Max(16L * 1024 * 1024, maxHeapBytes);

    private long _estimatedCacheBytes;
    private long _cacheHits;
    private long _cacheMisses;
    private long _evictionCount;
    /// <summary><!-- scaffold -->Scaffold documentation for field _evictionInProgress.</summary>
    private int _evictionInProgress;
    private int _regexEvictionInProgress;
    /// <summary><!-- scaffold -->Scaffold documentation for field _disposed.</summary>
    private int _disposed;

    /// <summary><!-- scaffold -->Scaffold documentation for property CachedFileCount.</summary>
    public int CachedFileCount => _issueCache.Count;

    /// <summary><!-- scaffold -->Scaffold documentation for property RegexPoolCount.</summary>
    public int RegexPoolCount => _regexPool.Count;

    /// <summary><!-- scaffold -->Scaffold documentation for property EstimatedCacheBytes.</summary>
    public long EstimatedCacheBytes => Volatile.Read(ref _estimatedCacheBytes);

    /// <summary><!-- scaffold -->Scaffold documentation for property CacheHits.</summary>
    public long CacheHits => Interlocked.Read(ref _cacheHits);

    /// <summary><!-- scaffold -->Scaffold documentation for property CacheMisses.</summary>
    public long CacheMisses => Interlocked.Read(ref _cacheMisses);

    /// <summary><!-- scaffold -->Scaffold documentation for property EvictionCount.</summary>
    public long EvictionCount => Interlocked.Read(ref _evictionCount);

    /// <summary><!-- scaffold -->Scaffold documentation for property HitRate.</summary>
    public double HitRate
    {
        get
        {
            long hits = CacheHits;
            long total = hits + CacheMisses;
            return total == 0 ? 0.0 : (double)hits / total;
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property SharedMetadataReferences.</summary>
    public ImmutableArray<MetadataReference> SharedMetadataReferences
    {
        get
        {
            ThrowIfDisposed();
            return _sharedMetadataReferences.Value;
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method GetStatistics.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the CacheStatistics result.</returns>
    public CacheStatistics GetStatistics() =>
        new(
            CachedEntries: _issueCache.Count,
            TrackedFiles: _keysByFile.Count,
            RegexPoolEntries: _regexPool.Count,
            EstimatedCacheBytes: EstimatedCacheBytes,
            MaxCacheBytes: _maxCacheBytes,
            MaxEntries: _maxEntries,
            Hits: CacheHits,
            Misses: CacheMisses,
            Evictions: EvictionCount,
            HitRate: HitRate);

    /// <summary><!-- scaffold -->Scaffold documentation for method GetOrAddRegex.</summary>
    /// <param name="pattern"><!-- scaffold -->Scaffold documentation for string parameter pattern.</param>
    /// <param name="options"><!-- scaffold -->Scaffold documentation for RegexOptions parameter options.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Regex result.</returns>
    public Regex GetOrAddRegex(string pattern, RegexOptions options = RegexOptions.Compiled)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ThrowIfDisposed();

        RegexKey key = new(pattern, options);
        if (_regexPool.TryGetValue(key, out Regex? existing))
            return existing;

        if (_regexPool.Count >= MaxRegexPoolEntries &&
            Interlocked.CompareExchange(ref _regexEvictionInProgress, 1, 0) == 0)
        {
            try
            {
                if (_regexPool.Count >= MaxRegexPoolEntries)
                {
                    int toRemove = Math.Max(1, MaxRegexPoolEntries / 4);
                    foreach (RegexKey candidate in _regexPool.Keys)
                    {
                        if (toRemove-- <= 0)
                            break;
                        _regexPool.TryRemove(candidate, out _);
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _regexEvictionInProgress, 0);
            }
        }

        Regex compiled = _regexPool.GetOrAdd(
            key,
            static k => new Regex(k.Pattern, k.Options, DefaultRegexTimeout));

        if (Volatile.Read(ref _disposed) != 0)
            _regexPool.TryRemove(key, out _);

        return compiled;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method TryGetCachedIssues.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <param name="auditorTag"><!-- scaffold -->Scaffold documentation for string parameter auditorTag.</param>
    /// <param name="issues"><!-- scaffold -->Scaffold documentation for List&lt;IssueModel&gt; parameter issues.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public bool TryGetCachedIssues(string filePath, string auditorTag, out List<IssueModel> issues)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(auditorTag);
        ThrowIfDisposed();

        issues = [];

        string cleanPath = PathHelper.SanitizePath(filePath);
        CacheKey key = new(cleanPath, auditorTag);
        if (!_issueCache.TryGetValue(key, out CacheEntry? entry))
        {
            Interlocked.Increment(ref _cacheMisses);
            return false;
        }

        if (!FileFingerprint.TryCapture(cleanPath, out FileFingerprint currentFingerprint) ||
            !entry.Fingerprint.Matches(currentFingerprint))
        {
            RemoveEntryIfMatch(key, entry);
            Interlocked.Increment(ref _cacheMisses);
            return false;
        }

        entry.Touch();
        Interlocked.Increment(ref _cacheHits);
        issues = [.. entry.Issues];
        return true;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method SetCachedIssues.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <param name="auditorTag"><!-- scaffold -->Scaffold documentation for string parameter auditorTag.</param>
    /// <param name="issues"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;IssueModel&gt; parameter issues.</param>
    public void SetCachedIssues(string filePath, string auditorTag, IReadOnlyList<IssueModel> issues)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(auditorTag);
        ArgumentNullException.ThrowIfNull(issues);
        ThrowIfDisposed();

        string cleanPath = PathHelper.SanitizePath(filePath);
        if (!FileFingerprint.TryCapture(cleanPath, out FileFingerprint fingerprint))
            return;

        CacheKey key = new(cleanPath, auditorTag);
        ImmutableArray<IssueModel> snapshot = [.. issues];
        long entryBytes = EstimateEntryBytes(cleanPath, auditorTag, snapshot);

        if (entryBytes > _maxCacheBytes)
        {
            RemoveEntry(key);
            return;
        }

        CacheEntry newEntry = new(
            fingerprint,
            snapshot,
            entryBytes);

        lock (_cacheSync)
        {
            ThrowIfDisposed();
            if (_issueCache.TryGetValue(key, out CacheEntry? existing))
            {
                _issueCache[key] = newEntry;
                Interlocked.Add(ref _estimatedCacheBytes, newEntry.EstimatedBytes - existing.EstimatedBytes);
            }
            else if (_issueCache.TryAdd(key, newEntry))
            {
                Interlocked.Add(ref _estimatedCacheBytes, newEntry.EstimatedBytes);
                var bucket = _keysByFile.GetOrAdd(cleanPath, static _ => new ConcurrentDictionary<CacheKey, byte>());
                bucket.TryAdd(key, 0);
            }
        }

        EnforceMemoryBounds();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method InvalidateFile.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    public void InvalidateFile(string filePath)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(filePath))
            return;

        string cleanPath = PathHelper.SanitizePath(filePath);
        lock (_cacheSync)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            if (_keysByFile.TryRemove(cleanPath, out var bucket))
            {
                foreach (CacheKey key in bucket.Keys)
                {
                    RemoveEntryLocked(key);
                }
            }
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method InvalidateDirectory.</summary>
    /// <param name="directoryPath"><!-- scaffold -->Scaffold documentation for string parameter directoryPath.</param>
    public void InvalidateDirectory(string directoryPath)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrWhiteSpace(directoryPath))
            return;

        string cleanDir = PathHelper.SanitizePath(directoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (cleanDir.Length == 0)
            return;

        string dirPrefix = cleanDir + Path.DirectorySeparatorChar;
        string altPrefix = cleanDir + Path.AltDirectorySeparatorChar;

        lock (_cacheSync)
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;

            List<string>? matchingFiles = null;
            foreach (string trackedFile in _keysByFile.Keys)
            {
                if (trackedFile.Equals(cleanDir, PathComparison) ||
                    trackedFile.StartsWith(dirPrefix, PathComparison) ||
                    trackedFile.StartsWith(altPrefix, PathComparison))
                {
                    matchingFiles ??= [];
                    matchingFiles.Add(trackedFile);
                }
            }

            if (matchingFiles is null)
                return;

            foreach (string file in matchingFiles)
            {
                if (_keysByFile.TryRemove(file, out var bucket))
                {
                    foreach (CacheKey key in bucket.Keys)
                    {
                        RemoveEntryLocked(key);
                    }
                }
            }
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Clear.</summary>
    public void Clear()
    {
        lock (_cacheSync)
        {
            _issueCache.Clear();
            _keysByFile.Clear();
            _regexPool.Clear();
            Interlocked.Exchange(ref _estimatedCacheBytes, 0);
        }
    }

    private void RemoveEntry(CacheKey key)
    {
        lock (_cacheSync)
        {
            RemoveEntryLocked(key);
        }
    }

    private void RemoveEntryIfMatch(CacheKey key, CacheEntry expectedEntry)
    {
        lock (_cacheSync)
        {
            if (_issueCache.TryGetValue(key, out CacheEntry? current) && ReferenceEquals(current, expectedEntry))
            {
                RemoveEntryLocked(key);
            }
        }
    }

    private bool RemoveEntryLocked(CacheKey key)
    {
        if (!_issueCache.TryRemove(key, out CacheEntry? removed))
            return false;

        long updatedBytes = Interlocked.Add(ref _estimatedCacheBytes, -removed.EstimatedBytes);
        if (updatedBytes < 0)
            Interlocked.Exchange(ref _estimatedCacheBytes, 0);

        if (_keysByFile.TryGetValue(key.FilePath, out var bucket))
        {
            bucket.TryRemove(key, out _);
            if (bucket.IsEmpty)
                _keysByFile.TryRemove(key.FilePath, out _);
        }

        return true;
    }

    private void EnforceMemoryBounds()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;

        if (_issueCache.Count <= _maxEntries &&
            Volatile.Read(ref _estimatedCacheBytes) <= _maxCacheBytes)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _evictionInProgress, 1, 0) != 0)
            return;

        try
        {
            int targetCount = (int)(_maxEntries * 0.75);
            long targetBytes = (long)(_maxCacheBytes * 0.75);

            while (Volatile.Read(ref _disposed) == 0)
            {
                int currentCount = _issueCache.Count;
                long currentBytes = Volatile.Read(ref _estimatedCacheBytes);

                if (currentCount == 0 || (currentCount <= _maxEntries && currentBytes <= _maxCacheBytes))
                    break;

                int countExcess = Math.Max(0, currentCount - targetCount);
                int toRemove = Math.Max(1, Math.Max(countExcess, currentCount / 4));

                PriorityQueue<CacheKey, long> oldestHeap = new(toRemove + 1);

                foreach (var kvp in _issueCache)
                {
                    long accessed = kvp.Value.LastAccessedTicks;
                    if (oldestHeap.Count < toRemove)
                    {
                        oldestHeap.Enqueue(kvp.Key, -accessed);
                    }
                    else if (oldestHeap.TryPeek(out _, out long negatedHeadTicks) && accessed < -negatedHeadTicks)
                    {
                        oldestHeap.DequeueEnqueue(kvp.Key, -accessed);
                    }
                }

                if (oldestHeap.Count == 0)
                    break;

                int evictedThisRound = 0;
                lock (_cacheSync)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                        break;

                    while (oldestHeap.TryDequeue(out CacheKey oldestKey, out _))
                    {
                        if (RemoveEntryLocked(oldestKey))
                            evictedThisRound++;
                    }
                }

                if (evictedThisRound == 0)
                    break;

                Interlocked.Add(ref _evictionCount, evictedThisRound);

                if (_issueCache.Count <= targetCount && Volatile.Read(ref _estimatedCacheBytes) <= targetBytes)
                    break;
            }
        }
        finally
        {
            Volatile.Write(ref _evictionInProgress, 0);
        }
    }

    private static long EstimateEntryBytes(string path, string tag, ImmutableArray<IssueModel> issues)
    {
        long bytes = EstimatedEntryOverheadBytes +
                     EstimateStringBytes(path) +
                     EstimateStringBytes(tag) +
                     ((long)issues.Length * IntPtr.Size);

        foreach (IssueModel issue in issues)
        {
            if (issue is null)
                continue;

            bytes += EstimatedIssueBytes +
                     EstimateStringBytes(issue.RuleId) +
                     EstimateStringBytes(issue.FilePath) +
                     EstimateStringBytes(issue.Category) +
                     EstimateStringBytes(issue.Description) +
                     EstimateStringBytes(issue.CodeSnippet) +
                     EstimateStringBytes(issue.SuggestedFix) +
                     EstimateStringBytes(issue.IssueType);
        }
        return bytes;
    }

    private static long EstimateStringBytes(string? value) =>
        value is null ? 0 : EstimatedStringOverheadBytes + ((long)value.Length * sizeof(char));

    private static ImmutableArray<MetadataReference> LoadDefaultContextReferences()
    {
        var builder = ImmutableArray.CreateBuilder<MetadataReference>();

        foreach (var assembly in AssemblyLoadContext.Default.Assemblies)
        {
            if (assembly.IsDynamic ||
                string.IsNullOrWhiteSpace(assembly.Location) ||
                !File.Exists(assembly.Location))
            {
                continue;
            }

            try
            {
                builder.Add(MetadataReference.CreateFromFile(assembly.Location));
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                AppLogger.Debug($"Skipping metadata reference '{assembly.Location}'.", ex);
            }
        }

        return builder.ToImmutable();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ThrowIfDisposed.</summary>
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Clear();
        GC.SuppressFinalize(this);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method DisposeAsync.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the ValueTask result.</returns>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for record CacheStatistics.</summary>
    public readonly record struct CacheStatistics(
        int CachedEntries,
        int TrackedFiles,
        int RegexPoolEntries,
        long EstimatedCacheBytes,
        long MaxCacheBytes,
        int MaxEntries,
        long Hits,
        long Misses,
        long Evictions,
        double HitRate);

    private readonly struct CacheKey(string filePath, string auditorTag) : IEquatable<CacheKey>
    {
        public string FilePath { get; } = filePath;
        public string AuditorTag { get; } = auditorTag;

        public bool Equals(CacheKey other) =>
            PathComparer.Equals(FilePath, other.FilePath) &&
            string.Equals(AuditorTag, other.AuditorTag, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is CacheKey other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(PathComparer.GetHashCode(FilePath), StringComparer.Ordinal.GetHashCode(AuditorTag));
    }

    private readonly record struct RegexKey(string Pattern, RegexOptions Options);

    private sealed class CacheEntry(
        FileFingerprint fingerprint,
        ImmutableArray<IssueModel> issues,
        long estimatedBytes)
    {
        private long _lastAccessedTicks = Environment.TickCount64;

        public FileFingerprint Fingerprint { get; } = fingerprint;
        public ImmutableArray<IssueModel> Issues { get; } = issues;
        public long EstimatedBytes { get; } = estimatedBytes;
        public long LastAccessedTicks => Volatile.Read(ref _lastAccessedTicks);

        public void Touch() => Volatile.Write(ref _lastAccessedTicks, Environment.TickCount64);
    }
}