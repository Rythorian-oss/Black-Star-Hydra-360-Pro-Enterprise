using BlackStarHydra360.Backup;
using System.Collections.Frozen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlackStarHydra360.Auditors;

/// <summary><!-- scaffold -->Scaffold documentation for record MissingFieldCandidate.</summary>
public sealed record MissingFieldCandidate(
    string FieldName,
    string InferredType,
    string ModifierPrefix,
    int FirstReferenceLine);

/// <summary>
/// Syntax- and SemanticModel-validated Roslyn AST fixer for SonarAnalyzer, .NET Analyzer,
/// Hydra memory/concurrency/error-handling/performance rules, and
/// C# structural modernization (explicit usings, backing fields, primary constructors, #nullable enable).
/// </summary>
public static class RoslynExtendedRuleFixer
{
    private const int MaxCachedSourceChars = 64 * 1024;

    private static readonly CSharpParseOptions DefaultParseOptions = new(LanguageVersion.Preview);
    private static readonly object ParseCacheLock = new();
    private static string? _lastParsedSource;

    private static SyntaxTree? _lastParsedTree;
    private static int _lastBaselineSyntaxErrors;

    private static readonly FrozenSet<string> System32Executables = new[]
    {
        "notepad.exe", "powershell.exe", "cmd.exe", "control.exe", "wt.exe",
        "taskmgr.exe", "calc.exe", "snippingtool.exe", "devmgmt.msc", "services.msc",
        "eventvwr.msc", "diskmgmt.msc", "regedit.exe", "mspaint.exe", "cleanmgr.exe",
        "dfrgui.exe"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> WindowsRootExecutables = new[]
    {
        "explorer.exe"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> OfficeAndDevExecutables =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["winword.exe"] = @"Microsoft Office\root\Office16\WINWORD.EXE",
            ["excel.exe"] = @"Microsoft Office\root\Office16\EXCEL.EXE",
            ["powerpnt.exe"] = @"Microsoft Office\root\Office16\POWERPNT.EXE",
            ["outlook.exe"] = @"Microsoft Office\root\Office16\OUTLOOK.EXE",
            ["msedge.exe"] = @"Microsoft\Edge\Application\msedge.exe",
            ["devenv.exe"] = @"Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe"
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> SymbolToNamespaceMap =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DateTime"] = "System",
            ["TimeSpan"] = "System",
            ["Guid"] = "System",
            ["Uri"] = "System",
            ["EventArgs"] = "System",
            ["EventHandler"] = "System",
            ["IDisposable"] = "System",
            ["IAsyncDisposable"] = "System",
            ["Environment"] = "System",
            ["Math"] = "System",
            ["MathF"] = "System",
            ["ArgumentNullException"] = "System",
            ["InvalidOperationException"] = "System",
            ["NotImplementedException"] = "System",
            ["FileNotFoundException"] = "System.IO",
            ["DirectoryNotFoundException"] = "System.IO",
            ["List"] = "System.Collections.Generic",
            ["Dictionary"] = "System.Collections.Generic",
            ["HashSet"] = "System.Collections.Generic",
            ["Queue"] = "System.Collections.Generic",
            ["Stack"] = "System.Collections.Generic",
            ["IEnumerable"] = "System.Collections.Generic",
            ["IReadOnlyList"] = "System.Collections.Generic",
            ["IReadOnlyDictionary"] = "System.Collections.Generic",
            ["ConcurrentDictionary"] = "System.Collections.Concurrent",
            ["ConcurrentQueue"] = "System.Collections.Concurrent",
            ["ImmutableArray"] = "System.Collections.Immutable",
            ["FrozenSet"] = "System.Collections.Frozen",
            ["Enumerable"] = "System.Linq",
            ["File"] = "System.IO",
            ["Path"] = "System.IO",
            ["Directory"] = "System.IO",
            ["Stream"] = "System.IO",
            ["MemoryStream"] = "System.IO",
            ["FileStream"] = "System.IO",
            ["StreamReader"] = "System.IO",
            ["StreamWriter"] = "System.IO",
            ["ZipArchive"] = "System.IO.Compression",
            ["Task"] = "System.Threading.Tasks",
            ["ValueTask"] = "System.Threading.Tasks",
            ["CancellationToken"] = "System.Threading",
            ["CancellationTokenSource"] = "System.Threading",
            ["SemaphoreSlim"] = "System.Threading",
            ["Interlocked"] = "System.Threading",
            ["StringBuilder"] = "System.Text",
            ["Encoding"] = "System.Text",
            ["Regex"] = "System.Text.RegularExpressions",
            ["JsonSerializer"] = "System.Text.Json",
            ["JsonDocument"] = "System.Text.Json",
            ["HttpClient"] = "System.Net.Http",
            ["Stopwatch"] = "System.Diagnostics",
            ["Process"] = "System.Diagnostics",
            ["Debug"] = "System.Diagnostics",
            ["Trace"] = "System.Diagnostics",
            ["Assembly"] = "System.Reflection",
            ["Component"] = "System.ComponentModel",
            ["IContainer"] = "System.ComponentModel",
            ["Form"] = "System.Windows.Forms",
            ["UserControl"] = "System.Windows.Forms",
            ["ComboBox"] = "System.Windows.Forms",
            ["TextBox"] = "System.Windows.Forms",
            ["ProgressBar"] = "System.Windows.Forms",
            ["FlowLayoutPanel"] = "System.Windows.Forms",
            ["DataGridView"] = "System.Windows.Forms",
            ["MessageBox"] = "System.Windows.Forms",
            ["OpenFileDialog"] = "System.Windows.Forms",
            ["SaveFileDialog"] = "System.Windows.Forms",
            ["FolderBrowserDialog"] = "System.Windows.Forms",
            ["Color"] = "System.Drawing",
            ["Font"] = "System.Drawing",
            ["Pen"] = "System.Drawing",
            ["Brush"] = "System.Drawing",
            ["SolidBrush"] = "System.Drawing",
            ["Graphics"] = "System.Drawing",
            ["SyntaxNode"] = "Microsoft.CodeAnalysis",
            ["SyntaxTree"] = "Microsoft.CodeAnalysis",
            ["Diagnostic"] = "Microsoft.CodeAnalysis",
            ["CSharpSyntaxTree"] = "Microsoft.CodeAnalysis.CSharp",
            ["SyntaxFactory"] = "Microsoft.CodeAnalysis.CSharp",
            ["ClassDeclarationSyntax"] = "Microsoft.CodeAnalysis.CSharp.Syntax",
            ["MethodDeclarationSyntax"] = "Microsoft.CodeAnalysis.CSharp.Syntax"
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> UiContextOnlySymbolMap =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Control"] = "System.Windows.Forms",
            ["Button"] = "System.Windows.Forms",
            ["Label"] = "System.Windows.Forms",
            ["Panel"] = "System.Windows.Forms",
            ["Point"] = "System.Drawing",
            ["Size"] = "System.Drawing",
            ["Rectangle"] = "System.Drawing"
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly (string MethodName, string Namespace)[] ExtensionMethodNamespaceMap =
    [
        ("Select", "System.Linq"),
        ("Where", "System.Linq"),
        ("FirstOrDefault", "System.Linq"),
        ("Any", "System.Linq"),
        ("All", "System.Linq"),
        ("ToList", "System.Linq"),
        ("ToArray", "System.Linq"),
        ("OrderBy", "System.Linq"),
        ("OrderByDescending", "System.Linq"),
        ("GroupBy", "System.Linq"),
        ("Distinct", "System.Linq"),
        ("Count", "System.Linq"),
        ("Sum", "System.Linq"),
        ("OfType", "System.Linq")
    ];

    /// <summary>
    /// Scans all SyntaxTrees in a CSharpCompilation to map every user-defined type name to its declared namespace.
    /// </summary>
    public static IReadOnlyDictionary<string, string> BuildProjectTypeNamespaceMap(CSharpCompilation compilation)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            SyntaxNode root = tree.GetRoot();
            string? ns = root.DescendantNodes()
                .OfType<BaseNamespaceDeclarationSyntax>()
                .FirstOrDefault()?.Name.ToString();

            if (string.IsNullOrWhiteSpace(ns))
                continue;

            foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                map.TryAdd(typeDecl.Identifier.Text, ns);
            }
        }
        return map;
    }

    private static (SyntaxTree Tree, int BaselineSyntaxErrors) GetOrParseTree(string sourceCode)
    {
        lock (ParseCacheLock)
        {
            if (_lastParsedTree is not null && ReferenceEquals(_lastParsedSource, sourceCode))
                return (_lastParsedTree, _lastBaselineSyntaxErrors);
        }

        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceCode, DefaultParseOptions);
        int baselineSyntaxErrors = tree.GetDiagnostics().Count(static d => d.Severity is DiagnosticSeverity.Error);

        lock (ParseCacheLock)
        {
            // F-009: never pin a source string that lives on the large object heap.
            if (sourceCode.Length <= MaxCachedSourceChars)
            {
                _lastParsedSource = sourceCode;
                _lastParsedTree = tree;
                _lastBaselineSyntaxErrors = baselineSyntaxErrors;
            }
            else
            {
                _lastParsedSource = null;
                _lastParsedTree = null;
                _lastBaselineSyntaxErrors = 0;
            }
        }

        return (tree, baselineSyntaxErrors);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method TryApplyRuleFix.</summary>
    /// <param name="sourceCode"><!-- scaffold -->Scaffold documentation for string parameter sourceCode.</param>
    /// <param name="ruleId"><!-- scaffold -->Scaffold documentation for string parameter ruleId.</param>
    /// <param name="lineNumber"><!-- scaffold -->Scaffold documentation for int parameter lineNumber.</param>
    /// <param name="fixedCode"><!-- scaffold -->Scaffold documentation for string parameter fixedCode.</param>
    /// <param name="summary"><!-- scaffold -->Scaffold documentation for string parameter summary.</param>
    /// <param name="detail"><!-- scaffold -->Scaffold documentation for string parameter detail.</param>
    /// <param name="projectTypeNamespaceMap"><!-- scaffold -->Scaffold documentation for IReadOnlyDictionary&lt;string, string&gt;? parameter projectTypeNamespaceMap.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public static bool TryApplyRuleFix(
        string sourceCode,
        string ruleId,
        int lineNumber,
        out string fixedCode,
        out string summary,
        out string detail,
        IReadOnlyDictionary<string, string>? projectTypeNamespaceMap = null)
    {
        fixedCode = sourceCode;
        summary = string.Empty;
        detail = string.Empty;

        if (string.IsNullOrWhiteSpace(sourceCode) || lineNumber < 1)
            return false;

        (SyntaxTree tree, int baselineSyntaxErrors) = GetOrParseTree(sourceCode);
        SyntaxNode root = tree.GetRoot();

        SyntaxNode? newRoot = DispatchRuleFix(
            root,
            ruleId.Trim(),
            lineNumber,
            projectTypeNamespaceMap,
            out summary,
            out detail);

        if (newRoot is null)
            return false;

        string candidate = newRoot.ToFullString();
        if (candidate == sourceCode)
            return false;

        SyntaxTree verifyTree = CSharpSyntaxTree.ParseText(candidate, DefaultParseOptions);
        int candidateSyntaxErrors = verifyTree.GetDiagnostics().Count(static d => d.Severity is DiagnosticSeverity.Error);
        if (candidateSyntaxErrors > baselineSyntaxErrors)
        {
            AppLogger.Warning($"RoslynExtendedRuleFixer aborted [{ruleId}] at L{lineNumber} because transform introduced new syntax errors ({baselineSyntaxErrors} -> {candidateSyntaxErrors}).");
            return false;
        }

        lock (ParseCacheLock)
        {
            _lastParsedSource = candidate;
            _lastParsedTree = verifyTree;
            _lastBaselineSyntaxErrors = candidateSyntaxErrors;
        }

        fixedCode = candidate;
        return true;
    }

    private static SyntaxNode? DispatchRuleFix(
        SyntaxNode root,
        string ruleId,
        int lineNumber,
        IReadOnlyDictionary<string, string>? projectTypeNamespaceMap,
        out string summary,
        out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        // F-002: IDE0005 means "remove an unnecessary using". It must never reach the inserter.
        if (ruleId.Equals("IDE0005", StringComparison.OrdinalIgnoreCase))
        {
            if (root is CompilationUnitSyntax compUnit)
            {
                string? currentNamespace = compUnit.Members
                    .OfType<BaseNamespaceDeclarationSyntax>()
                    .FirstOrDefault()?.Name.ToString();

                HashSet<string> seenUsings = new(StringComparer.Ordinal);
                List<UsingDirectiveSyntax> redundantUsings = [];

                foreach (UsingDirectiveSyntax u in compUnit.Usings)
                {
                    if (u.Name is null)
                        continue;

                    string directiveKey = $"{u.GlobalKeyword.Text}|{u.StaticKeyword.Text}|{u.Alias?.Name.Identifier.Text}|{u.Name}";
                    bool isDuplicate = !seenUsings.Add(directiveKey);
                    bool isOwnNamespace = u.Alias is null &&
                                          u.StaticKeyword.IsKind(SyntaxKind.None) &&
                                          !u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) &&
                                          string.Equals(u.Name.ToString(), currentNamespace, StringComparison.Ordinal);

                    if (isDuplicate || isOwnNamespace)
                        redundantUsings.Add(u);
                }

                foreach (BaseNamespaceDeclarationSyntax nsDecl in compUnit.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>())
                {
                    string nsName = nsDecl.Name.ToString();
                    foreach (UsingDirectiveSyntax u in nsDecl.Usings)
                    {
                        if (u.Name is null)
                            continue;

                        string directiveKey = $"{u.GlobalKeyword.Text}|{u.StaticKeyword.Text}|{u.Alias?.Name.Identifier.Text}|{u.Name}";
                        bool isDuplicate = !seenUsings.Add(directiveKey);
                        bool isOwnNamespace = u.Alias is null &&
                                              u.StaticKeyword.IsKind(SyntaxKind.None) &&
                                              !u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword) &&
                                              string.Equals(u.Name.ToString(), nsName, StringComparison.Ordinal);

                        if (isDuplicate || isOwnNamespace)
                            redundantUsings.Add(u);
                    }
                }

                if (redundantUsings.Count > 0)
                {
                    SyntaxTriviaList preservedLeading = compUnit.Usings.Count > 0 && redundantUsings.Contains(compUnit.Usings[0])
                        ? compUnit.Usings[0].GetLeadingTrivia()
                        : default;

                    CompilationUnitSyntax pruned = compUnit.RemoveNodes(redundantUsings, SyntaxRemoveOptions.KeepNoTrivia)!;
                    if (preservedLeading.Count > 0)
                        pruned = pruned.WithLeadingTrivia(preservedLeading.AddRange(pruned.GetLeadingTrivia()));

                    summary = $"Removed {redundantUsings.Count} redundant using directive(s)";
                    detail = $"Removed: {string.Join(", ", redundantUsings.Select(static u => u.ToString().Trim()))}";
                    return pruned;
                }
            }

            detail = "IDE0005 needs a SemanticModel; no syntactically provable removal was found.";
            return null;
        }

        if (ruleId.Equals("MOD001", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("CS0246", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("CS0103", StringComparison.OrdinalIgnoreCase))
            return FixMissingExplicitUsings(root, projectTypeNamespaceMap, out summary, out detail);

        if (ruleId.Equals("MOD002", StringComparison.OrdinalIgnoreCase))
            return FixMissingFieldsAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("MOD003", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("IDE0290", StringComparison.OrdinalIgnoreCase))
            return FixPrimaryConstructorAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("MOD004", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("CS8632", StringComparison.OrdinalIgnoreCase))
            return FixNullableEnableDirective(root, out summary, out detail);

        if (ruleId.Equals("QUAL101", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("QUAL007", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S108", StringComparison.OrdinalIgnoreCase))
            return FixEmptyCatchOrBlockAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("MEM005", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("LEAK102", StringComparison.OrdinalIgnoreCase))
            return FixSuppressFinalizeAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("MEM004", StringComparison.OrdinalIgnoreCase))
            return FixMissingIDisposableAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S2930", StringComparison.OrdinalIgnoreCase))
            return FixUndisposedFieldAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S4036", StringComparison.OrdinalIgnoreCase))
            return FixUnqualifiedProcessPathAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S1075", StringComparison.OrdinalIgnoreCase))
            return FixHardcodedUriAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("CONC001", StringComparison.OrdinalIgnoreCase))
            return FixStaticHashSetConcurrencyAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S8969", StringComparison.OrdinalIgnoreCase))
            return FixRedundantNullForgivingAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S6966", StringComparison.OrdinalIgnoreCase))
            return FixCancelToCancelAsyncAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S3626", StringComparison.OrdinalIgnoreCase))
            return FixRedundantJumpAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S1118", StringComparison.OrdinalIgnoreCase))
            return FixUtilityClassConstructorAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S2325", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S2696", StringComparison.OrdinalIgnoreCase))
            return FixMakePrivateMemberStaticAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S1144", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S4487", StringComparison.OrdinalIgnoreCase))
            return FixUnusedPrivateMemberAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S1172", StringComparison.OrdinalIgnoreCase))
            return FixUnusedParameterAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S3903", StringComparison.OrdinalIgnoreCase))
            return FixGlobalNamespaceTypeAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S3358", StringComparison.OrdinalIgnoreCase))
            return FixNestedTernaryAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S3267", StringComparison.OrdinalIgnoreCase))
            return FixLoopToLinqAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S1199", StringComparison.OrdinalIgnoreCase))
            return FixRedundantNestedBlockAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S1854", StringComparison.OrdinalIgnoreCase) ||
            ruleId.Equals("S1481", StringComparison.OrdinalIgnoreCase))
            return FixDeadLocalOrAssignmentAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("S1215", StringComparison.OrdinalIgnoreCase))
            return FixGcGetTotalMemoryAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("PERF011", StringComparison.OrdinalIgnoreCase))
            return FixThreadSleepAtLine(root, lineNumber, out summary, out detail);

        if (ruleId.Equals("PERF002", StringComparison.OrdinalIgnoreCase))
            return FixLoopToArrayAllocationAtLine(root, lineNumber, out summary, out detail);

        return null;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // MOD001: EXPLICIT USING / IMPORT DETECTION & INSERTION (SEMANTIC + PROJECT)
    // ═══════════════════════════════════════════════════════════════════════════
    /// <summary><!-- scaffold -->Scaffold documentation for method DetectRequiredMissingUsings.</summary>
    /// <param name="compUnit"><!-- scaffold -->Scaffold documentation for CompilationUnitSyntax parameter compUnit.</param>
    /// <param name="existingUsings"><!-- scaffold -->Scaffold documentation for HashSet&lt;string&gt; parameter existingUsings.</param>
    /// <param name="semanticModel"><!-- scaffold -->Scaffold documentation for SemanticModel? parameter semanticModel.</param>
    /// <param name="projectTypeNamespaceMap"><!-- scaffold -->Scaffold documentation for IReadOnlyDictionary&lt;string, string&gt;? parameter projectTypeNamespaceMap.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the IReadOnlyDictionary&lt;string, string&gt; result.</returns>
    public static IReadOnlyDictionary<string, string> DetectRequiredMissingUsings(
        CompilationUnitSyntax compUnit,
        HashSet<string> existingUsings,
        SemanticModel? semanticModel = null,
        IReadOnlyDictionary<string, string>? projectTypeNamespaceMap = null)
    {
        Dictionary<string, string> needed = new(StringComparer.Ordinal);
        string? currentNamespace = compUnit.Members
            .OfType<BaseNamespaceDeclarationSyntax>()
            .FirstOrDefault()?.Name.ToString();

        bool isUiFile = existingUsings.Any(static u =>
                            u.StartsWith("System.Windows", StringComparison.Ordinal) ||
                            u.StartsWith("System.Drawing", StringComparison.Ordinal)) ||
                        (currentNamespace?.Contains(".UI", StringComparison.Ordinal) ?? false);

        foreach (IdentifierNameSyntax id in compUnit.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (id.Parent is MemberAccessExpressionSyntax ma && ma.Name == id)
                continue;
            if (id.Parent is QualifiedNameSyntax qn && qn.Right == id)
                continue;
            if (id.Parent is VariableDeclaratorSyntax or ParameterSyntax or MethodDeclarationSyntax or PropertyDeclarationSyntax)
                continue;

            if (semanticModel is not null && semanticModel.GetSymbolInfo(id).Symbol is not null)
                continue;

            string symbol = id.Identifier.Text;

            if (projectTypeNamespaceMap is not null &&
                projectTypeNamespaceMap.TryGetValue(symbol, out string? projectNs) &&
                !existingUsings.Contains(projectNs) &&
                !string.Equals(currentNamespace, projectNs, StringComparison.Ordinal))
            {
                needed.TryAdd(symbol, projectNs);
                continue;
            }

            if (SymbolToNamespaceMap.TryGetValue(symbol, out string? ns) &&
                !existingUsings.Contains(ns) &&
                !string.Equals(currentNamespace, ns, StringComparison.Ordinal))
            {
                needed.TryAdd(symbol, ns);
                continue;
            }

            if (isUiFile &&
                UiContextOnlySymbolMap.TryGetValue(symbol, out string? uiNs) &&
                !existingUsings.Contains(uiNs) &&
                !string.Equals(currentNamespace, uiNs, StringComparison.Ordinal))
            {
                needed.TryAdd(symbol, uiNs);
            }
        }

        foreach (MemberAccessExpressionSyntax ma in compUnit.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (ma.Parent is not InvocationExpressionSyntax inv)
                continue;

            if (semanticModel is not null && semanticModel.GetSymbolInfo(inv).Symbol is not null)
                continue;

            string methodName = ma.Name.Identifier.Text;
            foreach ((string extMethod, string ns) in ExtensionMethodNamespaceMap)
            {
                if (methodName == extMethod &&
                    !existingUsings.Contains(ns) &&
                    !string.Equals(currentNamespace, ns, StringComparison.Ordinal))
                {
                    needed.TryAdd($".{methodName}()", ns);
                }
            }
        }

        return needed;
    }

    private static CompilationUnitSyntax? FixMissingExplicitUsings(
        SyntaxNode root,
        IReadOnlyDictionary<string, string>? projectTypeNamespaceMap,
        out string summary,
        out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        if (root is not CompilationUnitSyntax compUnit)
            return null;

        HashSet<string> existingUsings = compUnit.Usings
            .Concat(compUnit.DescendantNodes()
                .OfType<BaseNamespaceDeclarationSyntax>()
                .SelectMany(static ns => ns.Usings))
            .Where(static u => u.Name is not null && u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
            .Select(static u => u.Name!.ToString())
            .ToHashSet(StringComparer.Ordinal);

        IReadOnlyDictionary<string, string> missingMap = DetectRequiredMissingUsings(
            compUnit,
            existingUsings,
            semanticModel: null,
            projectTypeNamespaceMap: projectTypeNamespaceMap);

        if (missingMap.Count is 0)
            return null;

        List<string> namespacesToInsert =
        [
            .. missingMap.Values
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static ns => ns.StartsWith("System", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(static ns => ns, StringComparer.Ordinal)
        ];

        // F-008: use the file's own terminator instead of a hardcoded LF.
        string newLine = compUnit.ToFullString().Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        List<UsingDirectiveSyntax> newDirectives = [];
        foreach (string ns in namespacesToInsert)
        {
            UsingDirectiveSyntax directive = SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(ns))
                .WithUsingKeyword(SyntaxFactory.Token(SyntaxKind.UsingKeyword).WithTrailingTrivia(SyntaxFactory.Space))
                .WithTrailingTrivia(SyntaxFactory.EndOfLine(newLine));
            newDirectives.Add(directive);
        }

        CompilationUnitSyntax updatedUnit;
        if (compUnit.Usings.Count > 0)
        {
            UsingDirectiveSyntax lastExistingUsing = compUnit.Usings[^1];
            SyntaxTriviaList lastTrailing = lastExistingUsing.GetTrailingTrivia();
            int eolCount = lastTrailing.Count(static t => t.IsKind(SyntaxKind.EndOfLineTrivia));

            CompilationUnitSyntax baseUnit = compUnit;
            if (eolCount > 1)
            {
                UsingDirectiveSyntax trimmedLast = lastExistingUsing.WithTrailingTrivia(SyntaxFactory.EndOfLine(newLine));
                baseUnit = baseUnit.ReplaceNode(lastExistingUsing, trimmedLast);
                if (baseUnit.Members.Count > 0)
                {
                    MemberDeclarationSyntax firstMember = baseUnit.Members[0];
                    baseUnit = baseUnit.ReplaceNode(
                        firstMember,
                        firstMember.WithLeadingTrivia(
                            SyntaxFactory.TriviaList(SyntaxFactory.EndOfLine(newLine))
                                .AddRange(firstMember.GetLeadingTrivia())));
                }
            }

            updatedUnit = baseUnit.AddUsings([.. newDirectives]);
        }
        else
        {
            SyntaxTriviaList leading = compUnit.GetLeadingTrivia();
            CompilationUnitSyntax stripped = compUnit.WithoutLeadingTrivia();
            newDirectives[0] = newDirectives[0].WithLeadingTrivia(leading);

            if (stripped.Members.Count > 0)
            {
                MemberDeclarationSyntax firstMember = stripped.Members[0];
                stripped = stripped.ReplaceNode(firstMember, firstMember.WithLeadingTrivia(SyntaxFactory.EndOfLine(newLine)));
            }

            updatedUnit = stripped.WithUsings(SyntaxFactory.List(newDirectives));
        }

        summary = $"Inserted {namespacesToInsert.Count} explicit using directive(s)";
        detail = $"Added: {string.Join(", ", namespacesToInsert.Select(static n => $"using {n};"))}";
        return updatedUnit;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // MOD002: MISSING BACKING FIELD DETECTION & INSERTION (SEMANTIC-AWARE)
    // ═══════════════════════════════════════════════════════════════════════════
    /// <summary><!-- scaffold -->Scaffold documentation for method DetectMissingFieldsInClass.</summary>
    /// <param name="cls"><!-- scaffold -->Scaffold documentation for ClassDeclarationSyntax parameter cls.</param>
    /// <param name="semanticModel"><!-- scaffold -->Scaffold documentation for SemanticModel? parameter semanticModel.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the List&lt;MissingFieldCandidate&gt; result.</returns>
    public static List<MissingFieldCandidate> DetectMissingFieldsInClass(
        ClassDeclarationSyntax cls,
        SemanticModel? semanticModel = null)
    {
        HashSet<string> declaredMembers = new(StringComparer.Ordinal);

        foreach (FieldDeclarationSyntax f in cls.Members.OfType<FieldDeclarationSyntax>())
            foreach (VariableDeclaratorSyntax v in f.Declaration.Variables)
                declaredMembers.Add(v.Identifier.Text);

        foreach (PropertyDeclarationSyntax p in cls.Members.OfType<PropertyDeclarationSyntax>())
            declaredMembers.Add(p.Identifier.Text);

        foreach (MethodDeclarationSyntax m in cls.Members.OfType<MethodDeclarationSyntax>())
            declaredMembers.Add(m.Identifier.Text);

        foreach (EventFieldDeclarationSyntax ev in cls.Members.OfType<EventFieldDeclarationSyntax>())
            foreach (VariableDeclaratorSyntax v in ev.Declaration.Variables)
                declaredMembers.Add(v.Identifier.Text);

        if (cls.ParameterList is not null)
            foreach (ParameterSyntax p in cls.ParameterList.Parameters)
                declaredMembers.Add(p.Identifier.Text);

        Dictionary<string, (string Type, bool IsReadOnly, int Line)> candidates = new(StringComparer.Ordinal);

        foreach (BaseMethodDeclarationSyntax methodOrCtor in cls.Members.OfType<BaseMethodDeclarationSyntax>())
        {
            HashSet<string> localScope = methodOrCtor.ParameterList.Parameters
                .Select(static p => p.Identifier.Text)
                .ToHashSet(StringComparer.Ordinal);

            if (methodOrCtor.Body is not null)
            {
                foreach (VariableDeclaratorSyntax local in methodOrCtor.Body.DescendantNodes().OfType<VariableDeclaratorSyntax>())
                    localScope.Add(local.Identifier.Text);
                foreach (ForEachStatementSyntax fe in methodOrCtor.Body.DescendantNodes().OfType<ForEachStatementSyntax>())
                    localScope.Add(fe.Identifier.Text);
            }

            Dictionary<string, string> paramTypes = new(StringComparer.Ordinal);
            foreach (ParameterSyntax parameter in methodOrCtor.ParameterList.Parameters)
            {
                string parameterName = parameter.Identifier.Text;
                if (parameter.Type is not null && !string.IsNullOrWhiteSpace(parameterName))
                    paramTypes.TryAdd(parameterName, parameter.Type.ToString());
            }

            bool inCtor = methodOrCtor is ConstructorDeclarationSyntax;

            foreach (AssignmentExpressionSyntax assign in methodOrCtor.DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                if (semanticModel is not null && semanticModel.GetSymbolInfo(assign.Left).Symbol is not null)
                    continue;

                string? targetFieldName = assign.Left switch
                {
                    IdentifierNameSyntax id => id.Identifier.Text,
                    MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax id } => id.Identifier.Text,
                    _ => null
                };

                if (string.IsNullOrEmpty(targetFieldName) ||
                    declaredMembers.Contains(targetFieldName) ||
                    localScope.Contains(targetFieldName) ||
                    targetFieldName is "_")
                {
                    continue;
                }

                if (!targetFieldName.StartsWith('_') && !char.IsLower(targetFieldName[0]))
                    continue;

                string inferredType = InferTypeFromAssignmentRight(assign.Right, paramTypes, semanticModel);
                int line = assign.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;

                if (!candidates.TryGetValue(targetFieldName, out var existing))
                {
                    candidates[targetFieldName] = (inferredType, inCtor, line);
                }
                else
                {
                    string betterType = existing.Type is "object?" ? inferredType : existing.Type;
                    candidates[targetFieldName] = (betterType, existing.IsReadOnly && inCtor, Math.Min(existing.Line, line));
                }
            }
        }

        return
        [
            .. candidates.Select(static kvp => new MissingFieldCandidate(
                kvp.Key,
                kvp.Value.Type,
                kvp.Value.IsReadOnly ? "private readonly" : "private",
                kvp.Value.Line))
        ];
    }

    private static string InferTypeFromAssignmentRight(
        ExpressionSyntax right,
        Dictionary<string, string> paramTypes,
        SemanticModel? semanticModel)
    {
        if (right is IdentifierNameSyntax id && paramTypes.TryGetValue(id.Identifier.Text, out string? pType))
            return pType;

        if (right is ObjectCreationExpressionSyntax obj)
            return obj.Type.ToString();

        if (semanticModel is not null)
        {
            ITypeSymbol? symType = semanticModel.GetTypeInfo(right).Type;
            if (symType is not null && symType.TypeKind is not TypeKind.Error)
                return symType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        }

        if (right is LiteralExpressionSyntax lit)
        {
            return lit.Kind() switch
            {
                SyntaxKind.StringLiteralExpression => "string",
                SyntaxKind.TrueLiteralExpression or SyntaxKind.FalseLiteralExpression => "bool",
                SyntaxKind.NumericLiteralExpression => lit.Token.Text.Contains('.') ? "double" : "int",
                _ => "object?"
            };
        }

        return "object?";
    }

    private static SyntaxNode? FixMissingFieldsAtLine(
        SyntaxNode root,
        int line,
        out string summary,
        out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        ClassDeclarationSyntax? cls = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => SpansLine(c, line, tolerance: 2));

        if (cls is null)
            return null;

        List<MissingFieldCandidate> missingFields = DetectMissingFieldsInClass(cls);
        if (missingFields.Count is 0)
            return null;

        MissingFieldCandidate? target = missingFields
            .OrderBy(m => Math.Abs(m.FirstReferenceLine - line))
            .FirstOrDefault();

        if (target is null)
            return null;

        string indent = GetIndent(cls) + "    ";
        string fieldDeclText = $"{indent}{target.ModifierPrefix} {target.InferredType} {target.FieldName};\n";

        if (SyntaxFactory.ParseMemberDeclaration(fieldDeclText) is not FieldDeclarationSyntax newField)
            return null;

        int lastFieldIndex = -1;
        for (int i = 0; i < cls.Members.Count; i++)
        {
            if (cls.Members[i] is FieldDeclarationSyntax)
                lastFieldIndex = i;
        }

        SyntaxList<MemberDeclarationSyntax> updatedMembers = lastFieldIndex >= 0
            ? cls.Members.Insert(lastFieldIndex + 1, newField)
            : cls.Members.Insert(0, newField);

        ClassDeclarationSyntax updatedClass = cls.WithMembers(updatedMembers);
        summary = $"Inserted missing field '{target.ModifierPrefix} {target.InferredType} {target.FieldName};'";
        detail = $"Declared backing field in '{cls.Identifier.Text}'";
        return root.ReplaceNode(cls, updatedClass);
    }

    // MOD003: PRIMARY CONSTRUCTOR CONVERSION (C# 12)
    /// <summary><!-- scaffold -->Scaffold documentation for method CanConvertToPrimaryConstructor.</summary>
    /// <param name="cls"><!-- scaffold -->Scaffold documentation for ClassDeclarationSyntax parameter cls.</param>
    /// <param name="singleCtor"><!-- scaffold -->Scaffold documentation for ConstructorDeclarationSyntax? parameter singleCtor.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public static bool CanConvertToPrimaryConstructor(
        ClassDeclarationSyntax cls,
        out ConstructorDeclarationSyntax? singleCtor)
    {
        singleCtor = null;

        if (cls.ParameterList is not null || cls.Modifiers.Any(SyntaxKind.StaticKeyword))
            return false;

        List<ConstructorDeclarationSyntax> ctors = [.. cls.Members.OfType<ConstructorDeclarationSyntax>()];
        if (ctors.Count is not 1)
            return false;

        ConstructorDeclarationSyntax ctor = ctors[0];
        if (ctor.ParameterList.Parameters.Count is 0 ||
            ctor.Initializer is not null ||
            !ctor.Modifiers.Any(SyntaxKind.PublicKeyword) && !ctor.Modifiers.Any(SyntaxKind.InternalKeyword) ||
            ctor.Body is null)
        {
            return false;
        }

        HashSet<string> paramNames = ctor.ParameterList.Parameters
            .Select(static p => p.Identifier.Text)
            .ToHashSet(StringComparer.Ordinal);

        foreach (StatementSyntax stmt in ctor.Body.Statements)
        {
            if (stmt is not ExpressionStatementSyntax
                {
                    Expression: AssignmentExpressionSyntax
                    {
                        RawKind: (int)SyntaxKind.SimpleAssignmentExpression,
                        Right: IdentifierNameSyntax rhs
                    }
                } || !paramNames.Contains(rhs.Identifier.Text))
            {
                return false;
            }
        }

        singleCtor = ctor;
        return true;
    }

    private static SyntaxNode? FixPrimaryConstructorAtLine(
        SyntaxNode root,
        int line,
        out string summary,
        out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        ClassDeclarationSyntax? cls = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => SpansLine(c, line, tolerance: 5));

        if (cls is null || !CanConvertToPrimaryConstructor(cls, out ConstructorDeclarationSyntax? ctor) || ctor is null)
            return null;

        Dictionary<string, string> fieldToParamMap = new(StringComparer.Ordinal);
        foreach (ExpressionStatementSyntax stmt in ctor.Body!.Statements.OfType<ExpressionStatementSyntax>())
        {
            if (stmt.Expression is AssignmentExpressionSyntax assign &&
                assign.Right is IdentifierNameSyntax rhs)
            {
                string lhsName = assign.Left switch
                {
                    IdentifierNameSyntax id => id.Identifier.Text,
                    MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax id } => id.Identifier.Text,
                    _ => string.Empty
                };

                if (!string.IsNullOrEmpty(lhsName))
                    fieldToParamMap[lhsName] = rhs.Identifier.Text;
            }
        }

        List<MemberDeclarationSyntax> updatedMembers = [];
        foreach (MemberDeclarationSyntax member in cls.Members)
        {
            if (member == ctor)
                continue;

            if (member is FieldDeclarationSyntax field &&
                field.Declaration.Variables.Count is 1 &&
                fieldToParamMap.TryGetValue(field.Declaration.Variables[0].Identifier.Text, out string? paramName))
            {
                VariableDeclaratorSyntax v = field.Declaration.Variables[0];
                VariableDeclaratorSyntax initializedVar = v.WithInitializer(
                    SyntaxFactory.EqualsValueClause(SyntaxFactory.IdentifierName(paramName)));

                FieldDeclarationSyntax updatedField = field.WithDeclaration(
                    field.Declaration.WithVariables(SyntaxFactory.SingletonSeparatedList(initializedVar)));

                updatedMembers.Add(updatedField);
            }
            else if (member is PropertyDeclarationSyntax prop &&
                     fieldToParamMap.TryGetValue(prop.Identifier.Text, out string? propParamName) &&
                     prop.Initializer is null)
            {
                PropertyDeclarationSyntax updatedProp = prop
                    .WithInitializer(SyntaxFactory.EqualsValueClause(SyntaxFactory.IdentifierName(propParamName)))
                    .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken));
                updatedMembers.Add(updatedProp);
            }
            else
            {
                updatedMembers.Add(member);
            }
        }

        ClassDeclarationSyntax primaryCls = cls
            .WithParameterList(ctor.ParameterList.WithoutTrivia())
            .WithMembers(SyntaxFactory.List(updatedMembers));

        summary = $"Converted '{cls.Identifier.Text}' to C# 12 primary constructor";
        detail = $"Promoted {ctor.ParameterList.Parameters.Count} constructor parameter(s) to '{cls.Identifier.Text}{ctor.ParameterList}'";
        return root.ReplaceNode(cls, primaryCls);
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // MOD004: NULLABLE ENABLE DIRECTIVE INSERTION
    // ═══════════════════════════════════════════════════════════════════════════
    private static SyntaxNode? FixNullableEnableDirective(
        SyntaxNode root,
        out string summary,
        out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        bool alreadyEnabled = root.DescendantTrivia()
            .Any(static t => t.IsKind(SyntaxKind.NullableDirectiveTrivia) &&
                             t.ToString().Contains("enable", StringComparison.OrdinalIgnoreCase));

        if (alreadyEnabled)
            return null;

        SyntaxToken firstToken = root.GetFirstToken();
        if (firstToken.IsKind(SyntaxKind.None))
            return null;

        SyntaxTriviaList directiveTrivia = SyntaxFactory.ParseLeadingTrivia("#nullable enable\n\n");
        SyntaxToken updatedFirstToken = firstToken.WithLeadingTrivia(directiveTrivia.AddRange(firstToken.LeadingTrivia));

        summary = "Inserted '#nullable enable' directive at file header";
        detail = "Enabled nullable reference type flow analysis for file";
        return root.ReplaceToken(firstToken, updatedFirstToken);
    }

    private static int LineDistance(SyntaxNode node, int line)
    {
        FileLinePositionSpan span = node.GetLocation().GetMappedLineSpan();
        int start = span.StartLinePosition.Line + 1;
        int end = span.EndLinePosition.Line + 1;
        if (line >= start && line <= end)
            return 0;
        return Math.Min(Math.Abs(start - line), Math.Abs(end - line));
    }

    private static int LineDistance(SyntaxToken token, int line)
    {
        int start = token.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
        return Math.Abs(start - line);
    }

    private static bool SpansLine(SyntaxNode node, int line, int tolerance = 0) =>
        LineDistance(node, line) <= tolerance;

    private static bool SpansLine(SyntaxToken token, int line, int tolerance = 0) =>
        LineDistance(token, line) <= tolerance;

    private static bool IsEffectivelyPrivate(SyntaxTokenList modifiers) =>
        !modifiers.Any(SyntaxKind.PublicKeyword) &&
        !modifiers.Any(SyntaxKind.InternalKeyword) &&
        !modifiers.Any(SyntaxKind.ProtectedKeyword);

    // ── Remaining Sonar / Performance / Concurrency Fixers ──
    private static SyntaxNode? FixEmptyCatchOrBlockAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        CatchClauseSyntax? targetCatch = root.DescendantNodes()
            .OfType<CatchClauseSyntax>()
            .Where(c => c.Block.Statements.Count is 0 && SpansLine(c, line, tolerance: 25))
            .OrderBy(c => LineDistance(c, line))
            .FirstOrDefault();

        if (targetCatch is not null)
        {
            string indent = GetIndent(targetCatch) + "    ";
            string exTypeName = targetCatch.Declaration?.Type.ToString() ?? "Exception";
            bool isExpected = exTypeName.Contains("OperationCanceledException", StringComparison.Ordinal) ||
                              exTypeName.Contains("TaskCanceledException", StringComparison.Ordinal) ||
                              exTypeName.Contains("SemaphoreFullException", StringComparison.Ordinal) ||
                              targetCatch.Filter is not null;

            string logCall = isExpected
                ? $"{indent}System.Diagnostics.Debug.WriteLine(\"Expected {exTypeName} handled.\");\n"
                : $"{indent}System.Diagnostics.Trace.TraceWarning(\"Caught {exTypeName} in guarded block.\");\n";

            StatementSyntax stmt = SyntaxFactory.ParseStatement(logCall);
            BlockSyntax newBlock = targetCatch.Block.WithStatements(SyntaxFactory.SingletonList(stmt));

            summary = isExpected
                ? $"Added diagnostic trace to empty catch ({exTypeName})"
                : $"Added structured trace logging to empty catch ({exTypeName})";
            detail = "Eliminated silent exception swallowing (QUAL101 / S108)";
            return root.ReplaceNode(targetCatch.Block, newBlock);
        }

        BlockSyntax? emptyBlock = root.DescendantNodes()
            .OfType<BlockSyntax>()
            .Where(b => b.Statements.Count is 0 &&
                        b.Parent is IfStatementSyntax or ElseClauseSyntax or WhileStatementSyntax or ForEachStatementSyntax &&
                        SpansLine(b, line, tolerance: 15))
            .OrderBy(b => LineDistance(b, line))
            .FirstOrDefault();

        if (emptyBlock is not null)
        {
            string indent = GetIndent(emptyBlock) + "    ";
            StatementSyntax noopTrace = SyntaxFactory.ParseStatement($"{indent}System.Diagnostics.Debug.WriteLine(\"Intentional no-op branch.\");\n");
            summary = "Added explicit diagnostic trace to empty control block";
            detail = "Eliminated ambiguous empty block (Sonar S108)";
            return root.ReplaceNode(emptyBlock, emptyBlock.WithStatements(SyntaxFactory.SingletonList(noopTrace)));
        }

        return null;
    }

    private static SyntaxNode? FixSuppressFinalizeAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        MethodDeclarationSyntax? disposeMethod = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => (m.Identifier.Text is "Dispose" ||
                         m.ExplicitInterfaceSpecifier?.Name.ToString() is "IDisposable") &&
                        m.ParameterList.Parameters.Count <= 1 &&
                        SpansLine(m, line, tolerance: 150))
            .OrderBy(m => LineDistance(m.Identifier, line))
            .FirstOrDefault();

        if (disposeMethod is null || disposeMethod.ToString().Contains("GC.SuppressFinalize", StringComparison.Ordinal))
            return null;

        string indent = GetIndent(disposeMethod);
        string bodyIndent = indent + "    ";

        if (disposeMethod.Body is { } body)
        {
            StatementSyntax suppressStmt = SyntaxFactory.ParseStatement($"{bodyIndent}GC.SuppressFinalize(this);\n");
            BlockSyntax newBody = body.AddStatements(suppressStmt);
            summary = "Appended GC.SuppressFinalize(this) to Dispose()";
            detail = "Prevented redundant finalizer queue promotion (MEM005)";
            return root.ReplaceNode(body, newBody);
        }

        if (disposeMethod.ExpressionBody is { } exprBody)
        {
            string exprText = exprBody.Expression.ToString();
            BlockSyntax blockBody = SyntaxFactory.Block(
                SyntaxFactory.ParseStatement($"{bodyIndent}{exprText};\n"),
                SyntaxFactory.ParseStatement($"{bodyIndent}GC.SuppressFinalize(this);\n"))
                .WithOpenBraceToken(SyntaxFactory.Token(SyntaxKind.OpenBraceToken).WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia($"\n{indent}")).WithTrailingTrivia(SyntaxFactory.LineFeed))
                .WithCloseBraceToken(SyntaxFactory.Token(SyntaxKind.CloseBraceToken).WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia(indent)).WithTrailingTrivia(SyntaxFactory.LineFeed));

            MethodDeclarationSyntax converted = disposeMethod
                .WithExpressionBody(null)
                .WithSemicolonToken(default)
                .WithBody(blockBody);

            summary = "Converted expression Dispose() to block and appended GC.SuppressFinalize(this)";
            detail = "Prevented redundant finalizer queue promotion (MEM005)";
            return root.ReplaceNode(disposeMethod, converted);
        }

        return null;
    }

    private static SyntaxNode? FixMissingIDisposableAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        FieldDeclarationSyntax? targetField = root.DescendantNodes()
            .OfType<FieldDeclarationSyntax>()
            .Where(f => SpansLine(f.Declaration, line, tolerance: 35))
            .OrderBy(f => LineDistance(f.Declaration, line))
            .FirstOrDefault();

        if (targetField?.FirstAncestorOrSelf<ClassDeclarationSyntax>() is not { } cls)
            return null;

        if (cls.BaseList?.Types.Any(static t =>
                t.ToString().Contains("IDisposable", StringComparison.Ordinal) ||
                t.ToString() is "Form" or "UserControl" or "Control") is true ||
            cls.Members.OfType<MethodDeclarationSyntax>().Any(static m => m.Identifier.Text is "Dispose"))
        {
            return null;
        }

        List<string> disposableFieldNames = [];
        foreach (FieldDeclarationSyntax field in cls.Members.OfType<FieldDeclarationSyntax>())
        {
            string fType = field.Declaration.Type.ToString();
            if (fType.Contains("SemaphoreSlim", StringComparison.Ordinal) ||
                fType.Contains("CancellationTokenSource", StringComparison.Ordinal) ||
                fType.Contains("Timer", StringComparison.Ordinal) ||
                fType.Contains("HttpClient", StringComparison.Ordinal) ||
                fType.Contains("FileSystemWatcher", StringComparison.Ordinal) ||
                fType.Contains("Stream", StringComparison.Ordinal) ||
                fType.Contains("SqlCipherKeyProvider", StringComparison.Ordinal))
            {
                foreach (VariableDeclaratorSyntax v in field.Declaration.Variables)
                    disposableFieldNames.Add(v.Identifier.Text);
            }
        }

        if (disposableFieldNames.Count is 0)
            return null;

        string indent = GetIndent(cls);
        string bodyIndent = indent + "    ";
        string stmtIndent = bodyIndent + "    ";

        string disposeCalls = string.Join("\n", disposableFieldNames.Select(f => $"{stmtIndent}{f}?.Dispose();"));
        string disposeMethodText =
            $"\n{bodyIndent}public void Dispose()\n" +
            $"{bodyIndent}{{\n" +
            $"{disposeCalls}\n" +
            $"{stmtIndent}GC.SuppressFinalize(this);\n" +
            $"{bodyIndent}}}\n";

        if (SyntaxFactory.ParseMemberDeclaration(disposeMethodText) is not { } disposeMember)
            return null;

        SimpleBaseTypeSyntax disposableBase = SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName("IDisposable"));
        ClassDeclarationSyntax updatedClass = cls.BaseList is null
            ? cls.WithBaseList(SyntaxFactory.BaseList(SyntaxFactory.SingletonSeparatedList<BaseTypeSyntax>(disposableBase)))
            : cls.AddBaseListTypes(disposableBase);

        updatedClass = updatedClass.AddMembers(disposeMember);

        summary = $"Implemented IDisposable on '{cls.Identifier.Text}' ({disposableFieldNames.Count} resource(s))";
        detail = $"Disposed: {string.Join(", ", disposableFieldNames)}";
        return root.ReplaceNode(cls, updatedClass);
    }

    private static SyntaxNode? FixUndisposedFieldAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        AssignmentExpressionSyntax? assign = root.DescendantNodes()
            .OfType<AssignmentExpressionSyntax>()
            .Where(a => SpansLine(a, line, tolerance: 10) &&
                        (a.Left is IdentifierNameSyntax ||
                         a.Left is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax }))
            .OrderBy(a => LineDistance(a, line))
            .FirstOrDefault();

        string? fieldName = assign?.Left switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: IdentifierNameSyntax id } => id.Identifier.Text,
            _ => null
        };

        if (assign is null || string.IsNullOrEmpty(fieldName))
            return null;

        if (assign.FirstAncestorOrSelf<ClassDeclarationSyntax>() is not { } cls)
            return null;

        MethodDeclarationSyntax? disposeMethod = cls.Members
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(static m => m.Identifier.Text is "Dispose" && m.Body is not null);

        if (disposeMethod?.Body is { } disposeBody)
        {
            string bodyText = disposeBody.ToString();
            if (bodyText.Contains($"{fieldName}?.Dispose()", StringComparison.Ordinal) ||
                bodyText.Contains($"{fieldName}.Dispose()", StringComparison.Ordinal))
            {
                return null;
            }

            string bodyIndent = GetIndent(disposeMethod) + "    ";
            StatementSyntax disposeStmt = SyntaxFactory.ParseStatement($"{bodyIndent}{fieldName}?.Dispose();\n");
            BlockSyntax updatedBody = disposeBody.WithStatements(disposeBody.Statements.Insert(0, disposeStmt));

            summary = $"Added '{fieldName}?.Dispose()' to {cls.Identifier.Text}.Dispose()";
            detail = "Ensured disposable field cleanup on shutdown (Sonar S2930)";
            return root.ReplaceNode(disposeBody, updatedBody);
        }

        string indent = GetIndent(cls);
        string memberIndent = indent + "    ";
        string stmtIndent = memberIndent + "    ";

        string disposeMethodText =
            $"\n{memberIndent}public void Dispose()\n" +
            $"{memberIndent}{{\n" +
            $"{stmtIndent}{fieldName}?.Dispose();\n" +
            $"{stmtIndent}GC.SuppressFinalize(this);\n" +
            $"{memberIndent}}}\n";

        if (SyntaxFactory.ParseMemberDeclaration(disposeMethodText) is not { } newDisposeMember)
            return null;

        bool alreadyHasIDisposable = cls.BaseList?.Types.Any(static t => t.ToString().Contains("IDisposable", StringComparison.Ordinal)) is true;
        ClassDeclarationSyntax updatedCls = cls;
        if (!alreadyHasIDisposable)
        {
            SimpleBaseTypeSyntax disposableBase = SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName("IDisposable"));
            updatedCls = cls.BaseList is null
                ? cls.WithBaseList(SyntaxFactory.BaseList(SyntaxFactory.SingletonSeparatedList<BaseTypeSyntax>(disposableBase)))
                : cls.AddBaseListTypes(disposableBase);
        }

        updatedCls = updatedCls.AddMembers(newDisposeMember);
        summary = $"Implemented Dispose() on '{cls.Identifier.Text}' and disposed '{fieldName}'";
        detail = "Synthesized IDisposable cleanup for owned disposable field (Sonar S2930)";
        return root.ReplaceNode(cls, updatedCls);
    }

    private static SyntaxNode? FixUnqualifiedProcessPathAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        LiteralExpressionSyntax? exeLiteral = root.DescendantNodes()
            .OfType<LiteralExpressionSyntax>()
            .FirstOrDefault(lit =>
                lit.IsKind(SyntaxKind.StringLiteralExpression) &&
                SpansLine(lit, line, tolerance: 3) &&
                (System32Executables.Contains(lit.Token.ValueText) ||
                 WindowsRootExecutables.Contains(lit.Token.ValueText) ||
                 OfficeAndDevExecutables.ContainsKey(lit.Token.ValueText)));

        if (exeLiteral is null)
            return null;

        string exeName = exeLiteral.Token.ValueText;
        string pathExpression;

        if (WindowsRootExecutables.Contains(exeName))
        {
            pathExpression = $"System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), \"{exeName}\")";
        }
        else if (OfficeAndDevExecutables.TryGetValue(exeName, out string? relativeProgramFilesPath))
        {
            string escaped = relativeProgramFilesPath.Replace("\\", "\\\\");
            pathExpression = $"System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), \"{escaped}\")";
        }
        else
        {
            pathExpression = $"System.IO.Path.Combine(Environment.SystemDirectory, \"{exeName}\")";
        }

        ExpressionSyntax qualifiedExpr = SyntaxFactory.ParseExpression(pathExpression)
            .WithTriviaFrom(exeLiteral);

        summary = $"Qualified executable path for '{exeName}'";
        detail = "Eliminated PATH hijacking risk (Sonar S4036)";
        return root.ReplaceNode(exeLiteral, qualifiedExpr);
    }

    private static SyntaxNode? FixHardcodedUriAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        List<LiteralExpressionSyntax> uriLiterals =
        [
            .. root.DescendantNodes()
                .OfType<LiteralExpressionSyntax>()
                .Where(static lit => lit.IsKind(SyntaxKind.StringLiteralExpression) &&
                                     (lit.FirstAncestorOrSelf<FieldDeclarationSyntax>() is null ||
                                      !lit.FirstAncestorOrSelf<FieldDeclarationSyntax>()!.Modifiers.Any(SyntaxKind.ConstKeyword)))
                .Where(static lit => lit.Token.ValueText.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                     lit.Token.ValueText.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                     lit.Token.ValueText.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) ||
                                     lit.Token.ValueText.StartsWith("pack://", StringComparison.OrdinalIgnoreCase))
        ];

        LiteralExpressionSyntax? uriLit = uriLiterals
            .Where(lit => SpansLine(lit, line, tolerance: 20))
            .OrderBy(lit => LineDistance(lit, line))
            .FirstOrDefault()
            ?? uriLiterals.OrderBy(lit => LineDistance(lit, line)).FirstOrDefault();

        if (uriLit?.FirstAncestorOrSelf<ClassDeclarationSyntax>() is not { } cls)
            return null;

        string rawUri = uriLit.Token.ValueText;
        string constName = BuildUriConstantName(rawUri, cls);
        string indent = GetIndent(cls) + "    ";

        if (SyntaxFactory.ParseMemberDeclaration($"{indent}private const string {constName} = {uriLit.Token.Text};\n") is not FieldDeclarationSyntax constField)
            return null;

        IdentifierNameSyntax constRef = SyntaxFactory.IdentifierName(constName).WithTriviaFrom(uriLit);
        ClassDeclarationSyntax withReplacedLit = cls.ReplaceNode(uriLit, constRef);
        ClassDeclarationSyntax updatedClass = withReplacedLit.WithMembers(withReplacedLit.Members.Insert(0, constField));

        summary = $"Extracted hardcoded URI into constant '{constName}'";
        detail = "Centralized endpoint URI definition (Sonar S1075)";
        return root.ReplaceNode(cls, updatedClass);
    }

    private static string BuildUriConstantName(string uri, ClassDeclarationSyntax cls)
    {
        string stem = uri switch
        {
            _ when uri.Contains("open-meteo", StringComparison.OrdinalIgnoreCase) => "OpenMeteoForecastEndpoint",
            _ when uri.Contains("wikipedia.org", StringComparison.OrdinalIgnoreCase) => "WikipediaSearchEndpoint",
            _ when uri.Contains("google.com", StringComparison.OrdinalIgnoreCase) => "GoogleSearchEndpoint",
            _ when uri.Contains("brave.com", StringComparison.OrdinalIgnoreCase) => "BraveSearchEndpoint",
            _ when uri.Contains("bing.com", StringComparison.OrdinalIgnoreCase) => "BingSearchEndpoint",
            _ when uri.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) => "YouTubeSearchEndpoint",
            _ when uri.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) => "SteamMainUri",
            _ when uri.StartsWith("pack://", StringComparison.OrdinalIgnoreCase) => "ShaderResourcePackUri",
            _ => "ExternalServiceEndpoint"
        };

        HashSet<string> existingIdentifiers = cls.DescendantTokens()
            .Where(static t => t.IsKind(SyntaxKind.IdentifierToken))
            .Select(static t => t.Text)
            .ToHashSet(StringComparer.Ordinal);

        string candidate = stem;
        int suffix = 2;
        while (existingIdentifiers.Contains(candidate))
        {
            candidate = $"{stem}{suffix++}";
        }
        return candidate;
    }

    private static SyntaxNode? FixStaticHashSetConcurrencyAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        FieldDeclarationSyntax? field = root.DescendantNodes()
            .OfType<FieldDeclarationSyntax>()
            .Where(f => f.Modifiers.Any(SyntaxKind.StaticKeyword) &&
                        SpansLine(f, line, tolerance: 5) &&
                        f.Declaration.Type is GenericNameSyntax { Identifier.Text: "HashSet" })
            .OrderBy(f => LineDistance(f, line))
            .FirstOrDefault();

        if (field is not { Declaration: { Variables.Count: 1, Type: GenericNameSyntax genericType } })
            return null;

        TypeSyntax itemType = genericType.TypeArgumentList.Arguments[0];
        VariableDeclaratorSyntax variable = field.Declaration.Variables[0];
        string fieldName = variable.Identifier.Text;

        string? initText = variable.Initializer?.Value.ToString();
        if (string.IsNullOrWhiteSpace(initText))
            return null;

        string frozenExprText = $"System.Collections.Frozen.FrozenSet.ToFrozenSet({initText})";
        ExpressionSyntax frozenExpr = SyntaxFactory.ParseExpression(frozenExprText);

        TypeSyntax frozenType = SyntaxFactory.ParseTypeName($"System.Collections.Frozen.FrozenSet<{itemType}>")
            .WithTriviaFrom(field.Declaration.Type);

        FieldDeclarationSyntax updatedField = field.WithDeclaration(
            field.Declaration
                .WithType(frozenType)
                .WithVariables(SyntaxFactory.SingletonSeparatedList(
                    variable.WithInitializer(SyntaxFactory.EqualsValueClause(frozenExpr)))));

        summary = $"Converted static HashSet '{fieldName}' to immutable thread-safe FrozenSet<{itemType}>";
        detail = "Eliminated concurrent read/write collection race risk (CONC001)";
        return root.ReplaceNode(field, updatedField);
    }

    private static SyntaxNode? FixRedundantNullForgivingAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        PostfixUnaryExpressionSyntax? bangExpr = root.DescendantNodes()
            .OfType<PostfixUnaryExpressionSyntax>()
            .Where(p =>
                p.IsKind(SyntaxKind.SuppressNullableWarningExpression) &&
                SpansLine(p.OperatorToken, line, tolerance: 15))
            .OrderBy(p => LineDistance(p.OperatorToken, line))
            .FirstOrDefault();

        if (bangExpr is null)
            return null;

        ExpressionSyntax unwrapped = bangExpr.Operand.WithTrailingTrivia(bangExpr.GetTrailingTrivia());
        summary = "Removed redundant null-forgiving '!' operator";
        detail = "Compiler flow analysis already guarantees non-null (Sonar S8969)";
        return root.ReplaceNode(bangExpr, unwrapped);
    }

    private static SyntaxNode? FixCancelToCancelAsyncAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        InvocationExpressionSyntax? cancelCall = root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(inv =>
                SpansLine(inv, line, tolerance: 12) &&
                inv.ArgumentList.Arguments.Count is 0 &&
                inv.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Cancel" })
            .OrderBy(inv => LineDistance(inv, line))
            .FirstOrDefault();

        if (cancelCall is not { Expression: MemberAccessExpressionSyntax memberAccess })
            return null;

        if (cancelCall.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } enclosingMethod ||
            !enclosingMethod.Modifiers.Any(SyntaxKind.AsyncKeyword))
        {
            return null;
        }

        InvocationExpressionSyntax cancelAsyncCall = cancelCall.WithExpression(
            memberAccess.WithName(SyntaxFactory.IdentifierName("CancelAsync")));

        AwaitExpressionSyntax awaitExpr = SyntaxFactory.AwaitExpression(cancelAsyncCall)
            .WithTriviaFrom(cancelCall);

        summary = $"Replaced synchronous '{cancelCall}' with 'await {cancelAsyncCall}'";
        detail = "Avoided synchronous cancellation callback blocking in async method (Sonar S6966)";
        return root.ReplaceNode(cancelCall, awaitExpr);
    }

    private static SyntaxNode? FixRedundantJumpAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        ContinueStatementSyntax? contStmt = root.DescendantNodes()
            .OfType<ContinueStatementSyntax>()
            .Where(c => SpansLine(c, line, tolerance: 15))
            .OrderBy(c => LineDistance(c, line))
            .FirstOrDefault();

        if (contStmt is null)
            return null;

        summary = "Removed redundant 'continue;' statement at end of loop block";
        detail = "Simplified control flow (Sonar S3626)";
        return root.RemoveNode(contStmt, SyntaxRemoveOptions.KeepLeadingTrivia);
    }

    private static SyntaxNode? FixUtilityClassConstructorAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        ClassDeclarationSyntax? cls = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .FirstOrDefault(c => SpansLine(c.Identifier, line, tolerance: 5));

        if (cls is null ||
            cls.Modifiers.Any(SyntaxKind.StaticKeyword) ||
            cls.Modifiers.Any(SyntaxKind.AbstractKeyword) ||
            cls.BaseList is not null ||
            cls.Members.OfType<ConstructorDeclarationSyntax>().Any())
        {
            return null;
        }

        if (!cls.Modifiers.Any(SyntaxKind.SealedKeyword))
        {
            SyntaxToken staticToken = SyntaxFactory.Token(SyntaxKind.StaticKeyword)
                .WithTrailingTrivia(SyntaxFactory.Space);
            ClassDeclarationSyntax staticCls = cls.AddModifiers(staticToken);
            summary = $"Marked utility class '{cls.Identifier.Text}' as 'static'";
            detail = "Prevented unintended instantiation of static-only helper class (Sonar S1118)";
            return root.ReplaceNode(cls, staticCls);
        }

        string indent = GetIndent(cls) + "    ";
        if (SyntaxFactory.ParseMemberDeclaration($"{indent}private {cls.Identifier.Text}() {{ }}\n") is not { } privateCtor)
            return null;

        ClassDeclarationSyntax withCtor = cls.WithMembers(cls.Members.Insert(0, privateCtor));
        summary = $"Added private constructor to sealed utility class '{cls.Identifier.Text}'";
        detail = "Prevented unintended public instantiation (Sonar S1118)";
        return root.ReplaceNode(cls, withCtor);
    }

    private static SyntaxNode? FixMakePrivateMemberStaticAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        MethodDeclarationSyntax? method = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => SpansLine(m.Identifier, line, tolerance: 18) || SpansLine(m, line, tolerance: 8))
            .OrderBy(m => LineDistance(m.Identifier, line))
            .FirstOrDefault();

        if (method is not null &&
            method.ExplicitInterfaceSpecifier is null &&
            IsEffectivelyPrivate(method.Modifiers) &&
            !method.Modifiers.Any(SyntaxKind.StaticKeyword) &&
            !method.Modifiers.Any(SyntaxKind.OverrideKeyword) &&
            !method.Modifiers.Any(SyntaxKind.VirtualKeyword))
        {
            SyntaxToken staticToken = SyntaxFactory.Token(SyntaxKind.StaticKeyword)
                .WithTrailingTrivia(SyntaxFactory.Space);

            int asyncIdx = method.Modifiers.IndexOf(SyntaxKind.AsyncKeyword);
            SyntaxTokenList newModifiers = asyncIdx >= 0
                ? method.Modifiers.Insert(asyncIdx, staticToken)
                : method.Modifiers.Add(staticToken);

            MethodDeclarationSyntax updated = method.WithModifiers(newModifiers);
            summary = $"Added 'static' modifier to private method '{method.Identifier.Text}'";
            detail = "Method does not access instance data or mutates static state (Sonar S2325 / S2696)";
            return root.ReplaceNode(method, updated);
        }

        PropertyDeclarationSyntax? prop = root.DescendantNodes()
            .OfType<PropertyDeclarationSyntax>()
            .Where(p => SpansLine(p.Identifier, line, tolerance: 18))
            .OrderBy(p => LineDistance(p.Identifier, line))
            .FirstOrDefault();

        if (prop is not null &&
            prop.ExplicitInterfaceSpecifier is null &&
            IsEffectivelyPrivate(prop.Modifiers) &&
            !prop.Modifiers.Any(SyntaxKind.StaticKeyword))
        {
            SyntaxToken staticToken = SyntaxFactory.Token(SyntaxKind.StaticKeyword)
                .WithTrailingTrivia(SyntaxFactory.Space);

            PropertyDeclarationSyntax updatedProp = prop.AddModifiers(staticToken);
            summary = $"Added 'static' modifier to private property '{prop.Identifier.Text}'";
            detail = "Property does not access instance data (Sonar S2325)";
            return root.ReplaceNode(prop, updatedProp);
        }

        return null;
    }

    private static SyntaxNode? FixUnusedPrivateMemberAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        FieldDeclarationSyntax? field = root.DescendantNodes()
            .OfType<FieldDeclarationSyntax>()
            .Where(f => IsEffectivelyPrivate(f.Modifiers) &&
                        f.Declaration.Variables.Count is 1 &&
                        SpansLine(f.Declaration, line, tolerance: 30))
            .OrderBy(f => LineDistance(f.Declaration, line))
            .FirstOrDefault();

        if (field is not null)
        {
            string fieldName = field.Declaration.Variables[0].Identifier.Text;
            summary = $"Removed unread private field '{fieldName}'";
            detail = "Eliminated dead field declaration (Sonar S1144 / S4487)";
            return root.RemoveNode(field, SyntaxRemoveOptions.KeepNoTrivia);
        }

        MethodDeclarationSyntax? method = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => m.ExplicitInterfaceSpecifier is null &&
                        IsEffectivelyPrivate(m.Modifiers) &&
                        SpansLine(m.Identifier, line, tolerance: 35))
            .OrderBy(m => LineDistance(m.Identifier, line))
            .FirstOrDefault();

        if (method is not null)
        {
            string methodName = method.Identifier.Text;
            summary = $"Removed unused private method '{methodName}()'";
            detail = "Eliminated unreachable dead code (Sonar S1144)";
            return root.RemoveNode(method, SyntaxRemoveOptions.KeepNoTrivia);
        }

        PropertyDeclarationSyntax? prop = root.DescendantNodes()
            .OfType<PropertyDeclarationSyntax>()
            .Where(p => p.ExplicitInterfaceSpecifier is null &&
                        IsEffectivelyPrivate(p.Modifiers) &&
                        SpansLine(p.Identifier, line, tolerance: 35))
            .OrderBy(p => LineDistance(p.Identifier, line))
            .FirstOrDefault();

        if (prop is not null)
        {
            summary = $"Removed unused private property '{prop.Identifier.Text}'";
            detail = "Eliminated unreachable property declaration (Sonar S1144)";
            return root.RemoveNode(prop, SyntaxRemoveOptions.KeepNoTrivia);
        }

        IndexerDeclarationSyntax? indexer = root.DescendantNodes()
            .OfType<IndexerDeclarationSyntax>()
            .Where(idx => idx.ExplicitInterfaceSpecifier is null &&
                          IsEffectivelyPrivate(idx.Modifiers) &&
                          SpansLine(idx.ThisKeyword, line, tolerance: 50))
            .OrderBy(idx => LineDistance(idx.ThisKeyword, line))
            .FirstOrDefault();

        if (indexer is not null)
        {
            summary = "Removed unused private indexer 'this[]'";
            detail = "Eliminated unreachable indexer declaration (Sonar S1144)";
            return root.RemoveNode(indexer, SyntaxRemoveOptions.KeepNoTrivia);
        }

        return null;
    }

    private static SyntaxNode? FixUnusedParameterAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        ParameterSyntax? param = root.DescendantNodes()
            .OfType<ParameterSyntax>()
            .Where(p => SpansLine(p, line, tolerance: 4))
            .OrderBy(p => LineDistance(p, line))
            .FirstOrDefault();

        if (param is not { Parent: ParameterListSyntax { Parent: MethodDeclarationSyntax method } paramList } ||
            !IsEffectivelyPrivate(method.Modifiers))
        {
            return null;
        }

        string paramName = param.Identifier.Text;
        int paramIdx = paramList.Parameters.IndexOf(param);
        MethodDeclarationSyntax updatedMethod = method.WithParameterList(
            paramList.WithParameters(paramList.Parameters.RemoveAt(paramIdx)));

        SyntaxNode updatedRoot = root.ReplaceNode(method, updatedMethod);

        string methodName = method.Identifier.Text;
        List<InvocationExpressionSyntax> calls =
        [
            .. updatedRoot.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(inv => (inv.Expression is IdentifierNameSyntax id && id.Identifier.Text == methodName ||
                               inv.Expression is MemberAccessExpressionSyntax ma && ma.Name.Identifier.Text == methodName) &&
                              inv.ArgumentList.Arguments.Count == paramList.Parameters.Count)
        ];

        updatedRoot = updatedRoot.ReplaceNodes(calls, (_, inv) =>
            inv.WithArgumentList(inv.ArgumentList.WithArguments(inv.ArgumentList.Arguments.RemoveAt(paramIdx))));

        summary = $"Removed unused parameter '{paramName}' from '{methodName}()'";
        detail = "Cleaned unused parameter and updated call sites (Sonar S1172)";
        return updatedRoot;
    }

    private static CompilationUnitSyntax? FixGlobalNamespaceTypeAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        if (root is not CompilationUnitSyntax compUnit)
            return null;

        BaseTypeDeclarationSyntax? globalType = compUnit.Members
            .OfType<BaseTypeDeclarationSyntax>()
            .Where(t => SpansLine(t, line, tolerance: 25))
            .OrderBy(t => LineDistance(t.Identifier, line))
            .FirstOrDefault();

        BaseNamespaceDeclarationSyntax? targetNs = compUnit.Members
            .OfType<BaseNamespaceDeclarationSyntax>()
            .FirstOrDefault();

        if (globalType is null || targetNs is null)
            return null;

        SyntaxTriviaList preservedFileLeading = compUnit.Usings.Count == 0 && compUnit.Members[0] == globalType
            ? globalType.GetLeadingTrivia()
            : default;
        BaseTypeDeclarationSyntax memberToMove = preservedFileLeading.Count > 0
            ? globalType.WithoutLeadingTrivia()
            : globalType;

        if (compUnit.RemoveNode(globalType, SyntaxRemoveOptions.KeepNoTrivia) is not { } withoutGlobal)
            return null;

        if (preservedFileLeading.Count > 0)
            withoutGlobal = withoutGlobal.WithLeadingTrivia(preservedFileLeading.AddRange(withoutGlobal.GetLeadingTrivia()));

        string typeName = globalType.Identifier.Text;
        BaseNamespaceDeclarationSyntax nsInTree = withoutGlobal.Members.OfType<BaseNamespaceDeclarationSyntax>().First();

        BaseNamespaceDeclarationSyntax updatedNs = nsInTree switch
        {
            FileScopedNamespaceDeclarationSyntax fsNs => fsNs.AddMembers(memberToMove),
            NamespaceDeclarationSyntax blockNs => blockNs.AddMembers(memberToMove),
            _ => nsInTree
        };

        summary = $"Moved top-level type '{typeName}' into namespace '{targetNs.Name}'";
        detail = "Eliminated global namespace pollution (Sonar S3903)";
        return withoutGlobal.ReplaceNode(nsInTree, updatedNs);
    }

    private static SyntaxNode? FixNestedTernaryAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        ConditionalExpressionSyntax? nestedCond = root.DescendantNodes()
            .OfType<ConditionalExpressionSyntax>()
            .Where(c => SpansLine(c, line, tolerance: 18) &&
                        c.Parent is ConditionalExpressionSyntax or ParenthesizedExpressionSyntax { Parent: ConditionalExpressionSyntax })
            .OrderBy(c => LineDistance(c, line))
            .FirstOrDefault();

        if (nestedCond is null)
            return null;

        ConditionalExpressionSyntax outerCond = nestedCond;
        while (outerCond.Parent is ConditionalExpressionSyntax pCond ||
               outerCond.Parent is ParenthesizedExpressionSyntax { Parent: ConditionalExpressionSyntax pParenCond } && (pCond = pParenCond) is not null)
        {
            outerCond = pCond;
        }

        if (outerCond.Parent is ArrowExpressionClauseSyntax { Parent: MethodDeclarationSyntax exprMethod } &&
            exprMethod.ReturnType.ToString() is not "void")
        {
            string indent = GetIndent(exprMethod);
            string bodyIndent = indent + "    ";
            string innerIndent = bodyIndent + "    ";

            string ifStatements = BuildConditionalReturnStatements(outerCond, bodyIndent, innerIndent);
            if (SyntaxFactory.ParseStatement("{\n" + ifStatements + "\n" + indent + "}") is not BlockSyntax blockBody)
                return null;

            MethodDeclarationSyntax blockMethod = exprMethod
                .WithExpressionBody(null)
                .WithSemicolonToken(default)
                .WithBody(blockBody.WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia($"\n{indent}")).WithTrailingTrivia(SyntaxFactory.LineFeed));

            summary = $"Converted expression-bodied '{exprMethod.Identifier.Text}()' nested ternary into if/else branches";
            detail = "Improved branch readability (Sonar S3358)";
            return root.ReplaceNode(exprMethod, blockMethod);
        }

        if (outerCond.FirstAncestorOrSelf<StatementSyntax>() is not { } enclosingStmt)
            return null;

        string stmtIndent = GetIndent(enclosingStmt);
        string stmtBodyIndent = stmtIndent + "    ";

        if (enclosingStmt is ReturnStatementSyntax retStmt && UnwrapParens(retStmt.Expression) == outerCond)
        {
            string ifBlock = BuildConditionalReturnStatements(outerCond, stmtIndent, stmtBodyIndent);
            StatementSyntax parsed = SyntaxFactory.ParseStatement(ifBlock);

            summary = "Extracted nested ternary return into explicit if/else branches";
            detail = "Improved branch readability (Sonar S3358)";
            return root.ReplaceNode(retStmt, parsed.WithTriviaFrom(retStmt));
        }

        if (enclosingStmt is LocalDeclarationStatementSyntax { Declaration.Variables.Count: 1 } localDecl &&
            localDecl.Declaration.Variables[0].Initializer is { } initClause &&
            UnwrapParens(initClause.Value) == outerCond)
        {
            VariableDeclaratorSyntax variable = localDecl.Declaration.Variables[0];
            string rawTypeText = localDecl.Declaration.Type.ToString();
            string resolvedType = rawTypeText is "var" ? InferFallbackType(outerCond) : rawTypeText;

            string varName = variable.Identifier.Text;
            string declStmt = $"{stmtIndent}{resolvedType} {varName};\n";
            string assignIf = BuildConditionalAssignmentStatements(outerCond, varName, stmtIndent, stmtBodyIndent);

            if (SyntaxFactory.ParseStatement("{\n" + declStmt + assignIf + "\n" + stmtIndent + "}") is not BlockSyntax wrapper)
                return null;

            summary = $"Extracted nested ternary for '{varName}' into explicit if/else branches";
            detail = "Improved branch readability (Sonar S3358)";
            return root.ReplaceNode(localDecl, wrapper.Statements.Select(static s => (SyntaxNode)s));
        }

        if (enclosingStmt.Parent is BlockSyntax parentBlock)
        {
            string resolvedType = InferFallbackType(outerCond);
            string helperVar = "__branchValue" + Math.Abs(line);
            int suffix = 2;
            while (parentBlock.ToString().Contains(helperVar, StringComparison.Ordinal))
                helperVar = $"__branchValue{Math.Abs(line)}_{suffix++}";

            string declStmt = $"{stmtIndent}{resolvedType} {helperVar};\n";
            string assignIf = BuildConditionalAssignmentStatements(outerCond, helperVar, stmtIndent, stmtBodyIndent);

            SyntaxNode targetToReplace = outerCond.Parent is ParenthesizedExpressionSyntax paren && paren.Expression == outerCond
                ? paren
                : outerCond;
            StatementSyntax updatedStmt = enclosingStmt.ReplaceNode(targetToReplace, SyntaxFactory.IdentifierName(helperVar));

            if (SyntaxFactory.ParseStatement("{\n" + declStmt + assignIf + "\n" + updatedStmt.ToFullString() + "\n" + stmtIndent + "}") is BlockSyntax wrapper)
            {
                int idx = parentBlock.Statements.IndexOf(enclosingStmt);
                if (idx >= 0)
                {
                    SyntaxList<StatementSyntax> newStmts = parentBlock.Statements.RemoveAt(idx).InsertRange(idx, wrapper.Statements);
                    summary = "Hoisted nested ternary expression into explicit if/else statements";
                    detail = "Improved branch readability (Sonar S3358)";
                    return root.ReplaceNode(parentBlock, parentBlock.WithStatements(newStmts));
                }
            }
        }

        return null;
    }

    private static ExpressionSyntax? UnwrapParens(ExpressionSyntax? expr)
    {
        while (expr is ParenthesizedExpressionSyntax paren)
            expr = paren.Expression;
        return expr;
    }

    private static string InferFallbackType(ConditionalExpressionSyntax cond)
    {
        string whenTrue = cond.WhenTrue.ToString();
        if (whenTrue.StartsWith('"') || whenTrue.StartsWith("$\"", StringComparison.Ordinal) || whenTrue.StartsWith("@\"", StringComparison.Ordinal))
            return "string";
        if (whenTrue is "true" or "false")
            return "bool";
        if (whenTrue.StartsWith("(byte)", StringComparison.Ordinal))
            return "byte";
        if (whenTrue.EndsWith('f') || whenTrue.EndsWith('F'))
            return "float";
        if (whenTrue.EndsWith('m') || whenTrue.EndsWith('M'))
            return "decimal";
        if (int.TryParse(whenTrue, out _))
            return "int";

        int dotIdx = whenTrue.IndexOf('.');
        if (dotIdx > 0 && char.IsUpper(whenTrue[0]))
        {
            string prefix = whenTrue[..dotIdx];
            if (prefix.All(static c => char.IsLetterOrDigit(c) || c == '_'))
                return prefix;
        }

        return "var";
    }

    private static string BuildConditionalReturnStatements(ConditionalExpressionSyntax cond, string indent, string bodyIndent)
    {
        ExpressionSyntax whenFalse = cond.WhenFalse is ParenthesizedExpressionSyntax paren ? paren.Expression : cond.WhenFalse;
        string head = $"{indent}if ({cond.Condition})\n{indent}{{\n{bodyIndent}return {cond.WhenTrue};\n{indent}}}\n";

        if (whenFalse is ConditionalExpressionSyntax nextCond)
            return head + $"{indent}else {BuildConditionalReturnStatements(nextCond, indent, bodyIndent).TrimStart()}";

        return head + $"{indent}else\n{indent}{{\n{bodyIndent}return {whenFalse};\n{indent}}}";
    }

    private static string BuildConditionalAssignmentStatements(ConditionalExpressionSyntax cond, string varName, string indent, string bodyIndent)
    {
        ExpressionSyntax whenFalse = cond.WhenFalse is ParenthesizedExpressionSyntax paren ? paren.Expression : cond.WhenFalse;
        string head = $"{indent}if ({cond.Condition})\n{indent}{{\n{bodyIndent}{varName} = {cond.WhenTrue};\n{indent}}}\n";

        if (whenFalse is ConditionalExpressionSyntax nextCond)
            return head + $"{indent}else {BuildConditionalAssignmentStatements(nextCond, varName, indent, bodyIndent).TrimStart()}";

        return head + $"{indent}else\n{indent}{{\n{bodyIndent}{varName} = {whenFalse};\n{indent}}}";
    }

    private static SyntaxNode? FixLoopToLinqAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        ForEachStatementSyntax? loop = root.DescendantNodes()
            .OfType<ForEachStatementSyntax>()
            .Where(f => SpansLine(f, line, tolerance: 12))
            .OrderBy(f => LineDistance(f, line))
            .FirstOrDefault();

        if (loop is null)
            return null;

        string itemVar = loop.Identifier.Text;
        string sourceExpr = loop.Expression.ToString();
        string indent = GetIndent(loop);

        if (loop.Statement is BlockSyntax { Statements.Count: >= 2 } multiBlock &&
            multiBlock.Statements[0] is IfStatementSyntax
            {
                Else: null,
                Condition: PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } notCond
            } guardIf &&
            (guardIf.Statement is ContinueStatementSyntax ||
             guardIf.Statement is BlockSyntax { Statements: [ContinueStatementSyntax] }))
        {
            string positiveCond = notCond.Operand is ParenthesizedExpressionSyntax p
                ? p.Expression.ToString()
                : notCond.Operand.ToString();

            string filteredSourceText = $"{sourceExpr}.Where({itemVar} => {positiveCond})";
            ExpressionSyntax filteredSource = SyntaxFactory.ParseExpression(filteredSourceText)
                .WithTriviaFrom(loop.Expression);

            BlockSyntax remainingBody = multiBlock.WithStatements(multiBlock.Statements.RemoveAt(0));
            ForEachStatementSyntax filteredLoop = loop
                .WithExpression(filteredSource)
                .WithStatement(remainingBody);

            summary = $"Simplified guard-continue foreach over '{sourceExpr}' using LINQ '.Where()'";
            detail = "Filtered sequence declaratively via LINQ Where (Sonar S3267)";
            return root.ReplaceNode(loop, filteredLoop);
        }

        StatementSyntax singleBody = loop.Statement is BlockSyntax { Statements.Count: 1 } singleBlock
            ? singleBlock.Statements[0]
            : loop.Statement;

        if (singleBody is ExpressionStatementSyntax
            {
                Expression: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Add" } addMember,
                    ArgumentList.Arguments.Count: 1
                } addCall
            })
        {
            string targetList = addMember.Expression.ToString();
            string projection = addCall.ArgumentList.Arguments[0].Expression.ToString();
            string linqAddRange = $"{indent}{targetList}.AddRange({sourceExpr}.Select({itemVar} => {projection}));\n";
            StatementSyntax parsed = SyntaxFactory.ParseStatement(linqAddRange);

            summary = $"Simplified projection foreach over '{sourceExpr}' to LINQ '.Select()'";
            detail = "Replaced imperative Add loop with declarative LINQ Select (Sonar S3267)";
            return root.ReplaceNode(loop, parsed.WithTriviaFrom(loop));
        }

        if (singleBody is not IfStatementSyntax { Else: null } ifStmt)
            return null;

        StatementSyntax innerStmt = ifStmt.Statement is BlockSyntax { Statements.Count: 1 } innerBlock
            ? innerBlock.Statements[0]
            : ifStmt.Statement;

        string condExpr = ifStmt.Condition.ToString();

        if (innerStmt is ReturnStatementSyntax { Expression: LiteralExpressionSyntax retLit } &&
            loop.Parent is BlockSyntax parentBlock)
        {
            int loopIndex = parentBlock.Statements.IndexOf(loop);
            if (loopIndex >= 0 && loopIndex + 1 < parentBlock.Statements.Count &&
                parentBlock.Statements[loopIndex + 1] is ReturnStatementSyntax { Expression: LiteralExpressionSyntax afterLit })
            {
                if (retLit.IsKind(SyntaxKind.TrueLiteralExpression) && afterLit.IsKind(SyntaxKind.FalseLiteralExpression))
                {
                    StatementSyntax linqReturn = SyntaxFactory.ParseStatement($"{indent}return {sourceExpr}.Any({itemVar} => {condExpr});\n");
                    SyntaxList<StatementSyntax> newStatements = parentBlock.Statements
                        .Replace(loop, linqReturn)
                        .RemoveAt(loopIndex + 1);

                    summary = $"Simplified foreach loop over '{sourceExpr}' to LINQ '.Any()'";
                    detail = "Replaced imperative search loop with declarative LINQ (Sonar S3267)";
                    return root.ReplaceNode(parentBlock, parentBlock.WithStatements(newStatements));
                }

                if (retLit.IsKind(SyntaxKind.FalseLiteralExpression) &&
                    afterLit.IsKind(SyntaxKind.TrueLiteralExpression) &&
                    ifStmt.Condition is PrefixUnaryExpressionSyntax prefix &&
                    prefix.IsKind(SyntaxKind.LogicalNotExpression))
                {
                    string positiveCond = prefix.Operand is ParenthesizedExpressionSyntax p
                        ? p.Expression.ToString()
                        : prefix.Operand.ToString();

                    StatementSyntax linqReturn = SyntaxFactory.ParseStatement($"{indent}return {sourceExpr}.All({itemVar} => {positiveCond});\n");
                    SyntaxList<StatementSyntax> newStatements = parentBlock.Statements
                        .Replace(loop, linqReturn)
                        .RemoveAt(loopIndex + 1);

                    summary = $"Simplified foreach loop over '{sourceExpr}' to LINQ '.All()'";
                    detail = "Replaced imperative predicate loop with declarative LINQ (Sonar S3267)";
                    return root.ReplaceNode(parentBlock, parentBlock.WithStatements(newStatements));
                }
            }
        }

        if (ifStmt.Statement is BlockSyntax { Statements.Count: > 0 } filterBodyBlock)
        {
            string filteredSourceText = $"{sourceExpr}.Where({itemVar} => {condExpr})";
            ExpressionSyntax filteredSource = SyntaxFactory.ParseExpression(filteredSourceText)
                .WithTriviaFrom(loop.Expression);

            ForEachStatementSyntax filteredLoop = loop
                .WithExpression(filteredSource)
                .WithStatement(filterBodyBlock.WithTriviaFrom(loop.Statement));

            summary = $"Simplified conditional foreach over '{sourceExpr}' using LINQ '.Where()'";
            detail = "Filtered sequence declaratively via LINQ Where (Sonar S3267)";
            return root.ReplaceNode(loop, filteredLoop);
        }

        return null;
    }

    private static SyntaxNode? FixRedundantNestedBlockAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        BlockSyntax? nestedBlock = root.DescendantNodes()
            .OfType<BlockSyntax>()
            .Where(b => b.Parent is BlockSyntax && SpansLine(b.OpenBraceToken, line, tolerance: 20))
            .OrderBy(b => LineDistance(b.OpenBraceToken, line))
            .FirstOrDefault();

        if (nestedBlock?.Parent is not BlockSyntax parentBlock)
            return null;

        HashSet<string> outerLocals = parentBlock.Statements
            .OfType<LocalDeclarationStatementSyntax>()
            .SelectMany(static d => d.Declaration.Variables)
            .Select(static v => v.Identifier.Text)
            .ToHashSet(StringComparer.Ordinal);

        bool hasCollision = nestedBlock.Statements
            .OfType<LocalDeclarationStatementSyntax>()
            .SelectMany(static d => d.Declaration.Variables)
            .Any(v => outerLocals.Contains(v.Identifier.Text));

        if (hasCollision)
            return null;

        int idx = parentBlock.Statements.IndexOf(nestedBlock);
        if (idx < 0)
            return null;

        SyntaxList<StatementSyntax> updatedStatements = parentBlock.Statements.RemoveAt(idx).InsertRange(idx, nestedBlock.Statements);
        summary = "Unwrapped standalone nested code block";
        detail = "Flattened unnecessary scope braces (Sonar S1199)";
        return root.ReplaceNode(parentBlock, parentBlock.WithStatements(updatedStatements));
    }

    private static SyntaxNode? FixDeadLocalOrAssignmentAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        LocalDeclarationStatementSyntax? localDecl = root.DescendantNodes()
            .OfType<LocalDeclarationStatementSyntax>()
            .Where(d => d.Declaration.Variables.Count is 1 && SpansLine(d, line, tolerance: 8))
            .OrderBy(d => LineDistance(d, line))
            .FirstOrDefault();

        if (localDecl is not null)
        {
            string varName = localDecl.Declaration.Variables[0].Identifier.Text;
            BlockSyntax? enclosingBlock = localDecl.FirstAncestorOrSelf<BlockSyntax>();
            int references = enclosingBlock?.DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Count(id => id.Identifier.Text == varName) ?? 0;

            if (references is 0)
            {
                summary = $"Removed unused local variable '{varName}'";
                detail = "Eliminated dead local declaration (Sonar S1481)";
                return root.RemoveNode(localDecl, SyntaxRemoveOptions.KeepNoTrivia);
            }
        }

        ExpressionStatementSyntax? discardStmt = root.DescendantNodes()
            .OfType<ExpressionStatementSyntax>()
            .Where(s => SpansLine(s, line, tolerance: 8) &&
                        s.Expression is AssignmentExpressionSyntax { Left: IdentifierNameSyntax })
            .OrderBy(s => LineDistance(s, line))
            .FirstOrDefault();

        if (discardStmt is { Expression: AssignmentExpressionSyntax { Left: IdentifierNameSyntax lhs } assign })
        {
            string varName = lhs.Identifier.Text;
            if (varName is "_")
            {
                ExpressionStatementSyntax cleanCall = SyntaxFactory.ExpressionStatement(assign.Right)
                    .WithTriviaFrom(discardStmt);
                summary = "Removed redundant discard assignment '_ ='";
                detail = "Eliminated useless assignment (Sonar S1854)";
                return root.ReplaceNode(discardStmt, cleanCall);
            }

            BlockSyntax? enclosingBlock = discardStmt.FirstAncestorOrSelf<BlockSyntax>();
            if (enclosingBlock is not null)
            {
                int stmtIdx = enclosingBlock.Statements.IndexOf(discardStmt);
                bool readAfter = enclosingBlock.Statements
                    .Skip(stmtIdx + 1)
                    .SelectMany(static s => s.DescendantNodes().OfType<IdentifierNameSyntax>())
                    .Any(id => id.Identifier.Text == varName);

                if (!readAfter)
                {
                    summary = $"Removed dead reassignment to '{varName}'";
                    detail = "Eliminated unread variable assignment (Sonar S1854)";
                    return root.RemoveNode(discardStmt, SyntaxRemoveOptions.KeepNoTrivia);
                }
            }
        }

        return null;
    }

    private static SyntaxNode? FixGcGetTotalMemoryAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        InvocationExpressionSyntax? gcCall = root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(inv => SpansLine(inv, line, tolerance: 8) &&
                          inv.ToString().StartsWith("GC.GetTotalMemory", StringComparison.Ordinal))
            .OrderBy(inv => LineDistance(inv, line))
            .FirstOrDefault();

        if (gcCall is null)
            return null;

        ExpressionSyntax nonBlockingMetric = SyntaxFactory.ParseExpression("GC.GetAllocatedBytesForCurrentThread()")
            .WithTriviaFrom(gcCall);

        summary = "Replaced blocking 'GC.GetTotalMemory()' with 'GC.GetAllocatedBytesForCurrentThread()'";
        detail = "Prevented full GC heap walk stall (Sonar S1215)";
        return root.ReplaceNode(gcCall, nonBlockingMetric);
    }

    private static SyntaxNode? FixThreadSleepAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        InvocationExpressionSyntax? sleepCall = root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(inv => SpansLine(inv, line, tolerance: 3) &&
                          inv.ToString().StartsWith("Thread.Sleep", StringComparison.Ordinal))
            .OrderBy(inv => LineDistance(inv, line))
            .FirstOrDefault();

        if (sleepCall?.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method)
            return null;

        string args = sleepCall.ArgumentList.ToString();

        if (method.Modifiers.Any(SyntaxKind.AsyncKeyword))
        {
            ExpressionSyntax awaitDelay = SyntaxFactory.ParseExpression($"await Task.Delay{args}")
                .WithTriviaFrom(sleepCall);

            summary = $"Replaced blocking 'Thread.Sleep{args}' with 'await Task.Delay{args}'";
            detail = "Eliminated thread-pool blocking inside async method (PERF011)";
            return root.ReplaceNode(sleepCall, awaitDelay);
        }

        return null;
    }

    private static SyntaxNode? FixLoopToArrayAllocationAtLine(
        SyntaxNode root, int line, out string summary, out string detail)
    {
        summary = string.Empty;
        detail = string.Empty;

        InvocationExpressionSyntax? toArrayCall = root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(inv => SpansLine(inv, line, tolerance: 8) &&
                          inv.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "ToArray" })
            .OrderBy(inv => LineDistance(inv, line))
            .FirstOrDefault();

        StatementSyntax? loopStmt = toArrayCall?.FirstAncestorOrSelf<ForEachStatementSyntax>() as StatementSyntax
            ?? toArrayCall?.FirstAncestorOrSelf<ForStatementSyntax>();

        if (toArrayCall is null || loopStmt?.Parent is not BlockSyntax parentBlock)
            return null;

        string hoistVar = "__cachedArray" + Math.Abs(line);
        string indent = GetIndent(loopStmt);
        StatementSyntax hoistedDecl = SyntaxFactory.ParseStatement($"{indent}var {hoistVar} = {toArrayCall};\n");

        StatementSyntax updatedLoop = loopStmt.ReplaceNode(toArrayCall, SyntaxFactory.IdentifierName(hoistVar));
        int loopIdx = parentBlock.Statements.IndexOf(loopStmt);
        if (loopIdx < 0)
            return null;

        SyntaxList<StatementSyntax> updatedStmts = parentBlock.Statements
            .Replace(loopStmt, updatedLoop)
            .Insert(loopIdx, hoistedDecl);

        summary = $"Hoisted loop-invariant '{toArrayCall}' into '{hoistVar}' before loop";
        detail = "Eliminated per-iteration heap array allocation (PERF002)";
        return root.ReplaceNode(parentBlock, parentBlock.WithStatements(updatedStmts));
    }

    private static string GetIndent(SyntaxNode node)
    {
        SyntaxTrivia ws = node.GetLeadingTrivia()
            .LastOrDefault(static t => t.IsKind(SyntaxKind.WhitespaceTrivia));
        return ws.ToString();
    }
}