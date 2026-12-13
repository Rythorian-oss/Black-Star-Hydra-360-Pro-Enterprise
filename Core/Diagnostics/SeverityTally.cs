#nullable enable

using BlackStarHydra360.Model;
using System.Globalization;
using System;

namespace BlackStarHydra360.Core.Diagnostics;

/// <summary>
/// Five-bucket severity tally with no folding, no implicit conversion and no shared mutable state.
/// </summary>
/// <remarks>
/// <para>The previous summary accumulated two counters and mapped High onto Critical and Medium
/// onto Warning. The detail table kept five buckets, so the header and the table could not
/// reconcile: the 2026-11-26 baseline reports 287 critical in the header against
/// 278 Critical + 9 High in the findings.</para>
/// <para>This type counts exactly what is declared. It is a value type, so a tally is a
/// snapshot: adding a finding returns a new value and cannot mutate a tally another thread is
/// reading.</para>
/// </remarks>
public readonly record struct SeverityTally(
    int Critical,
    int High,
    int Medium,
    int Warning,
    int Low,
    int Info)
{
    /// <summary>Gets the empty tally.</summary>
    public static SeverityTally Empty => default;

    /// <summary>Gets the number of findings across all five buckets.</summary>
    public int Total => Critical + High + Medium + Warning + Low + Info;

    /// <summary>Gets the number of findings that block a release on their own.</summary>
    public int Blocking => Critical;

    /// <summary>Gets the number of findings that require a change before release.</summary>
    public int Actionable => Critical + High;

    /// <summary>Counts an issue sequence in one pass.</summary>
    public static SeverityTally From(IEnumerable<IssueModel> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);

        SeverityTally tally = Empty;
        foreach (IssueModel issue in issues)
        {
            ArgumentNullException.ThrowIfNull(issue);
            tally = tally.Add(issue.Severity);
        }

        return tally;
    }

    /// <summary>Counts a severity sequence in one pass.</summary>
    public static SeverityTally From(IEnumerable<IssueSeverity> severities)
    {
        ArgumentNullException.ThrowIfNull(severities);

        SeverityTally tally = Empty;
        foreach (IssueSeverity severity in severities)
            tally = tally.Add(severity);

        return tally;
    }

    /// <summary>Returns a new tally with one more finding in the bucket for <paramref name="severity"/>.</summary>
    public SeverityTally Add(IssueSeverity severity) => severity switch
    {
        IssueSeverity.Critical => this with { Critical = Critical + 1 },
        IssueSeverity.High => this with { High = High + 1 },
        IssueSeverity.Medium => this with { Medium = Medium + 1 },
        IssueSeverity.Warning => this with { Warning = Warning + 1 },
        IssueSeverity.Low => this with { Low = Low + 1 },
        _ => this with { Info = Info + 1 }
    };

    /// <summary>Gets the count for one bucket.</summary>
    public int this[IssueSeverity severity] => severity switch
    {
        IssueSeverity.Critical => Critical,
        IssueSeverity.High => High,
        IssueSeverity.Medium => Medium,
        IssueSeverity.Warning => Warning,
        IssueSeverity.Low => Low,
        _ => Info
    };

    /// <summary>
    /// Returns <see langword="true"/> when the tally accounts for every finding in the result.
    /// A false value means a severity was lost or double counted between collection and summary.
    /// </summary>
    public bool Reconciles(int expectedTotal) => Total == expectedTotal;

    /// <summary>Returns the single-line five-bucket header used by the text report.</summary>
    public string ToHeaderLine() => string.Create(
        CultureInfo.InvariantCulture,
        $"CRITICAL {Critical} | HIGH {High} | MEDIUM {Medium} | WARNING {Warning} | LOW {Low} | INFO {Info}");

    /// <summary>Returns the compact form used by the summary sentence.</summary>
    public string ToSummaryFragment() => string.Create(
        CultureInfo.InvariantCulture,
        $"{Critical} critical, {High} high, {Medium} medium, {Warning} warning, {Low} low, {Info} info");

    /// <summary>Returns a stable, machine-readable projection for JSON and SARIF output.</summary>
    public IReadOnlyDictionary<string, int> ToDictionary() => new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["critical"] = Critical,
        ["high"] = High,
        ["medium"] = Medium,
        ["warning"] = Warning,
        ["low"] = Low,
        ["info"] = Info
    };

    /// <inheritdoc />
    public override string ToString() => ToHeaderLine();
}