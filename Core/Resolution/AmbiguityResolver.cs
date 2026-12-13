using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Frozen;

namespace BlackStarHydra360.Core.Resolution;

/// <summary>
/// Architectural layer classification inferred from a syntax tree's file path.
/// </summary>
public enum TypeContextHint
{
    /// <summary>No specific architectural layer could be inferred.</summary>
    Unknown,

    /// <summary>Windows Forms, WPF, or UI theme source files (<c>*.Designer.cs</c>, <c>/Forms/</c>, <c>/Controls/</c>, <c>/Theme/</c>).</summary>
    UserInterface,

    /// <summary>Persistence and repository source files (<c>/Data/</c>, <c>/Repositories/</c>).</summary>
    DataAccess,

    /// <summary>Roslyn static analysis and auditor source files (<c>/Auditors/</c>).</summary>
    Roslyn,

    /// <summary>Automated unit or integration test source files (<c>*Tests.cs</c>, <c>*Test.cs</c>, <c>*Specs.cs</c>).</summary>
    Test,

    /// <summary>Application startup entry point (<c>Program.cs</c>).</summary>
    EntryPoint,
}

/// <summary>
/// Represents a disambiguated type symbol and its canonical <c>global::</c>-qualified name.
/// </summary>
/// <param name="FullyQualifiedName">Namespace-qualified type name without the <c>global::</c> prefix.</param>
/// <param name="Namespace">Containing namespace name, or <see cref="string.Empty"/> for the global namespace.</param>
/// <param name="RequiresGlobalPrefix">Indicates whether callers should prepend <c>global::</c> when emitting source fixes.</param>
/// <param name="Confidence">Confidence tier of the disambiguation heuristic.</param>
public sealed record ResolvedType(
    string FullyQualifiedName,
    string Namespace,
    bool RequiresGlobalPrefix,
    ResolutionConfidence Confidence);

/// <summary>
/// Confidence level assigned to a <see cref="ResolvedType"/> result.
/// </summary>
public enum ResolutionConfidence
{
    /// <summary>Unambiguously bound by the semantic model or matched to a single compilation symbol.</summary>
    Certain,

    /// <summary>Resolved uniquely via an active <c>using</c> or <c>global using</c> namespace import.</summary>
    High,

    /// <summary>Resolved uniquely via file-path architectural layer heuristics (<see cref="TypeContextHint"/>).</summary>
    Medium,

    /// <summary>Low-confidence heuristic match.</summary>
    Low
}

/// <summary>
/// Immutable per-tree semantic and import context used by <see cref="AmbiguityResolver"/>.
/// </summary>
public sealed class TypeResolutionContext
{
    /// <summary>Gets the Roslyn compilation containing the target syntax tree.</summary>
    public required Compilation Compilation { get; init; }

    /// <summary>Gets the syntax tree being analyzed.</summary>
    public required SyntaxTree Tree { get; init; }

    /// <summary>Gets the inferred architectural layer hint for <see cref="Tree"/>.</summary>
    public required TypeContextHint Hint { get; init; }

    /// <summary>Gets the set of open namespace imports active in <see cref="Tree"/> (including <c>global using</c> directives).</summary>
    public required IReadOnlySet<string> FileImports { get; init; }

    /// <summary>Gets the cached <see cref="Microsoft.CodeAnalysis.SemanticModel"/> for <see cref="Tree"/>, if available.</summary>
    public SemanticModel? SemanticModel { get; init; }

    /// <summary>
    /// Creates a <see cref="TypeResolutionContext"/> by inspecting open <c>using</c> directives
    /// and classifying the file path of <paramref name="tree"/>.
    /// </summary>
    public static TypeResolutionContext Create(Compilation compilation, SyntaxTree tree) =>
        Create(compilation, tree, semanticModel: null, CancellationToken.None);

    /// <summary>
    /// Creates a <see cref="TypeResolutionContext"/> with an optional pre-fetched <see cref="Microsoft.CodeAnalysis.SemanticModel"/>
    /// and cancellation support.
    /// </summary>
    public static TypeResolutionContext Create(
        Compilation compilation,
        SyntaxTree tree,
        SemanticModel? semanticModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(tree);
        cancellationToken.ThrowIfCancellationRequested();

        string normalizedPath = (tree.FilePath ?? string.Empty).Replace('\\', '/');
        HashSet<string> imports = new(StringComparer.Ordinal);

        CollectOpenNamespaceImports(tree.GetRoot(cancellationToken), globalOnly: false, imports);

        foreach (SyntaxTree otherTree in compilation.SyntaxTrees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReferenceEquals(otherTree, tree))
                continue;

            SyntaxNode otherRoot = otherTree.GetRoot(cancellationToken);
            CollectOpenNamespaceImports(otherRoot, globalOnly: true, imports);
        }

