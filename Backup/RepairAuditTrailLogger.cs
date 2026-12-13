using BlackStarHydra360.Engine;
using BlackStarHydra360.Model;
using BlackStarHydra360.Results;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BlackStarHydra360.Backup;

/// <summary>
/// Represents an issue that was evaluated during a repair session but could not be automatically fixed.
/// </summary>
public sealed class UnrepairedIssueLog
{
    /// <summary><!-- scaffold -->Scaffold documentation for property Timestamp.</summary>
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
    /// <summary><!-- scaffold -->Scaffold documentation for property RuleId.</summary>
    public string RuleId { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Category.</summary>
    public string Category { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Severity.</summary>
    public IssueSeverity Severity { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property FilePath.</summary>
    public string FilePath { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property LineNumber.</summary>
    public int LineNumber { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property Description.</summary>
    public string Description { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property IsFixable.</summary>
    public bool IsFixable { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property CodeSnippet.</summary>
    public string CodeSnippet { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property SuggestedFix.</summary>
    public string SuggestedFix { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property SkipReason.</summary>
    public string SkipReason { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property PolicyAction.</summary>
    public string PolicyAction { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property RiskClass.</summary>
    public string RiskClass { get; init; } = string.Empty;
}

/// <summary>
/// Writes a comprehensive, timestamped evaluation log detailing every repaired and un-repaired issue
/// directly into the output directory where corrected files are saved.
/// </summary>
/// <remarks>
/// <para><b>Memory & LOH Hygiene:</b> Streams directly to disk via <see cref="StreamWriter"/>
/// instead of materializing multi-megabyte <see cref="StringBuilder"/> / <see cref="string"/>
/// instances on the Large Object Heap.</para>
/// <para><b>Hot-Load Safe:</b> Holds zero static references to caller assemblies, types, or delegates,
/// ensuring clean <c>AssemblyLoadContext</c> unloading.</para>
/// </remarks>
public static class RepairAuditTrailLogger
{
    private const int FileStreamBufferSize = 4096;
    private const int MaxCollisionAttempts = 1000;

    // Cached corelib-only instances — zero AssemblyLoadContext retention.
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private readonly record struct RuleSummary(string RuleId, string Category, string SkipReason, int Count);

    /// <summary>
    /// Generates and saves a timestamped repair evaluation log file in the specified output directory.
    /// Returns the full path to the saved log file.
    /// </summary>
    public static string WriteSessionReport(
        string outputDirectory,
        string? auditTargetPath,
        string modeLabel,
        DateTime sessionStartedAt,
        DateTime sessionCompletedAt,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues)
    {
        return WriteSessionReportCore(
            outputDirectory,
            auditTargetPath,
            modeLabel,
            sessionStartedAt,
            sessionCompletedAt,
            repairedActions,
            unrepairedIssues,
            sessionOutcome: null);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method WriteSessionReport.</summary>
    /// <param name="outputDirectory"><!-- scaffold -->Scaffold documentation for string parameter outputDirectory.</param>
    /// <param name="sessionOutcome"><!-- scaffold -->Scaffold documentation for RepairSessionOutcome parameter sessionOutcome.</param>
    /// <param name="repairedActions"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;RepairActionLog&gt; parameter repairedActions.</param>
    /// <param name="unrepairedIssues"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;UnrepairedIssueLog&gt; parameter unrepairedIssues.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string WriteSessionReport(
        string outputDirectory,
        RepairSessionOutcome sessionOutcome,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues)
    {
        ArgumentNullException.ThrowIfNull(sessionOutcome);

        return WriteSessionReportCore(
            outputDirectory,
            sessionOutcome.AuditTargetPath,
            sessionOutcome.ModeLabel,
            sessionOutcome.StartedAtUtc,
            sessionOutcome.CompletedAtUtc,
            repairedActions,
            unrepairedIssues,
            sessionOutcome);
    }

    private static string WriteSessionReportCore(
        string outputDirectory,
        string? auditTargetPath,
        string modeLabel,
        DateTime sessionStartedAt,
        DateTime sessionCompletedAt,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues,
        RepairSessionOutcome? sessionOutcome)
    {
        ArgumentNullException.ThrowIfNull(modeLabel);
        ArgumentNullException.ThrowIfNull(repairedActions);
        ArgumentNullException.ThrowIfNull(unrepairedIssues);

        string targetDir = ResolveTargetDirectory(outputDirectory);
        Directory.CreateDirectory(targetDir);

        (FileStream stream, string fullLogPath) = CreateUniqueLogStream(
            targetDir, sessionCompletedAt, async: false);

        using (stream)
        using (var writer = new StreamWriter(stream, Utf8NoBom, FileStreamBufferSize, leaveOpen: false))
        {
            WriteReportContent(
                writer,
                targetDir,
                auditTargetPath,
                modeLabel,
                sessionStartedAt,
                sessionCompletedAt,
                repairedActions,
                unrepairedIssues,
                sessionOutcome);
        }

        string actionJournalPath = WriteActionJournal(fullLogPath, repairedActions);
        AppLogger.Info($"Saved timestamped repair evaluation log to: {fullLogPath}");
        AppLogger.Info($"Saved replayable repair action journal to: {actionJournalPath}");
        return fullLogPath;
    }

    /// <summary>
    /// Asynchronously generates and saves a timestamped repair evaluation log file without blocking thread-pool threads.
    /// </summary>
    public static async Task<string> WriteSessionReportAsync(
        string outputDirectory,
        string? auditTargetPath,
        string modeLabel,
        DateTime sessionStartedAt,
        DateTime sessionCompletedAt,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues,
        CancellationToken cancellationToken = default)
    {
        return await WriteSessionReportAsync(
            outputDirectory,
            auditTargetPath,
            modeLabel,
            sessionStartedAt,
            sessionCompletedAt,
            repairedActions,
            unrepairedIssues,
            sessionOutcome: null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method WriteSessionReportAsync.</summary>
    /// <param name="outputDirectory"><!-- scaffold -->Scaffold documentation for string parameter outputDirectory.</param>
    /// <param name="sessionOutcome"><!-- scaffold -->Scaffold documentation for RepairSessionOutcome parameter sessionOutcome.</param>
    /// <param name="repairedActions"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;RepairActionLog&gt; parameter repairedActions.</param>
    /// <param name="unrepairedIssues"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;UnrepairedIssueLog&gt; parameter unrepairedIssues.</param>
    /// <param name="cancellationToken"><!-- scaffold -->Scaffold documentation for CancellationToken parameter cancellationToken.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;string&gt; result.</returns>
    public static Task<string> WriteSessionReportAsync(
        string outputDirectory,
        RepairSessionOutcome sessionOutcome,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sessionOutcome);

        return WriteSessionReportAsync(
            outputDirectory,
            sessionOutcome.AuditTargetPath,
            sessionOutcome.ModeLabel,
            sessionOutcome.StartedAtUtc,
            sessionOutcome.CompletedAtUtc,
            repairedActions,
            unrepairedIssues,
            sessionOutcome,
            cancellationToken);
    }

    private static async Task<string> WriteSessionReportAsync(
        string outputDirectory,
        string? auditTargetPath,
        string modeLabel,
        DateTime sessionStartedAt,
        DateTime sessionCompletedAt,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues,
        RepairSessionOutcome? sessionOutcome,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(modeLabel);
        ArgumentNullException.ThrowIfNull(repairedActions);
        ArgumentNullException.ThrowIfNull(unrepairedIssues);

        cancellationToken.ThrowIfCancellationRequested();

        string targetDir = ResolveTargetDirectory(outputDirectory);
        Directory.CreateDirectory(targetDir);

        (FileStream stream, string fullLogPath) = CreateUniqueLogStream(
            targetDir, sessionCompletedAt, async: true);

        await using (stream.ConfigureAwait(false))
        await using (var writer = new StreamWriter(stream, Utf8NoBom, FileStreamBufferSize, leaveOpen: false))
        {
            WriteReportContent(
                writer,
                targetDir,
                auditTargetPath,
                modeLabel,
                sessionStartedAt,
                sessionCompletedAt,
                repairedActions,
                unrepairedIssues,
                sessionOutcome);

            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        AppLogger.Info($"Saved timestamped repair evaluation log to: {fullLogPath}");
        return fullLogPath;
    }

    private static string ResolveTargetDirectory(string outputDirectory) =>
        string.IsNullOrWhiteSpace(outputDirectory)
            ? AppContext.BaseDirectory
            : PathHelper.SanitizePath(outputDirectory);

    /// <summary>
    /// Atomically opens a brand-new log file using <see cref="FileMode.CreateNew"/> so concurrent
    /// or sub-second sessions never overwrite an existing audit trail.
    /// </summary>
    private static (FileStream Stream, string FullPath) CreateUniqueLogStream(
        string targetDir,
        DateTime sessionCompletedAt,
        bool async)
    {
        string baseStamp = string.Create(
            CultureInfo.InvariantCulture,
            $"hydra_repair_log_{sessionCompletedAt:yyyyMMdd_HHmmss_fff}");

        FileOptions options = async
            ? FileOptions.Asynchronous | FileOptions.SequentialScan
            : FileOptions.SequentialScan;

        for (int attempt = 0; attempt < MaxCollisionAttempts; attempt++)
        {
            string fileName = attempt == 0
                ? $"{baseStamp}.txt"
                : string.Create(CultureInfo.InvariantCulture, $"{baseStamp}_{attempt:D2}.txt");

            string candidatePath = Path.Combine(targetDir, fileName);

            try
            {
                var stream = new FileStream(
                    candidatePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.Read,
                    FileStreamBufferSize,
                    options);

                return (stream, candidatePath);
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
                // Collision within the same millisecond; advance suffix and retry.
            }
        }

        throw new IOException(
            $"Unable to allocate a unique repair log filename in '{targetDir}' after {MaxCollisionAttempts} attempts.");
    }

    private static void WriteReportContent(
        StreamWriter writer,
        string targetDir,
        string? auditTargetPath,
        string modeLabel,
        DateTime sessionStartedAt,
        DateTime sessionCompletedAt,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues,
        RepairSessionOutcome? sessionOutcome)
    {
        // Single-pass grouping: avoids duplicate Distinct().Count() HashSet allocations
        // and provides deterministic ordering for the file sections below.
        RepairActionLog[] completedActions = repairedActions.Where(static action => !action.WasRolledBack).ToArray();
        RepairActionLog[] rolledBackActions = repairedActions.Where(static action => action.WasRolledBack).ToArray();

        var groupedRepaired = completedActions.Length == 0
            ? []
            : completedActions
                .GroupBy(a => a.DestinationFile, PathComparer)
                .OrderBy(g => g.Key, PathComparer)
                .ToList();

        var groupedRolledBack = rolledBackActions.Length == 0
            ? []
            : rolledBackActions
                .GroupBy(a => a.DestinationFile, PathComparer)
                .OrderBy(g => g.Key, PathComparer)
                .ToList();

        var groupedUnrepaired = unrepairedIssues.Count == 0
            ? []
            : unrepairedIssues
                .GroupBy(u => u.FilePath, PathComparer)
                .OrderBy(g => g.Key, PathComparer)
                .ToList();

        TimeSpan duration = sessionCompletedAt - sessionStartedAt;
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;

        writer.WriteLine("================================================================================");
        writer.WriteLine("  ★ BLACK STAR HYDRA 360 — TIMESTAMPED REPAIR & EVALUATION AUDIT LOG");
        writer.WriteLine("================================================================================");
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  Session Started   : {sessionStartedAt:yyyy-MM-dd HH:mm:ss.fff}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  Session Completed : {sessionCompletedAt:yyyy-MM-dd HH:mm:ss.fff}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  Elapsed Duration  : {duration.TotalSeconds:F2}s"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  Execution Mode    : {SanitizeSingleLine(modeLabel)}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  Audit Source Path : {(string.IsNullOrWhiteSpace(auditTargetPath) ? "N/A" : auditTargetPath)}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  Saved Output Dir  : {targetDir}"));
        writer.WriteLine("--------------------------------------------------------------------------------");
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  TOTAL EVALUATED   : {sessionOutcome?.EvaluatedFindingCount ?? repairedActions.Count + unrepairedIssues.Count}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  APPLIED CORRECTIONS: {sessionOutcome?.AppliedCorrectionCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  VERIFIED CORRECTIONS: {sessionOutcome?.VerifiedCorrectionCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  STILL PRESENT      : {sessionOutcome?.StillPresentCorrectionCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  VERIFICATION UNAVAILABLE: {sessionOutcome?.VerificationUnavailableCorrectionCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  ROLLED-BACK CORRECTIONS: {sessionOutcome?.RolledBackCorrectionCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  CORRECTION ACCURACY: {FormatRatio(sessionOutcome?.VerifiedCorrectionCount, sessionOutcome?.AppliedCorrectionCount, sessionOutcome?.ActualCorrectionAccuracyRatePercent)}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  ACTUAL FILE CORRECTION RATE: {FormatRatio(sessionOutcome?.FilesWithVerifiedCorrections, sessionOutcome?.CorrectionCandidateFileCount, sessionOutcome?.ActualFileCorrectionRatePercent)}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  90% FILE TARGET    : {FormatTargetStatus(sessionOutcome?.Meets90PercentFileCorrectionTarget)}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  MARKED FIXABLE    : {sessionOutcome?.MarkedFixableFindingCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  APPLIED MARKED FIXABLE: {sessionOutcome?.AppliedMarkedFixableFindingCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  VERIFIED MARKED FIXABLE: {sessionOutcome?.VerifiedMarkedFixableFindingCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  UNRESOLVED FIXABLE: {sessionOutcome?.UnresolvedMarkedFixableFindingCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  UNACCOUNTED FIXABLE: {sessionOutcome?.UnaccountedMarkedFixableFindingCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  FILES MODIFIED    : {sessionOutcome?.ModifiedFileCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  FILES ROLLED BACK : {sessionOutcome?.RolledBackFileCount.ToString(CultureInfo.InvariantCulture) ?? "N/A"}"));
        string? recordedBuildVerification = sessionOutcome?.BuildVerificationSummary;
        string buildVerificationStatus = string.IsNullOrWhiteSpace(recordedBuildVerification)
            ? sessionOutcome is null
                ? "ERROR: repair outcome was unavailable."
                : sessionOutcome.ModifiedFileCount > 0
                    ? "ERROR: modified files have no recorded verification result."
                    : "NOT RUN: no modified files required verification."
            : recordedBuildVerification;
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  BUILD VERIFICATION: {SanitizeSingleLine(buildVerificationStatus)}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  TOTAL ACTIONS     : {sessionOutcome?.RepairActionCount.ToString(CultureInfo.InvariantCulture) ?? repairedActions.Count.ToString(CultureInfo.InvariantCulture)}"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  APPLIED ACTIONS   : {completedActions.Length} across {groupedRepaired.Count} file(s)"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  ROLLED-BACK ACTIONS: {rolledBackActions.Length} across {groupedRolledBack.Count} file(s)"));
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  UN-REPAIRED ITEMS : {unrepairedIssues.Count} across {groupedUnrepaired.Count} file(s)"));
        writer.WriteLine($"  NOTE              : {RepairSessionOutcome.FindingsDisclaimer}");
        writer.WriteLine("================================================================================");
        writer.WriteLine();

        // ── SECTION 1: APPLIED ITEMS ────────────────────────────────────────────
        writer.WriteLine("================================================================================");
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  [1] APPLIED ACTIONS ({completedActions.Length})"));
        writer.WriteLine("================================================================================");

        if (groupedRepaired.Count == 0)
        {
            writer.WriteLine("  No correction actions remained applied at session completion.");
            writer.WriteLine();
        }
        else
        {
            foreach (var group in groupedRepaired)
            {
                writer.Write("  FILE (SAVED): ");
                writer.WriteLine(group.Key);

                string sourceSample = group.First().SourceFile;
                if (!PathComparer.Equals(sourceSample, group.Key))
                {
                    writer.Write("  FILE (ORIG) : ");
                    writer.WriteLine(sourceSample);
                }

                writer.WriteLine("  ------------------------------------------------------------------------------");

                foreach (RepairActionLog item in group.OrderBy(x => x.LineNumber))
                {
                    writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"    [#{item.Sequence:D6} {item.Timestamp:HH:mm:ss.fff}] Line {item.LineNumber,-5} | [{item.RuleId}] {SanitizeSingleLine(item.Summary)}"));

                    if (!string.IsNullOrWhiteSpace(item.Detail))
                    {
                        WriteIndentedField(writer, "      Detail : ", item.Detail);
                    }

                    WriteIndentedField(writer, "      Policy : ", $"{item.PolicyAction} / Class {item.RiskClass}");
                    WriteIndentedField(writer, "      Before SHA-256: ", item.BeforeContentSha256);
                    WriteIndentedField(writer, "      After SHA-256 : ", item.AfterContentSha256);
                    foreach (RepairEditSpan span in item.EditSpans)
                    {
                        writer.WriteLine(string.Create(
                            CultureInfo.InvariantCulture,
                            $"      Edit span: old [{span.OldStart},{span.OldLength}] -> new [{span.NewStart},{span.NewLength}]"));
                    }
                }
                writer.WriteLine();
            }
        }

        writer.WriteLine("================================================================================");
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  [2] ROLLED-BACK ACTIONS ({rolledBackActions.Length})"));
        writer.WriteLine("================================================================================");

        if (groupedRolledBack.Count == 0)
        {
            writer.WriteLine("  No repair actions were rolled back.");
            writer.WriteLine();
        }
        else
        {
            foreach (var group in groupedRolledBack)
            {
                writer.Write("  FILE (RESTORED): ");
                writer.WriteLine(group.Key);

                foreach (RepairActionLog item in group.OrderBy(static action => action.LineNumber))
                {
                    writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"    [{item.Timestamp:HH:mm:ss.fff}] Line {item.LineNumber,-5} | [{item.RuleId}] {SanitizeSingleLine(item.Summary)}"));
                }

                writer.WriteLine();
            }
        }

        // ── SECTION 3: UN-REPAIRED SUMMARY BY RULE ──────────────────────────────
        writer.WriteLine("================================================================================");
        writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  [3] UN-REPAIRED ISSUES SUMMARY BY RULE ({unrepairedIssues.Count} TOTAL)"));
        writer.WriteLine("      Use this breakdown to prioritize new auto-repair rules or manual fixes.");
        writer.WriteLine("================================================================================");

        if (groupedUnrepaired.Count == 0)
        {
            writer.WriteLine("  No unresolved items were logged for this session.");
            writer.WriteLine();
        }
        else
        {
            var ruleBreakdown = unrepairedIssues
                .GroupBy(u => (u.RuleId, u.Category, u.SkipReason))
                .Select(g => new RuleSummary(g.Key.RuleId, g.Key.Category, g.Key.SkipReason, g.Count()))
                .OrderByDescending(r => r.Count)
                .ThenBy(r => r.RuleId, StringComparer.OrdinalIgnoreCase);

            foreach (RuleSummary r in ruleBreakdown)
            {
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"    • [{r.RuleId,-10}] ({r.Count,3}x) | {r.Category,-22} | Reason: {SanitizeSingleLine(r.SkipReason)}"));
            }
            writer.WriteLine();

            // ── SECTION 4: DETAILED ITEMIZED UN-REPAIRED LOG ────────────────────
            writer.WriteLine("================================================================================");
            writer.WriteLine("  [4] DETAILED ITEMIZED UN-REPAIRED ISSUES (WITH TIMESTAMPS & LOCATIONS)");
            writer.WriteLine("================================================================================");

            foreach (var fileGroup in groupedUnrepaired)
            {
                writer.Write("  FILE: ");
                writer.WriteLine(fileGroup.Key);
                writer.WriteLine("  ------------------------------------------------------------------------------");

                foreach (UnrepairedIssueLog u in fileGroup.OrderBy(x => x.LineNumber))
                {
                    writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"    [{u.Timestamp:HH:mm:ss.fff}] Line {u.LineNumber,-5} | [{u.RuleId}] [{u.Severity}] ({u.Category})"));
                    WriteIndentedField(writer, "      Issue       : ", u.Description);
                    WriteIndentedField(writer, "      Marked Fixable: ", u.IsFixable ? "Yes" : "No");
                    WriteIndentedField(writer, "      Policy      : ", $"{u.PolicyAction} / Class {u.RiskClass}");
                    WriteIndentedField(writer, "      Skip Reason : ", u.SkipReason);

                    if (!string.IsNullOrWhiteSpace(u.CodeSnippet))
                    {
                        WriteIndentedField(writer, "      Code        : ", u.CodeSnippet);
                    }

                    if (!string.IsNullOrWhiteSpace(u.SuggestedFix))
                    {
                        WriteIndentedField(writer, "      Suggestion  : ", u.SuggestedFix);
                    }
                }
                writer.WriteLine();
            }
        }

        writer.WriteLine("================================================================================");
        writer.WriteLine("  END OF REPORT");
        writer.WriteLine("================================================================================");
    }

    private static string FormatPercent(double? percent) =>
        percent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{percent.Value:F1}%")
            : "N/A (zero denominator)";

    private static string WriteActionJournal(string reportPath, IReadOnlyList<RepairActionLog> actions)
    {
        string journalPath = Path.ChangeExtension(reportPath, ".actions.jsonl");
        using FileStream stream = new(
            journalPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.Read,
            FileStreamBufferSize,
            FileOptions.SequentialScan);
        using StreamWriter writer = new(stream, Utf8NoBom, FileStreamBufferSize, leaveOpen: false);
        foreach (RepairActionLog action in actions.OrderBy(static action => action.Sequence))
            writer.WriteLine(JsonSerializer.Serialize(action));

        return journalPath;
    }

    private static string FormatRatio(int? numerator, int? denominator, double? percent) =>
        numerator.HasValue && denominator.HasValue
            ? string.Create(CultureInfo.InvariantCulture,
                $"{numerator.Value}/{denominator.Value} ({FormatPercent(percent)})")
            : "N/A (session outcome unavailable)";

    private static string FormatTargetStatus(bool? targetMet) => targetMet switch
    {
        true => "MET",
        false => "NOT MET",
        null => "N/A (no applied correction files)"
    };

    private static string SanitizeSingleLine(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        if (!value.AsSpan().ContainsAny('\r', '\n'))
            return value;

        return value.Replace("\r\n", " ", StringComparison.Ordinal)
                    .Replace('\r', ' ')
                    .Replace('\n', ' ');
    }

    private static void WriteIndentedField(StreamWriter writer, string prefix, string value)
    {
        if (!value.AsSpan().ContainsAny('\r', '\n'))
        {
            writer.Write(prefix);
            writer.WriteLine(value);
            return;
        }

        string continuationIndent = new(' ', prefix.Length);
        bool first = true;

        foreach (ReadOnlySpan<char> line in value.AsSpan().EnumerateLines())
        {
            writer.Write(first ? prefix : continuationIndent);
            writer.WriteLine(line);
            first = false;
        }
    }
}