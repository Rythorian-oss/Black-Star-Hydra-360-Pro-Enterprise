using BlackStarHydra360.Backup;
using BlackStarHydra360.Core.Diagnostics;
using BlackStarHydra360.Mode;
using BlackStarHydra360.Model;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlackStarHydra360.Results;

/// <summary>
/// Generates audit reports in TXT, JSON, HTML, CSV, and OASIS SARIF 2.1.0 formats
/// with locale-invariant formatting, HTML/CSV injection sanitization, pre-sized buffers,
/// root-relative path normalization, scope reconciliation, and atomic file persistence.
/// </summary>
public static class ReportGenerator
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    /// <summary><!-- scaffold -->Scaffold documentation for method GenerateTextReport.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string GenerateTextReport(AuditResult result) => GenerateTextReport(result, reportRoot: null);

    /// <summary><!-- scaffold -->Scaffold documentation for method GenerateTextReport.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <param name="reportRoot"><!-- scaffold -->Scaffold documentation for string? parameter reportRoot.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string GenerateTextReport(AuditResult result, string? reportRoot)
    {
        ArgumentNullException.ThrowIfNull(result);

        string root = ResolveReportRoot(result, reportRoot);
        int estimatedCapacity = 720 + (result.Issues.Count * 208);
        StringBuilder sb = new(estimatedCapacity);

        sb.AppendLine("══════════════════════════════════════════════════");
        sb.AppendLine("  ★ BLACK STAR HYDRA 360 — AUDIT REPORT ★");
        sb.AppendLine("══════════════════════════════════════════════════");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Target  : {result.TargetPath}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Root    : {root}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Date    : {AuditClock.ToDisplay(result.ScanDate)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Stamp   : {AuditClock.ToInvariantRoundTrip(result.ScanDate)}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Mode    : {result.Mode.ToCanonicalName()}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Duration: {result.Duration.TotalSeconds:F2}s");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Files   : {result.FilesScanned} enumerated · {result.FilesWithFindings} with findings");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Severity: {result.Tally.ToHeaderLine()}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"  Total   : {result.TotalIssues} findings · {result.FixableCount} fixable");
        sb.AppendLine($"  Note    : {RepairSessionOutcome.FindingsDisclaimer}");
        AppendScopeReconciliation(sb, result);
        sb.AppendLine("──────────────────────────────────────────────────");
        sb.AppendLine();

        if (result.Issues.Count == 0)
        {
            sb.AppendLine("  ✅ No issues detected — codebase looks clean.");
        }
        else
        {
            foreach (ReportFileGroup group in GroupByReportPath(result.Issues, root))
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"  [{group.WorstSeverity.ToLabel()}] {group.ReportPath} ({group.Issues.Count} issues)");

                foreach (IssueModel issue in group.Issues)
                {
                    sb.AppendLine(
                        CultureInfo.InvariantCulture,
                        $"    [{issue.SeverityLabel}] Line {issue.LineNumber}:{issue.Column} ({issue.RuleId}) {issue.Description}");

                    if (!string.IsNullOrEmpty(issue.CodeSnippet))
                    {
                        sb.AppendLine(
                            CultureInfo.InvariantCulture,
                            $"      Code: {issue.CodeSnippet.Truncate(100)}");
                    }

                    if (!string.IsNullOrEmpty(issue.SuggestedFix))
                    {
                        sb.AppendLine(
                            CultureInfo.InvariantCulture,
                            $"      Fix:  {issue.SuggestedFix}");
                    }
                }

                sb.AppendLine();
            }
        }

        sb.AppendLine("══════════════════════════════════════════════════");
        return sb.ToString();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method GenerateJsonReport.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string GenerateJsonReport(AuditResult result) => GenerateJsonReport(result, reportRoot: null);

    /// <summary><!-- scaffold -->Scaffold documentation for method GenerateJsonReport.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <param name="reportRoot"><!-- scaffold -->Scaffold documentation for string? parameter reportRoot.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string GenerateJsonReport(AuditResult result, string? reportRoot)
    {
        ArgumentNullException.ThrowIfNull(result);

        string root = ResolveReportRoot(result, reportRoot);

        var dto = new
        {
            targetPath = result.TargetPath,
            scanDate = AuditClock.ToInvariantRoundTrip(result.ScanDate),
            mode = result.Mode.ToCanonicalName(),
            duration = result.Duration.TotalSeconds,
            filesScanned = result.FilesScanned,
            filesWithFindings = result.FilesWithFindings,
            ledgerFileCount = result.FileLedger.Count,
            verifiedCleanFileCount = result.VerifiedCleanFileCount,
            fileRepairRatePercent = result.FileRepairRatePercent,
            ledgerReconciles = result.LedgerReconciles,
            countsReconcile = result.CountsReconcile,
            scopeReconciles = result.ScopeReconciles,
            totalIssues = result.TotalIssues,
            severity = result.Tally.ToDictionary(),
            criticalCount = result.CriticalCount,
            highCount = result.HighCount,
            mediumCount = result.MediumCount,
            warningCount = result.WarningCount,
            lowCount = result.LowCount,
            infoCount = result.InfoCount,
            fixableCount = result.FixableCount,
            disclaimer = RepairSessionOutcome.FindingsDisclaimer,
            issues = result.Issues.Select(i => new
            {
                ruleId = i.RuleId,
                file = i.FilePath,
                reportPath = PathHelper.ToReportPath(root, i.FilePath),
                line = i.LineNumber,
                column = i.Column,
                category = i.Category,
                description = i.Description,
                severity = i.SeverityLabel,
                isSuppressed = i.IsSuppressed,
                hasUnregisteredSuppression = i.HasUnregisteredSuppression,
                suppressionJustification = i.SuppressionJustification,
                suppressionOwner = i.SuppressionOwner,
                suppressionExpiresOn = i.SuppressionExpiresOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                snippet = i.CodeSnippet,
                fix = i.SuggestedFix,
                isFixable = i.IsFixable,
                type = i.IssueType
            }),
            fileLedger = result.FileLedger.Select(static entry => new
            {
                fileId = entry.FileId,
                contentSha256 = entry.ContentSha256,
                findingCount = entry.FindingCount,
                activeFindingCount = entry.ActiveFindingCount,
                suppressedFindingCount = entry.SuppressedFindingCount,
                disposition = entry.Disposition,
                compiles = entry.Compiles,
                verified = entry.Verified
            })
        };

        return JsonSerializer.Serialize(dto, IndentedJsonOptions);
    }

    /// <summary>
    /// Generates a standard OASIS SARIF 2.1.0 report for CI/CD, GitHub Code Scanning, and IDE integration.
    /// </summary>
    public static string GenerateSarifReport(AuditResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var distinctRules = result.Issues
            .GroupBy(static i => i.RuleId, StringComparer.OrdinalIgnoreCase)
            .Select(static g =>
            {
                IssueModel representative = g.First();
                return new
                {
                    id = g.Key,
                    shortDescription = new { text = representative.Category },
                    fullDescription = new { text = representative.SuggestedFix },
                    defaultConfiguration = new
                    {
                        level = ToSarifLevel(representative.Severity)
                    }
                };
            })
            .ToArray();

        var sarifResults = result.Issues.Select(static i => new
        {
            ruleId = i.RuleId,
            level = ToSarifLevel(i.Severity),
            message = new { text = i.Description },
            suppressions = i.IsSuppressed
                ? new[]
                {
                    new
                    {
                        kind = "external",
                        justification = string.IsNullOrWhiteSpace(i.SuppressionJustification)
                            ? "Diagnostic is suppressed by analyzer configuration."
                            : i.SuppressionJustification
                    }
                }
                : null,
            properties = new
            {
                isSuppressed = i.IsSuppressed,
                hasUnregisteredSuppression = i.HasUnregisteredSuppression,
                suppressionOwner = i.SuppressionOwner,
                suppressionExpiresOn = i.SuppressionExpiresOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            },
            locations = new[]
            {
                new
                {
                    physicalLocation = new
                    {
                        artifactLocation = new { uri = i.FilePath.Replace('\\', '/') },
                        region = new
                        {
                            startLine = Math.Max(1, i.LineNumber),
                            startColumn = Math.Max(1, i.Column)
                        }
                    }
                }
            }
        }).ToArray();

        var sarifLog = new
        {
            version = "2.1.0",
            schema = "https://json.schemastore.org/sarif-2.1.0.json",
            runs = new[]
            {
                new
                {
                    tool = new
                    {
                        driver = new
                        {
                            name = "BlackStarHydra360",
                            version = "1.0.0",
                            informationUri = "https://github.com/BlackStarHydra360",
                            properties = new { disclaimer = RepairSessionOutcome.FindingsDisclaimer },
                            rules = distinctRules
                        }
                    },
                    results = sarifResults
                }
            }
        };

        return JsonSerializer.Serialize(sarifLog, IndentedJsonOptions);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method GenerateHtmlReport.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string GenerateHtmlReport(AuditResult result) => GenerateHtmlReport(result, reportRoot: null);

    /// <summary><!-- scaffold -->Scaffold documentation for method GenerateHtmlReport.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <param name="reportRoot"><!-- scaffold -->Scaffold documentation for string? parameter reportRoot.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string GenerateHtmlReport(AuditResult result, string? reportRoot)
    {
        ArgumentNullException.ThrowIfNull(result);

        string root = ResolveReportRoot(result, reportRoot);
        int estimatedCapacity = 1600 + (result.Issues.Count * 280);
        StringBuilder sb = new(estimatedCapacity);

        sb.AppendLine("<!DOCTYPE html><html><head><meta charset='utf-8'>");
        sb.AppendLine("<title>Black Star Hydra 360 — Audit Report</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{font-family:'Segoe UI',sans-serif;background:#08090e;color:#e2e6f0;margin:0;padding:20px}");
        sb.AppendLine("h1{color:#c43440;border-bottom:2px solid #c43440;padding-bottom:10px}");
        sb.AppendLine("h2{color:#64a4d6;margin-top:30px}");
        sb.AppendLine(".summary{background:#12151f;padding:15px;border-radius:8px;margin:15px 0;border:1px solid #303648}");
        sb.AppendLine(".summary span{display:inline-block;margin-right:20px}");
        sb.AppendLine(".critical{color:#e24a58}.warning{color:#d48e30}.info{color:#606a80}");
        sb.AppendLine("table{width:100%;border-collapse:collapse;margin:10px 0}");
        sb.AppendLine("th{background:#24293a;padding:8px;text-align:left;color:#a2acbe}");
        sb.AppendLine("td{padding:8px;border-bottom:1px solid #1a1f2d}");
        sb.AppendLine("tr:hover{background:#1c2130}");
        sb.AppendLine(".snippet{font-family:Consolas,monospace;color:#c43440;font-size:0.85em}");
        sb.AppendLine(".fix{color:#38be6c;font-size:0.85em}");
        sb.AppendLine(".notice{background:#12151f;border-left:3px solid #d48e30;padding:10px 12px;color:#d9c18a}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h1>★ Black Star Hydra 360 — Audit Report</h1>");
        sb.AppendLine("<div class='summary'>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span>Target: <strong>{WebUtility.HtmlEncode(result.TargetPath)}</strong></span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span>Date: {WebUtility.HtmlEncode(AuditClock.ToDisplay(result.ScanDate))}</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span>Mode: {result.Mode.ToCanonicalName()}</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span>Duration: {result.Duration.TotalSeconds:F2}s</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span>Files: {result.FilesScanned} enumerated · {result.FilesWithFindings} with findings</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span class='critical'>Critical: {result.CriticalCount}</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span class='warning'>High: {result.HighCount}</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span class='warning'>Medium: {result.MediumCount}</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span class='warning'>Warning: {result.WarningCount}</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span class='info'>Low: {result.LowCount}</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span class='info'>Info: {result.InfoCount}</span>");
        sb.AppendLine(CultureInfo.InvariantCulture, $"<span>Fixable: {result.FixableCount}</span>");
        sb.AppendLine("</div>");
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"<p class='notice'>{WebUtility.HtmlEncode(RepairSessionOutcome.FindingsDisclaimer)}</p>");

        if (result.Issues.Count == 0)
        {
            sb.AppendLine("<p>✅ No issues detected — codebase looks clean.</p>");
        }
        else
        {
            sb.AppendLine("<table><tr><th>File</th><th>Line</th><th>Rule</th><th>Category</th><th>Severity</th><th>Description</th><th>Snippet</th></tr>");
            foreach (IssueModel issue in result.Issues
                .OrderBy(i => PathHelper.ToReportPath(root, i.FilePath), PathComparer)
                .ThenBy(static i => i.LineNumber)
                .ThenBy(static i => i.Column))
            {
                string sevClass = issue.Severity switch
                {
                    IssueSeverity.Critical or IssueSeverity.High => "critical",
                    IssueSeverity.Warning or IssueSeverity.Medium => "warning",
                    _ => "info"
                };

                string reportPath = PathHelper.ToReportPath(root, issue.FilePath);

                sb.AppendLine("<tr>");
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"<td title='{WebUtility.HtmlEncode(issue.FilePath)}'>{WebUtility.HtmlEncode(reportPath)}</td>");
                sb.AppendLine(CultureInfo.InvariantCulture, $"<td>{issue.LineNumber}</td>");
                sb.AppendLine(CultureInfo.InvariantCulture, $"<td>{WebUtility.HtmlEncode(issue.RuleId)}</td>");
                sb.AppendLine(CultureInfo.InvariantCulture, $"<td>{WebUtility.HtmlEncode(issue.Category)}</td>");
                sb.AppendLine(CultureInfo.InvariantCulture, $"<td class='{sevClass}'>{issue.SeverityLabel}</td>");
                sb.AppendLine(CultureInfo.InvariantCulture, $"<td>{WebUtility.HtmlEncode(issue.Description)}</td>");
                sb.AppendLine(CultureInfo.InvariantCulture, $"<td class='snippet'>{WebUtility.HtmlEncode(issue.CodeSnippet.Truncate(60))}</td>");
                sb.AppendLine("</tr>");
            }
            sb.AppendLine("</table>");
        }

        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method GenerateCsvReport.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string GenerateCsvReport(AuditResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        int estimatedCapacity = 128 + (result.Issues.Count * 192);
        StringBuilder sb = new(estimatedCapacity);
        sb.AppendLine("RuleId,File,Line,Column,Category,Severity,IsSuppressed,HasUnregisteredSuppression,SuppressionJustification,SuppressionOwner,SuppressionExpiresOn,Description,IsFixable,IssueType,CodeSnippet,SuggestedFix");

        foreach (IssueModel issue in result.Issues)
        {
            AppendCsvField(sb, issue.RuleId);
            sb.Append(',');
            AppendCsvField(sb, issue.FilePath);
            sb.Append(',');
            sb.Append(issue.LineNumber.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            sb.Append(issue.Column.ToString(CultureInfo.InvariantCulture));
            sb.Append(',');
            AppendCsvField(sb, issue.Category);
            sb.Append(',');
            sb.Append(issue.SeverityLabel);
            sb.Append(',');
            sb.Append(issue.IsSuppressed ? "true" : "false");
            sb.Append(',');
            sb.Append(issue.HasUnregisteredSuppression ? "true" : "false");
            sb.Append(',');
            AppendCsvField(sb, issue.SuppressionJustification);
            sb.Append(',');
            AppendCsvField(sb, issue.SuppressionOwner);
            sb.Append(',');
            AppendCsvField(sb, issue.SuppressionExpiresOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty);
            sb.Append(',');
            AppendCsvField(sb, issue.Description);
            sb.Append(',');
            sb.Append(issue.IsFixable ? "true" : "false");
            sb.Append(',');
            AppendCsvField(sb, issue.IssueType);
            sb.Append(',');
            AppendCsvField(sb, issue.CodeSnippet);
            sb.Append(',');
            AppendCsvField(sb, issue.SuggestedFix);
            sb.AppendLine();
        }

        return sb.ToString();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method SaveReport.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <param name="content"><!-- scaffold -->Scaffold documentation for string parameter content.</param>
    public static void SaveReport(string filePath, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(content);

        string cleanPath = Path.GetFullPath(filePath);
        string? dir = Path.GetDirectoryName(cleanPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = string.Create(
            CultureInfo.InvariantCulture,
            $"{cleanPath}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, cleanPath, overwrite: true);
            AppLogger.Info($"Report saved: {cleanPath}");
        }
        catch (Exception ex)
        {
            TryDeleteTempFile(tempPath);
            AppLogger.Error($"Failed to save report to {cleanPath}", ex);
            throw;
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method SaveReportAsync.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <param name="content"><!-- scaffold -->Scaffold documentation for string parameter content.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task result.</returns>
    public static async Task SaveReportAsync(string filePath, string content, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(content);

        string cleanPath = Path.GetFullPath(filePath);
        string? dir = Path.GetDirectoryName(cleanPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = string.Create(
            CultureInfo.InvariantCulture,
            $"{cleanPath}.{Guid.NewGuid():N}.tmp");

        try
        {
            await File.WriteAllTextAsync(tempPath, content, Utf8NoBom, ct).ConfigureAwait(false);
            File.Move(tempPath, cleanPath, overwrite: true);
            AppLogger.Info($"Report saved: {cleanPath}");
        }
        catch (Exception ex)
        {
            TryDeleteTempFile(tempPath);
            AppLogger.Error($"Failed to save report to {cleanPath}", ex);
            throw;
        }
    }

    private static string ToSarifLevel(IssueSeverity severity) => severity switch
    {
        IssueSeverity.Critical or IssueSeverity.High => "error",
        IssueSeverity.Warning or IssueSeverity.Medium => "warning",
        _ => "note"
    };

    private static void AppendCsvField(StringBuilder sb, string? value)
    {
        sb.Append('"');
        if (!string.IsNullOrEmpty(value))
        {
            // Neutralize spreadsheet formula injection characters (=, +, -, @) when opened in Excel/Sheets.
            char first = value[0];
            if (first is '=' or '+' or '-' or '@')
                sb.Append('\'');

            foreach (char c in value)
            {
                if (c == '"')
                    sb.Append("\"\"");
                else
                    sb.Append(c);
            }
        }
        sb.Append('"');
    }

    private static void TryDeleteTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort temp file cleanup.
        }
    }

    /// <summary>
    /// One file's findings, keyed by the report path rather than the leaf name, so two files that
    /// share a name in different directories stay separate sections.
    /// </summary>
    private sealed record ReportFileGroup(string ReportPath, IReadOnlyList<IssueModel> Issues)
    {
        public IssueSeverity WorstSeverity => Issues.Count == 0
            ? IssueSeverity.Info
            : Issues.Select(static i => i.Severity).OrderBy(static s => s.ToSortRank()).First();
    }

    /// <summary>
    /// Groups findings by root-relative report path, ordered by path, and within each file by
    /// urgency then line then column. Deterministic: the same result set always renders identically.
    /// </summary>
    private static List<ReportFileGroup> GroupByReportPath(IReadOnlyList<IssueModel> issues, string root)
    {
        return issues
            .GroupBy(issue => PathHelper.ToReportPath(root, issue.FilePath), PathComparer)
            .OrderBy(static g => g.Key, PathComparer)
            .Select(g => new ReportFileGroup(
                g.Key,
                g.OrderBy(static i => i.Severity.ToSortRank())
                 .ThenBy(static i => i.LineNumber)
                 .ThenBy(static i => i.Column)
                 .ThenBy(static i => i.RuleId, StringComparer.Ordinal)
                 .ToArray()))
            .ToList();
    }

    /// <summary>
    /// Resolves the root used for report paths: the explicit argument when supplied, otherwise the
    /// result's target (its containing directory when the target is a single file).
    /// </summary>
    private static string ResolveReportRoot(AuditResult result, string? reportRoot)
    {
        if (!string.IsNullOrWhiteSpace(reportRoot))
            return PathHelper.SanitizePath(reportRoot);

        if (File.Exists(result.TargetPath))
            return PathHelper.ResolveDirectory(result.TargetPath);

        return PathHelper.SanitizePath(result.TargetPath);
    }

    /// <summary>
    /// Writes an explicit scope line whenever the counts do not reconcile. The previous report
    /// silently printed a file count that disagreed with its own detail section.
    /// </summary>
    private static void AppendScopeReconciliation(StringBuilder sb, AuditResult result)
    {
        if (!result.CountsReconcile)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"  ⚠ Tally  : buckets={result.Tally.Total} but findings={result.TotalIssues} — counts do not reconcile.");
        }

        if (!result.ScopeReconciles)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"  ⚠ Scope  : {result.FilesWithFindings} files carry findings but only {result.FilesScanned} were enumerated.");
        }
    }
}

/// <summary><!-- scaffold -->Scaffold documentation for class StringExtensions.</summary>
internal static class StringExtensions
{
    /// <summary><!-- scaffold -->Scaffold documentation for method Truncate.</summary>
    /// <param name="s"><!-- scaffold -->Scaffold documentation for string? parameter s.</param>
    /// <param name="max"><!-- scaffold -->Scaffold documentation for int parameter max.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string Truncate(this string? s, int max)
    {
        if (string.IsNullOrEmpty(s))
            return string.Empty;
        if (max <= 0)
            return string.Empty;

        return s.Length <= max ? s : string.Concat(s.AsSpan(0, max), "...");
    }
}