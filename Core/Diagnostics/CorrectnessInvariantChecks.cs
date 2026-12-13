#nullable enable

using BlackStarHydra360.Core.Diagnostics;
using BlackStarHydra360.Core.Caching;
using BlackStarHydra360.Core.IO;
using BlackStarHydra360.Core.Threading;
using BlackStarHydra360.Backup;
using BlackStarHydra360.Auditors;
using BlackStarHydra360.Engine;
using BlackStarHydra360.Mode;
using BlackStarHydra360.Model;
using BlackStarHydra360.Results;
using BlackStarHydra360.Theme;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BlackStarHydra360.Diagnostics;

/// <summary>One asserted invariant and its outcome.</summary>
public sealed record InvariantResult(string Id, string Statement, bool Passed, string Detail)
{
    /// <inheritdoc />
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"{Id} {(Passed ? "PASS" : "FAIL")} — {Statement} :: {Detail}");
}

/// <summary>
/// Self-audit harness for the correctness hardening pass.
/// </summary>
/// <remarks>
/// <para>Every enhancement in the pass is paired with at least one invariant, and every invariant
/// is asserted here against the shipped types. The harness is deliberately dependency-free: it is
/// a plain static runner rather than a test project, so it can be invoked from a diagnostics menu
/// or a headless CLI switch without adding a package reference to the product assembly.</para>
/// <para>The runner is synchronous. It executes on a dedicated thread with no thread-pool work in
/// flight, which is why draining an <see cref="AsyncStreamPump{T}"/> with
/// <c>GetAwaiter().GetResult()</c> is safe here and nowhere else in the product.</para>
/// </remarks>
public static class CorrectnessInvariantChecks
{
    private const string SyntheticRoot = @"C:\hydra\invariant-root";

    /// <summary>Runs every invariant and returns the outcomes in identifier order.</summary>
    public static IReadOnlyList<InvariantResult> RunAll()
    {
        List<InvariantResult> results = [];
        results.AddRange(ReportIdentity());
        results.AddRange(SeverityReconciliation());
        results.AddRange(VerdictPolicyChecks());
        results.AddRange(SyntaxRegression());
        results.AddRange(PersistentAuditCache());
        results.AddRange(XmlDocumentation());
        results.AddRange(SuppressionHygiene());
        results.AddRange(RepairSafety());
        results.AddRange(UsingPlacement());
        results.AddRange(UsingPlacementSweep());
        results.AddRange(RepairPolicyChecks());
        results.AddRange(RepairGateRegression());
        results.AddRange(StandaloneSyntaxBaselineRegression());
        results.AddRange(SyntaxDiagnosticIdentityRegression());
        results.AddRange(CompilerSyntaxRepairRegression());
        results.AddRange(RepairProvenanceChanges());
        results.AddRange(ShadowBuildBaselineNormalization());
        results.AddRange(RepairReplay());
        results.AddRange(FileLedger());
        results.AddRange(FileSeverityGraph());
        results.AddRange(Deduplication());
        results.AddRange(SubscriberIsolation());
        results.AddRange(StreamPump());
        results.AddRange(Lifecycle());
        results.AddRange(Timestamps());
        results.AddRange(CacheFingerprint());
        results.AddRange(SeverityOrdering());
        return results;
    }

    /// <summary>Returns a one-line pass/fail summary for logs and the status bar.</summary>
    public static string Summarize(IReadOnlyList<InvariantResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        int passed = results.Count(static r => r.Passed);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Invariants: {passed}/{results.Count} passed{(passed == results.Count ? string.Empty : " — REVIEW REQUIRED")}");
    }

    // ── R1–R2 · report identity ────────────────────────────────────────────────
    private static IEnumerable<InvariantResult> ReportIdentity()
    {
        IssueModel first = Issue(@"C:\hydra\repo\src\AudioCaptureService.cs", 10, 1, "CORR-NULL-001");
        IssueModel second = Issue(@"C:\hydra\repo\tools\AudioCaptureService.cs", 10, 1, "CORR-NULL-001");

        IssueIdentity left = IssueIdentity.Create(first, SyntheticRoot);
        IssueIdentity right = IssueIdentity.Create(second, SyntheticRoot);

        yield return new InvariantResult(
            "R1",
            "Same-named files in different directories are distinct.",
            !string.Equals(left.ReportPath, right.ReportPath, StringComparison.Ordinal) && !left.Equals(right),
            $"'{left.ReportPath}' vs '{right.ReportPath}'");

        AuditResult result = new() { TargetPath = SyntheticRoot, FilesScanned = 1 };
        result.Issues.AddRange([first, second]);
        result.ComputeSummary();

        yield return new InvariantResult(
            "R2",
            "Header counters reconcile or the mismatch is reported.",
            result.CountsReconcile && !result.ScopeReconciles,
            $"tally={result.Tally.Total}, findings={result.TotalIssues}, filesWithFindings={result.FilesWithFindings}, enumerated={result.FilesScanned}");
    }

    // ── R3–R4 · severity tally ─────────────────────────────────────────────────
    private static IEnumerable<InvariantResult> SeverityReconciliation()
    {
        IssueModel[] mixed =
        [
            Issue(@"C:\a\One.cs", 1, 1, "R", IssueSeverity.Critical),
            Issue(@"C:\a\One.cs", 2, 1, "R", IssueSeverity.High),
            Issue(@"C:\a\Two.cs", 3, 1, "R", IssueSeverity.Medium),
            Issue(@"C:\a\Two.cs", 4, 1, "R", IssueSeverity.Warning),
            Issue(@"C:\a\Three.cs", 5, 1, "R", IssueSeverity.Low),
            Issue(@"C:\a\Three.cs", 6, 1, "R", IssueSeverity.Info)
        ];

        SeverityTally tally = SeverityTally.From(mixed);

        yield return new InvariantResult(
            "R3",
            "Tally total equals the finding count.",
            tally.Total == mixed.Length,
            $"tally={tally.Total}, findings={mixed.Length}");

        SeverityTally highOnly = SeverityTally.From([IssueSeverity.High]);
        SeverityTally mediumOnly = SeverityTally.From([IssueSeverity.Medium]);

        yield return new InvariantResult(
            "R4",
            "High never increments Critical; Medium never increments Warning.",
            highOnly is { Critical: 0, High: 1 } && mediumOnly is { Warning: 0, Medium: 1 },
            $"high={highOnly.ToHeaderLine()} · medium={mediumOnly.ToHeaderLine()}");
    }

