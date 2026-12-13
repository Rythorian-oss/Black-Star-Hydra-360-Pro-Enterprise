#nullable enable

using BlackStarHydra360.Model;
using System.Globalization;
using System;

namespace BlackStarHydra360.Core.Diagnostics;

/// <summary>
/// The identity of a single finding: canonical location, rule, and a fingerprint of the message.
/// Two findings are the same finding only when all five components agree.
/// </summary>
/// <remarks>
/// <para>The previous keys were <c>path|line|rule</c>. Column and message were absent, so a rule
/// that emits two distinct messages on one line — a multi-variable declaration, a compound
/// statement, a fluent chain — silently lost the second finding. The path component was the raw
/// string, so the same file name in two directories collided.</para>
/// <para>Column is part of the identity on purpose. Two tools reporting the same rule on the same
/// line at different columns are kept as separate findings rather than guessed to be the same
/// one; the explicit cross-tool rule pairs in the pipeline remain the only place where distinct
/// rules are collapsed.</para>
/// </remarks>
public readonly record struct IssueIdentity(
    string ReportPath,
    int Line,
    int Column,
    string RuleId,
    ulong MessageFingerprint)
{
    /// <summary>
    /// Builds the identity for <paramref name="issue"/>, canonicalizing its path against
    /// <paramref name="reportRoot"/> when one is supplied.
    /// </summary>
    public static IssueIdentity Create(IssueModel issue, string? reportRoot = null)
    {
        ArgumentNullException.ThrowIfNull(issue);

        string reportPath;
        if (CanonicalPathResolver.TryGetFullPath(reportRoot, out _) &&
            CanonicalPathResolver.TryNormalize(reportRoot, issue.FilePath, out CanonicalPath rootedPath))
        {
            reportPath = rootedPath.ReportPath;
        }
        else if (CanonicalPathResolver.TryGetFullPath(issue.FilePath, out string fullPath))
        {
            reportPath = CanonicalPathResolver.NormalizeSeparators(fullPath);
        }
        else
        {
            reportPath = CanonicalPathResolver.NormalizeSeparators(issue.FilePath ?? string.Empty);
        }

        return new IssueIdentity(
            reportPath,
            issue.LineNumber,
            issue.Column,
            (issue.RuleId ?? string.Empty).Trim().ToUpperInvariant(),
            Diagnostics.MessageFingerprint.Of(issue.Description));
    }

    /// <summary>
    /// Returns the stable string key used for hash-based deduplication. Culture-invariant and
    /// allocation-bounded: one string per finding.
    /// </summary>
    public string ToKey() => string.Create(
        CultureInfo.InvariantCulture,
        $"{ReportPath}|{Line}|{Column}|{RuleId}|{MessageFingerprint:x16}");

    /// <summary>Returns the human-readable location form used in reports and logs.</summary>
    public string ToLocation() => string.Create(
        CultureInfo.InvariantCulture,
        $"{ReportPath}:{Line}:{Column}");

    /// <summary>
    /// Returns the coarse location key (<c>path|line</c>) used by the explicit cross-rule
    /// suppression pairs, which intentionally ignore rule and message.
    /// </summary>
    public string ToLocationKey() => string.Create(
        CultureInfo.InvariantCulture,
        $"{ReportPath}|{Line}");

    /// <inheritdoc />
    public override string ToString() => ToKey();
}

/// <summary>
/// Stable, allocation-free fingerprint of a finding message.
/// </summary>
/// <remarks>
/// FNV-1a over UTF-16 code units, with whitespace runs collapsed and case folded. This is not a
/// security primitive and is never used as an integrity check: it exists so two findings that say
/// the same thing about the same location compare equal after a formatting-only difference.
/// Collisions are possible in principle and harmless in practice, because a collision alone cannot
/// merge two findings — the path, line, column and rule must match as well.
/// </remarks>
public static class MessageFingerprint
{
    private const ulong OffsetBasis = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    /// <summary>Computes the fingerprint of <paramref name="text"/>.</summary>
    public static ulong Of(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return 0UL;

        ulong hash = OffsetBasis;
        bool previousWasSpace = false;

        foreach (char raw in text)
        {
            char current = char.IsWhiteSpace(raw) ? ' ' : char.ToLowerInvariant(raw);

            if (current == ' ')
            {
                if (previousWasSpace)
                    continue;
                previousWasSpace = true;
            }
            else
            {
                previousWasSpace = false;
            }

            hash ^= current;
            hash *= Prime;
        }

        return hash;
    }
}