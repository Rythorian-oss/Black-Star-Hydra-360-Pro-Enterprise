using BlackStarHydra360.Auditors;
using BlackStarHydra360.Backup;
using BlackStarHydra360.Cache;
using BlackStarHydra360.Core.Caching;
using BlackStarHydra360.Core.Diagnostics;
using BlackStarHydra360.Core.Lifecycle;
using BlackStarHydra360.Core.Threading;
using BlackStarHydra360.Mode;
using BlackStarHydra360.Model;
using BlackStarHydra360.Results;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace BlackStarHydra360.Engine;

/// <summary>
/// Point-in-time runtime health and cache telemetry snapshot for <see cref="AuditEngine"/>.
/// </summary>
public sealed record AuditHealth(
    bool IsHealthy,
    int CachedL1Entries,
    int CachedL2Files,
    double CacheHitRatio,
    TimeSpan LastAuditDuration,
    long WorkingSetBytes);

/// <summary>
/// Top-level /audit Router Orchestrator (v4.2 - High-Throughput):
/// - Derives from AsyncDisposableBase for deterministic IDisposable / IAsyncDisposable lifecycle
/// - Keeps full audits gate- and verification-backed; cached findings never bypass those checks
/// - Exposes StreamAuditFindingsAsync (IAsyncEnumerable) for backpressure-bounded UI streaming
/// - Provides FastAuditSourceText for zero-temp-file in-memory repair verification
/// </summary>
public sealed class AuditEngine : AsyncDisposableBase
{
    private const string GitleaksConfigUrl = "https://raw.githubusercontent.com/gitleaks/gitleaks/master/config/gitleaks.toml";
    private const string GitleaksPackFileName = "gitleaks_online.toml";
    private const int StreamChannelCapacity = 256;
    private static readonly TimeSpan GateDrainTimeout = TimeSpan.FromSeconds(5);

