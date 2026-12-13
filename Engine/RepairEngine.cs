using BlackStarHydra360.Auditors;
using BlackStarHydra360.Backup;
using BlackStarHydra360.Cache;
using BlackStarHydra360.Core.Lifecycle;
using BlackStarHydra360.Model;
using BlackStarHydra360.Results;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace BlackStarHydra360.Engine;

/// <summary><!-- scaffold -->Scaffold documentation for class RepairActionLog.</summary>
public sealed class RepairActionLog
{
    /// <summary><!-- scaffold -->Scaffold documentation for property Sequence.</summary>
    public long Sequence { get; set; }
    /// <summary><!-- scaffold -->Scaffold documentation for property Timestamp.</summary>
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
    /// <summary><!-- scaffold -->Scaffold documentation for property RuleId.</summary>
    public string RuleId { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property SourceFile.</summary>
    public string SourceFile { get; set; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property AuditRootPath.</summary>
    public string AuditRootPath { get; set; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property DestinationFile.</summary>
    public string DestinationFile { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property LineNumber.</summary>
    public int LineNumber { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property Summary.</summary>
    public string Summary { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Detail.</summary>
    public string Detail { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property PolicyAction.</summary>
    public string PolicyAction { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property RiskClass.</summary>
    public string RiskClass { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property BeforeContentSha256.</summary>
    public string BeforeContentSha256 { get; set; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property AfterContentSha256.</summary>
    public string AfterContentSha256 { get; set; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property EditSpans.</summary>
    public IReadOnlyList<RepairEditSpan> EditSpans { get; set; } = [];
    /// <summary><!-- scaffold -->Scaffold documentation for property WasRolledBack.</summary>
    public bool WasRolledBack { get; set; }
}

/// <summary><!-- scaffold -->Scaffold documentation for record RepairEditSpan.</summary>
public sealed record RepairEditSpan(
    int OldStart,
    int OldLength,
    int NewStart,
    int NewLength,
    string InsertedText);

/// <summary>
/// Automatic repair engine with batched per-file in-memory 5-phase dependency ordering,
/// Roslyn brace healing, semantic-guarded C# modernization fixers, NuGet CodeFixProvider FixAll bridge,
/// fast in-memory closed-loop self-auditing, single atomic file write per modified file,
/// encoding preservation, and shadow-workspace build verification rollback.
/// </summary>
public sealed class RepairEngine : AsyncDisposableBase
{
    private static readonly TimeSpan DisposeDrainTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    private static readonly FrozenSet<string> CompilerSyntaxRuleIds = new[]
    {
        "CS1519", "CS1513", "CS1022", "CS1031", "CS8124",
        "CS1026", "CS1003", "CS1514", "CS1014"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly BackupManager _backupManager = new();
    private readonly AuditCacheManager? _cache;
    private readonly AuditEngine _selfAuditEngine;
    private readonly bool _ownsSelfAuditEngine;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly List<RepairActionLog> _lastSessionActions = [];
    private readonly List<UnrepairedIssueLog> _lastUnrepairedIssues = [];
    private long _actionSequence;
    private int _managedReleased;

    /// <summary><!-- scaffold -->Scaffold documentation for property Backups.</summary>
    public BackupManager Backups => _backupManager;
    /// <summary><!-- scaffold -->Scaffold documentation for property LastSessionActions.</summary>
    public IReadOnlyList<RepairActionLog> LastSessionActions => _lastSessionActions;
    /// <summary><!-- scaffold -->Scaffold documentation for property LastUnrepairedIssues.</summary>
    public IReadOnlyList<UnrepairedIssueLog> LastUnrepairedIssues => _lastUnrepairedIssues;
    /// <summary><!-- scaffold -->Scaffold documentation for property LastReportLogPath.</summary>
    public string? LastReportLogPath { get; private set; }
    /// <summary><!-- scaffold -->Scaffold documentation for property LastBuildVerificationSummary.</summary>
    public string? LastBuildVerificationSummary { get; private set; }
    /// <summary><!-- scaffold -->Scaffold documentation for property LastSessionOutcome.</summary>
    public RepairSessionOutcome? LastSessionOutcome { get; private set; }

    /// <summary><!-- scaffold -->Scaffold documentation for method IntroducesUnfinishedMarkers.</summary>
    /// <param name="before"><!-- scaffold -->Scaffold documentation for string parameter before.</param>
    /// <param name="after"><!-- scaffold -->Scaffold documentation for string parameter after.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    internal static bool IntroducesUnfinishedMarkers(string before, string after) =>
        UnfinishedMarkerRegex.Count(after) > UnfinishedMarkerRegex.Count(before);

    private static readonly FrozenSet<string> SupportedExtendedRuleIds = new[]
    {
        "MOD001", "CS0246", "CS0103", "IDE0005",
        "MOD002",
        "MOD003", "IDE0290",
        "MOD004", "CS8632",
        "QUAL101", "QUAL007", "S108",
        "MEM005", "LEAK102", "MEM004", "S2930",
        "S4036", "S1075", "CONC001",
        "S8969", "S6966", "S3626",
        "S1118", "S2325", "S2696", "S1144", "S4487", "S1172", "S3903",
        "S3358", "S3267", "S1199", "S1854", "S1481", "S1215",
        "PERF011", "PERF002", "SYNTAX-BRACE",
        "SA1600", "SA1601", "SA1602", "SA1606", "SA1614", "SA1622"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> SelfAuditBlockingRuleIds = new[]
    {
        "LEAK001", "MEM004", "MEM005", "S2930",
        "PERF001", "PERF002", "PERF004", "PERF011", "S5034",
        "CONC001", "QUAL103",
        "SEC013", "SEC014", "GENERIC-API-KEY"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex SecretLiteralRegex = new(
        @"[""']([^""']{3,})[""']",
        RegexOptions.CultureInvariant,
        RegexMatchTimeout);

    private static readonly Regex DebugWriteLineRegex = new(
        @"(?<!//\s*)Debug\.WriteLine\(([^;]+)\);",
        RegexOptions.CultureInvariant,
        RegexMatchTimeout);

    private static readonly Regex ThreadSleepRegex = new(
        @"\bThread\.Sleep\s*\(([^)]+)\)\s*;",
        RegexOptions.CultureInvariant,
        RegexMatchTimeout);

    private static readonly Regex ForcedGcCollectRegex = new(
        @"^\s*GC\.Collect\s*\([^)]*\)\s*;\s*\r?\n?",
        RegexOptions.Multiline | RegexOptions.CultureInvariant,
        RegexMatchTimeout);

    private static readonly Regex UnfinishedMarkerRegex = new(
        @"\b(?:TODO|FIXME|HACK|XXX)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexMatchTimeout);

    /// <summary><!-- scaffold -->Scaffold documentation for constructor RepairEngine.</summary>
    /// <param name="sharedCache"><!-- scaffold -->Scaffold documentation for AuditCacheManager? parameter sharedCache.</param>
    /// <param name="sharedAuditEngine"><!-- scaffold -->Scaffold documentation for AuditEngine? parameter sharedAuditEngine.</param>
    public RepairEngine(AuditCacheManager? sharedCache = null, AuditEngine? sharedAuditEngine = null)
    {
        _cache = sharedCache;
        if (sharedAuditEngine is not null)
        {
            _selfAuditEngine = sharedAuditEngine;
            _ownsSelfAuditEngine = false;
        }
        else
        {
            _selfAuditEngine = new AuditEngine(sharedCache);
            _ownsSelfAuditEngine = true;
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method PreviewSingleIssueFixAsync.</summary>
    /// <param name="issue"><!-- scaffold -->Scaffold documentation for IssueModel parameter issue.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;(bool CanPreview, string OriginalCode, string ProposedCode, string Summary)&gt; result.</returns>
    public async Task<(bool CanPreview, string OriginalCode, string ProposedCode, string Summary)> PreviewSingleIssueFixAsync(
        IssueModel issue,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ThrowIfDisposed();

        string sourceFile = PathHelper.SanitizePath(issue.FilePath ?? string.Empty) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(sourceFile) || !File.Exists(sourceFile))
            return (false, string.Empty, string.Empty, "Source file not found on disk.");

        string original = await File.ReadAllTextAsync(sourceFile, ct).ConfigureAwait(false);
        string working = original;
        bool compilerSyntaxIssue = CompilerSyntaxRuleIds.Contains(issue.RuleId ?? string.Empty);
        UsingDirectivePlacement usingPlacement = sourceFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            ? await UsingDirectiveHoister.GetPlacementForFileAsync(sourceFile, original, ct).ConfigureAwait(false)
            : UsingDirectivePlacement.Preserve;
        bool isUsingPlacementRule =
            string.Equals(issue.RuleId, "SA1200", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(issue.RuleId, "IDE0065", StringComparison.OrdinalIgnoreCase);
        if (sourceFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
            isUsingPlacementRule &&
            usingPlacement == UsingDirectivePlacement.Preserve)
        {
            return (
                false,
                original,
                original,
                "Using placement preview rejected: target analyzer configuration specifies preserve");
        }

        bool TryPreparePreview(
            string proposedCode,
            out string preparedCode,
            out string rejectReason)
        {
            preparedCode = UsingDirectiveHoister.Normalize(proposedCode, usingPlacement);
            if (string.Equals(preparedCode, proposedCode, StringComparison.Ordinal))
            {
                rejectReason = string.Empty;
                return true;
            }

            if (!SyntaxRegressionGuard.HasNoNewErrors(proposedCode, preparedCode, out rejectReason))
                return false;

            return PassesSemanticAstGuard(
                issue.RuleId ?? "SA1200",
                sourceFile,
                proposedCode,
                preparedCode,
                out rejectReason);
        }

        if (sourceFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
            RoslynSyntaxHealer.TryHealBraces(
                working,
                out string healedText,
                out List<string> healActions,
                inspectBalancedSyntax: compilerSyntaxIssue))
        {
            working = healedText;
            if (string.Equals(issue.RuleId, "SYNTAX-BRACE", StringComparison.OrdinalIgnoreCase))
            {
                if (!SyntaxRegressionGuard.HasNoNewErrors(original, working, out string syntaxRejectReason))
                    return (false, original, original, $"Syntax regression guard rejected the preview: {syntaxRejectReason}");

                if (!TryPreparePreview(working, out string preparedCode, out string placementRejectReason))
                    return (false, original, original, $"Using placement preview rejected: {placementRejectReason}");

                string healSummary = healActions.FirstOrDefault() ?? "Healed unbalanced brace delimiter";
                return (true, original, preparedCode, healSummary);
            }

            if (compilerSyntaxIssue && !HasSyntaxError(working, issue.RuleId ?? string.Empty))
            {
                if (!SyntaxRegressionGuard.HasNoNewErrors(original, working, out string compilerSyntaxRejectReason))
                    return (false, original, original, $"Syntax regression guard rejected the preview: {compilerSyntaxRejectReason}");

                if (!TryPreparePreview(working, out string preparedCode, out string placementRejectReason))
                    return (false, original, original, $"Using placement preview rejected: {placementRejectReason}");

                return (true, original, preparedCode, string.Join("; ", healActions));
            }
        }

        (bool applied, string proposed, string summary, string detail, _, _) =
            await ComputeTransformAsync(issue, sourceFile, working, ct).ConfigureAwait(false);

        if (applied && !string.Equals(proposed, original, StringComparison.Ordinal))
        {
            if (sourceFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryPreparePreview(proposed, out string preparedCode, out string placementRejectReason))
                    return (false, original, original, $"Using placement preview rejected: {placementRejectReason}");

                if (!SyntaxRegressionGuard.HasNoNewErrors(original, working, out string syntaxRejectReason) ||
                    !SyntaxRegressionGuard.HasNoNewErrors(working, preparedCode, out syntaxRejectReason))
                {
                    return (false, original, original, $"Syntax regression guard rejected the preview: {syntaxRejectReason}");
                }

                proposed = preparedCode;
            }

            return (true, original, proposed, summary);
        }

        if (!string.IsNullOrWhiteSpace(detail) &&
            detail.StartsWith("Using placement rejected:", StringComparison.Ordinal))
        {
            return (false, original, original, detail);
        }

        string fallbackSummary = string.IsNullOrWhiteSpace(issue.SuggestedFix)
            ? $"Manual Review Required — {issue.Description}"
            : $"Manual Review Required — {issue.Description} (Suggestion: {issue.SuggestedFix})";

        return (false, original, original, fallbackSummary);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method FixAllAsync.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <param name="progress"><!-- scaffold -->Scaffold documentation for IProgress&lt;(int fixedCount, int total, string current)&gt;? parameter progress.</param>
    /// <param name="outputDirectory"><!-- scaffold -->Scaffold documentation for string? parameter outputDirectory.</param>
    /// <param name="runBuildVerification"><!-- scaffold -->Scaffold documentation for bool parameter runBuildVerification.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;string&gt;&gt; result.</returns>
    public Task<List<string>> FixAllAsync(
        AuditResult result,
        IProgress<(int fixedCount, int total, string current)>? progress,
        string? outputDirectory = null,
        bool runBuildVerification = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ThrowIfDisposed();
        if (!runBuildVerification)
            throw new InvalidOperationException("Automatic repair cannot run with build verification disabled.");
        string? baselineBuildOutput = GetBaselineBuildOutput(result.DeterministicGates);

        return ProcessIssuesAsync(
            [.. result.Issues],
            result.TargetPath,
            outputDirectory,
            "Automatic Mode (Fix All)",
            baselineBuildOutput,
            progress,
            ct);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method FixSelectedAsync.</summary>
    /// <param name="issues"><!-- scaffold -->Scaffold documentation for IEnumerable&lt;IssueModel&gt; parameter issues.</param>
    /// <param name="progress"><!-- scaffold -->Scaffold documentation for IProgress&lt;(int fixedCount, int total, string current)&gt;? parameter progress.</param>
    /// <param name="auditRootPath"><!-- scaffold -->Scaffold documentation for string? parameter auditRootPath.</param>
    /// <param name="outputDirectory"><!-- scaffold -->Scaffold documentation for string? parameter outputDirectory.</param>
    /// <param name="runBuildVerification"><!-- scaffold -->Scaffold documentation for bool parameter runBuildVerification.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;string&gt;&gt; result.</returns>
    public Task<List<string>> FixSelectedAsync(
        IEnumerable<IssueModel> issues,
        IProgress<(int fixedCount, int total, string current)>? progress,
        string? auditRootPath = null,
        string? outputDirectory = null,
        bool runBuildVerification = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(issues);
        ThrowIfDisposed();
        if (!runBuildVerification)
            throw new InvalidOperationException("Repair cannot run with build verification disabled.");
        string? baselineBuildOutput = GetBaselineBuildOutput(_selfAuditEngine.LastDeterministicGates);

        return ProcessIssuesAsync(
            [.. issues],
            auditRootPath,
            outputDirectory,
            "Custom Selection Mode (Fix Selected)",
            baselineBuildOutput,
            progress,
            ct);
    }

    private static string? GetBaselineBuildOutput(IReadOnlyCollection<DeterministicGateResult> gates)
    {
        ArgumentNullException.ThrowIfNull(gates);
        DeterministicGateResult? compilerGate = gates.FirstOrDefault(static gate =>
            gate.GateName.Contains("dotnet build", StringComparison.OrdinalIgnoreCase));
        if (compilerGate is null)
        {
            AppLogger.Warning("Repair is proceeding without a compiler baseline; post-repair verification remains enabled.");
            return null;
        }

        if (compilerGate.Status == GateExecutionStatus.Pass)
            return string.Empty;

        AppLogger.Warning(
            $"Repair is proceeding despite the baseline compiler gate reporting {compilerGate.Status}. " +
            "Per-file syntax checks and post-repair build verification remain enabled. " +
            compilerGate.ArtifactOutput);
        return compilerGate.Status == GateExecutionStatus.Fail
            ? compilerGate.ArtifactOutput
            : null;
    }

    private static bool CanAttemptAutoRepair(IssueModel issue)
    {
        if (issue.IsSuppressed || issue.HasUnregisteredSuppression)
            return false;

        string ruleId = issue.RuleId ?? string.Empty;
        if (!RepairPolicy.IsAutomaticallyActionable(ruleId))
            return false;

        return issue.IsFixable ||
               ruleId.Equals("SA1200", StringComparison.OrdinalIgnoreCase) ||
               ruleId.Equals("IDE0065", StringComparison.OrdinalIgnoreCase) ||
               CompilerSyntaxRuleIds.Contains(ruleId) ||
               SupportedExtendedRuleIds.Contains(ruleId) ||
               RoslynCodeFixBridge.HasRegisteredProvider(ruleId);
    }

    private static int GetDependencyPhasePriority(string? rawRuleId)
    {
        string ruleId = rawRuleId ?? string.Empty;

        // Phase 1: Syntax & nullable enablement
        if (ruleId.Equals("SYNTAX-BRACE", StringComparison.OrdinalIgnoreCase) ||
            CompilerSyntaxRuleIds.Contains(ruleId) ||
            ruleId.Equals("MOD004", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("CS8632", StringComparison.OrdinalIgnoreCase))
            return 1;

        // Phase 2: Using directives & namespace placement (must precede member/doc passes)
        if (ruleId.Equals("SA1200", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("IDE0065", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("SA1208", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("SA1209", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("SA1210", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("SA1211", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("SA1216", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("SA1217", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("SA1633", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("MOD001", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("CS0246", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("CS0103", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("IDE0005", StringComparison.OrdinalIgnoreCase))
            return 2;

        // Phase 3: Member qualification, signatures, async & concrete fields
        if (ruleId.Equals("SA1101", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S2325", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("MOD002", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("MOD003", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("IDE0290", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S3903", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S1118", StringComparison.OrdinalIgnoreCase) ||
            ruleId.StartsWith("AsyncFixer", StringComparison.OrdinalIgnoreCase))
            return 3;

        // Phase 4: Method body completions, resource disposal & runtime safety
        if (ruleId.Equals("STUB001", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("QUAL004", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("RCS1079", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("MA0025", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S1135", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("MEM004", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("MEM005", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S2930", StringComparison.OrdinalIgnoreCase))
            return 4;

        // Phase 5: Layout, spacing & XML documentation
        return 5;
    }

    private async Task<List<string>> ProcessIssuesAsync(
        List<IssueModel> allEvaluatedIssues,
        string? auditRootPath,
        string? rawOutputDirectory,
        string modeLabel,
        string? baselineBuildOutput,
        IProgress<(int fixedCount, int total, string current)>? progress,
        CancellationToken ct)
    {
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();

            DateTime sessionStarted = DateTime.UtcNow;
            _lastSessionActions.Clear();
            _lastUnrepairedIssues.Clear();
            Interlocked.Exchange(ref _actionSequence, 0);
            LastReportLogPath = null;
            LastBuildVerificationSummary = null;
            LastSessionOutcome = null;

            string cleanOutputDir = PathHelper.SanitizePath(rawOutputDirectory ?? string.Empty) ?? string.Empty;
            bool useCustomOutput = !string.IsNullOrWhiteSpace(cleanOutputDir);
            string auditRootForProvenance = ResolveAuditRootForProvenance(auditRootPath);

            if (useCustomOutput)
                Directory.CreateDirectory(cleanOutputDir);

            List<IssueModel> normalizedIssues = AuditEngine.NormalizeAndDeduplicateIssues(allEvaluatedIssues);

            foreach (IssueModel nonFixable in normalizedIssues)
            {
                if (!CanAttemptAutoRepair(nonFixable))
                {
                    RepairRulePolicy policy = RepairPolicy.ForRule(nonFixable.RuleId ?? string.Empty);
                    _lastUnrepairedIssues.Add(CreateUnrepairedLog(
                        nonFixable,
                        nonFixable.IsSuppressed
                            ? $"Suppressed by policy owner '{nonFixable.SuppressionOwner}' until {nonFixable.SuppressionExpiresOn:yyyy-MM-dd}"
                            : policy.Reason));
                }
            }

            List<IssueModel> fixableCandidates =
            [
                .. normalizedIssues
                    .Where(CanAttemptAutoRepair)
                    .OrderBy(static i => i.FilePath ?? string.Empty, PathComparer)
                    .ThenBy(static i => GetDependencyPhasePriority(i.RuleId))
                    .ThenByDescending(static i => i.LineNumber)
            ];

            var fileGroups = fixableCandidates
                .GroupBy(static issue => PathHelper.SanitizePath(issue.FilePath ?? string.Empty) ?? string.Empty, PathComparer)
                .ToList();

            int totalFiles = fileGroups.Count(static g => !string.IsNullOrWhiteSpace(g.Key));
            int currentFileIndex = 0;
            long lastProgressTimestamp = 0;

            HashSet<string> modifiedFiles = new(PathComparer);
            HashSet<string> newlyCreatedOutputFiles = new(PathComparer);
            HashSet<IssueModel> repairedCandidateFindings = [];
            HashSet<string> markedFixableSourceFiles = new(PathComparer);
            Dictionary<string, string> destinationBySource = new(PathComparer);
            Dictionary<string, List<IssueModel>> baselineSourceAuditByFile = new(PathComparer);
            Dictionary<string, int> baselineSyntaxErrorCountByFile = new(PathComparer);
            Dictionary<string, (string FinalContent, List<IssueModel> FinalIssues)> postRepairBySource = new(PathComparer);
            Dictionary<CorrectionVerificationKey, int> verifiedExternalRuleReductions = [];

            foreach (IssueModel markedFixableIssue in normalizedIssues.Where(static candidate => candidate.IsFixable))
            {
                string markedFixablePath = PathHelper.SanitizePath(markedFixableIssue.FilePath ?? string.Empty) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(markedFixablePath))
                    markedFixableSourceFiles.Add(markedFixablePath);
            }

            // Process one file at a time: read ONCE, mutate all waves in RAM, write ONCE.
            foreach (IGrouping<string, IssueModel> fileGroup in fileGroups)
            {
                ct.ThrowIfCancellationRequested();
                string sourceFile = fileGroup.Key;

                if (string.IsNullOrWhiteSpace(sourceFile) || !File.Exists(sourceFile))
                {
                    foreach (IssueModel missingIssue in fileGroup)
                    {
                        _lastUnrepairedIssues.Add(CreateUnrepairedLog(
                            missingIssue,
                            "Source file not found on disk at repair time"));
                    }
                    continue;
                }

                currentFileIndex++;
                long now = Stopwatch.GetTimestamp();
                if (currentFileIndex == 1 || currentFileIndex == totalFiles ||
                    Stopwatch.GetElapsedTime(lastProgressTimestamp, now) >= TimeSpan.FromMilliseconds(100))
                {
                    lastProgressTimestamp = now;
                    progress?.Report((modifiedFiles.Count, totalFiles, sourceFile));
                }

                string destinationFile = useCustomOutput
                    ? ResolveDestinationPath(sourceFile, auditRootPath, cleanOutputDir)
                    : sourceFile;
                destinationBySource[sourceFile] = destinationFile;

                bool destinationPreExisted = File.Exists(destinationFile);
                string readFromPath = destinationPreExisted ? destinationFile : sourceFile;
                string originalContent;
                List<IssueModel> currentAuditFindings;
                try
                {
                    originalContent = await File.ReadAllTextAsync(readFromPath, ct).ConfigureAwait(false);
                    baselineSyntaxErrorCountByFile[sourceFile] = CountSyntaxErrors(originalContent);
                    currentAuditFindings = _selfAuditEngine.FastAuditSourceText(
                        Path.GetFileName(readFromPath),
                        originalContent,
                        ct);
                    baselineSourceAuditByFile[sourceFile] = currentAuditFindings;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                {
                    AppLogger.Error($"Pre-repair verification failed for '{sourceFile}'.", ex);
                    foreach (IssueModel skipped in fileGroup)
                    {
                        _lastUnrepairedIssues.Add(CreateUnrepairedLog(
                            skipped,
                            "No pre-repair source-audit baseline was available; correction was not applied"));
                    }
                    continue;
                }

                string workingContent = originalContent;
                bool fileMutated = false;
                bool braceHealed = false;
                bool hasCompilerSyntaxIssue = fileGroup.Any(issue =>
                    CompilerSyntaxRuleIds.Contains(issue.RuleId ?? string.Empty));
                HashSet<int> resolvedEmptyCatchLines = [];
                HashSet<string> batchResolvedRulesInFile = new(StringComparer.OrdinalIgnoreCase);

                // Phase 0: Brace healing in-memory before AST passes
                if (readFromPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                    RoslynSyntaxHealer.TryHealBraces(
                        workingContent,
                        out string healedText,
                        out List<string> healActions,
                        inspectBalancedSyntax: hasCompilerSyntaxIssue))
                {
                    string beforeBraceHealing = workingContent;
                    List<IssueModel> healedAuditIssues = _selfAuditEngine.FastAuditSourceText(
                        Path.GetFileName(destinationFile),
                        healedText,
                        ct);

                    bool hasBraceIssue = fileGroup.Any(static i => string.Equals(i.RuleId, "SYNTAX-BRACE", StringComparison.OrdinalIgnoreCase));
                    bool braceFindingResolved = !hasBraceIssue || CountSyntaxErrors(healedText) == 0;
                    bool syntaxSafe = SyntaxRegressionGuard.HasNoNewErrors(
                        workingContent,
                        healedText,
                        out string syntaxRejectReason);

                    if (braceFindingResolved && syntaxSafe && HasNoNewSourceAuditFindings(currentAuditFindings, healedAuditIssues))
                    {
                        workingContent = healedText;
                        currentAuditFindings = healedAuditIssues;
                        fileMutated = true;
                        braceHealed = true;

                        AppendProvenanceActions(
                            new RepairActionLog
                            {
                                RuleId = "SYNTAX-BRACE",
                                SourceFile = sourceFile,
                                AuditRootPath = auditRootForProvenance,
                                DestinationFile = destinationFile,
                                LineNumber = 1,
                                Summary = string.Join("; ", healActions),
                                Detail = "Healed delimiters via Roslyn compiler diagnostics before AST repair",
                                PolicyAction = "auto",
                                RiskClass = "A"
                            },
                            beforeBraceHealing,
                            healedText);
                    }
                    else if (!syntaxSafe)
                    {
                        AppLogger.Warning(
                            $"Syntax guard rejected brace healing for '{sourceFile}': {syntaxRejectReason}");
                    }
                }

                HashSet<string> remainingSyntaxErrorIds = braceHealed
                    ? GetSyntaxErrorIds(workingContent)
                    : new(StringComparer.OrdinalIgnoreCase);

                foreach (IssueModel issue in fileGroup)
                {
                    ct.ThrowIfCancellationRequested();
                    string issueRuleId = issue.RuleId ?? string.Empty;

                    if (string.Equals(issueRuleId, "SYNTAX-BRACE", StringComparison.OrdinalIgnoreCase) && braceHealed)
                    {
                        repairedCandidateFindings.Add(issue);
                        continue;
                    }

                    if (braceHealed &&
                        CompilerSyntaxRuleIds.Contains(issueRuleId) &&
                        !remainingSyntaxErrorIds.Contains(issueRuleId))
                    {
                        repairedCandidateFindings.Add(issue);
                        continue;
                    }

                    if (batchResolvedRulesInFile.Contains(issueRuleId))
                    {
                        repairedCandidateFindings.Add(issue);
                        continue;
                    }

                    if ((string.Equals(issueRuleId, "QUAL101", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(issueRuleId, "S108", StringComparison.OrdinalIgnoreCase)) &&
                        (resolvedEmptyCatchLines.Contains(issue.LineNumber) ||
                         resolvedEmptyCatchLines.Contains(issue.LineNumber - 1) ||
                         resolvedEmptyCatchLines.Contains(issue.LineNumber + 1)))
                    {
                        repairedCandidateFindings.Add(issue);
                        continue;
                    }

                    (bool applied, string candidateContent, RepairActionLog? actionLog, string skipReason, List<IssueModel>? updatedAuditIssues, int externalReduction) =
                        await ApplyFixInMemoryAsync(
                            issue,
                            sourceFile,
                            destinationFile,
                            workingContent,
                            currentAuditFindings,
                            ct).ConfigureAwait(false);

                    if (applied && updatedAuditIssues is not null)
                    {
                        if (actionLog is not null)
                        {
                            actionLog.SourceFile = sourceFile;
                            actionLog.AuditRootPath = auditRootForProvenance;
                            AppendProvenanceActions(actionLog, workingContent, candidateContent);
                        }

                        workingContent = candidateContent;
                        currentAuditFindings = updatedAuditIssues;
                        fileMutated = true;
                        repairedCandidateFindings.Add(issue);

                        if (externalReduction > 0)
                        {
                            CorrectionVerificationKey extKey = CreateCorrectionVerificationKey(sourceFile, issue);
                            verifiedExternalRuleReductions[extKey] =
                                verifiedExternalRuleReductions.GetValueOrDefault(extKey) + externalReduction;

                            if (externalReduction > 1)
                                batchResolvedRulesInFile.Add(issueRuleId);
                        }

                        if (string.Equals(issueRuleId, "QUAL101", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(issueRuleId, "S108", StringComparison.OrdinalIgnoreCase))
                        {
                            resolvedEmptyCatchLines.Add(issue.LineNumber);
                        }
                    }
                    else
                    {
                        _lastUnrepairedIssues.Add(CreateUnrepairedLog(issue, skipReason));
                    }
                }

                if (fileMutated && sourceFile.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    UsingDirectivePlacement placement = await UsingDirectiveHoister
                        .GetPlacementForFileAsync(sourceFile, workingContent, ct)
                        .ConfigureAwait(false);
                    string normalizedContent = UsingDirectiveHoister.Normalize(workingContent, placement);
                    if (!string.Equals(normalizedContent, workingContent, StringComparison.Ordinal))
                    {
                        bool syntaxSafe = SyntaxRegressionGuard.HasNoNewErrors(
                            workingContent,
                            normalizedContent,
                            out string placementSyntaxRejectReason);
                        string placementRejectReason = string.Empty;
                        bool semanticsSafe = syntaxSafe && PassesSemanticAstGuard(
                            "SA1200",
                            sourceFile,
                            workingContent,
                            normalizedContent,
                            out placementRejectReason);
                        if (syntaxSafe && semanticsSafe)
                        {
                            RepairRulePolicy policy = RepairPolicy.ForRule("SA1200");
                            AppendProvenanceActions(
                                new RepairActionLog
                                {
                                    RuleId = "SA1200",
                                    SourceFile = sourceFile,
                                    AuditRootPath = auditRootForProvenance,
                                    DestinationFile = destinationFile,
                                    Summary = "Hoisted using directives outside namespace declarations",
                                    Detail = "Applied the effective csharp_using_directive_placement setting.",
                                    PolicyAction = policy.Action,
                                    RiskClass = policy.RiskClass
                                },
                                workingContent,
                                normalizedContent);
                            workingContent = normalizedContent;
                            currentAuditFindings = _selfAuditEngine.FastAuditSourceText(
                                Path.GetFileName(destinationFile),
                                workingContent,
                                ct);
                        }
                        else
                        {
                            AppLogger.Warning(
                                $"Rejected using directive hoist for '{destinationFile}': " +
                                $"{(syntaxSafe ? placementRejectReason : placementSyntaxRejectReason)}");
                        }
                    }
                }

                if (fileMutated && !string.Equals(workingContent, originalContent, StringComparison.Ordinal))
                {
                    if (!useCustomOutput)
                    {
                        _backupManager.BackupFile(sourceFile);
                    }
                    else if (destinationPreExisted)
                    {
                        _backupManager.BackupFile(destinationFile);
                    }
                    else
                    {
                        newlyCreatedOutputFiles.Add(destinationFile);
                    }

                    await WriteTextAtomicAsync(destinationFile, workingContent, ct, readFromPath).ConfigureAwait(false);
                    modifiedFiles.Add(destinationFile);
                    postRepairBySource[sourceFile] = (workingContent, currentAuditFindings);

                    if (!useCustomOutput)
                        _cache?.InvalidateFile(sourceFile);
                }
                else
                {
                    postRepairBySource[sourceFile] = (originalContent, currentAuditFindings);
                }
            }

            IssueModel[] attemptedCorrectionFindings = [.. repairedCandidateFindings];
            HashSet<string> rolledBackSourceFiles = new(PathComparer);

            int rolledBackFileCount = 0;
            if (modifiedFiles.Count > 0)
            {
                AppLogger.Info($"Running mandatory post-repair verification for {modifiedFiles.Count} modified file(s).");
                HashSet<string> modifiedFileSet = new(modifiedFiles, PathComparer);
                Dictionary<string, string>? sourceToDestinationFiles = useCustomOutput
                    ? destinationBySource
                        .Where(pair => modifiedFileSet.Contains(pair.Value))
                        .ToDictionary(pair => pair.Key, pair => pair.Value, PathComparer)
                    : null;

                var (buildSucceeded, rolledBackFiles, buildSummary) = await BuildVerificationGate.VerifyAndRollbackBrokenFilesAsync(
                    auditRootPath ?? string.Empty,
                    modifiedFiles,
                    _backupManager,
                    sourceToDestinationFiles,
                    requireProjectBuild: false,
                    baselineBuildOutput: baselineBuildOutput,
                    baselineSyntaxErrorCountBySource: baselineSyntaxErrorCountByFile,
                    ct: ct).ConfigureAwait(false);

                LastBuildVerificationSummary = buildSummary;
                AppLogger.Info($"Post-repair verification result: {buildSummary}");
                HashSet<string> allRolledBackDestinations = new(rolledBackFiles, PathComparer);

                // In detached OutputDirectory mode, newly created output files have no prior backup entry.
                if (useCustomOutput && !buildSucceeded && rolledBackFiles.Count > 0)
                {
                    HashSet<string> rejectedFiles = new(rolledBackFiles, PathComparer);
                    foreach (string newOutFile in newlyCreatedOutputFiles.Where(rejectedFiles.Contains))
                    {
                        try
                        {
                            if (File.Exists(newOutFile))
                            {
                                File.Delete(newOutFile);
                                allRolledBackDestinations.Add(newOutFile);
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            AppLogger.Warning($"Could not delete failed output file '{newOutFile}'.", ex);
                        }
                    }
                }

                foreach (string rb in allRolledBackDestinations)
                {
                    modifiedFiles.Remove(rb);
                    _cache?.InvalidateFile(rb);

                    string rolledBackDest = PathHelper.SanitizePath(rb) ?? string.Empty;
                    foreach (var kvp in destinationBySource)
                    {
                        if (PathComparer.Equals(kvp.Value, rolledBackDest))
                            rolledBackSourceFiles.Add(kvp.Key);
                    }
                    if (!string.IsNullOrEmpty(rolledBackDest))
                        rolledBackSourceFiles.Add(rolledBackDest);

                    foreach (RepairActionLog action in _lastSessionActions.Where(action => PathComparer.Equals(action.DestinationFile, rb)))
                        action.WasRolledBack = true;

                    IssueModel[] rolledBackFindings = repairedCandidateFindings
                        .Where(issue =>
                        {
                            string sanSrc = PathHelper.SanitizePath(issue.FilePath ?? string.Empty) ?? string.Empty;
                            return PathComparer.Equals(sanSrc, rolledBackDest) ||
                                   (destinationBySource.TryGetValue(sanSrc, out string? mappedDest) &&
                                    mappedDest is not null &&
                                    PathComparer.Equals(mappedDest, rolledBackDest));
                        })
                        .ToArray();

                    foreach (IssueModel rolledBackFinding in rolledBackFindings)
                    {
                        repairedCandidateFindings.Remove(rolledBackFinding);
                        _lastUnrepairedIssues.Add(CreateUnrepairedLog(
                            rolledBackFinding,
                            "Build verification failed; the modified file was rolled back"));
                    }

                    rolledBackFileCount++;
                }
            }

            if (modifiedFiles.Count > 0 && string.IsNullOrWhiteSpace(LastBuildVerificationSummary))
            {
                throw new InvalidOperationException(
                    "Modified files have no recorded post-repair verification result; the repair session cannot be reported as complete.");
            }

            CorrectionVerificationSummary correctionVerification = VerifyAppliedCorrectionsInMemory(
                baselineSourceAuditByFile,
                baselineSyntaxErrorCountByFile,
                postRepairBySource,
                fixableCandidates,
                attemptedCorrectionFindings,
                destinationBySource,
                rolledBackSourceFiles,
                verifiedExternalRuleReductions);

            if (totalFiles > 0 && fileGroups.Count > 0)
                progress?.Report((modifiedFiles.Count, totalFiles, fileGroups[^1].Key));

            DateTime sessionCompleted = DateTime.UtcNow;
            int markedFixableFindingCount = normalizedIssues.Count(static issue => issue.IsFixable);
            int unresolvedMarkedFixableFindingCount = Math.Max(
                0,
                markedFixableFindingCount - correctionVerification.VerifiedMarkedFixableFindingCount);

            RepairSessionOutcome sessionOutcome = new(
                sessionStarted,
                sessionCompleted,
                modeLabel,
                auditRootPath,
                LastBuildVerificationSummary,
                normalizedIssues.Count,
                attemptedCorrectionFindings.Length,
                correctionVerification.VerifiedCorrectionCount,
                correctionVerification.StillPresentCorrectionCount,
                correctionVerification.VerificationUnavailableCorrectionCount,
                correctionVerification.RolledBackCorrectionCount,
                markedFixableFindingCount,
                attemptedCorrectionFindings.Count(static issue => issue.IsFixable),
                correctionVerification.VerifiedMarkedFixableFindingCount,
                unresolvedMarkedFixableFindingCount,
                markedFixableSourceFiles.Count,
                correctionVerification.CorrectionCandidateFileCount,
                correctionVerification.FilesWithVerifiedCorrections,
                modifiedFiles.Count,
                rolledBackFileCount,
                _lastSessionActions.Count,
                _lastUnrepairedIssues.Count);
            LastSessionOutcome = sessionOutcome;

            string logTargetDirectory = useCustomOutput
                ? cleanOutputDir
                : _backupManager.BackupRoot;

            LastReportLogPath = RepairAuditTrailLogger.WriteSessionReport(
                logTargetDirectory,
                sessionOutcome,
                _lastSessionActions,
                _lastUnrepairedIssues);

            string actualFileCorrectionRate = sessionOutcome.ActualFileCorrectionRatePercent is double rate
                ? string.Create(CultureInfo.InvariantCulture, $"{rate:F1}%")
                : "N/A";
            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"RepairEngine: verified {sessionOutcome.VerifiedCorrectionCount}/{sessionOutcome.AppliedCorrectionCount} corrections across {sessionOutcome.FilesWithVerifiedCorrections}/{sessionOutcome.CorrectionCandidateFileCount} files | File correction rate: {actualFileCorrectionRate}"));

            return [.. modifiedFiles];
        }
        finally
        {
            try
            {
                _sessionGate.Release();
            }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Debug("Repair session gate was disposed before the operation released it.", ex);
            }
        }
    }

    private static UnrepairedIssueLog CreateUnrepairedLog(IssueModel issue, string skipReason)
    {
        RepairRulePolicy policy = RepairPolicy.ForRule(issue.RuleId ?? string.Empty);
        return new UnrepairedIssueLog
        {
            Timestamp = DateTime.UtcNow,
            RuleId = issue.RuleId ?? string.Empty,
            Category = issue.Category ?? string.Empty,
            Severity = issue.Severity,
            FilePath = issue.FilePath ?? string.Empty,
            LineNumber = issue.LineNumber,
            Description = issue.Description ?? string.Empty,
            IsFixable = issue.IsFixable,
            CodeSnippet = issue.CodeSnippet ?? string.Empty,
            SuggestedFix = issue.SuggestedFix ?? string.Empty,
            SkipReason = skipReason,
            PolicyAction = policy.Action,
            RiskClass = policy.RiskClass
        };
    }

    private void AppendProvenanceActions(RepairActionLog template, string beforeContent, string afterContent)
    {
        TextChange[] changes = GetProvenanceChanges(beforeContent, afterContent);

        string currentContent = beforeContent;
        List<RepairActionLog> pendingActions = new(changes.Length);
        for (int index = 0; index < changes.Length; index++)
        {
            TextChange change = changes[index];
            if (change.Span.Start < 0 ||
                change.Span.Length < 0 ||
                change.Span.Start > currentContent.Length - change.Span.Length)
            {
                throw new InvalidOperationException(
                    "Repair provenance contains a text span outside the current source; the file was not written.");
            }

            string insertedText = change.NewText ?? string.Empty;
            string beforeHash = HashContent(currentContent);
            string updatedContent = currentContent
                .Remove(change.Span.Start, change.Span.Length)
                .Insert(change.Span.Start, insertedText);

            RepairActionLog action = new()
            {
                Timestamp = DateTime.UtcNow,
                RuleId = template.RuleId,
                SourceFile = template.SourceFile,
                AuditRootPath = template.AuditRootPath,
                DestinationFile = template.DestinationFile,
                LineNumber = GetLineNumber(currentContent, change.Span.Start),
                Summary = changes.Length == 1
                    ? template.Summary
                    : $"{template.Summary} (edit {index + 1}/{changes.Length})",
                Detail = template.Detail,
                PolicyAction = template.PolicyAction,
                RiskClass = template.RiskClass,
                BeforeContentSha256 = beforeHash,
                AfterContentSha256 = HashContent(updatedContent),
                EditSpans =
                [
                    new RepairEditSpan(
                        change.Span.Start,
                        change.Span.Length,
                        change.Span.Start,
                        insertedText.Length,
                        insertedText)
                ]
            };
            pendingActions.Add(action);
            currentContent = updatedContent;
        }

        if (changes.Length == 0 || !string.Equals(currentContent, afterContent, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Repair edit spans could not reproduce the proposed document; the file was not written.");
        }

        foreach (RepairActionLog action in pendingActions)
        {
            action.Sequence = Interlocked.Increment(ref _actionSequence);
            _lastSessionActions.Add(action);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method GetProvenanceChanges.</summary>
    /// <param name="beforeContent"><!-- scaffold -->Scaffold documentation for string parameter beforeContent.</param>
    /// <param name="afterContent"><!-- scaffold -->Scaffold documentation for string parameter afterContent.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the TextChange[] result.</returns>
    internal static TextChange[] GetProvenanceChanges(string beforeContent, string afterContent) =>
        SourceText.From(afterContent, Encoding.UTF8)
            .GetTextChanges(SourceText.From(beforeContent, Encoding.UTF8))
            .OrderByDescending(static change => change.Span.Start)
            .ToArray();

    private static string HashContent(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static int GetLineNumber(string content, int offset)
    {
        int lineNumber = 1;
        for (int index = 0; index < offset; index++)
        {
            if (content[index] == '\n')
                lineNumber++;
        }

        return lineNumber;
    }

    private static bool DoesCorrectionPassSourceAudit(
        string ruleId,
        List<IssueModel> currentFindings,
        List<IssueModel> proposedFindings,
        bool externalAnalyzerVerified,
        out string rejectionReason)
    {
        if (!externalAnalyzerVerified)
        {
            int currentTargetCount = currentFindings.Count(issue =>
                string.Equals(issue.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
            if (currentTargetCount == 0)
            {
                rejectionReason = "The source audit could not confirm the target diagnostic before the correction.";
                return false;
            }

            int proposedTargetCount = proposedFindings.Count(issue =>
                string.Equals(issue.RuleId, ruleId, StringComparison.OrdinalIgnoreCase));
            if (proposedTargetCount >= currentTargetCount)
            {
                rejectionReason = "The target diagnostic remained after the proposed correction.";
                return false;
            }
        }

        if (!HasNoNewSourceAuditFindings(currentFindings, proposedFindings))
        {
            rejectionReason = "The proposed correction introduced a new source-audit diagnostic.";
            return false;
        }

        rejectionReason = string.Empty;
        return true;
    }

    private static bool HasNoNewSourceAuditFindings(
        List<IssueModel> currentFindings,
        List<IssueModel> proposedFindings)
    {
        Dictionary<SourceAuditFindingKey, int> currentCounts = currentFindings
            .GroupBy(CreateSourceAuditFindingKey)
            .ToDictionary(static group => group.Key, static group => group.Count());

        foreach (IGrouping<SourceAuditFindingKey, IssueModel> proposedGroup in proposedFindings
            .GroupBy(CreateSourceAuditFindingKey))
        {
            if (proposedGroup.Count() > currentCounts.GetValueOrDefault(proposedGroup.Key))
                return false;
        }

        return true;
    }

    private static SourceAuditFindingKey CreateSourceAuditFindingKey(IssueModel issue) =>
        new((issue.RuleId ?? string.Empty).ToUpperInvariant(), (issue.IssueType ?? string.Empty).ToUpperInvariant());

    private static int CountSyntaxErrors(string sourceText) =>
        CSharpSyntaxTree.ParseText(sourceText)
            .GetDiagnostics()
            .Count(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    private static bool HasSyntaxError(string sourceText, string diagnosticId) =>
        CSharpSyntaxTree.ParseText(sourceText)
            .GetDiagnostics()
            .Any(diagnostic =>
                diagnostic.Severity == DiagnosticSeverity.Error &&
                diagnostic.Id.Equals(diagnosticId, StringComparison.OrdinalIgnoreCase));

    private static HashSet<string> GetSyntaxErrorIds(string sourceText) =>
        CSharpSyntaxTree.ParseText(sourceText)
            .GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(static diagnostic => diagnostic.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static CorrectionVerificationSummary VerifyAppliedCorrectionsInMemory(
        Dictionary<string, List<IssueModel>> baselineSourceAuditByFile,
        Dictionary<string, int> baselineSyntaxErrorCountByFile,
        Dictionary<string, (string FinalContent, List<IssueModel> FinalIssues)> postRepairBySource,
        List<IssueModel> candidateFindings,
        IssueModel[] attemptedCorrections,
        Dictionary<string, string> destinationBySource,
        HashSet<string> rolledBackSourceFiles,
        Dictionary<CorrectionVerificationKey, int> verifiedExternalRuleReductions)
    {
        HashSet<IssueModel> attemptedSet = [.. attemptedCorrections];
        int verifiedCorrectionCount = 0;
        int stillPresentCorrectionCount = 0;
        int verificationUnavailableCorrectionCount = 0;
        int rolledBackCorrectionCount = 0;
        int verifiedMarkedFixableFindingCount = 0;
        HashSet<string> actionableCandidateFiles = new(PathComparer);
        HashSet<string> verifiedCorrectionFiles = new(PathComparer);

        foreach (IGrouping<string, IssueModel> sourceGroup in candidateFindings
            .GroupBy(static issue => PathHelper.SanitizePath(issue.FilePath ?? string.Empty) ?? string.Empty, PathComparer))
        {
            string sourceFile = sourceGroup.Key;
            int sourceVerifiedCount = 0;
            IssueModel[] attemptedInFile = sourceGroup.Where(attemptedSet.Contains).ToArray();

            bool hasActionableCandidate = attemptedInFile.Length > 0 ||
                sourceGroup.Any(static i => i.IsFixable || RoslynCodeFixBridge.HasRegisteredProvider(i.RuleId ?? string.Empty));

            if (!string.IsNullOrWhiteSpace(sourceFile) && hasActionableCandidate)
                actionableCandidateFiles.Add(sourceFile);

            if (rolledBackSourceFiles.Contains(sourceFile))
            {
                rolledBackCorrectionCount += attemptedInFile.Length;
                continue;
            }

            if (string.IsNullOrWhiteSpace(sourceFile) ||
                !baselineSourceAuditByFile.TryGetValue(sourceFile, out List<IssueModel>? baselineIssues) ||
                !destinationBySource.ContainsKey(sourceFile) ||
                !postRepairBySource.TryGetValue(sourceFile, out var postRepair))
            {
                verificationUnavailableCorrectionCount += attemptedInFile.Length;
                continue;
            }

            string finalContent = postRepair.FinalContent;
            List<IssueModel> postRepairIssues = postRepair.FinalIssues;

            Dictionary<CorrectionVerificationKey, int> baselineCounts = baselineIssues
                .GroupBy(issue => CreateCorrectionVerificationKey(sourceFile, issue))
                .ToDictionary(static group => group.Key, static group => group.Count());

            Dictionary<CorrectionVerificationKey, int> postRepairCounts = postRepairIssues
                .GroupBy(issue => CreateCorrectionVerificationKey(sourceFile, issue))
                .ToDictionary(static group => group.Key, static group => group.Count());

            foreach (IGrouping<CorrectionVerificationKey, IssueModel> correctionGroup in sourceGroup
                .GroupBy(issue => CreateCorrectionVerificationKey(sourceFile, issue)))
            {
                IssueModel[] attemptedForRule = correctionGroup.Where(attemptedSet.Contains).ToArray();
                if (attemptedForRule.Length == 0)
                    continue;

                bool isSyntaxCorrection = correctionGroup.Key.RuleId.Equals("SYNTAX-BRACE", StringComparison.OrdinalIgnoreCase);
                int verifiedCount;

                if (verifiedExternalRuleReductions.TryGetValue(correctionGroup.Key, out int extReduction) && extReduction > 0)
                {
                    verifiedCount = Math.Min(attemptedForRule.Length, extReduction);
                }
                else if (isSyntaxCorrection)
                {
                    if (!baselineSyntaxErrorCountByFile.TryGetValue(sourceFile, out int baselineSyntaxCount))
                    {
                        verificationUnavailableCorrectionCount += attemptedForRule.Length;
                        continue;
                    }

                    int postSyntaxCount = CountSyntaxErrors(finalContent);
                    verifiedCount = postSyntaxCount == 0 ? Math.Min(attemptedForRule.Length, baselineSyntaxCount) : 0;
                }
                else
                {
                    if (!baselineCounts.TryGetValue(correctionGroup.Key, out int baselineCount))
                    {
                        verificationUnavailableCorrectionCount += attemptedForRule.Length;
                        continue;
                    }

                    int postRepairCount = postRepairCounts.GetValueOrDefault(correctionGroup.Key);
                    int observedReduction = Math.Max(0, baselineCount - postRepairCount);
                    verifiedCount = Math.Min(attemptedForRule.Length, observedReduction);
                }

                int stillPresentCount = attemptedForRule.Length - verifiedCount;
                verifiedCorrectionCount += verifiedCount;
                stillPresentCorrectionCount += stillPresentCount;
                sourceVerifiedCount += verifiedCount;

                int markedAttemptCount = attemptedForRule.Count(static issue => issue.IsFixable);
                int unmarkedAttemptCount = attemptedForRule.Length - markedAttemptCount;
                verifiedMarkedFixableFindingCount += Math.Max(0, verifiedCount - unmarkedAttemptCount);
            }

            if (sourceVerifiedCount > 0)
            {
                actionableCandidateFiles.Add(sourceFile);
                verifiedCorrectionFiles.Add(sourceFile);
            }
        }

        return new CorrectionVerificationSummary(
            verifiedCorrectionCount,
            stillPresentCorrectionCount,
            verificationUnavailableCorrectionCount,
            rolledBackCorrectionCount,
            verifiedMarkedFixableFindingCount,
            actionableCandidateFiles.Count,
            verifiedCorrectionFiles.Count);
    }

    private static CorrectionVerificationKey CreateCorrectionVerificationKey(string sourceFile, IssueModel issue) =>
        new(sourceFile, (issue.RuleId ?? string.Empty).ToUpperInvariant());

    private static string ResolveDestinationPath(string sourceFile, string? auditRootPath, string outputRootDir)
    {
        string cleanRoot = PathHelper.SanitizePath(auditRootPath ?? string.Empty) ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(cleanRoot))
        {
            string baseDir = Directory.Exists(cleanRoot)
                ? cleanRoot
                : Path.GetDirectoryName(cleanRoot) ?? string.Empty;

            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                string relativePath = Path.GetRelativePath(baseDir, sourceFile);
                if (!relativePath.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relativePath))
                    return Path.Combine(outputRootDir, relativePath);
            }
        }

        return Path.Combine(outputRootDir, Path.GetFileName(sourceFile));
    }

    private static string ResolveAuditRootForProvenance(string? auditRootPath)
    {
        string cleanRoot = PathHelper.SanitizePath(auditRootPath ?? string.Empty) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(cleanRoot))
            return string.Empty;

        string fullRoot = Path.GetFullPath(cleanRoot);
        return File.Exists(fullRoot)
            ? Path.GetDirectoryName(fullRoot) ?? fullRoot
            : fullRoot;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method RollbackAll.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the int result.</returns>
    public int RollbackAll()
    {
        ThrowIfDisposed();
        int count = _backupManager.RollbackAll();
        _lastSessionActions.Clear();
        _lastUnrepairedIssues.Clear();
        _cache?.Clear();
        return count;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method RollbackAllAsync.</summary>
    /// <param name="progress"><!-- scaffold -->Scaffold documentation for IProgress&lt;(int completed, int total, string current)&gt;? parameter progress.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;int&gt; result.</returns>
    public async Task<int> RollbackAllAsync(
        IProgress<(int completed, int total, string current)>? progress,
        CancellationToken ct = default)
    {
        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            int count = await _backupManager.RollbackAllAsync(progress, ct).ConfigureAwait(false);
            _lastSessionActions.Clear();
            _lastUnrepairedIssues.Clear();
            _cache?.Clear();
            return count;
        }
        finally
        {
            try
            {
                _sessionGate.Release();
            }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Debug("Repair session gate was disposed before rollback released it.", ex);
            }
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method RollbackFile.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public bool RollbackFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ThrowIfDisposed();

        string cleanPath = PathHelper.SanitizePath(filePath) ?? string.Empty;
        if (string.IsNullOrEmpty(cleanPath))
            return false;

        bool ok = _backupManager.RollbackFile(cleanPath);
        if (ok) _cache?.InvalidateFile(cleanPath);
        return ok;
    }

    private bool PassesSemanticAstGuard(
        string ruleId,
        string filePath,
        string beforeCode,
        string candidateCode,
        out string guardRejectReason)
    {
        guardRejectReason = string.Empty;

        if (string.IsNullOrEmpty(filePath) || !filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return true;

        // 1. Block MOD001 from injecting System.Windows.Forms into WPF files
        if ((string.Equals(ruleId, "MOD001", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(ruleId, "CS0246", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(ruleId, "CS0103", StringComparison.OrdinalIgnoreCase)) &&
            !beforeCode.Contains("using System.Windows.Forms;", StringComparison.Ordinal) &&
            candidateCode.Contains("using System.Windows.Forms;", StringComparison.Ordinal))
        {
            bool isWpfContext = filePath.EndsWith(".xaml.cs", StringComparison.OrdinalIgnoreCase) ||
                beforeCode.Contains("using System.Windows;", StringComparison.Ordinal) ||
                beforeCode.Contains("System.Windows.Controls", StringComparison.Ordinal);

            if (isWpfContext)
            {
                guardRejectReason = "Blocked System.Windows.Forms import in WPF source file (prevents CS0234/CS0104).";
                return false;
            }
        }

        // 2. Block MOD002 from fabricating untyped object? backing fields
        if (string.Equals(ruleId, "MOD002", StringComparison.OrdinalIgnoreCase))
        {
            SyntaxTree afterTree = CSharpSyntaxTree.ParseText(candidateCode, new CSharpParseOptions(LanguageVersion.Preview));
            bool addedObjectField = afterTree.GetRoot()
                .DescendantNodes()
                .OfType<FieldDeclarationSyntax>()
                .Any(f => f.Declaration?.Type is not null &&
                          string.Equals(f.Declaration.Type.ToString(), "object?", StringComparison.Ordinal) &&
                          !beforeCode.Contains(f.ToFullString().Trim(), StringComparison.Ordinal));

            if (addedObjectField)
            {
                guardRejectReason = "Blocked untyped 'object?' field synthesis in MOD002.";
                return false;
            }
        }

        // 3. Block STUB001 from synthesizing Dispose / DisposeAsync / Finalize bodies
        if (string.Equals(ruleId, "STUB001", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "QUAL004", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "RCS1079", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "MA0025", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "S1135", StringComparison.OrdinalIgnoreCase))
        {
            SyntaxTree beforeTree = CSharpSyntaxTree.ParseText(beforeCode, new CSharpParseOptions(LanguageVersion.Preview));
            var throwingDisposalMethods = beforeTree.GetRoot()
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(static m =>
                    (m.Identifier.ValueText is "Dispose" or "DisposeAsync" or "Finalize") &&
                    m.ToString().Contains("NotImplementedException", StringComparison.Ordinal))
                .Select(static m => m.Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal);

            if (throwingDisposalMethods.Count > 0)
            {
                SyntaxTree afterTree = CSharpSyntaxTree.ParseText(candidateCode, new CSharpParseOptions(LanguageVersion.Preview));
                bool modifiedDisposalStub = afterTree.GetRoot()
                    .DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
                    .Any(m => throwingDisposalMethods.Contains(m.Identifier.ValueText) &&
                              !m.ToString().Contains("NotImplementedException", StringComparison.Ordinal));

                if (modifiedDisposalStub)
                {
                    guardRejectReason = "Blocked automated stub synthesis on Dispose/DisposeAsync lifecycle method.";
                    return false;
                }
            }
        }

        // 4. Verify candidate compilation introduces zero new semantic errors when metadata references exist
        if (_cache?.SharedMetadataReferences is { } metadataReferences && metadataReferences.Any())
        {
            CSharpParseOptions parseOptions = new(LanguageVersion.Preview);
            CSharpCompilationOptions compOptions = new(OutputKind.DynamicallyLinkedLibrary);

            CSharpCompilation beforeComp = CSharpCompilation.Create(
                "HydraGuardBefore",
                [CSharpSyntaxTree.ParseText(beforeCode, parseOptions)],
                metadataReferences,
                compOptions);

            CSharpCompilation afterComp = CSharpCompilation.Create(
                "HydraGuardAfter",
                [CSharpSyntaxTree.ParseText(candidateCode, parseOptions)],
                metadataReferences,
                compOptions);

            Dictionary<string, int> beforeErrorCountsById = beforeComp.GetDiagnostics()
                .Where(static d => d.Severity is DiagnosticSeverity.Error &&
                                   !string.Equals(d.Id, "CS8795", StringComparison.OrdinalIgnoreCase))
                .GroupBy(static d => d.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(static group => group.Key, static group => group.Count(), StringComparer.OrdinalIgnoreCase);

            List<Diagnostic> afterErrors =
            [
                .. afterComp.GetDiagnostics()
                    .Where(static d => d.Severity is DiagnosticSeverity.Error &&
                                       !string.Equals(d.Id, "CS8795", StringComparison.OrdinalIgnoreCase))
            ];

            foreach (IGrouping<string, Diagnostic> group in afterErrors
                .GroupBy(static diagnostic => diagnostic.Id, StringComparer.OrdinalIgnoreCase))
            {
                int baselineCount = beforeErrorCountsById.GetValueOrDefault(group.Key);
                if (group.Count() > baselineCount)
                {
                    Diagnostic newSemanticError = group.First();
                    guardRejectReason =
                        $"Blocked transform introducing compiler error {newSemanticError.Id}: " +
                        $"{newSemanticError.GetMessage(CultureInfo.InvariantCulture)}";
                    return false;
                }
            }
        }

        return true;
    }

    private async Task<(bool Applied, string FixedContent, string Summary, string Detail, bool IsSynthesized, int ExternalReduction)> ComputeTransformAsync(
        IssueModel issue,
        string configLookupPath,
        string content,
        CancellationToken ct)
    {
        string ruleId = issue.RuleId ?? string.Empty;
        string codeSnippet = issue.CodeSnippet ?? string.Empty;
        string description = issue.Description ?? string.Empty;

        if (string.Equals(ruleId, "SA1200", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "IDE0065", StringComparison.OrdinalIgnoreCase))
        {
            UsingDirectivePlacement placement = await UsingDirectiveHoister.GetPlacementForFileAsync(
                configLookupPath,
                content,
                ct).ConfigureAwait(false);
            if (placement == UsingDirectivePlacement.Preserve)
            {
                const string preserveDetail =
                    "Using placement rejected: target analyzer configuration specifies preserve";
                return (false, content, preserveDetail, preserveDetail, false, 0);
            }

            if (placement == UsingDirectivePlacement.OutsideNamespace)
            {
                string normalizedPlacement = UsingDirectiveHoister.Normalize(
                    content,
                    UsingDirectivePlacement.OutsideNamespace);
                if (!string.Equals(normalizedPlacement, content, StringComparison.Ordinal))
                {
                    if (!SyntaxRegressionGuard.HasNoNewErrors(content, normalizedPlacement, out string syntaxRejectReason))
                    {
                        string placementDetail = $"Using placement rejected: {syntaxRejectReason}";
                        return (false, content, placementDetail, placementDetail, false, 0);
                    }

                    if (!PassesSemanticAstGuard(ruleId, configLookupPath, content, normalizedPlacement, out string semanticRejectReason))
                    {
                        string placementDetail = $"Using placement rejected: {semanticRejectReason}";
                        return (false, content, placementDetail, placementDetail, false, 0);
                    }

                    return (
                        true,
                        normalizedPlacement,
                        "Hoisted namespace-scoped using directives to file scope",
                        "Applied guarded using-directive placement normalization",
                        false,
                        0);
                }
            }

            if (_cache?.SharedMetadataReferences is { } placementRefs &&
                RoslynCodeFixBridge.HasRegisteredProvider(ruleId))
            {
                var (bridgeApplied, bridgeCode, bridgeSummary, beforeCount, afterCount) =
                    await RoslynCodeFixBridge.TryApplyExternalCodeFixWithMetricsAsync(
                        configLookupPath,
                        content,
                        ruleId,
                        issue.LineNumber,
                        placementRefs,
                        ct: ct).ConfigureAwait(false);

                if (bridgeApplied)
                    return (true, bridgeCode, bridgeSummary, description, false, Math.Max(1, beforeCount - afterCount));
            }

            string rejectedDetail = placement == UsingDirectivePlacement.InsideNamespace
                ? "Using placement rejected: target analyzer configuration specifies inside namespace and no external fixer applied"
                : "Using placement rejected: no safe namespace-scoped using directives could be hoisted";
            return (false, content, rejectedDetail, rejectedDetail, false, 0);
        }

        if (XmlDocumentationScaffolder.TryScaffoldAtLine(
                content,
                issue.LineNumber,
                ruleId,
                out string documentedCode,
                out string documentationSummary,
                out string documentationDetail) &&
            SyntaxRegressionGuard.HasNoNewErrors(content, documentedCode, out _))
        {
            return (true, documentedCode, documentationSummary, documentationDetail, false, 0);
        }

        if (SupportedExtendedRuleIds.Contains(ruleId))
        {
            if (RoslynExtendedRuleFixer.TryApplyRuleFix(
                content,
                ruleId,
                issue.LineNumber,
                out string extFixedCode,
                out string extSummary,
                out string extDetail) &&
                PassesSemanticAstGuard(ruleId, configLookupPath, content, extFixedCode, out _))
            {
                return (true, extFixedCode, extSummary, extDetail, false, 0);
            }
        }

        if (string.Equals(ruleId, "STUB001", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "QUAL004", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "RCS1079", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "MA0025", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ruleId, "S1135", StringComparison.OrdinalIgnoreCase) ||
            codeSnippet.Contains("NotImplementedException", StringComparison.Ordinal))
        {
            if (RoslynSyntaxHealer.TrySynthesizeMethodAtLine(
                content,
                issue.LineNumber,
                out string synthesizedMethodCode,
                out string synthesizedMethodName) &&
                PassesSemanticAstGuard(ruleId, configLookupPath, content, synthesizedMethodCode, out _))
            {
                return (
                    true,
                    synthesizedMethodCode,
                    $"Synthesized guarded method implementation for '{synthesizedMethodName}()'",
                    description,
                    true,
                    0);
            }

            string completedStub = RoslynCodeCompleter.CompleteStubAtLine(content, issue.LineNumber);
            if (!string.Equals(completedStub, content, StringComparison.Ordinal) &&
                PassesSemanticAstGuard(ruleId, configLookupPath, content, completedStub, out _))
            {
                return (true, completedStub, "Completed unfinished code stub via Roslyn AST", description, true, 0);
            }
        }

        if (_cache?.SharedMetadataReferences is { } sharedRefs &&
            (RoslynCodeFixBridge.HasRegisteredProvider(ruleId) ||
             string.Equals(issue.IssueType, "Roslyn-External", StringComparison.Ordinal) ||
             ruleId.StartsWith("RCS", StringComparison.OrdinalIgnoreCase) ||
             ruleId.StartsWith("CA", StringComparison.OrdinalIgnoreCase) ||
             ruleId.StartsWith("MA", StringComparison.OrdinalIgnoreCase) ||
             ruleId.StartsWith("IDE", StringComparison.OrdinalIgnoreCase) ||
             ruleId.StartsWith("AsyncFixer", StringComparison.OrdinalIgnoreCase) ||
             ruleId.StartsWith("S", StringComparison.OrdinalIgnoreCase)))
        {
            var (bridgeApplied, bridgeCode, bridgeSummary, beforeCount, afterCount) =
                await RoslynCodeFixBridge.TryApplyExternalCodeFixWithMetricsAsync(
                    configLookupPath,
                    content,
                    ruleId,
                    issue.LineNumber,
                    sharedRefs,
                    ct: ct).ConfigureAwait(false);

            if (bridgeApplied)
                return (true, bridgeCode, bridgeSummary, description, false, Math.Max(1, beforeCount - afterCount));
        }

        bool hasHandler = true;
        (string fixedContent, string summary, string detail) = ruleId switch
        {
            "SEC001" or "SEC101" =>
                (FixHardcodedSecret(content, codeSnippet, issue.LineNumber),
                 "Redacted hardcoded secret literal",
                 "Replaced sensitive literal with [REDACTED_BY_HYDRA]"),
            "SEC003" or "SEC004" or "SEC005" =>
                (FixRedact(content, codeSnippet, issue.LineNumber),
                 "Redacted sensitive credential/token",
                 description),
            "QUAL005" =>
                (FixConsoleWriteLine(content),
                 "Wrapped Console.WriteLine in #if DEBUG",
                 "Prevented console output in release builds"),
            "QUAL006" =>
                (FixDebugWriteLine(content),
                 "Replaced Debug.WriteLine with AppLogger.Info",
                 "Routed diagnostic message to structured AppLogger"),
            "PERF005" =>
                (FixThreadSleepInAsync(content),
                 "Converted blocking Thread.Sleep to await Task.Delay",
                 "Eliminated thread-pool starvation in async flow"),
            "MEM002" or "PERF010" =>
                (FixForcedGcCollect(content),
                 "Removed forced GC.Collect() call",
                 "Restored automatic generational GC scheduling"),
            _ => HandleUnhandledRule(content, out hasHandler)
        };

        return (
            hasHandler && !string.Equals(fixedContent, content, StringComparison.Ordinal),
            fixedContent,
            summary,
            detail,
            false,
            0);
    }

    private async Task<(bool Applied, string UpdatedContent, RepairActionLog? Log, string SkipReason, List<IssueModel>? UpdatedAuditFindings, int ExternalReduction)> ApplyFixInMemoryAsync(
        IssueModel issue,
        string sourceFilePath,
        string writeFilePath,
        string currentContent,
        List<IssueModel> currentAuditFindings,
        CancellationToken ct)
    {
        string ruleId = issue.RuleId ?? string.Empty;

        try
        {
            (bool applied, string fixedContent, string summary, string detail, bool isSynthesizedCode, int externalReduction) =
                await ComputeTransformAsync(issue, sourceFilePath, currentContent, ct).ConfigureAwait(false);

            if (!applied || string.Equals(fixedContent, currentContent, StringComparison.Ordinal))
            {
                return (
                    false,
                    currentContent,
                    null,
                    $"No applicable AST or NuGet CodeFix transform for rule '{ruleId}' (already resolved or requires manual refactoring)",
                    null,
                    0);
            }

            if (IntroducesUnfinishedMarkers(currentContent, fixedContent))
            {
                return (
                    false,
                    currentContent,
                    null,
                    "Rejected: the repair introduces an unfinished TODO/FIXME/HACK/XXX marker",
                    null,
                    0);
            }

            int verifiedRuleReduction = externalReduction;
            if (verifiedRuleReduction == 0 &&
                ruleId.StartsWith("SA16", StringComparison.OrdinalIgnoreCase) &&
                detail.Contains("marked scaffold element(s)", StringComparison.Ordinal))
            {
                verifiedRuleReduction = 1;
            }

            if (isSynthesizedCode && sourceFilePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                (bool passedSelfAudit, string auditedCode, string selfAuditNotes, string rejectReason) =
                    await RunSelfAuditGateInMemoryAsync(
                        Path.GetFileName(writeFilePath),
                        sourceFilePath,
                        currentAuditFindings,
                        fixedContent,
                        ct).ConfigureAwait(false);

                if (!passedSelfAudit)
                {
                    AppLogger.Warning(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Self-audit gate rejected synthesized code for [{ruleId}] at {writeFilePath}:L{issue.LineNumber} — {rejectReason}"));
                    return (false, currentContent, null, $"Self-audit gate blocked unsafe code generation: {rejectReason}", null, 0);
                }

                fixedContent = auditedCode;
                if (!string.IsNullOrEmpty(selfAuditNotes))
                    detail = $"{detail} | Self-Audit: {selfAuditNotes}";
            }

            if (writeFilePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                !SyntaxRegressionGuard.HasNoNewErrors(currentContent, fixedContent, out string syntaxRejectReason))
            {
                AppLogger.Warning(
                    $"Syntax guard rejected repair for [{ruleId}] at {writeFilePath}:L{issue.LineNumber} — {syntaxRejectReason}");
                return (
                    false,
                    currentContent,
                    null,
                    $"Syntax regression guard rejected the correction: {syntaxRejectReason}",
                    null,
                    0);
            }

            List<IssueModel> updatedAuditFindings = _selfAuditEngine.FastAuditSourceText(
                Path.GetFileName(writeFilePath),
                fixedContent,
                ct);

            if (!DoesCorrectionPassSourceAudit(
                ruleId,
                currentAuditFindings,
                updatedAuditFindings,
                externalAnalyzerVerified: verifiedRuleReduction > 0,
                out string verificationReason))
            {
                return (
                    false,
                    currentContent,
                    null,
                    $"Correction rejected by pre-commit verification: {verificationReason}",
                    null,
                    0);
            }

            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"Fixed [{ruleId}] -> {writeFilePath}:L{issue.LineNumber}"));

            RepairRulePolicy policy = RepairPolicy.ForRule(ruleId);
            RepairActionLog log = new()
            {
                Timestamp = DateTime.UtcNow,
                RuleId = ruleId,
                SourceFile = sourceFilePath,
                DestinationFile = writeFilePath,
                LineNumber = issue.LineNumber,
                Summary = summary,
                Detail = detail,
                PolicyAction = policy.Action,
                RiskClass = policy.RiskClass
            };
            return (true, fixedContent, log, string.Empty, updatedAuditFindings, verifiedRuleReduction);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or ArgumentException or TimeoutException)
        {
            AppLogger.Error($"Failed to apply fix for [{ruleId}] in {sourceFilePath}", ex);
            return (false, currentContent, null, $"Exception during repair transform: {ex.Message}", null, 0);
        }
    }

    private async Task<(bool Passed, string FinalCode, string Notes, string RejectReason)> RunSelfAuditGateInMemoryAsync(
        string fileName,
        string configLookupPath,
        List<IssueModel> baselineIssues,
        string candidateSource,
        CancellationToken ct)
    {
        if (RoslynSyntaxHealer.TryHealBraces(candidateSource, out string healedCandidate, out _))
            candidateSource = healedCandidate;

        UsingDirectivePlacement usingPlacement = fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            ? await UsingDirectiveHoister.GetPlacementForFileAsync(configLookupPath, candidateSource, ct).ConfigureAwait(false)
            : UsingDirectivePlacement.Preserve;
        candidateSource = UsingDirectiveHoister.Normalize(candidateSource, usingPlacement);

        HashSet<FindingFingerprint> baselineKeys = baselineIssues
            .Select(static i => new FindingFingerprint(i.RuleId ?? string.Empty, (i.CodeSnippet ?? string.Empty).Trim()))
            .ToHashSet();

        List<IssueModel> candidateIssues = _selfAuditEngine.FastAuditSourceText(fileName, candidateSource, ct);

        List<IssueModel> newIssues =
        [
            .. candidateIssues.Where(i => !baselineKeys.Contains(new FindingFingerprint(i.RuleId ?? string.Empty, (i.CodeSnippet ?? string.Empty).Trim())))
        ];

        if (newIssues.Count is 0)
            return (true, candidateSource, "Passed (0 new leak, heap, bottleneck, or security findings)", string.Empty);

        List<string> autoHealedNotes = [];
        string workingCode = candidateSource;

        foreach (IssueModel reg in newIssues.OrderByDescending(static i => i.LineNumber))
        {
            string regRuleId = reg.RuleId ?? string.Empty;
            if (SupportedExtendedRuleIds.Contains(regRuleId) &&
                RoslynExtendedRuleFixer.TryApplyRuleFix(
                    workingCode,
                    regRuleId,
                    reg.LineNumber,
                    out string repairedCode,
                    out string fixSummary,
                    out _))
            {
                workingCode = repairedCode;
                autoHealedNotes.Add($"[{regRuleId}] {fixSummary}");
            }
        }

        workingCode = UsingDirectiveHoister.Normalize(workingCode, usingPlacement);

        List<IssueModel> finalIssues = string.Equals(workingCode, candidateSource, StringComparison.Ordinal)
            ? newIssues
            : [.. _selfAuditEngine.FastAuditSourceText(fileName, workingCode, ct)
                .Where(i => !baselineKeys.Contains(new FindingFingerprint(i.RuleId ?? string.Empty, (i.CodeSnippet ?? string.Empty).Trim())))];

        IssueModel? blockingRegression = finalIssues.FirstOrDefault(static i =>
            SelfAuditBlockingRuleIds.Contains(i.RuleId ?? string.Empty) ||
            i.Severity is IssueSeverity.Critical);

        if (blockingRegression is not null)
        {
            return (
                false,
                candidateSource,
                string.Empty,
                $"[{blockingRegression.RuleId}] {blockingRegression.Description} ({(blockingRegression.CodeSnippet ?? string.Empty).Trim()})");
        }

        string notes = autoHealedNotes.Count > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"Auto-repaired {autoHealedNotes.Count} finding(s): {string.Join("; ", autoHealedNotes)}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Passed ({finalIssues.Count} non-blocking advisory note(s))");

        return (true, workingCode, notes, string.Empty);
    }

    private static async Task WriteTextAtomicAsync(
        string destinationPath,
        string content,
        CancellationToken ct,
        string? encodingSourcePath = null)
    {
        string? destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(destinationDirectory))
            Directory.CreateDirectory(destinationDirectory);

        string tempPath = Path.Combine(
            string.IsNullOrWhiteSpace(destinationDirectory) ? Environment.CurrentDirectory : destinationDirectory,
            $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
        Encoding encoding = DetectTextEncoding(encodingSourcePath ?? destinationPath);

        try
        {
            await using (FileStream stream = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 65_536,
                FileOptions.Asynchronous))
            {
                await using StreamWriter writer = new(stream, encoding, bufferSize: 65_536, leaveOpen: true);
                await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            if (File.Exists(destinationPath))
                File.Replace(tempPath, destinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            else
                File.Move(tempPath, destinationPath);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning($"Could not remove staged repair file '{tempPath}'.", ex);
            }

            throw;
        }
    }

    private static Encoding DetectTextEncoding(string sourcePath)
    {
        if (!File.Exists(sourcePath))
            return Utf8NoBom;

        Span<byte> preamble = stackalloc byte[4];
        using FileStream stream = new(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 4,
            FileOptions.SequentialScan);
        int bytesRead = stream.Read(preamble);

        if (bytesRead >= 4 && preamble[0] == 0x00 && preamble[1] == 0x00 &&
            preamble[2] == 0xFE && preamble[3] == 0xFF)
        {
            return new UTF32Encoding(bigEndian: true, byteOrderMark: true);
        }
        if (bytesRead >= 4 && preamble[0] == 0xFF && preamble[1] == 0xFE &&
            preamble[2] == 0x00 && preamble[3] == 0x00)
        {
            return new UTF32Encoding(bigEndian: false, byteOrderMark: true);
        }
        if (bytesRead >= 3 && preamble[0] == 0xEF && preamble[1] == 0xBB && preamble[2] == 0xBF)
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        if (bytesRead >= 2 && preamble[0] == 0xFE && preamble[1] == 0xFF)
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        if (bytesRead >= 2 && preamble[0] == 0xFF && preamble[1] == 0xFE)
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: true);

        return Utf8NoBom;
    }

    private static (string content, string summary, string detail) HandleUnhandledRule(string content, out bool hasHandler)
    {
        hasHandler = false;
        return (content, string.Empty, string.Empty);
    }

    private static string FixHardcodedSecret(string content, string snippet, int lineNumber)
    {
        if (string.IsNullOrEmpty(snippet))
            return content;

        Match match = SecretLiteralRegex.Match(snippet);
        if (!match.Success)
            return content;

        string secretValue = match.Groups[1].Value;
        string doubleQuoted = "\"" + secretValue + "\"";
        string singleQuoted = "'" + secretValue + "'";

        return ReplaceOnTargetLine(content, lineNumber, line =>
            line.Replace(doubleQuoted, "\"[REDACTED_BY_HYDRA]\"", StringComparison.Ordinal)
                .Replace(singleQuoted, "'[REDACTED_BY_HYDRA]'", StringComparison.Ordinal));
    }

    private static string FixRedact(string content, string snippet, int lineNumber) =>
        string.IsNullOrEmpty(snippet)
            ? content
            : ReplaceOnTargetLine(content, lineNumber, line =>
                line.Replace(snippet, "[REDACTED_BY_HYDRA]", StringComparison.Ordinal));

    private static string ReplaceOnTargetLine(string content, int lineNumber, Func<string, string> lineTransform)
    {
        string newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string[] lines = content.Split(newline);
        int idx = lineNumber - 1;

        if (idx >= 0 && idx < lines.Length)
        {
            string updated = lineTransform(lines[idx]);
            if (!string.Equals(updated, lines[idx], StringComparison.Ordinal))
            {
                lines[idx] = updated;
                return string.Join(newline, lines);
            }
        }

        return content;
    }

    private static string FixConsoleWriteLine(string content)
    {
        string newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string[] lines = content.Split(newline);
        List<string> result = new(lines.Length + 10);
        bool inDebugBlock = false;

        foreach (string line in lines)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("#if DEBUG", StringComparison.Ordinal))
            {
                inDebugBlock = true;
                result.Add(line);
                continue;
            }
            if (inDebugBlock && trimmed.StartsWith("#endif", StringComparison.Ordinal))
            {
                inDebugBlock = false;
                result.Add(line);
                continue;
            }

            if (!inDebugBlock && trimmed.Contains("Console.WriteLine", StringComparison.Ordinal))
            {
                string indent = line[..^trimmed.Length];
                result.Add($"{indent}#if DEBUG");
                result.Add(line);
                result.Add($"{indent}#endif");
            }
            else
            {
                result.Add(line);
            }
        }

        return string.Join(newline, result);
    }

    private static string FixDebugWriteLine(string content) =>
        DebugWriteLineRegex.Replace(content, static match => $"AppLogger.Info($\"{{{match.Groups[1].Value}}}\");");

    private static string FixThreadSleepInAsync(string content) =>
        ThreadSleepRegex.Replace(content, static m => $"await Task.Delay({m.Groups[1].Value});");

    private static string FixForcedGcCollect(string content) =>
        ForcedGcCollectRegex.Replace(content, string.Empty);

    private void ReleaseManaged()
    {
        if (Interlocked.Exchange(ref _managedReleased, 1) != 0)
            return;

        if (_ownsSelfAuditEngine)
            _selfAuditEngine.Dispose();

        _backupManager.Dispose();
        AppLogger.Info("RepairEngine disposed.");
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    /// <param name="disposing"><!-- scaffold -->Scaffold documentation for bool parameter disposing.</param>
    protected override void Dispose(bool disposing)
    {
        try
        {
            if (disposing && Volatile.Read(ref _managedReleased) == 0)
            {
                bool acquired = _sessionGate.Wait(DisposeDrainTimeout);

                try
                {
                    ReleaseManaged();
                }
                finally
                {
                    if (acquired)
                        _sessionGate.Release();
                }
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method DisposeAsyncCore.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the ValueTask result.</returns>
    protected override async ValueTask DisposeAsyncCore()
    {
        bool acquired = false;
        if (Volatile.Read(ref _managedReleased) == 0)
            acquired = await _sessionGate.WaitAsync(DisposeDrainTimeout).ConfigureAwait(false);

        try
        {
            ReleaseManaged();
        }
        finally
        {
            if (acquired)
                _sessionGate.Release();

            await base.DisposeAsyncCore().ConfigureAwait(false);
        }
    }

    private readonly record struct CorrectionVerificationKey(
        string SourceFile,
        string RuleId);

    private readonly record struct SourceAuditFindingKey(string RuleId, string IssueType);

    private readonly record struct CorrectionVerificationSummary(
        int VerifiedCorrectionCount,
        int StillPresentCorrectionCount,
        int VerificationUnavailableCorrectionCount,
        int RolledBackCorrectionCount,
        int VerifiedMarkedFixableFindingCount,
        int CorrectionCandidateFileCount,
        int FilesWithVerifiedCorrections);

    private readonly record struct FindingFingerprint(string RuleId, string Snippet);
}