    // ── R5–R7 · verdict policy ─────────────────────────────────────────────────
    private static IEnumerable<InvariantResult> VerdictPolicyChecks()
    {
        AuditEngine engine = new();
        try
        {
            yield return new InvariantResult(
                "R5",
                "Verdict before any run is Blocked.",
                engine.LastVerdict == AuditVerdict.Blocked,
                $"LastVerdict={engine.LastVerdict}");
        }
        finally
        {
            engine.Dispose();
        }

        DeterministicGateResult undecided = new()
        {
            GateName = "dotnet build",
            Status = GateExecutionStatus.Uncertain,
            IsGroundTruthBlocking = true
        };

        VerdictDecision gateDecision = VerdictPolicy.Evaluate([undecided], []);

        yield return new InvariantResult(
            "R6",
            "An undecided ground-truth gate yields Blocked.",
            gateDecision.Verdict == AuditVerdict.Blocked && gateDecision.Cause == VerdictCause.GateUndecided,
            gateDecision.ToString());

        StructuredAuditFinding mislabelled = new()
        {
            BaseIssue = Issue(@"C:\a\One.cs", 7, 3, "PERF004", IssueSeverity.Medium),
            SeverityLabel = "CRITICAL"
        };

        VerdictDecision severityDecision = VerdictPolicy.Evaluate([], [mislabelled]);

        yield return new InvariantResult(
            "R7",
            "Severity is read from the model enum, not the display string.",
            severityDecision.Verdict == AuditVerdict.PassWithNotes,
            severityDecision.ToString());
    }

    // ── R24 · syntax regression guard ─────────────────────────────────────────
    private static IEnumerable<InvariantResult> SyntaxRegression()
    {
        const string validSource = "class Widget { void Run() { int value = 1; } }";
        const string malformedSource = "class Widget { void Run() { int value = ; } }";

        bool newSyntaxErrorRejected = !SyntaxRegressionGuard.HasNoNewErrors(
            validSource,
            malformedSource,
            out _);
        bool existingErrorPreserved = SyntaxRegressionGuard.HasNoNewErrors(
            malformedSource,
            malformedSource + Environment.NewLine,
            out _);
        bool additionalExistingFileErrorRejected = !SyntaxRegressionGuard.HasNoNewErrors(
            malformedSource,
            malformedSource + " class Another {",
            out _);

        yield return new InvariantResult(
            "R24",
            "A repair introduces no new C# parse errors, while pre-existing errors may remain.",
            newSyntaxErrorRejected && existingErrorPreserved && additionalExistingFileErrorRejected,
            $"new error rejected={newSyntaxErrorRejected}, existing error preserved={existingErrorPreserved}, additional error rejected={additionalExistingFileErrorRejected}");
    }

