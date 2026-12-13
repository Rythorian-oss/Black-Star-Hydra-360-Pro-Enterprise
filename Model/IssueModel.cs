using BlackStarHydra360.Core.Diagnostics;
using System.Globalization;
using System;

namespace BlackStarHydra360.Model;

/// <summary>
/// Normalized severity classification across Grep, Roslyn, and external static analysis tools.
/// </summary>
/// <remarks>
/// <para><b>Storage contract.</b> The numeric values below are persisted: they appear in cached
/// findings, JSON and CSV exports, and SARIF mappings. They are pinned explicitly and must not be
/// renumbered. The declaration order is <i>not</i> the urgency order — Info is 0 and High is 5 —
/// so nothing may sort by the underlying value. Use <see cref="IssueSeverityExtensions.UrgencyComparer"/>
/// or <see cref="IssueSeverityExtensions.ToSortRank"/>.</para>
/// <para>Renumbering was the latent defect: with implicit values, adding a member or moving a line
/// would silently change every stored severity while leaving the source looking correct.</para>
/// </remarks>
public enum IssueSeverity
{
    /// <summary>Informational; no action implied.</summary>
    Info = 0,

    /// <summary>Standard analyzer warning.</summary>
    Warning = 1,

    /// <summary>Release-blocking defect.</summary>
    Critical = 2,

    /// <summary>Low-severity observation.</summary>
    Low = 3,

    /// <summary>Moderate defect; should be addressed.</summary>
    Medium = 4,

    /// <summary>Serious defect; requires a change before release.</summary>
    High = 5
}

/// <summary>
/// Allocation-free display, ranking and parsing helpers for <see cref="IssueSeverity"/>.
/// </summary>
public static class IssueSeverityExtensions
{
    /// <summary>
    /// The canonical urgency order, most urgent first. This array is the ranking table; the enum's
    /// declaration order carries no meaning.
    /// </summary>
    public static IReadOnlyList<IssueSeverity> ByUrgency { get; } = new[]
    {
        IssueSeverity.Critical,
        IssueSeverity.High,
        IssueSeverity.Medium,
        IssueSeverity.Warning,
        IssueSeverity.Low,
        IssueSeverity.Info
    };

    /// <summary>Gets a comparer that orders by urgency, most urgent first.</summary>
    public static IComparer<IssueSeverity> UrgencyComparer { get; } = Comparer<IssueSeverity>.Create(CompareByUrgency);

    /// <summary>
    /// Returns the uppercase canonical label for <paramref name="severity"/> without boxing.
    /// </summary>
    public static string ToLabel(this IssueSeverity severity) => severity switch
    {
        IssueSeverity.Critical => "CRITICAL",
        IssueSeverity.High => "HIGH",
        IssueSeverity.Medium => "MEDIUM",
        IssueSeverity.Warning => "WARNING",
        IssueSeverity.Low => "LOW",
        IssueSeverity.Info => "INFO",
        _ => "INFO"
    };

    /// <summary>
    /// Returns a deterministic sort rank (lower value = higher urgency) for
    /// <paramref name="severity"/>. Delegates to the same table as
    /// <see cref="UrgencyComparer"/>, so the two can never disagree.
    /// </summary>
    public static int ToSortRank(this IssueSeverity severity) => severity switch
    {
        IssueSeverity.Critical => 0,
        IssueSeverity.High => 1,
        IssueSeverity.Medium => 2,
        IssueSeverity.Warning => 3,
        IssueSeverity.Low => 4,
        IssueSeverity.Info => 5,
        _ => 6
    };

    /// <summary>Orders two severities by urgency.</summary>
    public static int CompareByUrgency(IssueSeverity left, IssueSeverity right) =>
        left.ToSortRank().CompareTo(right.ToSortRank());

    /// <summary>
    /// Returns <see langword="true"/> when the severity is release-blocking on its own.
    /// </summary>
    public static bool IsReleaseBlocking(this IssueSeverity severity) =>
        severity is IssueSeverity.Critical or IssueSeverity.High;
}

/// <summary>
/// Core domain model representing a single static-analysis or audit finding.
/// </summary>
public sealed class IssueModel
{
    private int _lineNumber;
    private int _column;

    /// <summary>Gets or sets the rule identifier that produced the finding.</summary>
    public string RuleId { get; set; } = string.Empty;

    /// <summary>Gets or sets the path of the file the finding refers to, as the auditor reported it.</summary>
    public string FilePath { get; set; } = string.Empty;

    /// <summary>Gets or sets the 1-based line number; negative values are clamped to zero.</summary>
    public int LineNumber
    {
        get => _lineNumber;
        set => _lineNumber = Math.Max(0, value);
    }

