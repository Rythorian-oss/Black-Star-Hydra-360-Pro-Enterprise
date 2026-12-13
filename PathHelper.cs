using BlackStarHydra360.Core.Diagnostics;
using System.IO;

namespace BlackStarHydra360;

/// <summary>
/// Compatibility surface over <see cref="CanonicalPathResolver"/>.
/// </summary>
/// <remarks>
/// <para>Every method previously returned the input after trimming quotes and whitespace. Two
/// consequences followed: a path typed as a bare file name and the same file discovered by
/// enumeration produced different keys, and nothing downstream could tell two same-named files in
/// different directories apart.</para>
/// <para>Behaviour change, intentional: <see cref="SanitizePath"/> now returns an absolute,
/// separator-normalized path. Callers that compared the result to the string they typed must
/// compare against <see cref="CanonicalPath.FullPath"/> semantics instead. Every in-repo call site
/// passes the value to <see cref="File"/>, <see cref="Directory"/> or a path-keyed lookup, so the
/// change is transparent to them.</para>
/// </remarks>
public static class PathHelper
{
    /// <summary>
    /// Resolves raw input to an absolute path, or returns an empty string when the input cannot be
    /// resolved. Never throws for user-supplied text.
    /// </summary>
    public static string SanitizePath(string? rawPath) =>
        CanonicalPathResolver.TryNormalize(rawPath, out CanonicalPath path) ? path.FullPath : string.Empty;

    /// <summary>Resolves raw input to an absolute path, reporting success.</summary>
    public static bool TrySanitizePath(string? rawPath, out string fullPath) =>
        CanonicalPathResolver.TryGetFullPath(rawPath, out fullPath);

    /// <summary>
    /// Resolves a pasted path to its containing directory: the parent when the path names an
    /// existing file, otherwise the path itself.
    /// </summary>
    public static string ResolveDirectory(string? rawPath) =>
        TryResolveDirectory(rawPath, out string directory) ? directory : string.Empty;

    /// <summary>
    /// Resolves a pasted path to its containing directory, reporting success. Returns
    /// <see langword="false"/> for empty or unresolvable input, which the previous implementation
    /// reported as an empty string with no way to distinguish it from a valid empty result.
    /// </summary>
    public static bool TryResolveDirectory(string? rawPath, out string directory)
    {
        directory = string.Empty;

        if (!CanonicalPathResolver.TryGetFullPath(rawPath, out string fullPath))
            return false;

        if (File.Exists(fullPath))
        {
            string? parent = Path.GetDirectoryName(fullPath);
            if (parent is null)
                return false;

            directory = Path.TrimEndingDirectorySeparator(parent);
            return directory.Length > 0;
        }

        directory = fullPath;
        return true;
    }

    /// <summary>
    /// Converts a candidate path to its root-relative report form. This is the only supported way
    /// to produce a path for a report, a finding identity or a cache key.
    /// </summary>
    public static string ToReportPath(string? rootFullPath, string? candidatePath) =>
        CanonicalPathResolver.TryNormalize(rootFullPath, candidatePath, out CanonicalPath path)
            ? path.ReportPath
            : string.Empty;

    /// <summary>Returns the leaf file name of a path, or an empty string when none can be resolved.</summary>
    public static string LeafName(string? rawPath) =>
        CanonicalPathResolver.TryGetFullPath(rawPath, out string fullPath) ? Path.GetFileName(fullPath) : string.Empty;
}