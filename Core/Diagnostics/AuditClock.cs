#nullable enable

using System.Globalization;
using System;

namespace BlackStarHydra360.Core.Diagnostics;

/// <summary>
/// Single authority for audit timestamps.
/// </summary>
/// <remarks>
/// <para>Every instant that is persisted, reported or compared is captured once, in UTC, and
/// carries an explicit offset. A <see cref="DateTime"/> with <see cref="DateTimeKind.Local"/>
/// cannot be ordered across a daylight-saving boundary, compared between machines, or proven
/// to precede the run it is being compared against.</para>
/// <para>The type is deliberately static and allocation-free apart from the formatting calls:
/// a clock abstraction is not warranted here, because the pipeline needs a monotonic wall-clock
/// reading, not a substitutable one.</para>
/// </remarks>
public static class AuditClock
{
    /// <summary>Captures the current instant in UTC.</summary>
    public static DateTimeOffset UtcNow() => DateTimeOffset.UtcNow;

    /// <summary>
    /// Formats an instant as an ISO-8601 round-trip string (<c>"O"</c>) in UTC.
    /// This is the only form written to JSON, SARIF or a cache entry.
    /// </summary>
    public static string ToInvariantRoundTrip(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// Formats an instant for human display with an explicit <c>zzz</c> offset, so a reader
    /// can always recover the instant even without knowing the machine's time zone.
    /// </summary>
    public static string ToDisplay(DateTimeOffset value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    /// <summary>Parses a value produced by <see cref="ToInvariantRoundTrip"/>.</summary>
    public static bool TryParseRoundTrip(string? text, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal,
            out value);
    }

    /// <summary>
    /// Produces a filesystem-safe UTC stamp for report and cache file names. Fixed-width and
    /// lexicographically sortable, so a directory listing is also a chronological listing.
    /// </summary>
    public static string FileNameStamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyyMMdd'_'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Returns a sortable value for record ordering. Uses UTC ticks so two instants that share
    /// a local wall-clock reading during a daylight-saving overlap never compare equal.
    /// </summary>
    public static long SortKey(DateTimeOffset value) => value.UtcTicks;

    /// <summary>
    /// Returns the elapsed time between two instants, guarding against a negative span caused by
    /// a clock adjustment during a long run.
    /// </summary>
    public static TimeSpan ElapsedSince(DateTimeOffset startedUtc, DateTimeOffset finishedUtc)
    {
        TimeSpan elapsed = finishedUtc - startedUtc;
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
    }
}