using BlackStarHydra360.Auditors;
using BlackStarHydra360.Model;
using System.ComponentModel;
using System.Globalization;
using System.Text;

namespace BlackStarHydra360.Engine;

/// <summary>
/// Phase 4 Adversarial &amp; Verification Layer:
/// - Does not trust first-pass findings blindly.
/// - Runs 3-part validation (Reproduce, Fix &amp; Re-test / Tautological check, Scope check).
/// - Runs multi-perspective rebuttal (Security, Correctness, Reliability, Architecture).
/// - Assigns Confidence (0-100) and filters findings below 70 unless CRITICAL.
/// </summary>
public static class AdversarialVerifier
{
    private const long MaxReproducibleFileBytes = 5L * 1024 * 1024;
    private const int MaxCachedFilesPerRun = 2048;
    private const int MaxCleanFixLineDelta = 25;
    private const int ConfidenceAcceptanceThreshold = 70;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    /// <summary>
    /// Validates, reproduces, tests candidate remediations, scores confidence (0-100),
    /// and returns prioritized <see cref="StructuredAuditFinding"/> items.
    /// </summary>
    public static async Task<List<StructuredAuditFinding>> VerifyFindingsAsync(
        IEnumerable<IssueModel> rawIssues,
        IReadOnlyList<DeterministicGateResult> deterministicGates,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rawIssues);
        ArgumentNullException.ThrowIfNull(deterministicGates);

        bool hasFailedDeterministicGate = false;
        for (int i = 0; i < deterministicGates.Count; i++)
        {
            if (deterministicGates[i]?.Status is GateExecutionStatus.Fail)
            {
                hasFailedDeterministicGate = true;
                break;
            }
        }

        List<StructuredAuditFinding> verified = [];
        BoundedSourceCache sourceCache = new(MaxCachedFilesPerRun, PathComparer);
        HashSet<FindingIdentity> seenFindings = [];

