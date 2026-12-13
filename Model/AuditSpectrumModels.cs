using System.Globalization;
using System.Text;
using System;

namespace BlackStarHydra360.Model;

/// <summary>
/// Eight-dimension classification taxonomy for BlackStar Hydra 360 audit findings.
/// </summary>
public enum AuditDimension
{
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Security.</summary>
    Security,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value CorrectnessAndLogic.</summary>
    CorrectnessAndLogic,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value PerformanceAndScalability.</summary>
    PerformanceAndScalability,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value MaintainabilityAndCodeHealth.</summary>
    MaintainabilityAndCodeHealth,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value ArchitectureAndDesign.</summary>
    ArchitectureAndDesign,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value TestingAndVerification.</summary>
    TestingAndVerification,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value OperabilityAndObservability.</summary>
    OperabilityAndObservability,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value DocumentationAndKnowledge.</summary>
    DocumentationAndKnowledge
}

/// <summary>
/// Target boundary evaluated by an audit session.
/// </summary>
public enum AuditScopeType
{
    /// <summary><!-- scaffold -->Scaffold documentation for enum value FullRepository.</summary>
    FullRepository,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value ModuleDirectory.</summary>
    ModuleDirectory,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value SingleFile.</summary>
    SingleFile,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value GitDiff.</summary>
    GitDiff
}

/// <summary>
/// Aggregate risk classification for the target codebase or change set.
/// </summary>
public enum RiskTier
{
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Low.</summary>
    Low,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Medium.</summary>
    Medium,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value High.</summary>
    High
}

/// <summary>
/// Outcome state of a deterministic build, security, or adversarial verification gate.
/// </summary>
public enum GateExecutionStatus
{
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Pass.</summary>
    Pass,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Fail.</summary>
    Fail,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Uncertain.</summary>
    Uncertain,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Blocked.</summary>
    Blocked
}

/// <summary>
/// Final release-readiness verdict emitted at the end of an audit pipeline run.
/// </summary>
public enum AuditVerdict
{
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Pass.</summary>
    Pass,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value PassWithNotes.</summary>
    PassWithNotes,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value RequestChanges.</summary>
    RequestChanges,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Blocked.</summary>
    Blocked
}

/// <summary>
/// Allocation-free display helpers for <see cref="BlackStarHydra360.Model"/> enums.
/// </summary>
public static class AuditModelEnumExtensions
{
    /// <summary><!-- scaffold -->Scaffold documentation for method ToCanonicalName.</summary>
    /// <param name="dimension"><!-- scaffold -->Scaffold documentation for AuditDimension parameter dimension.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string ToCanonicalName(this AuditDimension dimension) => dimension switch
    {
        AuditDimension.Security => nameof(AuditDimension.Security),
        AuditDimension.CorrectnessAndLogic => nameof(AuditDimension.CorrectnessAndLogic),
        AuditDimension.PerformanceAndScalability => nameof(AuditDimension.PerformanceAndScalability),
        AuditDimension.MaintainabilityAndCodeHealth => nameof(AuditDimension.MaintainabilityAndCodeHealth),
        AuditDimension.ArchitectureAndDesign => nameof(AuditDimension.ArchitectureAndDesign),
        AuditDimension.TestingAndVerification => nameof(AuditDimension.TestingAndVerification),
        AuditDimension.OperabilityAndObservability => nameof(AuditDimension.OperabilityAndObservability),
        AuditDimension.DocumentationAndKnowledge => nameof(AuditDimension.DocumentationAndKnowledge),
        _ => throw new ArgumentOutOfRangeException(nameof(dimension), dimension, "Unknown AuditDimension value.")
    };

    /// <summary><!-- scaffold -->Scaffold documentation for method ToCanonicalName.</summary>
    /// <param name="status"><!-- scaffold -->Scaffold documentation for GateExecutionStatus parameter status.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string ToCanonicalName(this GateExecutionStatus status) => status switch
    {
        GateExecutionStatus.Pass => nameof(GateExecutionStatus.Pass),
        GateExecutionStatus.Fail => nameof(GateExecutionStatus.Fail),
        GateExecutionStatus.Uncertain => nameof(GateExecutionStatus.Uncertain),
        GateExecutionStatus.Blocked => nameof(GateExecutionStatus.Blocked),
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown GateExecutionStatus value.")
    };
}