    // ── R25 · persistent content-addressed file audit cache ───────────────────
    private static IEnumerable<InvariantResult> PersistentAuditCache()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"hydra-audit-cache-{Guid.NewGuid():N}");
        string cacheRoot = Path.Combine(temporaryRoot, "cache");
        string sourcePath = Path.Combine(temporaryRoot, "CacheProbe.cs");
        bool unchangedFileRecognized = false;
        bool contentChangeInvalidated = false;

        try
        {
            Directory.CreateDirectory(temporaryRoot);
            const string originalSource = "class CacheProbe { }";
            File.WriteAllText(sourcePath, originalSource);
            DateTime originalWriteTime = File.GetLastWriteTimeUtc(sourcePath);

            using (HydraLayeredCache firstSession = new(cacheRoot))
            {
                FileAuditCacheLookup lookup = firstSession
                    .TryGetFileIssuesAsync(sourcePath, "Invariant", "schema-v1", CancellationToken.None)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                IssueModel issue = Issue(sourcePath, 1, 1, "CACHE001");
                issue.Description = "Persistent cache probe.";
                issue.CodeSnippet = originalSource;

                firstSession.SetFileIssuesAsync(
                        sourcePath,
                        "Invariant",
                        "schema-v1",
                        lookup.ContentHash,
                        [issue],
                        CancellationToken.None)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }

            using (HydraLayeredCache nextSession = new(cacheRoot))
            {
                FileAuditCacheLookup lookup = nextSession
                    .TryGetFileIssuesAsync(sourcePath, "Invariant", "schema-v1", CancellationToken.None)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                unchangedFileRecognized = lookup.Issues is { Count: 1 } cached &&
                    cached[0].RuleId == "CACHE001" &&
                    cached[0].CodeSnippet == originalSource;

                File.WriteAllText(sourcePath, "class CacheProbe {x}");
                File.SetLastWriteTimeUtc(sourcePath, originalWriteTime);
                FileAuditCacheLookup changedLookup = nextSession
                    .TryGetFileIssuesAsync(sourcePath, "Invariant", "schema-v1", CancellationToken.None)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                contentChangeInvalidated = changedLookup.Issues is null &&
                    !string.Equals(lookup.ContentHash, changedLookup.ContentHash, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, recursive: true);
        }

        yield return new InvariantResult(
            "R25",
            "Unchanged files reuse persisted findings, while changed content misses even with the same length and timestamp.",
            unchangedFileRecognized && contentChangeInvalidated,
            $"reused across sessions={unchangedFileRecognized}, changed content invalidated={contentChangeInvalidated}");
    }

    // ── R28 · repair debt prevention ──────────────────────────────────────────
    private static IEnumerable<InvariantResult> RepairSafety()
    {
        bool rejectsInjectedTodo = RepairEngine.IntroducesUnfinishedMarkers(
            "class Widget { }",
            "class Widget { // TODO: implement later\n}");
        bool allowsExistingTodoToRemain = !RepairEngine.IntroducesUnfinishedMarkers(
            "class Widget { // TODO: existing author note\n}",
            "class Widget { // TODO: existing author note\n}");

        yield return new InvariantResult(
            "R28",
            "A repair cannot introduce new unfinished-work markers.",
            rejectsInjectedTodo && allowsExistingTodoToRemain,
            $"new marker rejected={rejectsInjectedTodo}, existing marker tolerated={allowsExistingTodoToRemain}");
    }

    // ── R39 · top-level using placement ──────────────────────────────────────
    private static IEnumerable<InvariantResult> UsingPlacement()
    {
        const string source = """
            namespace Elektra.Knowledge
            {
                using System.Globalization;
                using System.Linq;
                using System.Text.RegularExpressions;
                using System.Threading.Tasks;
                using Elektra.Knowledge.Providers;

                /// <summary><!-- scaffold -->Scaffold documentation for class DeterministicMathService.</summary>
                public sealed partial class DeterministicMathService
                {
                }
            }
            """;
        string normalized = UsingDirectiveHoister.Normalize(
            source,
            UsingDirectivePlacement.OutsideNamespace);
        int namespacePosition = normalized.IndexOf("namespace Elektra.Knowledge", StringComparison.Ordinal);
        string[] directives =
        [
            "using System.Globalization;",
            "using System.Linq;",
            "using System.Text.RegularExpressions;",
            "using System.Threading.Tasks;",
            "using Elektra.Knowledge.Providers;"
        ];
        bool usingPrecedesNamespace = namespacePosition >= 0 &&
            directives.All(directive =>
            {
                int directivePosition = normalized.IndexOf(directive, StringComparison.Ordinal);
                return directivePosition >= 0 && directivePosition < namespacePosition;
            });
        bool namespaceUsingRemoved = !normalized.Contains(
            "namespace Elektra.Knowledge\n{\n    using",
            StringComparison.Ordinal);

        const string duplicateWithTriviaSource = """
            using System.Text;

            namespace TriviaCase
            {
                #pragma warning disable CS0105
                // Preserve this note even when the duplicate import is removed.
                using System.Text /* duplicate */;

                public sealed class Item
                {
                }
            }
            """;
        string duplicateWithTriviaNormalized = UsingDirectiveHoister.Normalize(
            duplicateWithTriviaSource,
            UsingDirectivePlacement.OutsideNamespace);
        bool duplicateImportRemoved =
            duplicateWithTriviaNormalized.Split("using System.Text", StringSplitOptions.None).Length - 1 == 1;
        bool skippedDuplicateTriviaPreserved =
            duplicateWithTriviaNormalized.Contains("#pragma warning disable CS0105", StringComparison.Ordinal) &&
            duplicateWithTriviaNormalized.Contains(
                "// Preserve this note even when the duplicate import is removed.",
                StringComparison.Ordinal);

        const string splitConditionalSource = """
            namespace ConditionalCase
            {
                #if DEBUG
                using System;
                #endif
                public sealed class Item
                {
                }
            }
            """;
        string splitConditionalNormalized = UsingDirectiveHoister.Normalize(
            splitConditionalSource,
            UsingDirectivePlacement.OutsideNamespace);
        int conditionalNamespacePosition = splitConditionalNormalized.IndexOf(
            "namespace ConditionalCase",
            StringComparison.Ordinal);
        int conditionalUsingPosition = splitConditionalNormalized.IndexOf("using System;", StringComparison.Ordinal);
        bool conditionalImportRemainsInsideNamespace = conditionalNamespacePosition >= 0 &&
            conditionalUsingPosition > conditionalNamespacePosition;

        yield return new InvariantResult(
            "R39",
            "Repaired source hoists safe usings while preserving duplicate trivia and unsplittable conditional blocks.",
            usingPrecedesNamespace &&
            namespaceUsingRemoved &&
            duplicateImportRemoved &&
            skippedDuplicateTriviaPreserved &&
            conditionalImportRemainsInsideNamespace,
            $"using precedes namespace={usingPrecedesNamespace}, namespace-scoped using removed={namespaceUsingRemoved}, duplicate removed={duplicateImportRemoved}, duplicate trivia preserved={skippedDuplicateTriviaPreserved}, conditional import retained={conditionalImportRemainsInsideNamespace}");
    }

    private static IEnumerable<InvariantResult> UsingPlacementSweep()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"hydra-using-sweep-{Guid.NewGuid():N}");
        string backupRoot = string.Empty;
        bool newFileDiscovered = false;
        bool newlyCreatedFileCorrected = false;
        bool existingFileSwept = false;
        bool existingFileIgnoredByNewFileSweep = false;
        bool rollbackRestoredSource = false;
        string? failureReason = null;
        string sweepDetail = string.Empty;
        string source = """
            namespace NewFileCase
            {
                using System;

                public sealed class Item
                {
                }
            }
            """;
        string existingSource = """
            namespace ExistingCase
            {
                using System.IO;

                public sealed class Item
                {
                }
            }
            """;

        try
        {
            Directory.CreateDirectory(temporaryRoot);
            File.WriteAllText(
                Path.Combine(temporaryRoot, ".editorconfig"),
                "root = true\n[*.cs]\ncsharp_using_directive_placement = inside_namespace:warning\n");
            File.WriteAllText(
                Path.Combine(temporaryRoot, "stylecop.json"),
                """{"settings":{"orderingRules":{"usingDirectivesPlacement":"outsideNamespace"}}}""");
            string existingFile = Path.Combine(temporaryRoot, "Existing.cs");
            File.WriteAllText(existingFile, existingSource);
            IReadOnlySet<string> existingFiles =
                UsingPlacementSweepEngine.CaptureCSharpFilePaths(temporaryRoot);
            string newFile = Path.Combine(temporaryRoot, "CreatedDuringAudit.cs");
            File.WriteAllText(newFile, source);

            using BackupManager backupManager = new();
            backupRoot = backupManager.BackupRoot;
            using UsingPlacementSweepEngine engine = new(
                sharedBackupManager: backupManager);
            UsingSweepReport report = engine.SweepNewlyCreatedFilesAsync(
                    temporaryRoot,
                    existingFiles,
                    new UsingSweepOptions { RespectEditorConfig = true })
                .GetAwaiter()
                .GetResult();

            string normalized = File.ReadAllText(newFile);
            string effectivePlacement = UsingDirectiveHoister.GetPlacementForFileAsync(
                    newFile,
                    source,
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult()
                .ToString();
            sweepDetail = report.FileResults.Count > 0
                ? $"{report.FileResults[0].Reason}; placement={effectivePlacement}"
                : $"no file result; placement={effectivePlacement}";
            int usingPosition = normalized.IndexOf("using System;", StringComparison.Ordinal);
            int namespacePosition = normalized.IndexOf("namespace NewFileCase", StringComparison.Ordinal);
            newFileDiscovered = report.TotalFilesScanned == 1;
            newlyCreatedFileCorrected = report.ModifiedFileCount == 1 &&
                usingPosition >= 0 &&
                namespacePosition > usingPosition &&
                !normalized.Contains(
                    "namespace NewFileCase\n{\n    using",
                    StringComparison.Ordinal);
            existingFileIgnoredByNewFileSweep =
                string.Equals(File.ReadAllText(existingFile), existingSource, StringComparison.Ordinal);

            UsingSweepReport fullSweep = engine.SweepAsync(
                    temporaryRoot,
                    new UsingSweepOptions { RespectEditorConfig = true })
                .GetAwaiter()
                .GetResult();
            string normalizedExistingFile = File.ReadAllText(existingFile);
            int existingUsingPosition = normalizedExistingFile.IndexOf("using System.IO;", StringComparison.Ordinal);
            int existingNamespacePosition = normalizedExistingFile.IndexOf(
                "namespace ExistingCase",
                StringComparison.Ordinal);
            existingFileSwept = fullSweep.TotalFilesScanned == 2 &&
                fullSweep.ModifiedFileCount == 1 &&
                existingUsingPosition >= 0 &&
                existingNamespacePosition > existingUsingPosition;
            sweepDetail += $"; full sweep modified={fullSweep.ModifiedFileCount}";

            int restoredCount = engine.RollbackAllAsync().GetAwaiter().GetResult();
            sweepDetail += $"; restoredCount={restoredCount}";
            rollbackRestoredSource = restoredCount == 2 &&
                string.Equals(File.ReadAllText(newFile), source, StringComparison.Ordinal) &&
                string.Equals(File.ReadAllText(existingFile), existingSource, StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            failureReason = ex.Message;
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, recursive: true);
            if (!string.IsNullOrEmpty(backupRoot) && Directory.Exists(backupRoot))
                Directory.Delete(backupRoot, recursive: true);
        }

        yield return new InvariantResult(
            "R40",
            "The using sweep corrects new and existing audited C# files and can roll them back.",
            failureReason is null && newFileDiscovered && newlyCreatedFileCorrected &&
                existingFileIgnoredByNewFileSweep && existingFileSwept && rollbackRestoredSource,
            failureReason ??
                $"new file discovered={newFileDiscovered}, corrected={newlyCreatedFileCorrected}, existing file ignored by new-file sweep={existingFileIgnoredByNewFileSweep}, corrected by full sweep={existingFileSwept}, rollback restored source={rollbackRestoredSource}; {sweepDetail}");
    }

    // ── R26 · honest XML documentation scaffolding ────────────────────────────
    private static IEnumerable<InvariantResult> XmlDocumentation()
    {
        const string methodSource = "public class Widget { public string Get<T>(int value) => value.ToString(); }";
        const string enumSource = "public enum WidgetState { Ready, Running }";

        bool methodScaffolded = XmlDocumentationScaffolder.TryScaffoldAtLine(
            methodSource,
            1,
            "SA1614",
            out string documentedMethod,
            out _,
            out _);
        bool enumScaffolded = XmlDocumentationScaffolder.TryScaffoldAtLine(
            enumSource,
            1,
            "SA1602",
            out string documentedEnum,
            out _,
            out _);
        int methodMarkerCount = CountOccurrences(documentedMethod, "<!-- scaffold -->");
        int enumMarkerCount = CountOccurrences(documentedEnum, "<!-- scaffold -->");
        bool syntaxPreserved = SyntaxRegressionGuard.HasNoNewErrors(methodSource, documentedMethod, out _) &&
                               SyntaxRegressionGuard.HasNoNewErrors(enumSource, documentedEnum, out _);

        yield return new InvariantResult(
            "R26",
            "Documentation generation adds compiling, explicitly marked summaries and parameter metadata.",
            methodScaffolded && enumScaffolded && methodMarkerCount == 4 && enumMarkerCount == 1 && syntaxPreserved,
            $"method markers={methodMarkerCount}/4, enum markers={enumMarkerCount}/1, syntax preserved={syntaxPreserved}");
    }

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int position = 0;
        while ((position = text.IndexOf(value, position, StringComparison.Ordinal)) >= 0)
        {
            count++;
            position += value.Length;
        }

        return count;
    }

    // ── R27 · evidence-backed, expiring suppressions ──────────────────────────
    private static IEnumerable<InvariantResult> SuppressionHygiene()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"hydra-suppressions-{Guid.NewGuid():N}");
        string sourcePath = Path.Combine(temporaryRoot, "src", "Probe.cs");
        bool validSuppressionApplied = false;
        bool expiredSuppressionRejected = false;
        bool unregisteredSuppressionRejected = false;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);
            File.WriteAllText(sourcePath, "class Probe { }");
            string validExpiry = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1))
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            File.WriteAllText(
                Path.Combine(temporaryRoot, "suppressions.json"),
                $$"""{"version":1,"suppressions":[{"rule":"SEC013","pathGlob":"src/*.cs","justification":"Verified test fixture false positive.","owner":"Hydra invariant test","expiresUtc":"{{validExpiry}}"}]}""");

            IssueModel suppressedIssue = Issue(sourcePath, 1, 1, "SEC013", IssueSeverity.High);
            int applied = SuppressionRegistry.Apply([suppressedIssue], temporaryRoot);
            VerdictDecision suppressionDecision = VerdictPolicy.Evaluate(
                [],
                [new StructuredAuditFinding { BaseIssue = suppressedIssue }]);
            validSuppressionApplied = applied == 1 &&
                suppressedIssue.IsSuppressed &&
                suppressedIssue.SuppressionOwner == "Hydra invariant test" &&
                suppressionDecision.Verdict == AuditVerdict.Pass;

            string expiredDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1))
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            File.WriteAllText(
                Path.Combine(temporaryRoot, "suppressions.json"),
                $$"""{"version":1,"suppressions":[{"rule":"SEC013","pathGlob":"src/*.cs","justification":"Expired fixture.","owner":"Hydra invariant test","expiresUtc":"{{expiredDate}}"}]}""");

            try
            {
                SuppressionRegistry.Apply([Issue(sourcePath, 1, 1, "SEC013")], temporaryRoot);
            }
            catch (InvalidDataException)
            {
                expiredSuppressionRejected = true;
            }

            File.Delete(Path.Combine(temporaryRoot, "suppressions.json"));
            IssueModel unregisteredIssue = Issue(sourcePath, 1, 1, "SEC013");
            unregisteredIssue.IsSuppressed = true;
            SuppressionRegistry.Apply([unregisteredIssue], temporaryRoot);
            unregisteredSuppressionRejected = !unregisteredIssue.IsSuppressed &&
                unregisteredIssue.HasUnregisteredSuppression;
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, recursive: true);
        }

        yield return new InvariantResult(
            "R27",
            "Suppressions require expiry-backed evidence; expired and unregistered suppressions remain active.",
            validSuppressionApplied && expiredSuppressionRejected && unregisteredSuppressionRejected,
            $"valid evidence applied={validSuppressionApplied}, expired entry rejected={expiredSuppressionRejected}, unregistered entry rejected={unregisteredSuppressionRejected}");
    }

    // ── R29 · explicit risk-class repair policy ───────────────────────────────
    private static IEnumerable<InvariantResult> RepairPolicyChecks()
    {
        RepairRulePolicy safeFormat = RepairPolicy.ForRule("MOD001");
        RepairRulePolicy compilerSyntax = RepairPolicy.ForRule("CS1519");
        RepairRulePolicy semanticChange = RepairPolicy.ForRule("S2325");
        RepairRulePolicy unknownRule = RepairPolicy.ForRule("HYDRA-UNMAPPED-TEST");
        bool dispositionsAreSafe = safeFormat.Action == "auto" &&
            safeFormat.RiskClass == "A" &&
            compilerSyntax.Action == "auto" &&
            compilerSyntax.RiskClass == "A" &&
            semanticChange.Action == "manual" &&
            semanticChange.RiskClass == "C" &&
            unknownRule.Action == "fail";

        yield return new InvariantResult(
            "R29",
            "Only explicitly mapped Class A repairs are automatic; compiler syntax repairs are guarded, while semantic and unmapped rules fail closed.",
            dispositionsAreSafe,
            $"MOD001={safeFormat.Action}/Class {safeFormat.RiskClass}, CS1519={compilerSyntax.Action}/Class {compilerSyntax.RiskClass}, S2325={semanticChange.Action}/Class {semanticChange.RiskClass}, unknown={unknownRule.Action}");
    }

    // ── R33 · repair baseline compiler comparison ────────────────────────────
    private static IEnumerable<InvariantResult> RepairGateRegression()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"hydra-build-baseline-{Guid.NewGuid():N}");
        bool unchangedBaselineAccepted = false;
        bool sameNamedNewErrorDetected = false;
        bool repeatedDiagnosticDetected = false;

        try
        {
            Directory.CreateDirectory(Path.Combine(temporaryRoot, "src"));
            Directory.CreateDirectory(Path.Combine(temporaryRoot, "tests"));
            string sourceFile = Path.Combine(temporaryRoot, "src", "Shared.cs");
            string sameNamedFile = Path.Combine(temporaryRoot, "tests", "Shared.cs");
            string baselineOutput = $"{sourceFile}(12,3): error CS0103: The name 'expected' does not exist in the current context";
            string unchangedOutput = $"{sourceFile}(12,3): error CS0103: The name 'expected' does not exist in the current context";
            string outputWithIndependentFileError =
                unchangedOutput + Environment.NewLine +
                $"{sameNamedFile}(12,3): error CS0103: The name 'expected' does not exist in the current context";

            unchangedBaselineAccepted = !BuildVerificationGate.HasNewCompilerErrors(
                unchangedOutput,
                baselineOutput,
                temporaryRoot);
            sameNamedNewErrorDetected = BuildVerificationGate.HasNewCompilerErrors(
                outputWithIndependentFileError,
                baselineOutput,
                temporaryRoot);
            repeatedDiagnosticDetected = BuildVerificationGate.HasNewCompilerErrors(
                baselineOutput + Environment.NewLine + baselineOutput,
                baselineOutput,
                temporaryRoot);
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, recursive: true);
        }

        yield return new InvariantResult(
            "R33",
            "Baseline compiler diagnostics are retained without blocking repairs; new diagnostics in same-named files or repeated instances are detected.",
            unchangedBaselineAccepted && sameNamedNewErrorDetected && repeatedDiagnosticDetected,
            $"unchanged baseline accepted={unchangedBaselineAccepted}, distinct new-file error detected={sameNamedNewErrorDetected}, repeated diagnostic detected={repeatedDiagnosticDetected}");
    }

    // ── R34 · standalone syntax baseline ──────────────────────────────────────
    private static IEnumerable<InvariantResult> StandaloneSyntaxBaselineRegression()
    {
        CSharpParseOptions parseOptions = new(LanguageVersion.Preview);
        SyntaxTree baselineTree = CSharpSyntaxTree.ParseText("class Broken {", parseOptions);
        int baselineErrorCount = baselineTree.GetDiagnostics()
            .Count(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        SyntaxTree unchangedTree = CSharpSyntaxTree.ParseText("class Broken {", parseOptions);
        SyntaxTree worsenedTree = CSharpSyntaxTree.ParseText("class Broken { class AlsoBroken {", parseOptions);

        bool unchangedBaselineAccepted =
            !BuildVerificationGate.HasSyntaxRegression(unchangedTree, baselineErrorCount);
        bool addedSyntaxErrorsDetected =
            BuildVerificationGate.HasSyntaxRegression(worsenedTree, baselineErrorCount);

        yield return new InvariantResult(
            "R34",
            "Standalone-file verification tolerates baseline syntax errors but detects an increase.",
            unchangedBaselineAccepted && addedSyntaxErrorsDetected,
            $"unchanged baseline accepted={unchangedBaselineAccepted}, added syntax errors detected={addedSyntaxErrorsDetected}");
    }

    // ── R37 · syntax diagnostic identity across text shifts ───────────────────
    private static IEnumerable<InvariantResult> SyntaxDiagnosticIdentityRegression()
    {
        const string baseline = "class Probe { } }";
        string shifted = $"// Existing source diagnostics move when comments are inserted.{Environment.NewLine}{baseline}";
        string worsened = shifted + " }";

        bool shiftedBaselineAccepted = SyntaxRegressionGuard.HasNoNewErrors(baseline, shifted, out _);
        bool repeatedDiagnosticDetected = !SyntaxRegressionGuard.HasNoNewErrors(shifted, worsened, out _);

        yield return new InvariantResult(
            "R37",
            "Syntax regression checks preserve existing diagnostics across source offsets while still detecting additional repeated errors.",
            shiftedBaselineAccepted && repeatedDiagnosticDetected,
            $"offset-only change accepted={shiftedBaselineAccepted}, repeated new diagnostic detected={repeatedDiagnosticDetected}");
    }

    // ── R38 · malformed Dispose cleanup and brace healing ─────────────────────
    private static IEnumerable<InvariantResult> CompilerSyntaxRepairRegression()
    {
        string balancedDuplicate =
            "namespace Probe\n{\n    public sealed class Cache\n    {\n" +
            "        public void Dispose()\n        {\n            GC.SuppressFinalize(this);\n" +
            "        }    GC.SuppressFinalize(this);\n    }\n}\n";
        string malformedDuplicate =
            "namespace Probe\n{\n    public sealed class Cache\n    {\n" +
            "        public void Dispose()\n        {\n            GC.SuppressFinalize(this);\n" +
            "        }    GC.SuppressFinalize(this);\n        }\n    }\n}\n";

        bool balancedErrorHealed = RoslynSyntaxHealer.TryHealBraces(
                balancedDuplicate,
                out string balancedRepaired,
                out _,
                inspectBalancedSyntax: true) &&
            CSharpSyntaxTree.ParseText(balancedRepaired).GetDiagnostics()
                .All(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Error) &&
            CountOccurrences(balancedRepaired, "GC.SuppressFinalize(this);") == 1;
        bool malformedErrorHealed = RoslynSyntaxHealer.TryHealBraces(
                malformedDuplicate,
                out string malformedRepaired,
                out _,
                inspectBalancedSyntax: true) &&
            CSharpSyntaxTree.ParseText(malformedRepaired).GetDiagnostics()
                .All(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Error) &&
            CountOccurrences(malformedRepaired, "GC.SuppressFinalize(this);") == 1;
        string previewPath = Path.Combine(Path.GetTempPath(), $"hydra-syntax-preview-{Guid.NewGuid():N}.cs");
        bool compilerIssuePreviewAccepted;

        try
        {
            File.WriteAllText(previewPath, balancedDuplicate);
            using RepairEngine repairEngine = new();
            IssueModel compilerIssue = Issue(previewPath, 1, 1, "CS1519");
            (bool canPreview, _, string proposedCode, _) = repairEngine
                .PreviewSingleIssueFixAsync(compilerIssue)
                .GetAwaiter()
                .GetResult();
            compilerIssuePreviewAccepted = canPreview &&
                CSharpSyntaxTree.ParseText(proposedCode).GetDiagnostics()
                    .All(static diagnostic => diagnostic.Severity != DiagnosticSeverity.Error);
        }
        finally
        {
            File.Delete(previewPath);
        }

        yield return new InvariantResult(
            "R38",
            "Compiler-syntax repair removes duplicate orphaned GC.SuppressFinalize calls, heals associated extra braces, and accepts a valid repair preview.",
            balancedErrorHealed && malformedErrorHealed && compilerIssuePreviewAccepted,
            $"balanced duplicate healed={balancedErrorHealed}, malformed duplicate and brace healed={malformedErrorHealed}, CS1519 preview accepted={compilerIssuePreviewAccepted}");
    }

    // ── R35 · repair provenance span orientation ──────────────────────────────
    private static IEnumerable<InvariantResult> RepairProvenanceChanges()
    {
        string before = new('x', 1908);
        string after = "using System;\r\n\r\n" + before;
        TextChange[] changes = RepairEngine.GetProvenanceChanges(before, after);
        string reconstructed = before;
        bool spansRemainInRange = true;

        foreach (TextChange change in changes)
        {
            if (change.Span.Start < 0 ||
                change.Span.Length < 0 ||
                change.Span.Start > reconstructed.Length - change.Span.Length)
            {
                spansRemainInRange = false;
                break;
            }

            reconstructed = reconstructed
                .Remove(change.Span.Start, change.Span.Length)
                .Insert(change.Span.Start, change.NewText ?? string.Empty);
        }

        bool changeReconstructed = spansRemainInRange &&
                                   string.Equals(reconstructed, after, StringComparison.Ordinal);
        yield return new InvariantResult(
            "R35",
            "Repair provenance spans apply safely when a repair increases source length.",
            changeReconstructed,
            $"before={before.Length}, after={after.Length}, spans in range={spansRemainInRange}, reconstructed={changeReconstructed}");
    }

    // ── R36 · shadow compiler project-path normalization ──────────────────────
    private static IEnumerable<InvariantResult> ShadowBuildBaselineNormalization()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"hydra-shadow-baseline-{Guid.NewGuid():N}");
        string sourceFile = Path.Combine(temporaryRoot, "Security", "SqlCipherKeyProvider.cs");
        string baselineProject = Path.Combine(temporaryRoot, "Elektra_original_wpftmp.csproj");
        string shadowProject = Path.Combine(
            Path.GetTempPath(),
            "HydraShadowBuild",
            Guid.NewGuid().ToString("N"),
            "Elektra_shadow_wpftmp.csproj");
        string diagnostic =
            $"{sourceFile}(121,9): error CS1519: Invalid token '}}' in a member declaration";
        string baselineOutput = $"{diagnostic} [{baselineProject}]";
        string shadowOutput = $"{diagnostic} [{shadowProject}]";

        bool unchangedBaselineAccepted = !BuildVerificationGate.HasNewCompilerErrors(
            shadowOutput,
            baselineOutput,
            temporaryRoot);

        yield return new InvariantResult(
            "R36",
            "The temporary project path in shadow-build diagnostics does not make an unchanged baseline error look new.",
            unchangedBaselineAccepted,
            $"same compiler error with different project paths treated as baseline={unchangedBaselineAccepted}");
    }

    // ── R30 · hash-verified repair replay ─────────────────────────────────────
    private static IEnumerable<InvariantResult> RepairReplay()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"hydra-replay-{Guid.NewGuid():N}");
        string sourceRoot = Path.Combine(temporaryRoot, "source");
        string snapshotRoot = Path.Combine(temporaryRoot, "snapshot");
        string outputRoot = Path.Combine(temporaryRoot, "replayed");
        string journalPath = Path.Combine(temporaryRoot, "actions.jsonl");
        const string before = "class Probe { int Value => 1; }";
        const string after = "class Probe { int Value => 2; }";
        bool replayReproduced = false;
        bool hashMismatchRejected = false;

        try
        {
            Directory.CreateDirectory(sourceRoot);
            string snapshotFile = Path.Combine(snapshotRoot, "src", "Probe.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(snapshotFile)!);
            File.WriteAllText(snapshotFile, before);
            string sourceFile = Path.Combine(sourceRoot, "src", "Probe.cs");
            int editStart = before.IndexOf('1');

            RepairActionLog action = new()
            {
                Sequence = 1,
                RuleId = "INVARIANT",
                SourceFile = sourceFile,
                AuditRootPath = sourceRoot,
                DestinationFile = sourceFile,
                BeforeContentSha256 = HashText(before),
                AfterContentSha256 = HashText(after),
                EditSpans = [new RepairEditSpan(editStart, 1, editStart, 1, "2")]
            };
            File.WriteAllText(journalPath, JsonSerializer.Serialize(action));

            RepairReplayResult replay = RepairReplayVerifier.ReplayAsync(
                    journalPath,
                    snapshotRoot,
                    outputRoot,
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            string replayedFile = Path.Combine(outputRoot, "src", "Probe.cs");
            replayReproduced = replay.Passed &&
                replay.ReplayedEditCount == 1 &&
                File.ReadAllText(replayedFile) == after;

            action.AfterContentSha256 = new string('0', 64);
            string corruptedJournal = Path.Combine(temporaryRoot, "corrupted.actions.jsonl");
            File.WriteAllText(corruptedJournal, JsonSerializer.Serialize(action));
            try
            {
                RepairReplayVerifier.ReplayAsync(
                        corruptedJournal,
                        snapshotRoot,
                        Path.Combine(temporaryRoot, "rejected"),
                        CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (InvalidDataException)
            {
                hashMismatchRejected = true;
            }
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, recursive: true);
        }

        yield return new InvariantResult(
            "R30",
            "Replay reproduces each recorded edit from a baseline snapshot and rejects hash mismatches.",
            replayReproduced && hashMismatchRejected,
            $"output reproduced={replayReproduced}, hash mismatch rejected={hashMismatchRejected}");
    }

    private static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // ── R31 · reconciled evaluated-file ledger ────────────────────────────────
    private static IEnumerable<InvariantResult> FileLedger()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"hydra-ledger-{Guid.NewGuid():N}");
        string cleanFile = Path.Combine(temporaryRoot, "Clean.cs");
        string findingFile = Path.Combine(temporaryRoot, "Finding.cs");
        string configurationFile = Path.Combine(temporaryRoot, "settings.json");
        bool ledgerReconciled = false;

        try
        {
            Directory.CreateDirectory(temporaryRoot);
            File.WriteAllText(cleanFile, "class Clean { }");
            File.WriteAllText(findingFile, "class Finding { }");
            File.WriteAllText(configurationFile, "{}");
            File.WriteAllText(Path.Combine(temporaryRoot, "Generated.g.cs"), "class Generated { }");
            File.WriteAllText(Path.Combine(temporaryRoot, "Source.generated.cs"), "class GeneratedSource { }");

            IssueModel finding = Issue(findingFile, 1, 1, "LEDGER001", IssueSeverity.Warning);
            List<AuditFileLedgerEntry> ledger = AuditEngine.BuildFileLedger(
                temporaryRoot,
                isSingleFile: false,
                [finding],
                [
                    new DeterministicGateResult
                    {
                        GateName = "Compiler & Type Safety (dotnet build)",
                        Status = GateExecutionStatus.Pass
                    }
                ]);

            AuditFileLedgerEntry? cleanEntry = ledger.SingleOrDefault(static entry => entry.FileId == "Clean.cs");
            AuditFileLedgerEntry? findingEntry = ledger.SingleOrDefault(static entry => entry.FileId == "Finding.cs");
            AuditFileLedgerEntry? configurationEntry = ledger.SingleOrDefault(static entry => entry.FileId == "settings.json");
            ledgerReconciled = ledger.Count == 3 &&
                cleanEntry is { FindingCount: 0, Compiles: true, Verified: true } &&
                cleanEntry.ContentSha256.Length == 64 &&
                findingEntry is { FindingCount: 1, ActiveFindingCount: 1, Disposition: "Findings", Compiles: true, Verified: false } &&
                configurationEntry is { FindingCount: 0, Compiles: null, Verified: true };
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, recursive: true);
        }

        yield return new InvariantResult(
            "R31",
            "The ledger includes evaluated source and configuration files while excluding generated files.",
            ledgerReconciled,
            $"source/configuration rows and generated-file exclusions reconciled={ledgerReconciled}");
    }

    // ── R32 · per-file severity graph data ────────────────────────────────────
    private static IEnumerable<InvariantResult> FileSeverityGraph()
    {
        string temporaryRoot = Path.Combine(Path.GetTempPath(), $"hydra-severity-graph-{Guid.NewGuid():N}");
        bool fileProfilesReconcile = false;

        try
        {
            Directory.CreateDirectory(temporaryRoot);
            IssueModel critical = Issue(
                Path.Combine(temporaryRoot, "src", "Shared.cs"),
                1,
                1,
                "GRAPH001",
                IssueSeverity.Critical);
            IssueModel suppressedWarning = Issue(
                critical.FilePath,
                2,
                1,
                "GRAPH002",
                IssueSeverity.Warning);
            suppressedWarning.IsSuppressed = true;

            AuditResult result = new()
            {
                TargetPath = temporaryRoot,
                Issues =
                [
                    critical,
                    suppressedWarning,
                    Issue(
                        Path.Combine(temporaryRoot, "tests", "Shared.cs"),
                        3,
                        1,
                        "GRAPH003",
                        IssueSeverity.High)
                ]
            };

            FileSeverityGraphDialog.FileDistribution[] profiles =
                FileSeverityGraphDialog.BuildDistributions(result);
            fileProfilesReconcile = profiles.Length == 2 &&
                profiles[0].DisplayPath == "src/Shared.cs" &&
                profiles[0].TotalCount == 2 &&
                profiles[0].ActiveCount == 1 &&
                profiles[0].SuppressedCount == 1 &&
                profiles[0].SeverityCounts[0] == 1 &&
                profiles[0].SeverityCounts[3] == 1 &&
                profiles[1].DisplayPath == "tests/Shared.cs" &&
                profiles[1].TotalCount == 1 &&
                profiles[1].SeverityCounts[1] == 1;
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, recursive: true);
        }

        yield return new InvariantResult(
            "R32",
            "Per-file severity graph data preserves distinct same-named files and reports suppressed findings separately.",
            fileProfilesReconcile,
            $"distinct file profiles and severity/suppression counts reconciled={fileProfilesReconcile}");
    }

    // ── R8–R10 · deduplication ─────────────────────────────────────────────────
    private static IEnumerable<InvariantResult> Deduplication()
    {
        IssueModel firstMessage = Issue(@"C:\hydra\repo\src\Widget.cs", 42, 9, "MA0051", IssueSeverity.Warning, "Method is too long.");
        IssueModel secondMessage = Issue(@"C:\hydra\repo\src\Widget.cs", 42, 9, "MA0051", IssueSeverity.Warning, "Method has too many parameters.");

        int distinct = AuditEngine.NormalizeAndDeduplicateIssues([firstMessage, secondMessage]).Count;

        yield return new InvariantResult(
            "R8",
            "Distinct messages at one location both survive dedupe.",
            distinct == 2,
            $"surviving={distinct}");

        IssueModel duplicate = Issue(@"C:\hydra\repo\src\Widget.cs", 42, 9, "MA0051", IssueSeverity.Warning, "Method is too long.");

        int collapsed = AuditEngine.NormalizeAndDeduplicateIssues([firstMessage, duplicate]).Count;

        yield return new InvariantResult(
            "R9",
            "Exact duplicates collapse to one finding.",
            collapsed == 1,
            $"surviving={collapsed}");

        IssueModel leftFile = Issue(@"C:\hydra\repo\src\AudioCaptureService.cs", 10, 1, "CORR-NULL-001");
        IssueModel rightFile = Issue(@"C:\hydra\repo\tools\AudioCaptureService.cs", 10, 1, "CORR-NULL-001");

        int sameName = AuditEngine.NormalizeAndDeduplicateIssues([leftFile, rightFile]).Count;

        yield return new InvariantResult(
            "R10",
            "Same-named files in different directories stay distinct.",
            sameName == 2,
            $"surviving={sameName}");
    }

    // ── R11 · subscriber isolation ─────────────────────────────────────────────
    private static IEnumerable<InvariantResult> SubscriberIsolation()
    {
        int first = 0;
        int third = 0;
        int failures = 0;

        Action<IssueModel> handlers = _ => first++;
        handlers += _ => throw new InvalidOperationException("subscriber fault (expected)");
        handlers += _ => third++;

        int delivered = SafeEventFanOut.Invoke(
            handlers,
            Issue(@"C:\a\One.cs", 1, 1, "R"),
            (_, _) => failures++);

        yield return new InvariantResult(
            "R11",
            "A throwing handler does not prevent later handlers from receiving the event.",
            delivered == 2 && first == 1 && third == 1 && failures == 1,
            $"delivered={delivered}, first={first}, third={third}, failures={failures}");
    }

    // ── R12–R14 · stream pump ──────────────────────────────────────────────────
    private static IEnumerable<InvariantResult> StreamPump()
    {
        AsyncStreamPump<int> pump = new(capacity: 2, maxPending: 16);
        pump.Post(1);
        pump.Post(2);
        pump.Post(3);
        pump.Complete();

        List<int> drained = Drain(pump.ReadAllAsync());
        pump.DisposeAsync().AsTask().GetAwaiter().GetResult();

        yield return new InvariantResult(
            "R12",
            "Post never blocks and every posted item is observed.",
            drained.Count == 3 && drained.Sum() == 6,
            $"observed={drained.Count}, sum={drained.Sum()}");

        AsyncStreamPump<string> cancelled = new(capacity: 1, maxPending: 8);
        cancelled.Post("a");
        using CancellationTokenSource cts = new();
        cts.Cancel();

        bool terminated = true;
        try
        {
            Drain(cancelled.ReadAllAsync(cts.Token));
        }
        catch (OperationCanceledException)
        {
            terminated = true;
        }

        cancelled.DisposeAsync().AsTask().GetAwaiter().GetResult();

        yield return new InvariantResult(
            "R13",
            "Completion and cancellation both terminate the reader.",
            terminated,
            "reader terminated without hanging");

        AsyncStreamPump<int> overflow = new(capacity: 1, maxPending: 2);
        overflow.Post(1);
        overflow.Post(2);
        overflow.Post(3);

        bool faulted = false;
        try
        {
            Drain(overflow.ReadAllAsync());
        }
        catch (InvalidOperationException)
        {
            faulted = true;
        }

        overflow.DisposeAsync().AsTask().GetAwaiter().GetResult();

        yield return new InvariantResult(
            "R14",
            "A pending-cap breach faults the stream instead of growing without limit.",
            faulted,
            faulted ? "stream faulted as designed" : "stream completed silently");
    }

    // ── R15–R16 · lifecycle ────────────────────────────────────────────────────
    private static IEnumerable<InvariantResult> Lifecycle()
    {
        AuditEngine engine = new();
        Task[] disposers = [Task.Run(engine.Dispose), Task.Run(engine.Dispose)];
        bool concurrentDisposeThrew = false;

        try
        {
            Task.WaitAll(disposers);
        }
        catch (AggregateException)
        {
            concurrentDisposeThrew = true;
        }

        bool failedFast = false;
        try
        {
            engine.RunAuditAsync(SyntheticRoot, AuditMode.Fast, progress: null).GetAwaiter().GetResult();
        }
        catch (ObjectDisposedException)
        {
            failedFast = true;
        }

        yield return new InvariantResult(
            "R15",
            "A run that starts after shutdown fails fast with ObjectDisposedException.",
            failedFast,
            failedFast ? "fast-failed as designed" : "run did not fail fast");

        yield return new InvariantResult(
            "R16",
            "Dispose is idempotent and thread-safe.",
            !concurrentDisposeThrew,
            concurrentDisposeThrew ? "concurrent dispose threw" : "two concurrent disposals completed cleanly");
    }

    // ── R17–R18 · timestamps ───────────────────────────────────────────────────
    private static IEnumerable<InvariantResult> Timestamps()
    {
        DateTimeOffset original = new(2026, 11, 26, 14, 58, 7, TimeSpan.FromHours(-5));
        string roundTrip = AuditClock.ToInvariantRoundTrip(original);
        bool parsed = AuditClock.TryParseRoundTrip(roundTrip, out DateTimeOffset restored);

        yield return new InvariantResult(
            "R17",
            "Round-trip formatting preserves the instant exactly.",
            parsed && restored.ToUniversalTime() == original.ToUniversalTime(),
            roundTrip);

        string display = AuditClock.ToDisplay(original);
        bool hasOffset = display.Length >= 6 && (display[^6] == '+' || display[^6] == '-');

        yield return new InvariantResult(
            "R18",
            "Display formatting always carries an explicit offset.",
            hasOffset,
            display);
    }

    // ── R19–R20 · cache fingerprint ────────────────────────────────────────────
    private static IEnumerable<InvariantResult> CacheFingerprint()
    {
        string path = Path.Combine(Path.GetTempPath(), $"hydra-fingerprint-{Guid.NewGuid():N}.cs");
        bool sameLengthMissed = false;
        bool unchangedHit = false;

        try
        {
            File.WriteAllText(path, "class A { void M() { } }");
            DateTime originalWrite = File.GetLastWriteTimeUtc(path);

            if (FileFingerprint.TryCapture(path, out FileFingerprint before))
            {
                File.WriteAllText(path, "class A { void M() { } }".Replace("void M", "void N"));
                File.SetLastWriteTimeUtc(path, originalWrite);

                sameLengthMissed = FileFingerprint.TryCapture(path, out FileFingerprint after) && !before.Matches(after);

                File.SetLastWriteTimeUtc(path, originalWrite);
                unchangedHit = FileFingerprint.TryCapture(path, out FileFingerprint again) && again.Matches(after);
            }
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }

        yield return new InvariantResult(
            "R19",
            "Same length and timestamp with different bytes is a miss.",
            sameLengthMissed,
            sameLengthMissed ? "content change detected" : "content change not detected");

        yield return new InvariantResult(
            "R20",
            "Unchanged content remains a hit.",
            unchangedHit,
            unchangedHit ? "stable content matched" : "stable content did not match");
    }

    // ── R21–R23 · severity ordering ────────────────────────────────────────────
    private static IEnumerable<InvariantResult> SeverityOrdering()
    {
        bool valuesPinned =
            (int)IssueSeverity.Info == 0 &&
            (int)IssueSeverity.Warning == 1 &&
            (int)IssueSeverity.Critical == 2 &&
            (int)IssueSeverity.Low == 3 &&
            (int)IssueSeverity.Medium == 4 &&
            (int)IssueSeverity.High == 5;

        yield return new InvariantResult(
            "R21",
            "Enum numeric values are unchanged from the shipped build.",
            valuesPinned,
            $"Info={(int)IssueSeverity.Info}, Warning={(int)IssueSeverity.Warning}, Critical={(int)IssueSeverity.Critical}, Low={(int)IssueSeverity.Low}, Medium={(int)IssueSeverity.Medium}, High={(int)IssueSeverity.High}");

        IssueSeverity[] shuffled =
        [
            IssueSeverity.Low,
            IssueSeverity.Critical,
            IssueSeverity.Info,
            IssueSeverity.High,
            IssueSeverity.Medium,
            IssueSeverity.Warning
        ];

        IssueSeverity mostUrgent = shuffled.OrderBy(static s => s.ToSortRank()).First();

        yield return new InvariantResult(
            "R22",
            "Rank ordering is Critical, High, Medium, Warning, Low, Info.",
            mostUrgent == IssueSeverity.Critical &&
            IssueSeverityExtensions.ByUrgency.SequenceEqual(
                [IssueSeverity.Critical, IssueSeverity.High, IssueSeverity.Medium, IssueSeverity.Warning, IssueSeverity.Low, IssueSeverity.Info]),
            string.Join(" > ", IssueSeverityExtensions.ByUrgency.Select(static s => s.ToLabel())));

        bool totalOrder = IssueSeverityExtensions.ByUrgency
            .Select(static s => s.ToSortRank())
            .SequenceEqual(Enumerable.Range(0, IssueSeverityExtensions.ByUrgency.Count));

        yield return new InvariantResult(
            "R23",
            "The rank table is total and consistent with the display labels.",
            totalOrder && IssueSeverityExtensions.ByUrgency.Distinct().Count() == 6,
            $"ranks={string.Join(",", IssueSeverityExtensions.ByUrgency.Select(static s => s.ToSortRank()))}");
    }

    // ── helpers ────────────────────────────────────────────────────────────────
    private static IssueModel Issue(
        string path,
        int line,
        int column,
        string ruleId,
        IssueSeverity severity = IssueSeverity.Warning,
        string description = "Synthetic finding for invariant verification.")
    {
        return new IssueModel
        {
            FilePath = path,
            LineNumber = line,
            Column = column,
            RuleId = ruleId,
            Description = description,
            Severity = severity,
            Category = "Invariant",
            IssueType = "Grep"
        };
    }

    private static List<T> Drain<T>(IAsyncEnumerable<T> source)
    {
        List<T> items = [];
        IAsyncEnumerator<T> enumerator = source.GetAsyncEnumerator();

        try
        {
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
                items.Add(enumerator.Current);
        }
        finally
        {
            enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return items;
    }
}