        SemanticModel? resolvedModel = semanticModel ??
            (compilation.ContainsSyntaxTree(tree) ? compilation.GetSemanticModel(tree) : null);

        return new TypeResolutionContext
        {
            Compilation = compilation,
            Tree = tree,
            Hint = ClassifyContext(normalizedPath),
            FileImports = imports,
            SemanticModel = resolvedModel
        };
    }

    private static void CollectOpenNamespaceImports(SyntaxNode root, bool globalOnly, HashSet<string> imports)
    {
        foreach (UsingDirectiveSyntax usingDirective in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            if (usingDirective.Alias is not null ||
                usingDirective.StaticKeyword.IsKind(SyntaxKind.StaticKeyword))
            {
                continue;
            }

            if (globalOnly && !usingDirective.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                continue;

            string? ns = usingDirective.Name?.ToString();
            if (!string.IsNullOrWhiteSpace(ns))
                imports.Add(ns);
        }
    }

    private static TypeContextHint ClassifyContext(string normalizedPath)
    {
        if (string.IsNullOrEmpty(normalizedPath))
            return TypeContextHint.Unknown;

        if (normalizedPath.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) ||
            ContainsDirectorySegment(normalizedPath, "Forms") ||
            ContainsDirectorySegment(normalizedPath, "Controls") ||
            ContainsDirectorySegment(normalizedPath, "Theme"))
        {
            return TypeContextHint.UserInterface;
        }

        if (ContainsDirectorySegment(normalizedPath, "Auditors"))
            return TypeContextHint.Roslyn;

        if (normalizedPath.EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.EndsWith("Test.cs", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.EndsWith("Specs.cs", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.EndsWith("Spec.cs", StringComparison.OrdinalIgnoreCase))
        {
            return TypeContextHint.Test;
        }

        // Accept both ".../Program.cs" and a bare "Program.cs" (in-memory trees).
        if (normalizedPath.EndsWith("/Program.cs", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalizedPath, "Program.cs", StringComparison.OrdinalIgnoreCase))
        {
            return TypeContextHint.EntryPoint;
        }

        if (ContainsDirectorySegment(normalizedPath, "Data") ||
            ContainsDirectorySegment(normalizedPath, "Repositories"))
        {
            return TypeContextHint.DataAccess;
        }

        return TypeContextHint.Unknown;
    }

    private static bool ContainsDirectorySegment(string normalizedPath, string segmentName)
    {
        int searchStart = 0;
        while (searchStart < normalizedPath.Length)
        {
            int idx = normalizedPath.IndexOf(segmentName, searchStart, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;

            bool validStart = idx == 0 || normalizedPath[idx - 1] == '/';
            int endIdx = idx + segmentName.Length;
            bool validEnd = endIdx < normalizedPath.Length && normalizedPath[endIdx] == '/';

            if (validStart && validEnd)
                return true;

            searchStart = idx + 1;
        }

        return false;
    }
}

/// <summary>
/// Resolves ambiguous short type identifiers (<c>CS0104</c>) using <see cref="SemanticModel"/>,
/// active <c>using</c> imports, project assembly references, file context hints, and <c>global::</c> qualification.
/// </summary>
public static class AmbiguityResolver
{
    private const string GlobalPrefix = "global::";

    private static readonly FrozenDictionary<string, FrozenSet<string>> KnownAmbiguous =
        new Dictionary<string, FrozenSet<string>>(StringComparer.Ordinal)
        {
            ["Accessibility"] = new[] { "Microsoft.CodeAnalysis.Accessibility", "System.Windows.Forms.Accessibility" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Point"] = new[] { "System.Drawing.Point", "System.Windows.Point" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Size"] = new[] { "System.Drawing.Size", "System.Windows.Size" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Color"] = new[] { "System.Drawing.Color", "System.Windows.Media.Color" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Control"] = new[] { "System.Windows.Forms.Control", "System.Windows.Controls.Control" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Application"] = new[] { "System.Windows.Forms.Application", "System.Windows.Application" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Timer"] = new[] { "System.Threading.Timer", "System.Windows.Forms.Timer", "System.Timers.Timer" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Path"] = new[] { "System.IO.Path", "System.Windows.Shapes.Path" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Binding"] = new[] { "System.Windows.Forms.Binding", "System.Windows.Data.Binding" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Brush"] = new[] { "System.Drawing.Brush", "System.Windows.Media.Brush" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Pen"] = new[] { "System.Drawing.Pen", "System.Windows.Media.Pen" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["FontFamily"] = new[] { "System.Drawing.FontFamily", "System.Windows.Media.FontFamily" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Image"] = new[] { "System.Drawing.Image", "System.Windows.Controls.Image" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Clipboard"] = new[] { "System.Windows.Forms.Clipboard", "System.Windows.Clipboard" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["DataFormats"] = new[] { "System.Windows.Forms.DataFormats", "System.Windows.DataFormats" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["DragDropEffects"] = new[] { "System.Windows.Forms.DragDropEffects", "System.Windows.DragDropEffects" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["MessageBox"] = new[] { "System.Windows.Forms.MessageBox", "System.Windows.MessageBox" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["ToolTip"] = new[] { "System.Windows.Forms.ToolTip", "System.Windows.Controls.ToolTip" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Panel"] = new[] { "System.Windows.Forms.Panel", "System.Windows.Controls.Panel" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Button"] = new[] { "System.Windows.Forms.Button", "System.Windows.Controls.Button" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Label"] = new[] { "System.Windows.Forms.Label", "System.Windows.Controls.Label" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["TextBox"] = new[] { "System.Windows.Forms.TextBox", "System.Windows.Controls.TextBox" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["CheckBox"] = new[] { "System.Windows.Forms.CheckBox", "System.Windows.Controls.CheckBox" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["RadioButton"] = new[] { "System.Windows.Forms.RadioButton", "System.Windows.Controls.RadioButton" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["ComboBox"] = new[] { "System.Windows.Forms.ComboBox", "System.Windows.Controls.ComboBox" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["ListBox"] = new[] { "System.Windows.Forms.ListBox", "System.Windows.Controls.ListBox" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["ListView"] = new[] { "System.Windows.Forms.ListView", "System.Windows.Controls.ListView" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["TreeView"] = new[] { "System.Windows.Forms.TreeView", "System.Windows.Controls.TreeView" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["TabControl"] = new[] { "System.Windows.Forms.TabControl", "System.Windows.Controls.TabControl" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["ProgressBar"] = new[] { "System.Windows.Forms.ProgressBar", "System.Windows.Controls.ProgressBar" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["GroupBox"] = new[] { "System.Windows.Forms.GroupBox", "System.Windows.Controls.GroupBox" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["File"] = new[] { "System.IO.File" }
                .ToFrozenSet(StringComparer.Ordinal),
            ["Task"] = new[] { "System.Threading.Tasks.Task" }
                .ToFrozenSet(StringComparer.Ordinal),
        }
        .ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>
    /// Attempts to disambiguate <paramref name="identifier"/> using semantic candidates,
    /// active namespace imports, and architectural layer hints in <paramref name="context"/>.
    /// </summary>
    public static ResolvedType? Resolve(IdentifierNameSyntax identifier, TypeResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        ArgumentNullException.ThrowIfNull(context);

        if (!ReferenceEquals(identifier.SyntaxTree, context.Tree))
            throw new ArgumentException("Identifier syntax node must belong to TypeResolutionContext.Tree.", nameof(identifier));

        SemanticModel semanticModel = context.SemanticModel ?? context.Compilation.GetSemanticModel(context.Tree);
        SymbolInfo symbolInfo = semanticModel.GetSymbolInfo(identifier);

        if (symbolInfo.Symbol is INamedTypeSymbol resolvedSymbol)
            return CreateResolvedType(resolvedSymbol, ResolutionConfidence.Certain);

        // Already bound unambiguously to a non-type symbol (local, parameter, method, property, namespace).
        if (symbolInfo.Symbol is not null)
            return null;

        int expectedArity = identifier.Parent is GenericNameSyntax genericName ? genericName.Arity : 0;
        List<INamedTypeSymbol> candidates = [];

        foreach (ISymbol candidate in symbolInfo.CandidateSymbols)
        {
            if (candidate is not INamedTypeSymbol namedType ||
                namedType.Arity != expectedArity ||
                ContainsSymbol(candidates, namedType))
            {
                continue;
            }

            candidates.Add(namedType);
        }

        if (candidates.Count == 0 &&
            symbolInfo.CandidateReason is CandidateReason.Ambiguous or CandidateReason.None &&
            KnownAmbiguous.TryGetValue(identifier.Identifier.ValueText, out FrozenSet<string>? knownNames))
        {
            foreach (string knownName in knownNames)
            {
                if (context.Compilation.GetTypeByMetadataName(knownName) is { } knownType &&
                    knownType.Arity == expectedArity &&
                    !ContainsSymbol(candidates, knownType))
                {
                    candidates.Add(knownType);
                }
            }
        }

        if (candidates.Count == 0)
            return null;

        if (candidates.Count == 1)
            return CreateResolvedType(candidates[0], ResolutionConfidence.Certain);

        if (TryFindSingleImportMatch(candidates, context.FileImports, out INamedTypeSymbol? importedMatch))
            return CreateResolvedType(importedMatch!, ResolutionConfidence.High);

        if (TryFindSingleContextMatch(candidates, context.Hint, out INamedTypeSymbol? contextualMatch))
            return CreateResolvedType(contextualMatch!, ResolutionConfidence.Medium);

        return null;
    }

    private static bool ContainsSymbol(List<INamedTypeSymbol> list, INamedTypeSymbol target)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (SymbolEqualityComparer.Default.Equals(list[i], target))
                return true;
        }
        return false;
    }

    private static bool TryFindSingleImportMatch(
        List<INamedTypeSymbol> candidates,
        IReadOnlySet<string> fileImports,
        out INamedTypeSymbol? singleMatch)
    {
        singleMatch = null;
        for (int i = 0; i < candidates.Count; i++)
        {
            INamedTypeSymbol candidate = candidates[i];
            if (candidate.ContainingNamespace.IsGlobalNamespace)
                continue;

            string ns = candidate.ContainingNamespace.ToDisplayString();
            if (!fileImports.Contains(ns))
                continue;

            if (singleMatch is not null)
            {
                singleMatch = null;
                return false;
            }

            singleMatch = candidate;
        }

        return singleMatch is not null;
    }

    private static bool TryFindSingleContextMatch(
        List<INamedTypeSymbol> candidates,
        TypeContextHint hint,
        out INamedTypeSymbol? singleMatch)
    {
        singleMatch = null;
        if (hint is TypeContextHint.Unknown)
            return false;

        for (int i = 0; i < candidates.Count; i++)
        {
            INamedTypeSymbol candidate = candidates[i];
            if (!MatchesContext(candidate, hint))
                continue;

            if (singleMatch is not null)
            {
                singleMatch = null;
                return false;
            }

            singleMatch = candidate;
        }

        return singleMatch is not null;
    }

    private static bool MatchesContext(INamedTypeSymbol type, TypeContextHint hint)
    {
        if (type.ContainingNamespace.IsGlobalNamespace)
            return false;

        string namespaceName = type.ContainingNamespace.ToDisplayString();
        return hint switch
        {
            TypeContextHint.UserInterface =>
                IsNamespaceOrChild(namespaceName, "System.Windows.Forms") ||
                IsNamespaceOrChild(namespaceName, "System.Drawing"),
            TypeContextHint.DataAccess =>
                IsNamespaceOrChild(namespaceName, "Microsoft.Data") ||
                IsNamespaceOrChild(namespaceName, "System.Data") ||
                IsNamespaceOrChild(namespaceName, "Microsoft.EntityFrameworkCore") ||
                IsNamespaceOrChild(namespaceName, "System.IO"),
            TypeContextHint.Roslyn =>
                IsNamespaceOrChild(namespaceName, "Microsoft.CodeAnalysis"),
            TypeContextHint.Test =>
                IsNamespaceOrChild(namespaceName, "Xunit") ||
                IsNamespaceOrChild(namespaceName, "NUnit") ||
                IsNamespaceOrChild(namespaceName, "Microsoft.VisualStudio.TestTools.UnitTesting"),
            TypeContextHint.EntryPoint =>
                IsNamespaceOrChild(namespaceName, "System.Threading.Tasks") ||
                IsNamespaceOrChild(namespaceName, "Microsoft.Extensions.Hosting") ||
                IsNamespaceOrChild(namespaceName, "Microsoft.Extensions.DependencyInjection"),
            TypeContextHint.Unknown => false,
            _ => false,
        };
    }

    private static bool IsNamespaceOrChild(string namespaceName, string rootNamespace) =>
        namespaceName.Equals(rootNamespace, StringComparison.Ordinal) ||
        (namespaceName.StartsWith(rootNamespace, StringComparison.Ordinal) &&
         namespaceName.Length > rootNamespace.Length &&
         namespaceName[rootNamespace.Length] == '.');

    private static ResolvedType CreateResolvedType(INamedTypeSymbol type, ResolutionConfidence confidence)
    {
        string fullyQualifiedName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string nameWithoutGlobalPrefix = fullyQualifiedName.StartsWith(GlobalPrefix, StringComparison.Ordinal)
            ? fullyQualifiedName[GlobalPrefix.Length..]
            : fullyQualifiedName;

        string containingNamespace = type.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : type.ContainingNamespace.ToDisplayString();

        return new ResolvedType(
            nameWithoutGlobalPrefix,
            containingNamespace,
            RequiresGlobalPrefix: true,
            confidence);
    }
}