/// <summary>
/// Contextual metadata describing the target project's language, framework, and trust boundaries.
/// </summary>
public sealed class AuditContextProfile
{
    /// <summary><!-- scaffold -->Scaffold documentation for property Scope.</summary>
    public AuditScopeType Scope { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property PrimaryLanguage.</summary>
    public string PrimaryLanguage { get; init; } = "C#";
    /// <summary><!-- scaffold -->Scaffold documentation for property Framework.</summary>
    public string Framework { get; init; } = ".NET";
    /// <summary><!-- scaffold -->Scaffold documentation for property RiskTier.</summary>
    public RiskTier RiskTier { get; set; } = RiskTier.Medium;
    /// <summary><!-- scaffold -->Scaffold documentation for property RiskSignals.</summary>
    public List<string> RiskSignals { get; } = [];
    /// <summary><!-- scaffold -->Scaffold documentation for property TrustBoundaries.</summary>
    public List<string> TrustBoundaries { get; } = [];
}

/// <summary>
/// Execution record for an external deterministic verification gate (e.g., <c>dotnet build</c>, analyzers).
/// </summary>
public sealed class DeterministicGateResult
{
    /// <summary><!-- scaffold -->Scaffold documentation for property GateName.</summary>
    public string GateName { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property ToolCommand.</summary>
    public string ToolCommand { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Status.</summary>
    public GateExecutionStatus Status { get; set; } = GateExecutionStatus.Uncertain;
    /// <summary><!-- scaffold -->Scaffold documentation for property ExitCode.</summary>
    public int ExitCode { get; set; } = -1;
    /// <summary><!-- scaffold -->Scaffold documentation for property ArtifactOutput.</summary>
    public string ArtifactOutput { get; set; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Duration.</summary>
    public TimeSpan Duration { get; set; }
    /// <summary><!-- scaffold -->Scaffold documentation for property IsGroundTruthBlocking.</summary>
    public bool IsGroundTruthBlocking { get; init; } = true;
}

/// <summary>
/// Phase 4 adversarial verification and multi-perspective rebuttal metadata for a finding.
/// </summary>
public sealed class AdversarialValidationRecord
{
    private int _confidenceScore = 75;

    /// <summary><!-- scaffold -->Scaffold documentation for property Reproduced.</summary>
    public bool Reproduced { get; set; }
    /// <summary><!-- scaffold -->Scaffold documentation for property FixVerified.</summary>
    public bool FixVerified { get; set; }
    /// <summary><!-- scaffold -->Scaffold documentation for property IsTautologicalTest.</summary>
    public bool IsTautologicalTest { get; set; }
    /// <summary><!-- scaffold -->Scaffold documentation for property ScopeClean.</summary>
    public bool ScopeClean { get; set; } = true;
    /// <summary><!-- scaffold -->Scaffold documentation for property RebuttalNotes.</summary>
    public string RebuttalNotes { get; set; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property VerificationSteps.</summary>
    public string VerificationSteps { get; set; } = string.Empty;

    /// <summary><!-- scaffold -->Scaffold documentation for property ConfidenceScore.</summary>
    public int ConfidenceScore
    {
        get => _confidenceScore;
        set => _confidenceScore = Math.Clamp(value, 0, 100);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property VerificationStatus.</summary>
    public GateExecutionStatus VerificationStatus { get; set; } = GateExecutionStatus.Pass;
}

/// <summary>
/// Verified, structured audit finding enriched with dimension taxonomy, impact analysis, and confidence score.
/// </summary>
public sealed class StructuredAuditFinding
{
    private int _confidence = 75;

    /// <summary><!-- scaffold -->Scaffold documentation for property BaseIssue.</summary>
    public required IssueModel BaseIssue { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property Dimension.</summary>
    public AuditDimension Dimension { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property SeverityLabel.</summary>
    public string SeverityLabel { get; init; } = "MEDIUM";
    /// <summary><!-- scaffold -->Scaffold documentation for property Title.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary><!-- scaffold -->Scaffold documentation for property Location.</summary>
    public string Location => string.Create(
        CultureInfo.InvariantCulture,
        $"{BaseIssue.FilePath}:{BaseIssue.LineNumber}");

    /// <summary><!-- scaffold -->Scaffold documentation for property Evidence.</summary>
    public string Evidence { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Impact.</summary>
    public string Impact { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Fix.</summary>
    public string Fix { get; init; } = string.Empty;
    /// <summary><!-- scaffold -->Scaffold documentation for property Verification.</summary>
    public string Verification { get; set; } = string.Empty;

    /// <summary><!-- scaffold -->Scaffold documentation for property Confidence.</summary>
    public int Confidence
    {
        get => _confidence;
        set => _confidence = Math.Clamp(value, 0, 100);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property IsDeterministicToolFinding.</summary>
    public bool IsDeterministicToolFinding { get; init; }
    /// <summary><!-- scaffold -->Scaffold documentation for property Validation.</summary>
    public AdversarialValidationRecord Validation { get; init; } = new();

    /// <summary>
    /// Formats the structured finding into a deterministic, locale-invariant Markdown block
    /// using a pre-sized <see cref="StringBuilder"/> to avoid intermediate heap reallocations.
    /// </summary>
    public string ToFormattedBlock()
    {
        int estimatedCapacity =
            128 +
            SeverityLabel.Length +
            Title.Length +
            BaseIssue.FilePath.Length +
            Evidence.Length +
            Impact.Length +
            Fix.Length +
            Verification.Length;

        StringBuilder sb = new(estimatedCapacity);
        AppendFormattedBlock(sb);
        return sb.ToString();
    }

    /// <summary>
    /// Appends the locale-invariant Markdown block to an existing <see cref="StringBuilder"/>.
    /// </summary>
    public void AppendFormattedBlock(StringBuilder sb)
    {
        ArgumentNullException.ThrowIfNull(sb);

        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"- [{SeverityLabel}] [{Dimension.ToCanonicalName()}] {Title}");
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"  Location: {BaseIssue.FilePath}:{BaseIssue.LineNumber}");
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"  Evidence: {Evidence}");
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"  Impact: {Impact}");
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"  Fix: {Fix}");
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"  Verification: {Verification}");
        sb.AppendLine(
            CultureInfo.InvariantCulture,
            $"  Confidence: {Confidence}/100 ({Validation.VerificationStatus.ToCanonicalName()})");
    }

    /// <summary>
    /// Streams the locale-invariant Markdown block directly to a <see cref="TextWriter"/>
    /// without allocating an intermediate formatted string on the heap.
    /// </summary>
    public void WriteFormattedBlock(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        writer.Write("- [");
        writer.Write(SeverityLabel);
        writer.Write("] [");
        writer.Write(Dimension.ToCanonicalName());
        writer.Write("] ");
        writer.WriteLine(Title);

        writer.Write("  Location: ");
        writer.Write(BaseIssue.FilePath);
        writer.Write(':');
        writer.WriteLine(BaseIssue.LineNumber.ToString(CultureInfo.InvariantCulture));

        writer.Write("  Evidence: ");
        writer.WriteLine(Evidence);

        writer.Write("  Impact: ");
        writer.WriteLine(Impact);

        writer.Write("  Fix: ");
        writer.WriteLine(Fix);

        writer.Write("  Verification: ");
        writer.WriteLine(Verification);

        writer.Write("  Confidence: ");
        writer.Write(Confidence.ToString(CultureInfo.InvariantCulture));
        writer.Write("/100 (");
        writer.Write(Validation.VerificationStatus.ToCanonicalName());
        writer.WriteLine(')');
    }
}