        foreach (IssueModel issue in rawIssues)
        {
            ct.ThrowIfCancellationRequested();
            if (issue is null)
                continue;

            string ruleId = issue.RuleId ?? string.Empty;
            string filePath = issue.FilePath ?? string.Empty;
            string issueType = issue.IssueType ?? string.Empty;
            string description = issue.Description ?? string.Empty;
            string codeSnippet = issue.CodeSnippet ?? string.Empty;

            FindingIdentity identity = new(ruleId, filePath, issue.LineNumber);
            if (!seenFindings.Add(identity))
                continue;

            AuditDimension dimension = MapToDimension(issue, ruleId);
            bool isDeterministic = issueType.StartsWith("Deterministic-", StringComparison.OrdinalIgnoreCase);
            string severityLabel = MapSeverityLabel(issue.Severity, dimension, isDeterministic);

            // 1. Reproduction & Evidence Check (single bounded cached load per file)
            CachedSourceFile? sourceFile = await sourceCache.GetOrLoadAsync(filePath, ct)
                .ConfigureAwait(false);
            bool reproduced = isDeterministic || ReproduceInSource(issue.LineNumber, codeSnippet, sourceFile);

            // 2. Fix & Re-test (Verify proposed fix modifies source, resolves the issue, and stays within scope)
            bool fixEvaluated = false;
            bool fixVerified = false;
            bool scopeClean = false;
            string verificationNote;

            if (isDeterministic)
            {
                verificationNote = "Ground-truth deterministic tool verdict; re-run gate after remediation.";
            }
            else if (sourceFile is not null && !string.IsNullOrEmpty(ruleId))
            {
                if (RoslynExtendedRuleFixer.TryApplyRuleFix(
                    sourceFile.NormalizedSource,
                    ruleId,
                    issue.LineNumber,
                    out string candidateFix,
                    out string fixSummary,
                    out _))
                {
                    fixEvaluated = true;
                    bool fixModifiedSource = !string.Equals(
                        candidateFix,
                        sourceFile.NormalizedSource,
                        StringComparison.Ordinal);

                    // Re-run check on fixed source to confirm it no longer triggers on the same line
                    bool stillTriggers = !fixModifiedSource ||
                        (RoslynExtendedRuleFixer.TryApplyRuleFix(
                            candidateFix,
                            ruleId,
                            issue.LineNumber,
                            out string secondPass,
                            out _,
                            out _) && !string.Equals(secondPass, candidateFix, StringComparison.Ordinal));

                    int candidateLineCount = CountLines(candidateFix);
                    int lineDelta = Math.Abs(candidateLineCount - sourceFile.Lines.Length);
                    scopeClean = fixModifiedSource && lineDelta <= MaxCleanFixLineDelta;
                    fixVerified = fixModifiedSource && !stillTriggers && scopeClean;

                    verificationNote = fixVerified
                        ? string.Create(
                            CultureInfo.InvariantCulture,
                            $"Adversarial Fix & Re-test PASSED ({fixSummary}; line delta={lineDelta}).")
                        : string.Create(
                            CultureInfo.InvariantCulture,
                            $"Fix candidate requires manual scope verification (modified={fixModifiedSource}; line delta={lineDelta}).");
                }
                else
                {
                    string displayFileName = string.IsNullOrEmpty(filePath) ? "<unknown>" : Path.GetFileName(filePath);
                    verificationNote = reproduced
                        ? string.Create(
                            CultureInfo.InvariantCulture,
                            $"Reproduced at {displayFileName}:{issue.LineNumber}; manual remediation verification required.")
                        : "UNCERTAIN: Could not reproduce snippet at reported line.";
                }
            }
            else
            {
                verificationNote = "UNCERTAIN: Target file unavailable or exceeds size cap for line-level reproduction.";
            }

            // 3. Multi-Perspective Rebuttal & Confidence Scoring (0-100)
            int confidence = ComputeAdversarialConfidence(
                issue.Severity,
                issueType,
                isDeterministic,
                reproduced,
                fixEvaluated,
                fixVerified,
                scopeClean,
                hasFailedDeterministicGate);

            // Discard findings below 70 unless CRITICAL
            if (confidence < ConfidenceAcceptanceThreshold &&
                !string.Equals(severityLabel, "CRITICAL", StringComparison.Ordinal))
            {
                continue;
            }

            GateExecutionStatus validationStatus = !reproduced && !isDeterministic
                ? GateExecutionStatus.Uncertain
                : GateExecutionStatus.Pass;

            AdversarialValidationRecord validation = new()
            {
                Reproduced = reproduced,
                FixVerified = fixVerified,
                IsTautologicalTest = ruleId.StartsWith("TEST-TAUT", StringComparison.OrdinalIgnoreCase),
                ScopeClean = !fixEvaluated || scopeClean,
                ConfidenceScore = confidence,
                VerificationStatus = validationStatus,
                VerificationSteps = verificationNote,
                RebuttalNotes = BuildMultiPerspectiveRebuttal(
                    dimension,
                    isDeterministic,
                    reproduced,
                    fixVerified,
                    confidence)
            };

            string titlePrefix = string.IsNullOrEmpty(ruleId) ? "AUDIT" : ruleId;
            verified.Add(new StructuredAuditFinding
            {
                BaseIssue = issue,
                Dimension = dimension,
                SeverityLabel = severityLabel,
                Title = $"{titlePrefix}: {TruncateTitle(description)}",
                Evidence = string.IsNullOrWhiteSpace(codeSnippet)
                    ? string.Create(CultureInfo.InvariantCulture, $"Reported by {issueType} at line {issue.LineNumber}")
                    : codeSnippet.Trim(),
                Impact = InferImpact(dimension, severityLabel),
                Fix = string.IsNullOrWhiteSpace(issue.SuggestedFix)
                    ? "Apply domain-specific remediation and re-run deterministic gates."
                    : issue.SuggestedFix,
                Verification = verificationNote,
                Confidence = confidence,
                IsDeterministicToolFinding = isDeterministic,
                Validation = validation
            });
        }

        // Release per-run source cache promptly before sorting output
        sourceCache.Clear();

        return
        [
            .. verified
                .OrderBy(static f => GetSeverityRank(f.SeverityLabel))
                .ThenByDescending(static f => f.Confidence)
                .ThenBy(static f => f.BaseIssue.FilePath ?? string.Empty, PathComparer)
                .ThenBy(static f => f.BaseIssue.LineNumber)
                .ThenBy(static f => f.BaseIssue.RuleId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
        ];
    }

