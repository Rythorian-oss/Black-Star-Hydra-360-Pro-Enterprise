using BlackStarHydra360.Model;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System;
using System.IO;
using System.Linq;

namespace BlackStarHydra360.Core.Diagnostics;

/// <summary><!-- scaffold -->Scaffold documentation for class SuppressionRegistry.</summary>
public static class SuppressionRegistry
{
    /// <summary><!-- scaffold -->Scaffold documentation for record Entry.</summary>
    private sealed record Entry(
        string Rule,
        string PathGlob,
        string Justification,
        string Owner,
        DateOnly ExpiresOn,
        Regex PathPattern);

    /// <summary><!-- scaffold -->Scaffold documentation for method Apply.</summary>
    /// <param name="issues"><!-- scaffold -->Scaffold documentation for IReadOnlyCollection&lt;IssueModel&gt; parameter issues.</param>
    /// <param name="auditRoot"><!-- scaffold -->Scaffold documentation for string parameter auditRoot.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the int result.</returns>
    public static int Apply(IReadOnlyCollection<IssueModel> issues, string auditRoot)
    {
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentException.ThrowIfNullOrWhiteSpace(auditRoot);

        string rootDirectory = File.Exists(auditRoot)
            ? Path.GetDirectoryName(Path.GetFullPath(auditRoot)) ?? Path.GetFullPath(auditRoot)
            : Path.GetFullPath(auditRoot);
        string registryPath = Path.Combine(rootDirectory, "suppressions.json");
        Entry[] entries = File.Exists(registryPath) ? LoadEntries(registryPath) : [];
        int suppressedCount = 0;
        foreach (IssueModel issue in issues)
        {
            bool analyzerSuppressed = issue.IsSuppressed;
            if (string.IsNullOrWhiteSpace(issue.FilePath))
                continue;

            string relativePath = Path.GetRelativePath(rootDirectory, Path.GetFullPath(issue.FilePath))
                .Replace('\\', '/');
            Entry? matchingEntry = entries.FirstOrDefault(entry =>
                entry.Rule.Equals(issue.RuleId, StringComparison.OrdinalIgnoreCase) &&
                entry.PathPattern.IsMatch(relativePath));

            if (matchingEntry is null)
            {
                if (analyzerSuppressed)
                {
                    issue.IsSuppressed = false;
                    issue.HasUnregisteredSuppression = true;
                    issue.SuppressionJustification = "Analyzer suppression lacks expiry-backed registry evidence.";
                }
                continue;
            }

            issue.IsSuppressed = true;
            issue.IsFixable = false;
            issue.HasUnregisteredSuppression = false;
            issue.SuppressionJustification = matchingEntry.Justification;
            issue.SuppressionOwner = matchingEntry.Owner;
            issue.SuppressionExpiresOn = matchingEntry.ExpiresOn;
            suppressedCount++;
        }

        return suppressedCount;
    }

    private static Entry[] LoadEntries(string registryPath)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(registryPath));
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("version", out JsonElement version) ||
            version.GetInt32() != 1 ||
            !root.TryGetProperty("suppressions", out JsonElement suppressions) ||
            suppressions.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Suppression registry '{registryPath}' must have version 1 and a suppressions array.");
        }

        List<Entry> entries = [];
        DateOnly todayUtc = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (JsonElement element in suppressions.EnumerateArray())
        {
            string rule = ReadRequiredString(element, "rule", registryPath);
            string pathGlob = ReadRequiredString(element, "pathGlob", registryPath);
            string justification = ReadRequiredString(element, "justification", registryPath);
            string owner = ReadRequiredString(element, "owner", registryPath);
            string expiryText = ReadRequiredString(element, "expiresUtc", registryPath);
            if (!DateOnly.TryParseExact(
                    expiryText,
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateOnly expiresOn))
            {
                throw new InvalidDataException($"Suppression '{rule}' in '{registryPath}' has an invalid expiresUtc date.");
            }

            if (expiresOn <= todayUtc)
                throw new InvalidDataException($"Suppression '{rule}' in '{registryPath}' expired on {expiryText}; remove or renew it.");

            entries.Add(new Entry(
                rule,
                pathGlob,
                justification,
                owner,
                expiresOn,
                CompilePathGlob(pathGlob)));
        }

        return [.. entries];
    }

    private static string ReadRequiredString(JsonElement element, string propertyName, string registryPath)
    {
        if (!element.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidDataException($"Every suppression in '{registryPath}' requires a non-empty '{propertyName}'.");
        }

        return value.GetString()!;
    }

    private static Regex CompilePathGlob(string glob)
    {
        string normalized = glob.Replace('\\', '/');
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        StringBuilder pattern = new("^");
        for (int index = 0; index < normalized.Length; index++)
        {
            char current = normalized[index];
            if (current == '*' && index + 1 < normalized.Length && normalized[index + 1] == '*')
            {
                if (index + 2 < normalized.Length && normalized[index + 2] == '/')
                {
                    pattern.Append("(?:.*/)?");
                    index += 2;
                }
                else
                {
                    pattern.Append(".*");
                    index++;
                }
            }
            else if (current == '*')
            {
                pattern.Append("[^/]*");
            }
            else if (current == '?')
            {
                pattern.Append("[^/]");
            }
            else
            {
                pattern.Append(Regex.Escape(current.ToString()));
            }
        }

        pattern.Append('$');
        RegexOptions options = RegexOptions.CultureInvariant;
        if (comparison == StringComparison.OrdinalIgnoreCase)
            options |= RegexOptions.IgnoreCase;

        return new Regex(pattern.ToString(), options, TimeSpan.FromMilliseconds(250));
    }
}
