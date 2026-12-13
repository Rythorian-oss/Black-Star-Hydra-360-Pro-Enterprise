namespace BlackStarHydra360.Mode;

/// <summary>
/// Execution depth and capability profile for an audit run.
/// </summary>
public enum AuditMode
{
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Fast.</summary>
    Fast,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Secrets.</summary>
    Secrets,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Security.</summary>
    Security,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Full.</summary>
    Full,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Remediation.</summary>
    Remediation,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Deep.</summary>
    Deep
}

/// <summary>
/// Pipeline lifecycle stage reported during audit and repair execution.
/// </summary>
public enum AuditPhase
{
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Scout.</summary>
    Scout,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value SemanticAnalysis.</summary>
    SemanticAnalysis,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Remediation.</summary>
    Remediation,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Refactor.</summary>
    Refactor,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Complete.</summary>
    Complete
}

/// <summary>
/// Allocation-free metadata and capability helpers for <see cref="AuditMode"/> and <see cref="AuditPhase"/>.
/// </summary>
public static class AuditModeExtensions
{
    /// <summary>
    /// Returns a human-readable summary of the specified <paramref name="mode"/> without boxing or reflection.
    /// </summary>
    public static string Description(this AuditMode mode) => mode switch
    {
        AuditMode.Fast => "Fast — Grep-only quick scan for patterns",
        AuditMode.Secrets => "Secrets — Grep + Roslyn focused on hardcoded credentials",
        AuditMode.Security => "Security — All security and vulnerability checks",
        AuditMode.Full => "Full — Complete audit: security, quality, memory leaks, and best practices",
        AuditMode.Remediation => "Remediation — Full audit + automatic repair with rollback",
        AuditMode.Deep => "Deep — Exhaustive multi-pass semantic, cross-file, and adversarial audit",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown AuditMode value.")
    };

    /// <summary>
    /// Returns the canonical non-boxing name of <paramref name="mode"/>.
    /// </summary>
    public static string ToCanonicalName(this AuditMode mode) => mode switch
    {
        AuditMode.Fast => nameof(AuditMode.Fast),
        AuditMode.Secrets => nameof(AuditMode.Secrets),
        AuditMode.Security => nameof(AuditMode.Security),
        AuditMode.Full => nameof(AuditMode.Full),
        AuditMode.Remediation => nameof(AuditMode.Remediation),
        AuditMode.Deep => nameof(AuditMode.Deep),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown AuditMode value.")
    };

    /// <summary>
    /// Returns a human-readable label for the current pipeline <paramref name="phase"/> without boxing.
    /// </summary>
    public static string Description(this AuditPhase phase) => phase switch
    {
        AuditPhase.Scout => "Scout — Discovering files and scanning fast patterns",
        AuditPhase.SemanticAnalysis => "Semantic Analysis — Evaluating Roslyn syntax and symbol trees",
        AuditPhase.Remediation => "Remediation — Applying safe automated repairs and backups",
        AuditPhase.Refactor => "Refactor — Harmonizing project structure and code style",
        AuditPhase.Complete => "Complete — Pipeline finished",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), phase, "Unknown AuditPhase value.")
    };

    /// <summary>
    /// Indicates whether <paramref name="mode"/> invokes Roslyn semantic/AST analyzers.
    /// </summary>
    public static bool RequiresSemanticAnalysis(this AuditMode mode) => mode switch
    {
        AuditMode.Fast => false,
        AuditMode.Secrets or AuditMode.Security or AuditMode.Full or AuditMode.Remediation or AuditMode.Deep => true,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown AuditMode value.")
    };

    /// <summary>
    /// Indicates whether <paramref name="mode"/> permits mutating disk files via automated remediation.
    /// </summary>
    public static bool AllowsFileMutation(this AuditMode mode) => mode is AuditMode.Remediation;

    /// <summary>
    /// Indicates whether <paramref name="phase"/> represents a completed pipeline run.
    /// </summary>
    public static bool IsTerminal(this AuditPhase phase) => phase is AuditPhase.Complete;
}