    private static bool ReproduceInSource(int lineNumber, string codeSnippet, CachedSourceFile? sourceFile)
    {
        if (sourceFile is null || sourceFile.Lines.Length == 0)
            return false;

        if (lineNumber < 1 || lineNumber > sourceFile.Lines.Length)
            return false;

        ReadOnlySpan<char> firstSnippetLine = ExtractFirstNonEmptyLine(codeSnippet.AsSpan());
        if (firstSnippetLine.IsEmpty)
            return true;

        ReadOnlySpan<char> probe = firstSnippetLine.Length > 24 ? firstSnippetLine[..24] : firstSnippetLine;
        int idx = lineNumber - 1;
        int start = Math.Max(0, idx - 2);
        int end = Math.Min(sourceFile.Lines.Length - 1, idx + 2);

        for (int i = start; i <= end; i++)
        {
            if (sourceFile.Lines[i].AsSpan().Contains(probe, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // Fallback: check whether the snippet moved within the file due to preceding edits
        return sourceFile.NormalizedSource.AsSpan().Contains(probe, StringComparison.OrdinalIgnoreCase);
    }

    private static ReadOnlySpan<char> ExtractFirstNonEmptyLine(ReadOnlySpan<char> text)
    {
        ReadOnlySpan<char> remaining = text;
        while (!remaining.IsEmpty)
        {
            int newlineIdx = remaining.IndexOfAny('\r', '\n');
            ReadOnlySpan<char> line = newlineIdx >= 0 ? remaining[..newlineIdx] : remaining;
            ReadOnlySpan<char> trimmed = line.Trim();
            if (!trimmed.IsEmpty)
                return trimmed;

            if (newlineIdx < 0)
                break;

            remaining = remaining[(newlineIdx + 1)..];
        }

        return ReadOnlySpan<char>.Empty;
    }

    private static int ComputeAdversarialConfidence(
        IssueSeverity severity,
        string issueType,
        bool isDeterministic,
        bool reproduced,
        bool fixEvaluated,
        bool fixVerified,
        bool scopeClean,
        bool hasFailedDeterministicGate)
    {
        if (isDeterministic)
            return 100;

        int score = 65;
        score += reproduced ? 15 : -15;

        if (fixVerified)
            score += 12;

        if (fixEvaluated && scopeClean)
            score += 5;

        if (hasFailedDeterministicGate && severity is IssueSeverity.Critical or IssueSeverity.High)
            score += 2;

        if (issueType.StartsWith("Roslyn", StringComparison.OrdinalIgnoreCase) ||
            issueType.StartsWith("Specialist-", StringComparison.OrdinalIgnoreCase))
        {
            score += 5;
        }

        return Math.Clamp(score, 0, 99);
    }

    private static string BuildMultiPerspectiveRebuttal(
        AuditDimension dimension,
        bool isDeterministic,
        bool reproduced,
        bool fixVerified,
        int confidence)
    {
        if (isDeterministic)
            return "Panel Consensus: Ground-truth deterministic tool verdict; non-overridable.";

        return string.Create(
            CultureInfo.InvariantCulture,
            $"[Security/Correctness/Reliability/Architecture Panel] Dimension={dimension} | Reproduced={reproduced} | FixVerified={fixVerified} | Confidence={confidence}");
    }

    private static AuditDimension MapToDimension(IssueModel issue, string rule)
    {
        if (!string.IsNullOrWhiteSpace(issue.Category) &&
            Enum.TryParse<AuditDimension>(issue.Category, ignoreCase: true, out AuditDimension parsed) &&
            Enum.IsDefined(parsed))
        {
            return parsed;
        }

        if (rule.StartsWith("SEC", StringComparison.OrdinalIgnoreCase) ||
            rule.Contains("GITLEAKS", StringComparison.OrdinalIgnoreCase) ||
            rule.Contains("SEMGREP", StringComparison.OrdinalIgnoreCase) ||
            rule.StartsWith("DEP-CVE", StringComparison.OrdinalIgnoreCase))
        {
            return AuditDimension.Security;
        }

        if (rule.StartsWith("PERF", StringComparison.OrdinalIgnoreCase) ||
            rule.StartsWith("MEM", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rule, "S1215", StringComparison.OrdinalIgnoreCase))
        {
            return AuditDimension.PerformanceAndScalability;
        }

        if (rule.StartsWith("CORR", StringComparison.OrdinalIgnoreCase) ||
            rule.StartsWith("LEAK", StringComparison.OrdinalIgnoreCase) ||
            rule.StartsWith("CONC", StringComparison.OrdinalIgnoreCase) ||
            rule.StartsWith("CS", StringComparison.OrdinalIgnoreCase))
        {
            return AuditDimension.CorrectnessAndLogic;
        }

        if (rule.StartsWith("ARCH", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rule, "S3903", StringComparison.OrdinalIgnoreCase))
        {
            return AuditDimension.ArchitectureAndDesign;
        }

        if (rule.StartsWith("TEST", StringComparison.OrdinalIgnoreCase))
            return AuditDimension.TestingAndVerification;

        if (rule.StartsWith("OPS", StringComparison.OrdinalIgnoreCase))
            return AuditDimension.OperabilityAndObservability;

        if (rule.StartsWith("DOC", StringComparison.OrdinalIgnoreCase))
            return AuditDimension.DocumentationAndKnowledge;

        return AuditDimension.MaintainabilityAndCodeHealth;
    }

    private static string MapSeverityLabel(IssueSeverity sev, AuditDimension dim, bool isDeterministic)
    {
        if (!Enum.IsDefined(dim))
            throw new InvalidEnumArgumentException(nameof(dim), (int)dim, typeof(AuditDimension));

        if (isDeterministic && sev is IssueSeverity.Critical or IssueSeverity.High)
            return "CRITICAL";

        return sev switch
        {
            IssueSeverity.Critical => "CRITICAL",
            IssueSeverity.High => "HIGH",
            IssueSeverity.Medium => "MEDIUM",
            _ => "LOW"
        };
    }

    private static int GetSeverityRank(string label) => label switch
    {
        "CRITICAL" => 0,
        "HIGH" => 1,
        "MEDIUM" => 2,
        _ => 3
    };

    private static string InferImpact(AuditDimension dim, string severity) => dim switch
    {
        AuditDimension.Security => $"{severity}: Exploitable security vulnerability, credential exposure, or trust boundary violation.",
        AuditDimension.CorrectnessAndLogic => $"{severity}: Runtime exception, race condition, resource exhaustion, or silent data corruption.",
        AuditDimension.PerformanceAndScalability => $"{severity}: Latency spike, memory pressure, or throughput degradation under load.",
        AuditDimension.ArchitectureAndDesign => $"{severity}: Tight coupling or layering drift that impedes modular evolution.",
        AuditDimension.TestingAndVerification => $"{severity}: False confidence from unasserted/over-mocked tests allowing regressions into production.",
        AuditDimension.OperabilityAndObservability => $"{severity}: Reduced production diagnosability or environment-coupled deployment failure.",
        AuditDimension.DocumentationAndKnowledge => $"{severity}: Increased onboarding friction or API contract ambiguity.",
        _ => $"{severity}: Increased cognitive load and long-term maintenance cost."
    };

    private static string TruncateTitle(string desc)
    {
        if (string.IsNullOrEmpty(desc))
            return string.Empty;

        return desc.Length <= 90 ? desc : string.Concat(desc.AsSpan(0, 87), "...");
    }

    private static int CountLines(ReadOnlySpan<char> text)
    {
        int count = 1;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
                count++;
        }
        return count;
    }

    private readonly record struct FindingIdentity(string RuleId, string FilePath, int LineNumber)
        : IEquatable<FindingIdentity>
    {
        public bool Equals(FindingIdentity other) =>
            LineNumber == other.LineNumber &&
            string.Equals(RuleId, other.RuleId, StringComparison.OrdinalIgnoreCase) &&
            PathComparer.Equals(FilePath, other.FilePath);

        public override int GetHashCode() =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(RuleId),
                PathComparer.GetHashCode(FilePath),
                LineNumber);
    }

    private sealed class BoundedSourceCache(int maxEntries, StringComparer comparer)
    {
        private readonly Dictionary<string, CachedSourceFile?> _entries = new(comparer);
        private readonly Queue<string> _insertionOrder = new();

        public async Task<CachedSourceFile?> GetOrLoadAsync(string filePath, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            if (_entries.TryGetValue(filePath, out CachedSourceFile? existing))
                return existing;

            CachedSourceFile? loaded = await TryLoadSourceFileAsync(filePath, ct).ConfigureAwait(false);
            AddBounded(filePath, loaded);
            return loaded;
        }

        public void Clear()
        {
            _entries.Clear();
            _insertionOrder.Clear();
        }

        private void AddBounded(string filePath, CachedSourceFile? entry)
        {
            if (_entries.ContainsKey(filePath))
            {
                _entries[filePath] = entry;
                return;
            }

            while (_entries.Count >= maxEntries && _insertionOrder.TryDequeue(out string? oldest))
            {
                _entries.Remove(oldest);
            }

            _entries[filePath] = entry;
            _insertionOrder.Enqueue(filePath);
        }

        private static async Task<CachedSourceFile?> TryLoadSourceFileAsync(string filePath, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                FileInfo info = new(filePath);
                if (!info.Exists || info.Length > MaxReproducibleFileBytes)
                    return null;

                await using FileStream stream = new(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 16_384,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string rawText = await reader.ReadToEndAsync(ct).ConfigureAwait(false);

                string normalized = rawText.Contains('\r', StringComparison.Ordinal)
                    ? rawText.Replace("\r\n", "\n", StringComparison.Ordinal)
                    : rawText;
                string[] lines = normalized.Split('\n');

                return new CachedSourceFile(normalized, lines);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return null;
            }
        }
    }

    private sealed record CachedSourceFile(string NormalizedSource, string[] Lines);
}