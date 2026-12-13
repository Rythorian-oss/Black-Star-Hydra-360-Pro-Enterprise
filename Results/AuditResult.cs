using BlackStarHydra360.Backup;
using BlackStarHydra360.Core.Diagnostics;
using BlackStarHydra360.Engine;
using BlackStarHydra360.Mode;
using BlackStarHydra360.Model;
using System.Globalization;

namespace BlackStarHydra360.Results;

/// <summary><!-- scaffold -->Scaffold documentation for record AuditFileLedgerEntry.</summary>
public sealed record AuditFileLedgerEntry(
    string FileId,
    string ContentSha256,
    int FindingCount,
    int ActiveFindingCount,
    int SuppressedFindingCount,
    string Disposition,
    bool? Compiles,
    bool Verified);

/// <summary>
/// The outcome of one audit run: what was examined, what was found, and the reconciled counts.
/// </summary>
/// <remarks>
/// <para>Two corrections are applied here. The scan instant is a <see cref="DateTimeOffset"/>
/// captured in UTC rather than a local <see cref="DateTime"/>, so a report can be ordered and
/// compared across machines and daylight-saving boundaries. And the severity counters are derived
/// from a <see cref="SeverityTally"/> instead of being accumulated with High folded into Critical
/// and Medium into Warning, which is what made the header disagree with the detail table
/// (287 critical against 278 Critical + 9 High in the 2026-11-26 baseline).</para>
/// <para><see cref="CriticalCount"/>, <see cref="WarningCount"/> and <see cref="InfoCount"/> are
/// retained as read-only projections so existing call sites in the form, the CLI and the report
/// writers keep compiling. They now mean exactly one bucket each.</para>
/// </remarks>
public sealed class AuditResult
{
    /// <summary>Gets or sets the resolved audit target: a directory, or a single file.</summary>
    public string TargetPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the instant the run started, in UTC.</summary>
    public DateTimeOffset ScanDate { get; set; } = AuditClock.UtcNow();

    /// <summary>Gets or sets the audit mode the run was started with.</summary>
    public AuditMode Mode { get; set; }

    /// <summary>Gets or sets the wall-clock duration of the run.</summary>
    public TimeSpan Duration { get; set; }

    /// <summary>Gets or sets the verified findings, in collection order.</summary>
    public List<IssueModel> Issues { get; set; } = [];

    /// <summary>Gets or sets the deterministic gate outcomes that informed this audit.</summary>
    public List<DeterministicGateResult> DeterministicGates { get; set; } = [];

    /// <summary>Gets or sets one disposition row for every evaluated file in the audit scope.</summary>
    public List<AuditFileLedgerEntry> FileLedger { get; set; } = [];

    /// <summary>Gets or sets the number of files enumerated in the target scope.</summary>
    public int FilesScanned { get; set; }

    /// <summary>Gets or sets the number of distinct files carrying at least one finding.</summary>
    public int FilesWithFindings { get; set; }

    /// <summary>Gets or sets the number of files skipped because they could not be read.</summary>
    public int FilesSkipped { get; set; }

    /// <summary>Gets or sets the number of analyzer results reused from a content-matched prior audit.</summary>
    public int CachedAnalyzerResultCount { get; set; }

    /// <summary>Gets the five-bucket severity tally for the current issue set.</summary>
    public SeverityTally Tally { get; private set; } = SeverityTally.Empty;

    /// <summary>Gets the number of findings.</summary>
    public int TotalIssues => Issues.Count;

    /// <summary>Gets the number of Critical findings.</summary>
    public int CriticalCount => Tally.Critical;

    /// <summary>Gets the number of High findings.</summary>
    public int HighCount => Tally.High;

    /// <summary>Gets the number of Medium findings.</summary>
    public int MediumCount => Tally.Medium;

    /// <summary>Gets the number of Warning findings.</summary>
    public int WarningCount => Tally.Warning;

    /// <summary>Gets the number of Low findings.</summary>
    public int LowCount => Tally.Low;

    /// <summary>Gets the number of Info findings.</summary>
    public int InfoCount => Tally.Info;

