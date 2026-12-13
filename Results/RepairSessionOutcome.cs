using System;

namespace BlackStarHydra360.Results;

/// <summary>
/// Captures finding-level repair outcomes and file-level coverage for one repair session.
/// </summary>
public sealed record RepairSessionOutcome(
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    string ModeLabel,
    string? AuditTargetPath,
    string? BuildVerificationSummary,
    int EvaluatedFindingCount,
    int AppliedCorrectionCount,
    int VerifiedCorrectionCount,
    int StillPresentCorrectionCount,
    int VerificationUnavailableCorrectionCount,
    int RolledBackCorrectionCount,
    int MarkedFixableFindingCount,
    int AppliedMarkedFixableFindingCount,
    int VerifiedMarkedFixableFindingCount,
    int UnresolvedMarkedFixableFindingCount,
    int MarkedFixableFileCount,
    int CorrectionCandidateFileCount,
    int FilesWithVerifiedCorrections,
    int ModifiedFileCount,
    int RolledBackFileCount,
    int RepairActionCount,
    int UnrepairedItemCount)
{
    /// <summary><!-- scaffold -->Scaffold documentation for field CorrectionAccuracyTargetPercent.</summary>
    public const double CorrectionAccuracyTargetPercent = 90.0;
    /// <summary><!-- scaffold -->Scaffold documentation for field FindingsDisclaimer.</summary>
    public const string FindingsDisclaimer = "Findings are diagnostics and heuristics—not a guarantee of a defect, a safe automatic fix, or a successful build.";

    /// <summary><!-- scaffold -->Scaffold documentation for property Duration.</summary>
    public TimeSpan Duration => CompletedAtUtc - StartedAtUtc;

    /// <summary><!-- scaffold -->Scaffold documentation for property UnaccountedMarkedFixableFindingCount.</summary>
    public int UnaccountedMarkedFixableFindingCount => Math.Max(
        0,
        MarkedFixableFindingCount - VerifiedMarkedFixableFindingCount - UnresolvedMarkedFixableFindingCount);

    /// <summary><!-- scaffold -->Scaffold documentation for property ActualCorrectionAccuracyRatePercent.</summary>
    public double? ActualCorrectionAccuracyRatePercent => CalculatePercent(
        VerifiedCorrectionCount,
        AppliedCorrectionCount);

    /// <summary><!-- scaffold -->Scaffold documentation for property ActualFileCorrectionRatePercent.</summary>
    public double? ActualFileCorrectionRatePercent => CalculatePercent(
        FilesWithVerifiedCorrections,
        CorrectionCandidateFileCount);

    /// <summary><!-- scaffold -->Scaffold documentation for property FixedFileCoveragePercent.</summary>
    public double? FixedFileCoveragePercent => ActualFileCorrectionRatePercent;

    /// <summary><!-- scaffold -->Scaffold documentation for property Meets90PercentFileCorrectionTarget.</summary>
    public bool? Meets90PercentFileCorrectionTarget => ActualFileCorrectionRatePercent is double rate
        ? rate >= CorrectionAccuracyTargetPercent
        : null;

    private static double? CalculatePercent(int numerator, int denominator) =>
        denominator == 0 ? null : numerator * 100.0 / denominator;
}