    /// <summary>Gets or sets the 1-based column; zero means the auditor did not report one.</summary>
    public int Column
    {
        get => _column;
        set => _column = Math.Max(0, value);
    }

    /// <summary>Gets or sets the display category.</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable description. Part of the finding identity.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>Gets or sets the severity. This is the only authoritative severity value.</summary>
    public IssueSeverity Severity { get; set; } = IssueSeverity.Info;

    /// <summary>Gets or sets a value indicating whether the finding is suppressed by configuration.</summary>
    public bool IsSuppressed { get; set; }

    /// <summary>Gets or sets the justification for an explicit, expiry-backed suppression.</summary>
    public string SuppressionJustification { get; set; } = string.Empty;

    /// <summary>Gets or sets the owner responsible for reviewing a suppression.</summary>
    public string SuppressionOwner { get; set; } = string.Empty;

    /// <summary>Gets or sets the expiry date of an explicit suppression.</summary>
    public DateOnly? SuppressionExpiresOn { get; set; }

    /// <summary>Gets or sets a value indicating that an analyzer suppression lacks registry evidence.</summary>
    public bool HasUnregisteredSuppression { get; set; }

    /// <summary>Gets or sets the source excerpt the finding refers to.</summary>
    public string CodeSnippet { get; set; } = string.Empty;

    /// <summary>Gets or sets the suggested repair, when one is known.</summary>
    public string SuggestedFix { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the repair engine can attempt this finding.</summary>
    public bool IsFixable { get; set; }

    /// <summary>Gets or sets the producing pipeline: Grep, Roslyn, Roslyn-External, Refactor or Deterministic-*.</summary>
    public string IssueType { get; set; } = "Grep";

    /// <summary>
    /// Gets the uppercase canonical severity label without boxing <see cref="Severity"/>.
    /// Display only — never use this value to make a decision; read <see cref="Severity"/>.
    /// </summary>
    public string SeverityLabel => Severity.ToLabel();

    /// <summary>Formats a deterministic, locale-invariant summary line for logs and diagnostics.</summary>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"[{SeverityLabel}] Line {LineNumber} {Category}: {Description}");

    /// <summary>
    /// Parses a severity string into <see cref="IssueSeverity"/> with zero heap allocations.
    /// </summary>
    public static IssueSeverity ParseSeverity(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return IssueSeverity.Info;

        ReadOnlySpan<char> span = value.AsSpan().Trim();

        if (span.Equals("critical", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("fatal", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("blocker", StringComparison.OrdinalIgnoreCase))
        {
            return IssueSeverity.Critical;
        }

        if (span.Equals("high", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("error", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("major", StringComparison.OrdinalIgnoreCase))
        {
            return IssueSeverity.High;
        }

        if (span.Equals("medium", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("moderate", StringComparison.OrdinalIgnoreCase))
        {
            return IssueSeverity.Medium;
        }

        if (span.Equals("warning", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("warn", StringComparison.OrdinalIgnoreCase))
        {
            return IssueSeverity.Warning;
        }

        if (span.Equals("low", StringComparison.OrdinalIgnoreCase) ||
            span.Equals("minor", StringComparison.OrdinalIgnoreCase))
        {
            return IssueSeverity.Low;
        }

        return IssueSeverity.Info;
    }

    /// <summary>
    /// Determines whether <paramref name="other"/> is the same finding: same canonical path, line,
    /// column, rule and message.
    /// </summary>
    /// <remarks>
    /// The previous comparison ignored column and message, so two distinct findings from one rule
    /// on one line compared equal and the second was dropped. Identity is now built by
    /// <see cref="IssueIdentity"/>, which every deduplication path uses.
    /// </remarks>
    public bool IsSameFinding(IssueModel? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;

        return IssueIdentity.Create(this).Equals(IssueIdentity.Create(other));
    }

    /// <summary>
    /// Determines whether this finding targets the same rule at the same coarse location.
    /// </summary>
    /// <remarks>
    /// Retained for the explicit cross-rule suppression pairs, which intentionally ignore column
    /// and message. Not a deduplication key: use <see cref="IsSameFinding"/> for that.
    /// </remarks>
    public bool IsSameLocationAndRule(IssueModel? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;

        return LineNumber == other.LineNumber &&
               string.Equals(RuleId, other.RuleId, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(
                   CanonicalPathResolver.NormalizeSeparators(FilePath ?? string.Empty),
                   CanonicalPathResolver.NormalizeSeparators(other.FilePath ?? string.Empty),
                   CanonicalPathResolver.Comparison);
    }
}