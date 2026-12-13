#nullable enable

using System.IO;

namespace BlackStarHydra360.Core.Diagnostics;

/// <summary>
/// A path resolved once at a trust boundary: an absolute form for I/O and a root-relative
/// report form for identity, grouping and display.
/// </summary>
/// <param name="FullPath">Absolute path, trailing separator removed.</param>
/// <param name="ReportPath">Path relative to the audit root, forward-slash normalized.</param>
public readonly record struct CanonicalPath(string FullPath, string ReportPath)
{
    /// <summary>Gets a value indicating whether this instance carries a usable path.</summary>
    public bool IsValid => FullPath.Length > 0;

    /// <summary>Gets the leaf file name.</summary>
    public string FileName => Path.GetFileName(FullPath);

    /// <summary>Gets the containing directory, or an empty string at a volume root.</summary>
    public string DirectoryPath => Path.GetDirectoryName(FullPath) ?? string.Empty;

    /// <summary>Returns the report form, which is what identity and display use.</summary>
    public override string ToString() => ReportPath.Length > 0 ? ReportPath : FullPath;
}

/// <summary>
/// Canonicalization contract for every path that reaches a report, a cache key or a finding
/// identity. One implementation, so a path cannot mean two things in two subsystems.
/// </summary>
/// <remarks>
/// The previous helper only trimmed quotes and whitespace. Two consequences followed: a path
/// pasted as a bare file name and the same file discovered by enumeration produced different
/// keys, and the report rendered <see cref="Path.GetFileName(string)"/> so two files sharing a
/// name were indistinguishable. Both are resolved here, at the boundary, once.
/// </remarks>
public static class CanonicalPathResolver
{
    private static readonly char[] TrimChars = [' ', '"', '\'', '\r', '\n', '\t'];

    /// <summary>Gets the comparison used for every path equality and ordering decision.</summary>
    public static StringComparison Comparison { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>Gets a comparer matching <see cref="Comparison"/>.</summary>
    public static StringComparer Comparer { get; } = StringComparer.FromComparison(Comparison);

    /// <summary>
    /// Resolves a standalone path. The report form is the leaf name, because no root is known.
    /// </summary>
    public static bool TryNormalize(string? rawPath, out CanonicalPath path)
    {
        path = default;
        if (!TryGetFullPath(rawPath, out string fullPath))
            return false;

        path = new CanonicalPath(fullPath, Path.GetFileName(fullPath));
        return true;
    }

    /// <summary>
    /// Resolves a path against the audit root. The report form is relative to that root, which
    /// is what makes two same-named files in different directories distinguishable.
    /// </summary>
    public static bool TryNormalize(string? rootPath, string? candidatePath, out CanonicalPath path)
    {
        path = default;
        if (!TryGetFullPath(candidatePath, out string fullPath))
            return false;

        string reportPath = TryGetFullPath(rootPath, out string rootFullPath)
            ? ToReportPath(rootFullPath, fullPath)
            : Path.GetFileName(fullPath);

        path = new CanonicalPath(fullPath, reportPath);
        return true;
    }

    /// <summary>
    /// Produces an absolute path from raw input: trims quotes and whitespace (Explorer's
    /// "Copy as path" wraps the value in quotes), rejects an embedded null, and normalizes the
    /// trailing separator. Returns <see langword="false"/> rather than throwing for bad input.
    /// </summary>
    public static bool TryGetFullPath(string? rawPath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        ReadOnlySpan<char> trimmed = rawPath.AsSpan().Trim(TrimChars);
        if (trimmed.IsEmpty)
            return false;

        string candidate = trimmed.ToString();
        if (candidate.Contains('\0'))
            return false;

        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            return fullPath.Length > 0;
        }
        catch (Exception ex) when (ex is ArgumentException
                                      or NotSupportedException
                                      or PathTooLongException
                                      or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Converts an absolute path to its root-relative report form. A path outside the root keeps
    /// its absolute form: reporting a bare file name there would be ambiguous, which is the
    /// defect this method exists to remove.
    /// </summary>
    public static string ToReportPath(string rootFullPath, string fullPath)
    {
        if (string.IsNullOrEmpty(rootFullPath))
            return NormalizeSeparators(fullPath);

        string root = Path.TrimEndingDirectorySeparator(rootFullPath);
        if (string.Equals(root, fullPath, Comparison))
            return NormalizeSeparators(Path.GetFileName(fullPath));

        string prefix = HasTrailingSeparator(root) ? root : root + Path.DirectorySeparatorChar;

        return fullPath.StartsWith(prefix, Comparison)
            ? NormalizeSeparators(fullPath[prefix.Length..])
            : NormalizeSeparators(fullPath);
    }

    /// <summary>Normalizes directory separators to forward slashes for report output.</summary>
    public static string NormalizeSeparators(string path) => path.Replace('\\', '/');

    /// <summary>
    /// Determines whether <paramref name="fullPath"/> is the root itself or sits beneath it.
    /// Uses the same prefix rule as <see cref="ToReportPath"/>, so containment and relative
    /// form can never disagree.
    /// </summary>
    public static bool IsUnderRoot(string? rootFullPath, string? fullPath)
    {
        if (!TryGetFullPath(rootFullPath, out string root) || !TryGetFullPath(fullPath, out string full))
            return false;

        if (string.Equals(root, full, Comparison))
            return true;

        string prefix = HasTrailingSeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, Comparison);
    }

    private static bool HasTrailingSeparator(string value) =>
        value.EndsWith(Path.DirectorySeparatorChar) || value.EndsWith(Path.AltDirectorySeparatorChar);
}