    private static readonly FrozenSet<string> ExcludedDirNames =
        new[] { "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages", "TestResults" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly SemaphoreSlim _auditGate = new(1, 1);
    private readonly AuditCacheManager _cache;
    private readonly bool _ownsCache;
    private readonly HydraLayeredCache _layeredCache;
    private readonly bool _ownsLayeredCache;
    private readonly GrepAuditor _grepAuditor;
    private readonly RoslynAuditor _roslynAuditor;
    private readonly string _externalRoslynAnalyzersDir;
    private readonly ConcurrentDictionary<string, byte> _liveSeenKeys = new(StringComparer.OrdinalIgnoreCase);
    private int _l2SweepStarted;
    private int _managedReleased;

    /// <summary>Root used to canonicalize every finding path for this run.</summary>
    private string? _reportRoot;

    /// <summary>Set once when disposal begins; stops new runs from entering the pipeline.</summary>
    private int _shutdown;

    /// <summary>
    /// Raised incrementally as deduplicated candidate issues are discovered during an audit run.
    /// </summary>
    public event Action<IssueModel>? IssueFound;

    /// <summary>Gets the per-file metadata-validated issue and regex cache.</summary>
    public AuditCacheManager Cache => _cache;

    /// <summary>Gets the two-tier L1/L2 content-addressed analysis cache.</summary>
    public HydraLayeredCache LayeredCache => _layeredCache;

    /// <summary>Gets the number of active Grep/regex rules loaded in the engine.</summary>
    public int LoadedGrepRuleCount => _grepAuditor.LoadedRuleCount;

    /// <summary>Gets the number of external Roslyn analyzer rules discovered on disk.</summary>
    public int LoadedRoslynExternalRuleCount => RoslynAuditor.CountLoadedExternalRules(_externalRoslynAnalyzersDir);

    /// <summary>Gets the scope and risk profile detected during the most recent audit run.</summary>
    public AuditContextProfile? LastContextProfile { get; private set; }

    /// <summary>Gets the ground-truth deterministic gate results from the most recent audit run.</summary>
    public IReadOnlyList<DeterministicGateResult> LastDeterministicGates { get; private set; } = [];

    /// <summary>Gets the adversarially verified findings from the most recent audit run.</summary>
    public IReadOnlyList<StructuredAuditFinding> LastVerifiedFindings { get; private set; } = [];

    /// <summary>
    /// Gets the verdict of the most recent run. Defaults to <see cref="AuditVerdict.Blocked"/>
    /// because an engine that has not completed a run has not established anything: the previous
    /// default of Pass reported a release-ready state that was never evaluated.
    /// </summary>
    public AuditVerdict LastVerdict { get; private set; } = AuditVerdict.Blocked;

    /// <summary>Gets the elapsed wall-clock duration of the most recent audit run.</summary>
    public TimeSpan LastAuditDuration { get; private set; }

    /// <summary>
    /// Initializes a new <see cref="AuditEngine"/> instance with optional shared cache instances.
    /// </summary>
    public AuditEngine(AuditCacheManager? sharedCache = null, HydraLayeredCache? sharedLayeredCache = null)
    {
        _ownsCache = sharedCache is null;
        _ownsLayeredCache = sharedLayeredCache is null;

        try
        {
            _cache = sharedCache ?? new AuditCacheManager();
            _layeredCache = sharedLayeredCache ?? new HydraLayeredCache();
            _grepAuditor = new GrepAuditor(_cache, sharedLayeredCache: _layeredCache);
            _roslynAuditor = new RoslynAuditor(_cache, _layeredCache);
            _externalRoslynAnalyzersDir = Path.Combine(AppContext.BaseDirectory, "Analyzers", "Roslyn");

            _grepAuditor.IssueFound += OnIssueFound;
            _roslynAuditor.IssueFound += OnIssueFound;
        }
        catch
        {
            if (_grepAuditor is not null)
            {
                _grepAuditor.IssueFound -= OnIssueFound;
                _grepAuditor.Dispose();
            }

            if (_roslynAuditor is not null)
            {
                _roslynAuditor.IssueFound -= OnIssueFound;
                _roslynAuditor.Dispose();
            }

            if (_ownsLayeredCache)
                _layeredCache?.Dispose();

            if (_ownsCache)
                _cache?.Dispose();

            _auditGate.Dispose();
            throw;
        }

        AppLogger.Info(string.Create(
            CultureInfo.InvariantCulture,
            $"AuditEngine v4.2 initialized (Grep={_grepAuditor.LoadedRuleCount}, RoslynExternal={LoadedRoslynExternalRuleCount}, OwnsCache={_ownsCache})."));
    }

    /// <summary>
    /// Captures a point-in-time health and cache efficiency snapshot.
    /// </summary>
    public AuditHealth GetHealthSnapshot()
    {
        ThrowIfDisposed();
        long workingSet;
        try
        {
            using Process proc = Process.GetCurrentProcess();
            workingSet = proc.WorkingSet64;
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            workingSet = GC.GetTotalMemory(forceFullCollection: false);
        }

        return new AuditHealth(
            IsHealthy: !IsDisposed,
            CachedL1Entries: _layeredCache.ApproximateL1EntryCount,
            CachedL2Files: _layeredCache.ApproximateL2FileCount,
            CacheHitRatio: _layeredCache.HitRatio,
            LastAuditDuration: LastAuditDuration,
            WorkingSetBytes: workingSet);
    }

    /// <summary>
    /// Incrementally streams live findings via <see cref="IAsyncEnumerable{T}"/> with bounded channel backpressure.
    /// </summary>
    public async IAsyncEnumerable<IssueModel> StreamAuditFindingsAsync(
        string rawTargetPath,
        AuditMode mode,
        IProgress<AuditProgress>? progress = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(rawTargetPath);

        using CancellationTokenSource runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using AsyncStreamPump<IssueModel> pump = new(
            StreamChannelCapacity,
            cancellationToken: runCts.Token);

        IssueFound += pump.Post;

        Task producer = Task.Run(async () =>
        {
            try
            {
                await RunAuditAsync(rawTargetPath, mode, progress, runCts.Token).ConfigureAwait(false);
                pump.Complete();
            }
            catch (OperationCanceledException) when (runCts.IsCancellationRequested)
            {
                pump.Complete();
            }
            catch (Exception ex)
            {
                pump.Complete(ex);
            }
            finally
            {
                IssueFound -= pump.Post;
            }
        }, CancellationToken.None);

        try
        {
            await foreach (IssueModel item in pump.ReadAllAsync(ct).ConfigureAwait(false))
                yield return item;

            await producer.ConfigureAwait(false);
        }
        finally
        {
            IssueFound -= pump.Post;

            if (!producer.IsCompleted)
            {
                runCts.Cancel();
                try
                {
                    await producer.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (runCts.IsCancellationRequested)
                {
                }
            }
        }
    }

    /// <summary>
    /// Downloads and refreshes online Gitleaks and external Roslyn analyzer rule packs.
    /// </summary>
    public async Task<(int GrepRulesAdded, int TotalGrepRules, int RoslynPacksSynced, int TotalRoslynRules)> SyncAllOnlineRuleLibrariesAsync(
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();

        statusProgress?.Report("Syncing Gitleaks & security regex packs...");
        int grepAdded = await _grepAuditor.SyncOnlineRulePackAsync(
            GitleaksConfigUrl,
            GitleaksPackFileName,
            ct: ct).ConfigureAwait(false);

        (int roslynPacks, int totalRoslynRules) = await _roslynAuditor.SyncOnlineRoslynAnalyzersAsync(
            _externalRoslynAnalyzersDir,
            statusProgress,
            ct).ConfigureAwait(false);

        AppLogger.Info(string.Create(
            CultureInfo.InvariantCulture,
            $"Rule sync finished: +{grepAdded} Grep rules (Total={_grepAuditor.LoadedRuleCount}), {roslynPacks} Roslyn packs (Total={totalRoslynRules})."));
        return (grepAdded, _grepAuditor.LoadedRuleCount, roslynPacks, totalRoslynRules);
    }

    /// <summary>
    /// Fast in-memory source audit (zero temp-file disk I/O, skips external NuGet analyzer compilation spin-up)
    /// used by RepairEngine's per-fix verification loop.
    /// </summary>
    public List<IssueModel> FastAuditSourceText(
        string virtualFileName,
        string sourceText,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(virtualFileName);
        ArgumentNullException.ThrowIfNull(sourceText);

        List<IssueModel> grepIssues = _grepAuditor.ScanTextInMemory(virtualFileName, sourceText, ct);
        List<IssueModel> roslynIssues = virtualFileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            ? _roslynAuditor.AnalyzeTextInMemory(virtualFileName, sourceText, ct)
            : [];

        return NormalizeAndDeduplicateIssues([.. grepIssues, .. roslynIssues]);
    }

    /// <summary>
    /// Runs both in-memory built-in rules and external Roslyn analyzer assemblies against virtual source text.
    /// </summary>
    public async Task<List<IssueModel>> AuditSourceTextAsync(
        string virtualFileName,
        string sourceText,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(virtualFileName);
        ArgumentNullException.ThrowIfNull(sourceText);

        List<IssueModel> baseIssues = FastAuditSourceText(virtualFileName, sourceText, ct);
        string[] externalDlls = GetExternalAnalyzerDlls();
        if (externalDlls.Length == 0 || !virtualFileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return baseIssues;

        List<IssueModel> externalIssues = await _roslynAuditor.RunExternalAnalyzersOnTextAsync(
            virtualFileName,
            sourceText,
            externalDlls,
            ct).ConfigureAwait(false);

        return NormalizeAndDeduplicateIssues([.. baseIssues, .. externalIssues]);
    }

    /// <summary>
    /// Executes the full 5-phase audit pipeline (context detection, deterministic gates,
    /// specialist analyzers, adversarial verification, and verdict synthesis).
    /// </summary>
    public async Task<AuditResult> RunAuditAsync(
        string rawTargetPath,
        AuditMode mode,
        IProgress<AuditProgress>? progress,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(rawTargetPath);

        string cleanTargetPath = PathHelper.SanitizePath(rawTargetPath);
        if (string.IsNullOrWhiteSpace(cleanTargetPath) || !Path.Exists(cleanTargetPath))
            throw new FileNotFoundException($"Target path not found: '{rawTargetPath}' (resolved to '{cleanTargetPath}')");

        string fullTargetPath = Path.GetFullPath(cleanTargetPath);
        bool isSingleFile = File.Exists(fullTargetPath);

        await _auditGate.WaitAsync(ct).ConfigureAwait(false);

        if (Volatile.Read(ref _shutdown) != 0)
        {
            _auditGate.Release();
            throw new ObjectDisposedException(nameof(AuditEngine));
        }

        _reportRoot = isSingleFile ? Path.GetDirectoryName(fullTargetPath) : fullTargetPath;

        Stopwatch? sw = null;
        AuditResult result = new()
        {
            TargetPath = fullTargetPath,
            ScanDate = AuditClock.UtcNow(),
            Mode = mode
        };
        long cacheHitsAtStart = _layeredCache.L1Hits + _layeredCache.L2Hits;

        try
        {
            ThrowIfDisposed();

            _liveSeenKeys.Clear();
            LastContextProfile = null;
            LastDeterministicGates = [];
            LastVerifiedFindings = [];
            LastVerdict = AuditVerdict.Blocked;

            sw = Stopwatch.StartNew();
            List<IssueModel> rawIssues = [];

            if (Interlocked.Exchange(ref _l2SweepStarted, 1) == 0)
                await _layeredCache.SweepExpiredAsync(ct).ConfigureAwait(false);

            // ── PHASE 1: SCOPE & CONTEXT DETECTION ──────────────────────────────────
            AuditContextProfile context = DetectAuditContext(fullTargetPath, isSingleFile);
            LastContextProfile = context;

            progress?.Report(new AuditProgress
            {
                Phase = "Phase 1: Scope & Context",
                Message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Scope={context.Scope} | RiskTier={context.RiskTier} | Framework={context.Framework}"),
                TotalFiles = isSingleFile ? 1 : 0,
                FilesProcessed = 0,
                IssuesFound = 0
            });
            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"[Router Phase 1] Scope={context.Scope}, RiskTier={context.RiskTier}, Signals=[{string.Join(", ", context.RiskSignals)}]"));

            // ── PHASE 2: DETERMINISTIC FLOOR (GROUND-TRUTH GATES) ───────────────────
            progress?.Report(new AuditProgress
            {
                Phase = "Phase 2: Deterministic Gates",
                Message = "Running ground-truth build, test, CVE, gitleaks & semgrep gates...",
                IssuesFound = 0
            });

            var gateStatus = new Progress<string>(msg =>
                progress?.Report(new AuditProgress
                {
                    Phase = "Phase 2: Deterministic Gates",
                    Message = msg,
                    IssuesFound = _liveSeenKeys.Count
                }));

            var (gates, groundTruthIssues) = await DeterministicGateRunner.RunAllGatesAsync(
                fullTargetPath,
                runFullBuildAndTests: mode is not AuditMode.Fast,
                gateStatus,
                ct).ConfigureAwait(false);

            LastDeterministicGates = gates;
            result.DeterministicGates.AddRange(gates);
            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"[Router Phase 2] Deterministic Gates: {string.Join(", ", gates.Select(g => $"{g.GateName}={g.Status}"))}"));

            foreach (IssueModel gt in groundTruthIssues)
            {
                rawIssues.Add(gt);
                OnIssueFound(gt);
            }

            // ── PHASE 3: DOMAIN-ISOLATED SPECIALIST REVIEWS ─────────────────────────
            progress?.Report(new AuditProgress
            {
                Phase = "Phase 3: Scout & Specialists",
                Message = isSingleFile
                    ? $"Running Grep scout on {Path.GetFileName(fullTargetPath)}..."
                    : "Running Grep scout scan...",
                TotalFiles = isSingleFile ? 1 : 0,
                FilesProcessed = 0,
                IssuesFound = _liveSeenKeys.Count
            });

            long lastGrepProgressTimestamp = 0;
            var grepProgress = new Progress<(string file, int processed, int total)>(p =>
            {
                if (!ShouldReportFileProgress(ref lastGrepProgressTimestamp, p.processed, p.total))
                    return;

                progress?.Report(new AuditProgress
                {
                    Phase = "Phase 3: Scout",
                    CurrentFile = p.file,
                    FilesProcessed = p.processed,
                    TotalFiles = p.total,
                    IssuesFound = _liveSeenKeys.Count,
                    Message = $"Scanning: {Path.GetFileName(p.file)}"
                });
            });

            List<IssueModel> grepIssues = await _grepAuditor.ScanTargetAsync(fullTargetPath, mode, grepProgress, ct).ConfigureAwait(false);
            rawIssues.AddRange(grepIssues);

            if (mode is not AuditMode.Fast)
            {
                progress?.Report(new AuditProgress
                {
                    Phase = "Phase 3: Roslyn & 8-Dimension Specialists",
                    Message = "Dispatching isolated Security, Correctness, Perf, Arch, Test & Ops specialists...",
                    IssuesFound = _liveSeenKeys.Count
                });

                long lastRoslynProgressTimestamp = 0;
                var roslynProgress = new Progress<(string file, int processed, int total)>(p =>
                {
                    if (!ShouldReportFileProgress(ref lastRoslynProgressTimestamp, p.processed, p.total))
                        return;

                    progress?.Report(new AuditProgress
                    {
                        Phase = "Phase 3: Roslyn AST",
                        CurrentFile = p.file,
                        FilesProcessed = p.processed,
                        TotalFiles = p.total,
                        IssuesFound = _liveSeenKeys.Count,
                        Message = $"AST: {Path.GetFileName(p.file)}"
                    });
                });

                string[] externalDlls = GetExternalAnalyzerDlls();
                Task<List<IssueModel>> roslynTask = _roslynAuditor.AnalyzeTargetAsync(
                    fullTargetPath,
                    externalDlls,
                    roslynProgress,
                    ct);

                Task<List<IssueModel>> specialistTask = EightDimensionAuditors.RunAllSpecialistsAsync(
                    fullTargetPath,
                    OnIssueFound,
                    ct);

                await Task.WhenAll(roslynTask, specialistTask).ConfigureAwait(false);
                rawIssues.AddRange(await roslynTask.ConfigureAwait(false));
                rawIssues.AddRange(await specialistTask.ConfigureAwait(false));
            }

            List<IssueModel> dedupedIssues = NormalizeAndDeduplicateIssues(rawIssues, _reportRoot);
            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"[Router Phase 3] Raw candidates={rawIssues.Count}, Deduplicated={dedupedIssues.Count}"));

            // ── PHASE 4: ADVERSARIAL & VERIFICATION LAYER ───────────────────────────
            progress?.Report(new AuditProgress
            {
                Phase = "Phase 4: Adversarial Verification",
                Message = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Adversarially verifying {dedupedIssues.Count} candidate findings..."),
                IssuesFound = dedupedIssues.Count
            });

            List<StructuredAuditFinding> verifiedFindings = await AdversarialVerifier.VerifyFindingsAsync(
                dedupedIssues,
                gates,
                ct).ConfigureAwait(false);
            int suppressedCount = SuppressionRegistry.Apply(
                verifiedFindings.Select(static finding => finding.BaseIssue).ToArray(),
                _reportRoot ?? fullTargetPath);
            LastVerifiedFindings = verifiedFindings;

            int discardedCount = dedupedIssues.Count - verifiedFindings.Count;
            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"[Router Phase 4] Adversarial Verification: Verified={verifiedFindings.Count}, DiscardedLowConfidence={discardedCount}, Suppressed={suppressedCount}"));

            result.Issues.AddRange(verifiedFindings.Select(v => v.BaseIssue));
            result.FilesScanned = isSingleFile
                ? IsGeneratedSourceFile(fullTargetPath) ? 0 : 1
                : CountEvaluatedFiles(fullTargetPath);
            result.FileLedger = BuildFileLedger(
                fullTargetPath,
                isSingleFile,
                result.Issues,
                gates);

            // ── PHASE 5: VERDICT SYNTHESIS ──────────────────────────────────────────
            VerdictDecision decision = VerdictPolicy.Evaluate(gates, verifiedFindings);
            LastVerdict = decision.Verdict;

            AppLogger.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"[Router Phase 5] Verdict={FormatVerdict(LastVerdict)} cause={decision.Cause} — {decision.Explanation}"));
        }
        catch (OperationCanceledException)
        {
            AppLogger.Warning("Audit was cancelled by user.");
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Audit engine error", ex);
            throw;
        }
        finally
        {
            if (sw is not null)
            {
                sw.Stop();
                LastAuditDuration = sw.Elapsed;
                result.Duration = sw.Elapsed;
            }

            try
            {
                result.CachedAnalyzerResultCount = (int)Math.Min(
                    int.MaxValue,
                    Math.Max(0, _layeredCache.L1Hits + _layeredCache.L2Hits - cacheHitsAtStart));
                result.ComputeSummary();
            }
            finally
            {
                _auditGate.Release();
            }
        }

        string verdictSummary = $"Verdict: {FormatVerdict(LastVerdict)} | {result.Summary}";
        progress?.Report(new AuditProgress
        {
            Phase = "Phase 5: Complete",
            Message = verdictSummary,
            IssuesFound = result.TotalIssues
        });

        return result;
    }

    /// <summary>
    /// Computes the overall <see cref="AuditVerdict"/> from deterministic gate outcomes and
    /// verified findings. Retained as a compatibility surface; the rules live in
    /// <see cref="VerdictPolicy"/> so there is exactly one implementation.
    /// </summary>
    public static AuditVerdict ComputeFinalVerdict(
        IReadOnlyList<DeterministicGateResult> gates,
        IReadOnlyList<StructuredAuditFinding> findings) =>
        VerdictPolicy.Evaluate(gates, findings).Verdict;

    /// <summary>
    /// Formats an <see cref="AuditVerdict"/> into its canonical uppercase display label.
    /// </summary>
    public static string FormatVerdict(AuditVerdict verdict) => verdict switch
    {
        AuditVerdict.Pass => "PASS",
        AuditVerdict.PassWithNotes => "PASS WITH NOTES",
        AuditVerdict.RequestChanges => "REQUEST CHANGES",
        AuditVerdict.Blocked => "BLOCKED",
        _ => "PASS WITH NOTES"
    };

    /// <summary>
    /// Renders a full-spectrum Markdown audit report for <paramref name="result"/>.
    /// </summary>
    public string GenerateFullSpectrumMarkdownReport(AuditResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        StringBuilder sb = new(capacity: 4096);

        sb.AppendLine("# BlackStar Hydra 360 — Comprehensive Full-Spectrum Audit Report (v4.2)");
        sb.AppendLine();

        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Target:** `{result.TargetPath}`");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Scan Date:** {result.ScanDate:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Final Verdict:** **{FormatVerdict(LastVerdict)}**");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Cache Telemetry:** L1 Hits={_layeredCache.L1Hits}, L2 Hits={_layeredCache.L2Hits}, Hit Ratio={_layeredCache.HitRatio:P1}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- **Previously Audited Results Reused:** {result.CachedAnalyzerResultCount}");

        if (LastContextProfile is { } ctx)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"- **Scope & Risk Tier:** `{ctx.Scope}` | Risk: **{ctx.RiskTier}** ({ctx.Framework})");
        }
        sb.AppendLine();

        sb.AppendLine("## Phase 2: Deterministic Floor (Ground-Truth Tool Gates)");
        sb.AppendLine("| Gate | Tool Command | Status | Exit Code | Duration |");
        sb.AppendLine("| :--- | :--- | :--- | :---: | :---: |");

        if (LastDeterministicGates is { Count: > 0 } gates)
        {
            foreach (DeterministicGateResult g in gates)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"| {g.GateName} | `{g.ToolCommand}` | **{g.Status}** | {g.ExitCode} | {g.Duration.TotalSeconds:F2}s |");
            }
        }
        else
        {
            sb.AppendLine("_No deterministic gates were executed._");
        }
        sb.AppendLine();

        sb.AppendLine("## Phase 3 & 4: Adversarially Verified Findings (8 Dimensions)");

        if (LastVerifiedFindings is not { Count: > 0 } findings)
        {
            sb.AppendLine("No verified findings above confidence threshold.");
        }
        else
        {
            foreach (StructuredAuditFinding f in findings)
            {
                sb.AppendLine(f.ToFormattedBlock());
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Atomically exports the <c>.agents/skills/audit/SKILL.md</c> workflow template under <paramref name="targetRoot"/>.
    /// </summary>
    public static string ExportAgentSkillTemplate(string targetRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);

        string baseDir = Directory.Exists(targetRoot)
            ? targetRoot
            : Path.GetDirectoryName(targetRoot) ?? Environment.CurrentDirectory;

        string skillDir = Path.Combine(baseDir, ".agents", "skills", "audit");
        Directory.CreateDirectory(skillDir);
        string skillPath = Path.Combine(skillDir, "SKILL.md");
        string tempPath = string.Create(
            CultureInfo.InvariantCulture,
            $"{skillPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        const string skillMarkdown = """
---
name: comprehensive-code-audit
description: Run a full-spectrum code audit covering security, correctness, performance, maintainability, architecture, testing, and operability. Uses deterministic tools for ground truth and adversarial verification for findings.
---

# Comprehensive Code Audit Skill (v4.2)

You are a senior code auditor. You do **not** guess. You gather evidence, run tools, and verify findings adversarially.

## Phase 1: Scope & Context
1. Determine the audit target: full repo, diff, or specific module.
2. Detect language/framework and risk tier (money/auth/numeric = HIGH risk).
3. Identify trust boundaries and data sensitivity.

## Phase 2: Deterministic Gates (Run First)
Run these and record exit codes as artifacts. Do **not** proceed to LLM review if a gate fails.
- Build / compile (`dotnet build` / `tsc` / `pyright`)
- Linter (`dotnet format --verify-no-changes` / `eslint` / `ruff` / `clippy`)
- SAST (`semgrep` / `CodeQL`)
- Secrets scanner (`gitleaks`)
- Dependency audit (`dotnet list package --vulnerable` / `npm audit` / `pip-audit`)
- Test suite (`dotnet test` / `pytest`)

## Phase 3: Specialized Reviews (8 Dimensions + v4.1 Symbol Hygiene)
- Security, Correctness (`SYMBOL001`, `LIBIMPORT001`, `AMBIG001`, `STUB002`), Performance, Maintainability (`ENUM001`, `CONST001`), Architecture, Testing, Operability, Documentation.

## Phase 4: Adversarial Verification
1. Reproduce with minimal test.
2. Confirm test fails without fix.
3. Check for scope creep.
4. Score confidence (0-100); discard < 70 unless CRITICAL.

## Phase 5: Report
Output verdict: **PASS**, **PASS WITH NOTES**, **REQUEST CHANGES**, or **BLOCKED**.
""";

        try
        {
            File.WriteAllText(tempPath, skillMarkdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, skillPath, overwrite: true);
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
            }
            throw;
        }

        AppLogger.Info($"Exported SKILL.md template to '{skillPath}'.");
        return skillPath;
    }

    private static AuditContextProfile DetectAuditContext(string fullTargetPath, bool isSingleFile)
    {
        AuditScopeType scope = isSingleFile
            ? AuditScopeType.SingleFile
            : (Path.Exists(Path.Combine(fullTargetPath, ".git")) ||
               Directory.EnumerateFiles(fullTargetPath, "*.sln*", SearchOption.TopDirectoryOnly).Any()
                ? AuditScopeType.FullRepository
                : AuditScopeType.ModuleDirectory);

        AuditContextProfile profile = new()
        {
            Scope = scope,
            PrimaryLanguage = "C#",
            Framework = ".NET 9 / Roslyn",
            RiskTier = RiskTier.Medium
        };

        string targetLeafName = Path.GetFileName(fullTargetPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (ContainsHighSensitivityKeyword(targetLeafName))
        {
            profile.RiskTier = RiskTier.High;
            profile.RiskSignals.Add("High-sensitivity target naming (auth/payment/crypto/data)");
        }

        if (!isSingleFile)
        {
            try
            {
                bool hasHighRiskFiles = EnumerateAuditedFiles(fullTargetPath)
                    .Take(300)
                    .Any(f => ContainsHighSensitivityKeyword(Path.GetRelativePath(fullTargetPath, f)));
                if (hasHighRiskFiles)
                {
                    profile.RiskTier = RiskTier.High;
                    profile.RiskSignals.Add("Detected auth/token/payment/SQL modules in target scope");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning($"Could not inspect all subdirectories for risk signals in '{fullTargetPath}'.", ex);
            }
        }

        profile.TrustBoundaries.Add("File System / Path Input");
        profile.TrustBoundaries.Add("External Process & Network Boundaries");
        return profile;
    }

    private static bool ContainsHighSensitivityKeyword(string relativeOrLeafPath) =>
        relativeOrLeafPath.Contains("Auth", StringComparison.OrdinalIgnoreCase) ||
        relativeOrLeafPath.Contains("Payment", StringComparison.OrdinalIgnoreCase) ||
        relativeOrLeafPath.Contains("Token", StringComparison.OrdinalIgnoreCase) ||
        relativeOrLeafPath.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
        relativeOrLeafPath.Contains("Crypto", StringComparison.OrdinalIgnoreCase) ||
        relativeOrLeafPath.Contains("Sql", StringComparison.OrdinalIgnoreCase);

    private string[] GetExternalAnalyzerDlls() =>
        RoslynAuditor.GetActiveAnalyzerDlls(_externalRoslynAnalyzersDir);

    private void OnIssueFound(IssueModel issue)
    {
        if (issue is null || IsTestOrBenchmarkFalsePositive(issue))
            return;

        try
        {
            string ruleId = issue.RuleId ?? string.Empty;
            string snippet = issue.CodeSnippet ?? string.Empty;

            if (ruleId.Equals("QUAL004", StringComparison.OrdinalIgnoreCase) &&
                snippet.Contains("NotImplementedException", StringComparison.Ordinal))
            {
                issue.IsFixable = true;
            }

            // Identity is canonical path + line + column + rule + message fingerprint.
            // The previous key (path|line|rule) dropped the second of two distinct findings
            // that one rule reported on a single line.
            IssueIdentity identity = IssueIdentity.Create(issue, _reportRoot);
            if (!_liveSeenKeys.TryAdd(identity.ToKey(), 0))
                return;

            SafeEventFanOut.Invoke(IssueFound, issue, static (handler, ex) => AppLogger.Warning(
                $"Audit issue subscriber '{SafeEventFanOut.Describe(handler)}' threw; the finding was still recorded.",
                ex));
        }
        catch (Exception ex)
        {
            AppLogger.Warning("An audit issue could not be published.", ex);
        }
    }

    /// <summary>
    /// Filters test/benchmark false positives and deduplicates overlapping rule findings.
    /// Identity is <see cref="IssueIdentity"/>: canonical report path, line, column, rule and
    /// message fingerprint.
    /// </summary>
    public static List<IssueModel> NormalizeAndDeduplicateIssues(IEnumerable<IssueModel> issues) =>
        NormalizeAndDeduplicateIssues(issues, reportRoot: null);

    /// <summary>
    /// Overload used by the pipeline, which knows the audit root and therefore can distinguish
    /// two same-named files in different directories.
    /// </summary>
    public static List<IssueModel> NormalizeAndDeduplicateIssues(IEnumerable<IssueModel> issues, string? reportRoot)
    {
        ArgumentNullException.ThrowIfNull(issues);

        List<IssueModel> filtered = [];
        foreach (IssueModel issue in issues)
        {
            if (issue is null || IsTestOrBenchmarkFalsePositive(issue))
                continue;

            string ruleId = issue.RuleId ?? string.Empty;
            string snippet = issue.CodeSnippet ?? string.Empty;

            if (ruleId.Equals("QUAL004", StringComparison.OrdinalIgnoreCase) &&
                snippet.Contains("NotImplementedException", StringComparison.Ordinal))
            {
                issue.IsFixable = true;
            }

            filtered.Add(issue);
        }

        // The explicit cross-rule pairs are the only place where distinct rules are collapsed.
        HashSet<string> stubLocations = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> qual101Locations = new(StringComparer.OrdinalIgnoreCase);

        foreach (IssueModel item in filtered)
        {
            IssueIdentity identity = IssueIdentity.Create(item, reportRoot);

            if (identity.RuleId is "STUB001" or "STUB002" or "RCS1079" or "MA0025" or "S1135")
                stubLocations.Add(identity.ToLocationKey());
            else if (identity.RuleId is "QUAL101")
                qual101Locations.Add(identity.ToLocationKey());
        }

        List<IssueModel> deduped = new(filtered.Count);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        foreach (IssueModel issue in filtered)
        {
            IssueIdentity identity = IssueIdentity.Create(issue, reportRoot);

            if (identity.RuleId is "QUAL004" && stubLocations.Contains(identity.ToLocationKey()))
                continue;

            if (identity.RuleId is "S108" &&
                (qual101Locations.Contains(identity.ToLocationKey()) ||
                 qual101Locations.Contains(LineKey(identity, -1)) ||
                 qual101Locations.Contains(LineKey(identity, +1))))
            {
                continue;
            }

            if (seen.Add(identity.ToKey()))
                deduped.Add(issue);
        }

        return deduped;
    }

    private static string LineKey(IssueIdentity identity, int delta) => string.Create(
        CultureInfo.InvariantCulture,
        $"{identity.ReportPath}|{Math.Max(0, identity.Line + delta)}");

    private static bool IsTestOrBenchmarkFalsePositive(IssueModel issue)
    {
        string rawPath = issue.FilePath ?? string.Empty;
        string normalizedPath = rawPath.Replace('\\', '/');
        string fileName = Path.GetFileNameWithoutExtension(normalizedPath);
        string ruleId = issue.RuleId ?? string.Empty;

        bool isTestOrBenchmarkFile =
            normalizedPath.Contains("/tests/", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.Contains("/test/", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.Contains(".Tests/", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.Contains(".Benchmarks/", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("Tests", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("Test", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("Benchmarks", StringComparison.OrdinalIgnoreCase);

        if (!isTestOrBenchmarkFile)
            return false;

        if (ruleId.Equals("DEAD003", StringComparison.OrdinalIgnoreCase))
            return true;

        if (ruleId.Equals("QUAL005", StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith("Benchmarks", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool ShouldReportFileProgress(ref long lastReportedTimestamp, int processed, int total)
    {
        long now = Stopwatch.GetTimestamp();
        while (true)
        {
            long previous = Volatile.Read(ref lastReportedTimestamp);
            if ((total <= 0 || processed < total) &&
                Stopwatch.GetElapsedTime(previous, now) < TimeSpan.FromMilliseconds(100))
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref lastReportedTimestamp, now, previous) == previous)
                return true;
        }
    }

    private static IEnumerable<string> EnumerateAuditedFiles(string root)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        Stack<string> pending = new();
        pending.Push(root);

        while (pending.Count > 0)
        {
            string current = pending.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(current, "*", options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                continue;
            }

            foreach (string entry in entries)
            {
                string name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!ExcludedDirNames.Contains(name))
                        pending.Push(entry);
                }
                else if (!name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) &&
                         !name.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase))
                {
                    yield return entry;
                }
            }
        }
    }

    private static bool IsGeneratedSourceFile(string path)
    {
        string name = Path.GetFileName(path);
        return name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method BuildFileLedger.</summary>
    /// <param name="targetPath"><!-- scaffold -->Scaffold documentation for string parameter targetPath.</param>
    /// <param name="isSingleFile"><!-- scaffold -->Scaffold documentation for bool parameter isSingleFile.</param>
    /// <param name="issues"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;IssueModel&gt; parameter issues.</param>
    /// <param name="gates"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;DeterministicGateResult&gt; parameter gates.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the List&lt;AuditFileLedgerEntry&gt; result.</returns>
    internal static List<AuditFileLedgerEntry> BuildFileLedger(
        string targetPath,
        bool isSingleFile,
        IReadOnlyList<IssueModel> issues,
        IReadOnlyList<DeterministicGateResult> gates)
    {
        IEnumerable<string> files = isSingleFile
            ? IsGeneratedSourceFile(targetPath) ? [] : [targetPath]
            : EnumerateAuditedFiles(targetPath);
        Dictionary<string, List<IssueModel>> findingsByPath = new(CanonicalPathResolver.Comparer);
        foreach (IssueModel issue in issues)
        {
            if (!CanonicalPathResolver.TryNormalize(issue.FilePath, out CanonicalPath canonical))
                continue;

            if (!findingsByPath.TryGetValue(canonical.FullPath, out List<IssueModel>? fileFindings))
            {
                fileFindings = [];
                findingsByPath.Add(canonical.FullPath, fileFindings);
            }

            fileFindings.Add(issue);
        }

        DeterministicGateResult? buildGate = gates.FirstOrDefault(static gate =>
            gate.GateName.Contains("dotnet build", StringComparison.OrdinalIgnoreCase));
        bool? buildPassed = buildGate?.Status switch
        {
            GateExecutionStatus.Pass => true,
            GateExecutionStatus.Fail or GateExecutionStatus.Blocked => false,
            _ => null
        };
        string rootDirectory = isSingleFile
            ? Path.GetDirectoryName(targetPath) ?? targetPath
            : targetPath;

        List<AuditFileLedgerEntry> ledger = [];
        foreach (string file in files)
        {
            string fullPath = Path.GetFullPath(file);
            string fileId = Path.GetRelativePath(rootDirectory, fullPath).Replace('\\', '/');
            string contentHash = string.Empty;
            bool readable = true;
            try
            {
                using FileStream stream = File.OpenRead(fullPath);
                contentHash = Convert.ToHexString(SHA256.HashData(stream));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                readable = false;
                AppLogger.Warning($"Could not hash audited file for the file ledger: '{fullPath}'.", ex);
            }

            findingsByPath.TryGetValue(fullPath, out List<IssueModel>? fileFindings);
            int findingCount = fileFindings?.Count ?? 0;
            int suppressedCount = fileFindings?.Count(static issue => issue.IsSuppressed) ?? 0;
            int activeCount = findingCount - suppressedCount;
            string disposition = !readable
                ? "Unreadable"
                : activeCount > 0
                    ? "Findings"
                    : suppressedCount > 0
                        ? "Suppressed"
                        : "Clean";

            ledger.Add(new AuditFileLedgerEntry(
                fileId,
                contentHash,
                findingCount,
                activeCount,
                suppressedCount,
                disposition,
                readable && fullPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    ? buildPassed
                    : null,
                readable &&
                activeCount == 0 &&
                (!fullPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || buildPassed == true)));
        }

        return ledger;
    }

    private static int CountEvaluatedFiles(string root)
    {
        try
        {
            return EnumerateAuditedFiles(root).Count();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            AppLogger.Warning($"Could not count source files in {root}.", ex);
            return 0;
        }
    }

    private void ReleaseManaged()
    {
        if (Interlocked.Exchange(ref _managedReleased, 1) != 0)
            return;

        _grepAuditor.IssueFound -= OnIssueFound;
        _roslynAuditor.IssueFound -= OnIssueFound;
        _grepAuditor.Dispose();
        _roslynAuditor.Dispose();
        _liveSeenKeys.Clear();
        LastDeterministicGates = [];
        LastVerifiedFindings = [];

        if (_ownsCache)
            _cache.Dispose();
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        try
        {
            if (!disposing)
                return;

            EnterShutdown();

            bool drained = false;
            try
            {
                drained = _auditGate.Wait(GateDrainTimeout);
            }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Debug("Audit engine gate was disposed before the shutdown wait completed.", ex);
            }

            try
            {
                ReleaseManaged();

                if (_ownsLayeredCache)
                    _layeredCache.Dispose();
            }
            finally
            {
                // The semaphore is intentionally NOT disposed. SemaphoreSlim owns no unmanaged
                // handle unless AvailableWaitHandle is used, which this type never does, and a
                // run still inside its own finally block would call Release() on a disposed
                // instance — replacing the audit outcome with ObjectDisposedException.
                if (drained)
                    _auditGate.Release();
                else
                    AppLogger.Warning("AuditEngine disposed without draining the audit gate within the timeout.");
            }

            AppLogger.Info("AuditEngine disposed cleanly.");
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore()
    {
        EnterShutdown();

        bool drained = false;
        try
        {
            drained = await _auditGate.WaitAsync(GateDrainTimeout).ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            AppLogger.Debug("Audit engine gate was disposed before the async shutdown wait completed.", ex);
        }

        try
        {
            ReleaseManaged();

            if (_ownsLayeredCache)
                await _layeredCache.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (drained)
                _auditGate.Release();
            else
                AppLogger.Warning("AuditEngine async shutdown did not drain the audit gate within the timeout.");

            await base.DisposeAsyncCore().ConfigureAwait(false);
        }
    }

    /// <summary>Marks the engine as shutting down so no new run enters the pipeline.</summary>
    private void EnterShutdown() => Interlocked.Exchange(ref _shutdown, 1);
}

/// <summary>
/// Incremental progress payload reported during an <see cref="AuditEngine"/> run.
/// </summary>
public sealed class AuditProgress
{
    /// <summary>Gets or sets the current audit pipeline phase label.</summary>
    public string Phase { get; set; } = string.Empty;

    /// <summary>Gets or sets the human-readable status message.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>Gets or sets the file currently being scanned, if applicable.</summary>
    public string CurrentFile { get; set; } = string.Empty;

    /// <summary>Gets or sets the number of files processed in the current phase.</summary>
    public int FilesProcessed { get; set; }

    /// <summary>Gets or sets the total number of files scheduled in the current phase.</summary>
    public int TotalFiles { get; set; }

    /// <summary>Gets or sets the running count of deduplicated candidate issues discovered.</summary>
    public int IssuesFound { get; set; }
}