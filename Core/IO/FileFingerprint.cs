#nullable enable

using System.Buffers;
using System.IO;

namespace BlackStarHydra360.Core.IO;

/// <summary>
/// Content-sensitive fingerprint of a file, used to decide whether a cache entry still describes
/// what is on disk.
/// </summary>
/// <remarks>
/// <para>Length and last-write time are metadata, and metadata is not content. Git checkout,
/// archive extraction, a formatter that preserves modification time, and any filesystem with
/// coarse timestamp granularity all produce a file whose bytes differ while both fields match.
/// A cache keyed on those two fields then returns the findings for the previous content as a hit
/// — a false clean, which is the worst outcome an audit tool can produce.</para>
/// <para>The hash is FNV-1a 64 over the file bytes. It is deliberately not cryptographic: it is
/// combined with length and timestamp for invalidation, never used as an identity or an integrity
/// proof, and it must cost less than the analysis it is protecting.</para>
/// </remarks>
public readonly record struct FileFingerprint(long Length, long LastWriteUtcTicks, ulong ContentHash)
{
    private const int BufferSize = 64 * 1024;

    /// <summary>
    /// Captures the fingerprint of <paramref name="fullPath"/>, or returns
    /// <see langword="false"/> when the file cannot be read.
    /// </summary>
    public static bool TryCapture(string fullPath, out FileFingerprint fingerprint)
    {
        fingerprint = default;
        if (string.IsNullOrWhiteSpace(fullPath))
            return false;

        try
        {
            using FileStream stream = OpenForRead(fullPath);
            long length = stream.Length;
            long lastWriteTicks = File.GetLastWriteTimeUtc(fullPath).Ticks;
            ulong hash = HashStream(stream);

            fingerprint = new FileFingerprint(length, lastWriteTicks, hash);
            return true;
        }
        catch (Exception ex) when (ex is IOException
                                      or UnauthorizedAccessException
                                      or NotSupportedException
                                      or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Captures the fingerprint asynchronously. The stream is opened with
    /// <see cref="FileOptions.Asynchronous"/> so the read does not occupy a thread-pool thread.
    /// </summary>
    public static async Task<(bool Ok, FileFingerprint Fingerprint)> CaptureAsync(
        string fullPath,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return (false, default);

        try
        {
            await using FileStream stream = OpenForRead(fullPath, asynchronous: true);
            long length = stream.Length;
            long lastWriteTicks = File.GetLastWriteTimeUtc(fullPath).Ticks;
            ulong hash = await HashStreamAsync(stream, ct).ConfigureAwait(false);

            return (true, new FileFingerprint(length, lastWriteTicks, hash));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException
                                      or UnauthorizedAccessException
                                      or NotSupportedException
                                      or ArgumentException)
        {
            return (false, default);
        }
    }

    /// <summary>
    /// Determines whether this fingerprint still describes <paramref name="current"/>.
    /// All three components must agree; a match on two of three is exactly the stale case.
    /// </summary>
    public bool Matches(FileFingerprint current) =>
        Length == current.Length &&
        LastWriteUtcTicks == current.LastWriteUtcTicks &&
        ContentHash == current.ContentHash;

    /// <inheritdoc />
    public override string ToString() => string.Create(
        System.Globalization.CultureInfo.InvariantCulture,
        $"{Length} bytes · {ContentHash:x16}");

    private static FileStream OpenForRead(string fullPath, bool asynchronous = false) => new(
        fullPath,
        FileMode.Open,
        FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete,
        BufferSize,
        asynchronous ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.SequentialScan);

    private static ulong HashStream(Stream stream)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            ulong hash = offsetBasis;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    hash ^= buffer[i];
                    hash *= prime;
                }
            }

            return hash;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<ulong> HashStreamAsync(Stream stream, CancellationToken ct)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            ulong hash = offsetBasis;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    hash ^= buffer[i];
                    hash *= prime;
                }
            }

            return hash;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}