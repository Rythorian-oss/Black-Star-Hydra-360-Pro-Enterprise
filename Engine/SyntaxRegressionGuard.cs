using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.Globalization;

namespace BlackStarHydra360.Engine;

/// <summary><!-- scaffold -->Scaffold documentation for class SyntaxRegressionGuard.</summary>
internal static class SyntaxRegressionGuard
{
    /// <summary><!-- scaffold -->Scaffold documentation for method HasNoNewErrors.</summary>
    /// <param name="beforeCode"><!-- scaffold -->Scaffold documentation for string parameter beforeCode.</param>
    /// <param name="afterCode"><!-- scaffold -->Scaffold documentation for string parameter afterCode.</param>
    /// <param name="rejectionReason"><!-- scaffold -->Scaffold documentation for string parameter rejectionReason.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public static bool HasNoNewErrors(string beforeCode, string afterCode, out string rejectionReason)
    {
        ArgumentNullException.ThrowIfNull(beforeCode);
        ArgumentNullException.ThrowIfNull(afterCode);

        Dictionary<SyntaxDiagnosticKey, int> beforeErrors = GetErrorCounts(beforeCode);
        Dictionary<SyntaxDiagnosticKey, int> afterErrors = GetErrorCounts(afterCode);
        List<string> introducedErrors = [];

        foreach (KeyValuePair<SyntaxDiagnosticKey, int> pair in afterErrors)
        {
            int introducedCount = pair.Value - beforeErrors.GetValueOrDefault(pair.Key);
            for (int i = 0; i < introducedCount; i++)
                introducedErrors.Add($"{pair.Key.Id}: {pair.Key.Message}");
        }

        if (introducedErrors.Count == 0)
        {
            rejectionReason = string.Empty;
            return true;
        }

        rejectionReason = string.Create(
            CultureInfo.InvariantCulture,
            $"Transform introduced {introducedErrors.Count} C# syntax error(s): {string.Join("; ", introducedErrors)}");
        return false;
    }

    private static Dictionary<SyntaxDiagnosticKey, int> GetErrorCounts(string sourceCode) =>
        CSharpSyntaxTree.ParseText(
                sourceCode,
                new CSharpParseOptions(LanguageVersion.Preview))
            .GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .GroupBy(static diagnostic => new SyntaxDiagnosticKey(
                diagnostic.Id,
                diagnostic.GetMessage(CultureInfo.InvariantCulture)))
            .ToDictionary(static group => group.Key, static group => group.Count());

    private readonly record struct SyntaxDiagnosticKey(string Id, string Message);
}