    /// <summary>Gets the number of findings the repair engine can attempt.</summary>
    public int FixableCount { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the five buckets account for every finding. A false value
    /// means a severity was lost or double counted between collection and summary.
    /// </summary>
    public bool CountsReconcile => Tally.Reconciles(TotalIssues);

    /// <summary>
    /// Gets a value indicating whether the finding-file count is consistent with the enumerated
    /// count. A false value is reported in the header rather than hidden.
    /// </summary>
    public bool ScopeReconciles => FilesScanned == 0 || FilesWithFindings <= FilesScanned;

    /// <summary>Gets a value indicating whether the ledger accounts for every enumerated source file.</summary>
    public bool LedgerReconciles => FileLedger.Count == FilesScanned;

    /// <summary>Gets the number of files with zero active findings, a passing build, and completed verification.</summary>
    public int VerifiedCleanFileCount => FileLedger.Count(static entry =>
        entry.ActiveFindingCount == 0 && entry.Compiles == true && entry.Verified);

    /// <summary>Gets the verified clean-file percentage over every file in the ledger.</summary>
    public double? FileRepairRatePercent => FileLedger.Count == 0
        ? null
        : (double)VerifiedCleanFileCount / FileLedger.Count * 100;

    /// <summary>Gets the one-line run summary used by logs, the CLI and the status bar.</summary>
    public string Summary => string.Create(
        CultureInfo.InvariantCulture,
        $"{TotalIssues} issues ({Tally.ToSummaryFragment()}) — {FixableCount} policy-actionable in {FilesScanned} files (ledger {FileLedger.Count}) over {Duration.TotalSeconds:F1}s; reused {CachedAnalyzerResultCount} cached analyzer result(s); verified clean files {VerifiedCleanFileCount}/{FileLedger.Count} ({(FileRepairRatePercent is double rate ? $"{rate:F1}%" : "N/A")})");

    /// <summary>
    /// Recomputes the tally, the fixable count and the distinct-file count from
    /// <see cref="Issues"/>. Idempotent, and safe to call after a repair pass mutates the list.
    /// </summary>
    public void ComputeSummary()
    {
        Tally = SeverityTally.From(Issues);
        FixableCount = Issues.Count(static issue =>
        {
            if (issue.IsSuppressed || issue.HasUnregisteredSuppression)
                return false;

            RepairRulePolicy policy = RepairPolicy.ForRule(issue.RuleId);
            return policy.Action == "generate" || issue.IsFixable && policy.Action == "auto";
        });
        FilesWithFindings = CountDistinctFiles(Issues);

        if (!CountsReconcile)
        {
            AppLogger.Warning(string.Create(
                CultureInfo.InvariantCulture,
                $"Severity tally does not reconcile: buckets={Tally.Total}, findings={TotalIssues}."));
        }

        if (!ScopeReconciles)
        {
            AppLogger.Warning(string.Create(
                CultureInfo.InvariantCulture,
                $"Scope does not reconcile: {FilesWithFindings} files carry findings but only {FilesScanned} were enumerated."));
        }

        if (!LedgerReconciles)
        {
            AppLogger.Warning(string.Create(
                CultureInfo.InvariantCulture,
                $"File ledger does not reconcile: ledger={FileLedger.Count}, enumerated={FilesScanned}."));
        }

        AppLogger.Info($"Audit complete: {Summary}");
    }

    /// <summary>
    /// Counts distinct canonical file paths. Uses the same resolver as finding identity, so the
    /// number in the header and the rows in the detail cannot disagree about what a file is.
    /// </summary>
    private static int CountDistinctFiles(IReadOnlyList<IssueModel> issues)
    {
        HashSet<string> paths = new(CanonicalPathResolver.Comparer);

        foreach (IssueModel issue in issues)
        {
            string path = CanonicalPathResolver.TryNormalize(issue.FilePath, out CanonicalPath canonical)
                ? canonical.FullPath
                : issue.FilePath ?? string.Empty;

            if (path.Length > 0)
                paths.Add(path);
        }

        return paths.Count;
    }
}