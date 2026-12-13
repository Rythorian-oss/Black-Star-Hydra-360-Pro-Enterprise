#nullable enable

using BlackStarHydra360.Core.Diagnostics;
using BlackStarHydra360.Model;
using System.Globalization;
using System;
using System.Linq;

namespace BlackStarHydra360.Engine;

/// <summary>Why a verdict was reached. Logged and written into the report so a verdict is auditable.</summary>
public enum VerdictCause
{
    /// <summary><!-- scaffold -->Scaffold documentation for enum value Clean.</summary>
    Clean,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value FindingsPresent.</summary>
    FindingsPresent,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value HighSeverityFinding.</summary>
    HighSeverityFinding,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value CriticalFinding.</summary>
    CriticalFinding,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value BlockingGateFailed.</summary>
    BlockingGateFailed,
    /// <summary><!-- scaffold -->Scaffold documentation for enum value GateUndecided.</summary>
    GateUndecided
}

/// <summary>
/// A verdict together with the rule that produced it.
/// </summary>
public sealed record VerdictDecision(AuditVerdict Verdict, VerdictCause Cause, string Explanation)
{
    /// <summary>Gets a value indicating whether this decision forbids release.</summary>
    public bool IsReleaseBlocking => Verdict == AuditVerdict.Blocked;

    /// <inheritdoc />
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"{Verdict} ({Cause}): {Explanation}");
}

/// <summary>
/// Ordered, fail-closed verdict rules.
/// </summary>
/// <remarks>
/// <para>Two defects are removed here. First, <c>DeterministicGateResult.Status</c> defaults to
/// <see cref="GateExecutionStatus.Uncertain"/>, which is exactly the state of a gate that timed
/// out, was skipped or produced no output; the previous rules only blocked on Fail or Blocked, so
/// an unevaluated build gate could not stop a release. Second, severity was decided by comparing
/// the display string <c>SeverityLabel</c> to "CRITICAL" — a second value that can disagree with
/// <c>BaseIssue.Severity</c>. Severity is now read from the model enum only.</para>
/// <para>Rules are evaluated in order and the first match wins, so the reason attached to a
/// verdict is always the strongest applicable one.</para>
/// </remarks>
public static class VerdictPolicy
{
    /// <summary>Evaluates gates and verified findings into a single decision.</summary>
    public static VerdictDecision Evaluate(
        IReadOnlyList<DeterministicGateResult> gates,
        IReadOnlyList<StructuredAuditFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(gates);
        ArgumentNullException.ThrowIfNull(findings);

        // Rule 1 — fail closed on an undecided ground-truth gate.
        DeterministicGateResult? undecided = gates.FirstOrDefault(static g =>
            g.IsGroundTruthBlocking && g.Status == GateExecutionStatus.Uncertain);

        if (undecided is not null)
        {
            return new VerdictDecision(
                AuditVerdict.Blocked,
                VerdictCause.GateUndecided,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Ground-truth gate '{undecided.GateName}' did not reach a decision; a pass cannot be asserted."));
        }

        // Rule 2 — a failed or blocked ground-truth gate.
        DeterministicGateResult? failed = gates.FirstOrDefault(static g =>
            g.IsGroundTruthBlocking &&
            (g.Status == GateExecutionStatus.Fail || g.Status == GateExecutionStatus.Blocked));

        if (failed is not null)
        {
            return new VerdictDecision(
                AuditVerdict.Blocked,
                VerdictCause.BlockingGateFailed,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Ground-truth gate '{failed.GateName}' reported {failed.Status} (exit code {failed.ExitCode})."));
        }

        // Rule 3 onward — severity from the model enum, never from a display string.
        SeverityTally tally = SeverityTally.From(
            findings
                .Where(static finding => !finding.BaseIssue.IsSuppressed)
                .Select(static finding => finding.BaseIssue.Severity));

        if (tally.Critical > 0)
        {
            return new VerdictDecision(
                AuditVerdict.Blocked,
                VerdictCause.CriticalFinding,
                string.Create(CultureInfo.InvariantCulture, $"{tally.Critical} critical finding(s) survived adversarial verification."));
        }

        if (tally.High > 0)
        {
            return new VerdictDecision(
                AuditVerdict.RequestChanges,
                VerdictCause.HighSeverityFinding,
                string.Create(CultureInfo.InvariantCulture, $"{tally.High} high-severity finding(s) survived adversarial verification."));
        }

        if (tally.Total > 0)
        {
            return new VerdictDecision(
                AuditVerdict.PassWithNotes,
                VerdictCause.FindingsPresent,
                string.Create(CultureInfo.InvariantCulture, $"{tally.Total} non-blocking finding(s): {tally.ToSummaryFragment()}."));
        }

        return new VerdictDecision(
            AuditVerdict.Pass,
            VerdictCause.Clean,
            "Every ground-truth gate reached a decision, none failed, and no finding survived verification.");
    }

    /// <summary>
    /// Returns the advisory gate names that failed without blocking. Reported alongside a verdict
    /// so a non-blocking failure is visible rather than implied absent.
    /// </summary>
    public static IReadOnlyList<string> AdvisoryGateFailures(IReadOnlyList<DeterministicGateResult> gates)
    {
        ArgumentNullException.ThrowIfNull(gates);

        return gates
            .Where(static g => !g.IsGroundTruthBlocking &&
                               (g.Status == GateExecutionStatus.Fail || g.Status == GateExecutionStatus.Blocked))
            .Select(static g => g.GateName)
            .ToArray();
    }
}