using BlackStarHydra360.Core.Enums;
using BlackStarHydra360.Core.Resolution;
using BlackStarHydra360.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Phase 3 Domain-Isolated Specialist Auditors covering all 8 Full-Spectrum Dimensions
/// plus v4.1 Symbol Completeness, Compiler/Analyzer Guardrails (CS0117, CS1501, CS1525,
/// CS1529/CS8954, CS1574, CS1620, CS7036, CS8795, CS8862, CS8947, CA1028/IDE0049,
/// CA1031, CA1063/CA1816, CA1305, ARCH-DEP-001, WFO1000).
/// </summary>
public static class EightDimensionAuditors
{
    private const long MaxFileSizeBytes = 10 * 1024 * 1024;
    private const int MaxMethodLinesThreshold = 75;
    private const int MaxNestingDepthThreshold = 4;
    private const int OverMockingThreshold = 5;
    private const int PublicMembersDocThreshold = 4;
    private const int RepeatedLiteralThreshold = 3;

    private static readonly FrozenSet<string> HttpUriPrefixes =
        new[] { "http://", "https://", "steam://", "pack://" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> IgnoredDirectoryNames =
        new[] { "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages", "TestResults" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> GeneratedFileSuffixes =
        new[] { ".g.cs", ".g.i.cs", ".designer.cs", ".assemblyinfo.cs", ".assemblyattributes.cs" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> DomainLayerSegmentNames =
        new[] { "Core", "Domain", "Model", "Models", "Entities" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> NPlusOneCallNames =
        new[]
        {
            "ExecuteReader", "ExecuteReaderAsync",
            "ExecuteNonQuery", "ExecuteNonQueryAsync",
            "ExecuteScalar", "ExecuteScalarAsync",
            "FirstOrDefaultAsync", "SingleOrDefaultAsync",
            "ToListAsync", "ToArrayAsync", "FindAsync",
            "QueryAsync", "QueryFirstOrDefaultAsync",
            "SendAsync", "GetStringAsync", "GetFromJsonAsync"
        }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    private static readonly Lazy<ImmutableArray<MetadataReference>> DefaultMetadataReferences =
        new(LoadDefaultMetadataReferences, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Regex WeakCryptoRegex = new(
        @"\b(MD5|SHA1|DES|RC2|TripleDES)\.Create\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(300));

    private static readonly Regex JwtNoneRegex = new(
        @"alg\s*[:=]\s*[""']none[""']|RequireExpirationTime\s*=\s*false|ValidateLifetime\s*=\s*false",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(300));

    private static readonly Regex SqlConcatRegex = new(
        @"(CommandText\s*=\s*|ExecuteSqlRaw\s*\(\s*|FromSqlRaw\s*\(\s*)(\$\""|""[^""]*""\s*\+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(300));

    private static readonly Regex PiiLogRegex = new(
        @"(Log|Logger|Console\.Write|Debug\.Write|Trace\.Write)\w*\s*\([^)]*\b(password|passwd|secret|token|ssn|creditcard|apikey|bearer)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(300));

    private static readonly Regex MockCreationRegex = new(
        @"\bnew\s+Mock<|\bSubstitute\.For<",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(300));

    private readonly record struct ParsedFileEntry(string FilePath, string Source, SourceText Text, SyntaxTree Tree);

    /// <summary><!-- scaffold -->Scaffold documentation for method RunAllSpecialistsAsync.</summary>
    /// <param name="targetPath"><!-- scaffold -->Scaffold documentation for string parameter targetPath.</param>
    /// <param name="onIssueFound"><!-- scaffold -->Scaffold documentation for Action&lt;IssueModel&gt;? parameter onIssueFound.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public static async Task<List<IssueModel>> RunAllSpecialistsAsync(
        string targetPath,
        Action<IssueModel>? onIssueFound,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        List<string> csFiles = EnumerateCSharpFiles(targetPath, ct);
        if (csFiles.Count == 0)
            return [];

        csFiles.Sort(PathComparer);

        ConcurrentBag<IssueModel> findings = [];
        object callbackSync = new();
        bool projectAllowsUnsafe = await CheckProjectAllowsUnsafeBlocksAsync(targetPath, ct).ConfigureAwait(false);

        ConcurrentDictionary<string, ParsedFileEntry> parsedFiles = new(PathComparer);
        int maxDegree = Math.Max(1, Environment.ProcessorCount);

        ParallelOptions parallelOpts = new()
        {
            MaxDegreeOfParallelism = maxDegree,
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(csFiles, parallelOpts, async (file, token) =>
        {
            try
            {
                FileInfo info = new(file);
                if (!info.Exists || info.Length is 0 or > MaxFileSizeBytes)
                    return;

                SourceText sourceText;
                using (FileStream stream = new(
                    file,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite,
                    bufferSize: 16_384,
                    FileOptions.SequentialScan))
                {
                    sourceText = SourceText.From(stream, Encoding.UTF8, canBeEmbedded: false);
                }

                string source = sourceText.ToString();
                SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText, path: file, cancellationToken: token);
                SyntaxNode root = await tree.GetRootAsync(token).ConfigureAwait(false);
                if (IsAutoGeneratedSyntaxTree(root))
                    return;

                parsedFiles[file] = new ParsedFileEntry(file, source, sourceText, tree);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip transient inaccessible or locked files
            }
        }).ConfigureAwait(false);

        if (parsedFiles.IsEmpty)
            return [];

        ParsedFileEntry[] orderedEntries =
        [
            .. parsedFiles.Values.OrderBy(static entry => entry.FilePath, PathComparer)
        ];

        CSharpCompilation compilation = BuildSharedCompilation(orderedEntries.Select(static entry => entry.Tree));

        await Parallel.ForEachAsync(orderedEntries, parallelOpts, async (entry, token) =>
        {
            string file = entry.FilePath;
            SyntaxNode root = await entry.Tree.GetRootAsync(token).ConfigureAwait(false);
            SemanticModel semanticModel = compilation.GetSemanticModel(entry.Tree);
            TypeResolutionContext resContext = TypeResolutionContext.Create(compilation, entry.Tree);

            bool isTestFile = IsTestSourceFile(file);

            EmitAll(RunSecuritySpecialist(file, entry.Source, entry.Text, root), findings, onIssueFound, callbackSync);
            EmitAll(RunCorrectnessSpecialist(file, root, isTestFile), findings, onIssueFound, callbackSync);
            EmitAll(RunSymbolAndAmbiguitySpecialist(file, root, semanticModel, resContext, projectAllowsUnsafe, isTestFile), findings, onIssueFound, callbackSync);
            EmitAll(RunCompilerAndAnalyzerGuardrails(file, root, semanticModel), findings, onIssueFound, callbackSync);
            EmitAll(RunPerformanceSpecialist(file, root, semanticModel), findings, onIssueFound, callbackSync);
            EmitAll(RunMaintainabilityAndConstantsSpecialist(file, root), findings, onIssueFound, callbackSync);
            EmitAll(RunArchitectureSpecialist(file, root), findings, onIssueFound, callbackSync);

            if (isTestFile)
                EmitAll(RunTestingSpecialist(file, root), findings, onIssueFound, callbackSync);

            EmitAll(RunOperabilitySpecialist(file, root), findings, onIssueFound, callbackSync);
            EmitAll(RunDocumentationSpecialist(file, root, semanticModel, isTestFile), findings, onIssueFound, callbackSync);
        }).ConfigureAwait(false);

        if (Directory.Exists(targetPath))
        {
            EmitAll(RunRepoLevelDocsAndOpsCheck(targetPath), findings, onIssueFound, callbackSync);
        }

        return
        [
            .. findings
                .OrderBy(static issue => issue.FilePath, PathComparer)
                .ThenBy(static issue => issue.LineNumber)
                .ThenBy(static issue => issue.RuleId, StringComparer.OrdinalIgnoreCase)
        ];
    }

    private static List<string> EnumerateCSharpFiles(string targetPath, CancellationToken ct)
    {
        if (File.Exists(targetPath))
        {
            return targetPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !IsGeneratedFileName(targetPath)
                ? [targetPath]
                : [];
        }

        if (!Directory.Exists(targetPath))
            return [];

        List<string> results = [];
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        Stack<string> pending = new();
        pending.Push(targetPath);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string current = pending.Pop();

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(current, "*", options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string entry in entries)
            {
                string name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!IgnoredDirectoryNames.Contains(name))
                        pending.Push(entry);
                }
                else if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !IsGeneratedFileName(name))
                {
                    results.Add(entry);
                }
            }
        }

        return results;
    }

    private static bool IsGeneratedFileName(string fileName)
    {
        foreach (string suffix in GeneratedFileSuffixes)
        {
            if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsAutoGeneratedSyntaxTree(SyntaxNode root)
    {
        foreach (SyntaxTrivia trivia in root.GetLeadingTrivia())
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) &&
                !trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                continue;
            }

            string text = trivia.ToString();
            if (text.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsTestSourceFile(string filePath)
    {
        string fileName = Path.GetFileNameWithoutExtension(filePath);
        if (fileName.EndsWith("Tests", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("Test", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("Spec", StringComparison.OrdinalIgnoreCase) ||
            fileName.EndsWith("Specs", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        ReadOnlySpan<char> span = filePath.AsSpan();
        int start = 0;
        for (int i = 0; i <= span.Length; i++)
        {
            if (i < span.Length && span[i] != '/' && span[i] != '\\')
                continue;

            ReadOnlySpan<char> segment = span[start..i];
            if (!segment.IsEmpty &&
                (segment.EndsWith("Tests", StringComparison.OrdinalIgnoreCase) ||
                 segment.EndsWith("Test", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            start = i + 1;
        }

        return false;
    }

    private static ImmutableArray<MetadataReference> LoadDefaultMetadataReferences()
    {
        var builder = ImmutableArray.CreateBuilder<MetadataReference>();
        foreach (var asm in AssemblyLoadContext.Default.Assemblies)
        {
            if (asm.IsDynamic || string.IsNullOrEmpty(asm.Location) || !File.Exists(asm.Location))
                continue;

            try
            {
                builder.Add(MetadataReference.CreateFromFile(asm.Location));
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
            {
                // Skip native or non-PE metadata assemblies
            }
        }

        return builder.ToImmutable();
    }

    private static CSharpCompilation BuildSharedCompilation(IEnumerable<SyntaxTree> trees) =>
        CSharpCompilation.Create(
            assemblyName: "HydraSpecialistAnalysis",
            syntaxTrees: trees,
            references: DefaultMetadataReferences.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static async Task<bool> CheckProjectAllowsUnsafeBlocksAsync(string targetPath, CancellationToken ct)
    {
        string? dir = Directory.Exists(targetPath) ? targetPath : Path.GetDirectoryName(targetPath);
        DirectoryInfo? current = dir is not null ? new DirectoryInfo(dir) : null;
        bool inspectedProject = false;

        while (current is not null)
        {
            ct.ThrowIfCancellationRequested();

            if (!inspectedProject)
            {
                string[] csprojFiles = [];
                try
                {
                    csprojFiles = Directory.GetFiles(current.FullName, "*.csproj", SearchOption.TopDirectoryOnly);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Continue walking upward
                }

                if (csprojFiles.Length > 0)
                {
                    inspectedProject = true;
                    foreach (string csproj in csprojFiles)
                    {
                        try
                        {
                            string xml = await File.ReadAllTextAsync(csproj, ct).ConfigureAwait(false);
                            if (ContainsAllowUnsafeBlocksEnabled(xml))
                                return true;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // Continue inspecting remaining project files
                        }
                    }
                }
            }

            string propsPath = Path.Combine(current.FullName, "Directory.Build.props");
            try
            {
                if (File.Exists(propsPath))
                {
                    string propsXml = await File.ReadAllTextAsync(propsPath, ct).ConfigureAwait(false);
                    if (ContainsAllowUnsafeBlocksEnabled(propsXml))
                        return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Continue walking upward
            }

            current = current.Parent;
        }

        return false;
    }

    private static bool ContainsAllowUnsafeBlocksEnabled(string xml)
    {
        int searchStart = 0;
        while (searchStart < xml.Length)
        {
            int openIdx = xml.IndexOf("<AllowUnsafeBlocks", searchStart, StringComparison.OrdinalIgnoreCase);
            if (openIdx < 0)
                return false;

            int tagClose = xml.IndexOf('>', openIdx);
            if (tagClose < 0)
                return false;

            int endTag = xml.IndexOf("</AllowUnsafeBlocks>", tagClose + 1, StringComparison.OrdinalIgnoreCase);
            if (endTag < 0)
                return false;

            ReadOnlySpan<char> value = xml.AsSpan(tagClose + 1, endTag - (tagClose + 1)).Trim();
            if (value.Equals("true", StringComparison.OrdinalIgnoreCase))
                return true;

            searchStart = endTag + "</AllowUnsafeBlocks>".Length;
        }

        return false;
    }

    private static void EmitAll(
        IEnumerable<IssueModel> batch,
        ConcurrentBag<IssueModel> target,
        Action<IssueModel>? callback,
        object callbackSync)
    {
        foreach (IssueModel item in batch)
        {
            target.Add(item);
            if (callback is not null)
            {
                lock (callbackSync)
                {
                    callback(item);
                }
            }
        }
    }

    private static IEnumerable<IssueModel> RunCompilerAndAnalyzerGuardrails(
        string file,
        SyntaxNode root,
        SemanticModel semanticModel)
    {
        // CS1529 / CS8954: Multiple namespace declarations or using directives pasted after members
        if (root is CompilationUnitSyntax cu)
        {
            int nsCount = 0;
            BaseNamespaceDeclarationSyntax? secondNs = null;
            foreach (MemberDeclarationSyntax member in cu.Members)
            {
                if (member is BaseNamespaceDeclarationSyntax nsDecl)
                {
                    nsCount++;
                    if (nsCount == 2)
                    {
                        secondNs = nsDecl;
                        break;
                    }
                }
            }

            if (secondNs is not null)
            {
                int line = secondNs.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CS1529",
                    IssueType = "Specialist-CompilerGuard",
                    Category = nameof(AuditDimension.CorrectnessAndLogic),
                    Severity = IssueSeverity.Critical,
                    FilePath = file,
                    LineNumber = line,
                    Description = "Duplicate namespace declaration detected (likely pasted below existing file contents — CS1529/CS8954).",
                    CodeSnippet = secondNs.Name.ToString(),
                    SuggestedFix = "Remove duplicate namespace/using block and replace the entire file cleanly.",
                    IsFixable = false
                };
            }
        }

        // CS1525: Invalid `[with(...)]` collection expression syntax
        foreach (CollectionExpressionSyntax colExpr in root.DescendantNodes().OfType<CollectionExpressionSyntax>())
        {
            if (colExpr.Elements.Count > 0 &&
                root.SyntaxTree.GetDiagnostics().Any(diagnostic =>
                    diagnostic.Id == "CS1525" &&
                    diagnostic.Location.SourceSpan.IntersectsWith(colExpr.Span)) &&
                colExpr.Elements[0] is ExpressionElementSyntax { Expression: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "with" } } })
            {
                string text = colExpr.ToString();
                int line = colExpr.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CS1525",
                    IssueType = "Specialist-CompilerGuard",
                    Category = nameof(AuditDimension.CorrectnessAndLogic),
                    Severity = IssueSeverity.Critical,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Invalid C# 12 collection-expression syntax '{text}' (CS1525). '[with(...)]' is not valid inside collection expressions.",
                    CodeSnippet = text,
                    SuggestedFix = "Use standard constructor syntax: new(..., StringComparer.Ordinal).",
                    IsFixable = true
                };
            }
        }

        // CS0117: Unqualified `Accessibility.Private` shadowed in WinForms/UI files
        foreach (MemberAccessExpressionSyntax ma in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (ma.Expression is IdentifierNameSyntax { Identifier.Text: "Accessibility" })
            {
                ISymbol? resolvedSymbol = semanticModel.GetSymbolInfo(ma).Symbol;
                if (resolvedSymbol is null ||
                    resolvedSymbol.ContainingNamespace?.ToDisplayString().StartsWith("System.Windows.Forms", StringComparison.Ordinal) is true)
                {
                    int line = ma.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                    yield return new IssueModel
                    {
                        RuleId = "CS0117",
                        IssueType = "Specialist-CompilerGuard",
                        Category = nameof(AuditDimension.CorrectnessAndLogic),
                        Severity = IssueSeverity.Critical,
                        FilePath = file,
                        LineNumber = line,
                        Description = $"Unqualified '{ma}' risks shadowing by System.Windows.Forms.Accessibility (CS0117).",
                        CodeSnippet = ma.ToString(),
                        SuggestedFix = "Qualify as 'Microsoft.CodeAnalysis.Accessibility'.",
                        IsFixable = true
                    };
                }
            }
        }

        foreach (InvocationExpressionSyntax inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            string? methodName = GetInvokedMethodName(inv.Expression);
            if (methodName is null)
                continue;

            // CS1501 / CS1503: FrozenSet.Create(comparer, ...) instead of .ToFrozenSet(comparer)
            if (methodName == "Create" &&
                inv.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "FrozenSet" } } &&
                inv.ArgumentList.Arguments.Count >= 2 &&
                inv.ArgumentList.Arguments[0].Expression.ToString().Contains("Comparer", StringComparison.Ordinal))
            {
                int line = inv.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CS1501",
                    IssueType = "Specialist-CompilerGuard",
                    Category = nameof(AuditDimension.CorrectnessAndLogic),
                    Severity = IssueSeverity.Critical,
                    FilePath = file,
                    LineNumber = line,
                    Description = "FrozenSet.Create(comparer, params T[]) does not exist as a params overload (CS1501/CS1503).",
                    CodeSnippet = inv.ToString(),
                    SuggestedFix = "Use '.ToFrozenSet(comparer)' or pass an explicit ReadOnlySpan<T>.",
                    IsFixable = true
                };
            }

            if (methodName == "AppendLine" && inv.Expression is MemberAccessExpressionSyntax appendAccess)
            {
                ITypeSymbol? receiverType = semanticModel.GetTypeInfo(appendAccess.Expression).Type;
                bool isStringBuilder = receiverType is null ||
                                       receiverType.ToDisplayString() == "System.Text.StringBuilder";

                if (isStringBuilder)
                {
                    // CA1305: Culture-sensitive StringBuilder.AppendLine($"...") without CultureInfo.InvariantCulture
                    if (inv.ArgumentList.Arguments.Count == 1 &&
                        inv.ArgumentList.Arguments[0].Expression is InterpolatedStringExpressionSyntax)
                    {
                        int line = inv.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                        yield return new IssueModel
                        {
                            RuleId = "CA1305",
                            IssueType = "Specialist-Globalization",
                            Category = nameof(AuditDimension.CorrectnessAndLogic),
                            Severity = IssueSeverity.Warning,
                            FilePath = file,
                            LineNumber = line,
                            Description = "Culture-sensitive interpolated StringBuilder.AppendLine($\"...\") without CultureInfo.InvariantCulture (CA1305).",
                            CodeSnippet = inv.ToString(),
                            SuggestedFix = "Pass CultureInfo.InvariantCulture as the first argument to AppendLine.",
                            IsFixable = true
                        };
                    }

                    // CS1620: Ternary conditional passed to AppendLine(IFormatProvider, ...)
                    if (inv.ArgumentList.Arguments.Count == 2 &&
                        inv.ArgumentList.Arguments[1].Expression is ConditionalExpressionSyntax)
                    {
                        int line = inv.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                        yield return new IssueModel
                        {
                            RuleId = "CS1620",
                            IssueType = "Specialist-CompilerGuard",
                            Category = nameof(AuditDimension.CorrectnessAndLogic),
                            Severity = IssueSeverity.Critical,
                            FilePath = file,
                            LineNumber = line,
                            Description = "Ternary expression passed to AppendLine(IFormatProvider, ...) resolves to AppendInterpolatedStringHandler and triggers CS1620.",
                            CodeSnippet = inv.ToString(),
                            SuggestedFix = "Split the ternary conditional into explicit if/else AppendLine calls.",
                            IsFixable = false
                        };
                    }
                }
            }

            // CS7036: FileInfo.Create(FileMode...) collision with FileSystemAclExtensions.Create
            if (methodName == "Create" &&
                inv.Expression is MemberAccessExpressionSyntax createAccess &&
                inv.ArgumentList.Arguments.Count >= 1 &&
                inv.ArgumentList.Arguments[0].Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "FileMode" } })
            {
                ITypeSymbol? receiverType = semanticModel.GetTypeInfo(createAccess.Expression).Type;
                if (receiverType is null || receiverType.ToDisplayString() == "System.IO.FileInfo")
                {
                    int line = inv.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                    yield return new IssueModel
                    {
                        RuleId = "CS7036",
                        IssueType = "Specialist-CompilerGuard",
                        Category = nameof(AuditDimension.CorrectnessAndLogic),
                        Severity = IssueSeverity.Critical,
                        FilePath = file,
                        LineNumber = line,
                        Description = "FileInfo.Create(FileMode...) collides with FileSystemAclExtensions.Create (CS7036).",
                        CodeSnippet = inv.ToString(),
                        SuggestedFix = "Use explicit 'new FileStream(...)' or 'File.OpenRead(...)'.",
                        IsFixable = true
                    };
                }
            }
        }

        // CS8795 / CS8947: [GeneratedRegex] or [InterpolatedStringHandlerArgument] in environments without source generators
        foreach (AttributeSyntax attr in root.DescendantNodes().OfType<AttributeSyntax>())
        {
            string attrName = attr.Name.ToString();
            if (attrName.Contains("GeneratedRegex", StringComparison.Ordinal))
            {
                int line = attr.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CS8795",
                    IssueType = "Specialist-CompilerGuard",
                    Category = nameof(AuditDimension.CorrectnessAndLogic),
                    Severity = IssueSeverity.Critical,
                    FilePath = file,
                    LineNumber = line,
                    Description = "[GeneratedRegex] requires regex source generation enabled; use static readonly Regex with timeout for hot-reload safety (CS8795).",
                    CodeSnippet = attr.ToString(),
                    SuggestedFix = "Replace [GeneratedRegex] partial method with static readonly Regex(..., RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500)).",
                    IsFixable = true
                };
            }
            else if (attrName.Contains("InterpolatedStringHandlerArgument", StringComparison.Ordinal))
            {
                int line = attr.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CS8947",
                    IssueType = "Specialist-CompilerGuard",
                    Category = nameof(AuditDimension.CorrectnessAndLogic),
                    Severity = IssueSeverity.Critical,
                    FilePath = file,
                    LineNumber = line,
                    Description = "Invalid [InterpolatedStringHandlerArgument] receiver or DefaultInterpolatedStringHandler constructor signature (CS8947).",
                    CodeSnippet = attr.ToString(),
                    SuggestedFix = "Use standard string.Create(CultureInfo.InvariantCulture, $\"...\") or TextWriter.Write.",
                    IsFixable = false
                };
            }
        }

        // CA1028 / IDE0049: Redundant `: int` underlying type on enum declarations
        foreach (EnumDeclarationSyntax enumDecl in root.DescendantNodes().OfType<EnumDeclarationSyntax>())
        {
            if (enumDecl.BaseList?.Types.FirstOrDefault()?.ToString() is "int" or "Int32")
            {
                int line = enumDecl.Identifier.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CA1028",
                    IssueType = "Specialist-Maintainability",
                    Category = nameof(AuditDimension.MaintainabilityAndCodeHealth),
                    Severity = IssueSeverity.Info,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Enum '{enumDecl.Identifier.Text}' declares redundant ': int' underlying type (CA1028 / IDE0049).",
                    CodeSnippet = $"enum {enumDecl.Identifier.Text} : int",
                    SuggestedFix = "Remove redundant ': int' base type declaration.",
                    IsFixable = true
                };
            }
        }

        // CA1031: Catching general `Exception` without a `when` filter
        foreach (CatchClauseSyntax catchClause in root.DescendantNodes().OfType<CatchClauseSyntax>())
        {
            string? exType = catchClause.Declaration?.Type.ToString();
            if ((exType is null || exType is "Exception" or "System.Exception") && catchClause.Filter is null)
            {
                int line = catchClause.CatchKeyword.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CA1031",
                    IssueType = "Specialist-Correctness",
                    Category = nameof(AuditDimension.CorrectnessAndLogic),
                    Severity = IssueSeverity.Warning,
                    FilePath = file,
                    LineNumber = line,
                    Description = "General 'catch (Exception)' without a 'when' filter violates CA1031.",
                    CodeSnippet = catchClause.Declaration?.ToString() ?? "catch",
                    SuggestedFix = "Catch specific exception types or add a 'when (...)' exception filter.",
                    IsFixable = false
                };
            }
        }

        // CS8862: Record with primary constructor declaring secondary constructor without `: this(...)`
        foreach (RecordDeclarationSyntax rec in root.DescendantNodes().OfType<RecordDeclarationSyntax>())
        {
            if (rec.ParameterList is null)
                continue;

            foreach (ConstructorDeclarationSyntax ctor in rec.Members.OfType<ConstructorDeclarationSyntax>())
            {
                if (ctor.Initializer is null || !ctor.Initializer.ThisOrBaseKeyword.IsKind(SyntaxKind.ThisKeyword))
                {
                    int line = ctor.Identifier.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                    yield return new IssueModel
                    {
                        RuleId = "CS8862",
                        IssueType = "Specialist-CompilerGuard",
                        Category = nameof(AuditDimension.CorrectnessAndLogic),
                        Severity = IssueSeverity.Critical,
                        FilePath = file,
                        LineNumber = line,
                        Description = $"Secondary constructor on record '{rec.Identifier.Text}' must chain to ': this(...)' (CS8862).",
                        CodeSnippet = $"{rec.Identifier.Text}{ctor.ParameterList}",
                        SuggestedFix = "Add ': this(...)' initializer chaining to the primary constructor.",
                        IsFixable = false
                    };
                }
            }
        }

        // WFO1000: Public read-write property on Control/Panel subclass missing [DesignerSerializationVisibility]
        foreach (ClassDeclarationSyntax cls in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (!IsWinFormsControlClass(cls, semanticModel))
                continue;

            foreach (PropertyDeclarationSyntax prop in cls.Members.OfType<PropertyDeclarationSyntax>())
            {
                if (!prop.Modifiers.Any(SyntaxKind.PublicKeyword) ||
                    prop.Modifiers.Any(SyntaxKind.StaticKeyword) ||
                    prop.AccessorList is null)
                {
                    continue;
                }

                AccessorDeclarationSyntax? setAccessor = prop.AccessorList.Accessors
                    .FirstOrDefault(static a => a.IsKind(SyntaxKind.SetAccessorDeclaration));
                if (setAccessor is null || setAccessor.Modifiers.Count > 0)
                    continue;

                bool hasDesignerOrBrowsableAttr = prop.AttributeLists
                    .SelectMany(static al => al.Attributes)
                    .Any(static a =>
                    {
                        string name = a.Name.ToString();
                        return name.Contains("DesignerSerializationVisibility", StringComparison.Ordinal) ||
                               name.Contains("Browsable", StringComparison.Ordinal);
                    });

                if (!hasDesignerOrBrowsableAttr)
                {
                    int line = prop.Identifier.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                    yield return new IssueModel
                    {
                        RuleId = "WFO1000",
                        IssueType = "Specialist-WinForms",
                        Category = nameof(AuditDimension.MaintainabilityAndCodeHealth),
                        Severity = IssueSeverity.Warning,
                        FilePath = file,
                        LineNumber = line,
                        Description = $"WinForms control property '{cls.Identifier.Text}.{prop.Identifier.Text}' lacks [DesignerSerializationVisibility] (WFO1000).",
                        CodeSnippet = $"{prop.Type} {prop.Identifier.Text}",
                        SuggestedFix = "Add [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)].",
                        IsFixable = true
                    };
                }
            }
        }
    }

    private static bool IsWinFormsControlClass(ClassDeclarationSyntax cls, SemanticModel semanticModel)
    {
        INamedTypeSymbol? symbol = semanticModel.GetDeclaredSymbol(cls);
        for (INamedTypeSymbol? baseType = symbol?.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.ToDisplayString() == "System.Windows.Forms.Control")
                return true;
        }

        return cls.BaseList?.Types.Any(static t =>
            t.ToString() is "Panel" or "Control" or "UserControl" or "Form") is true;
    }

    private static string? GetInvokedMethodName(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax mb => mb.Name.Identifier.ValueText,
        GenericNameSyntax gn => gn.Identifier.ValueText,
        _ => null
    };

    private static IEnumerable<IssueModel> RunSymbolAndAmbiguitySpecialist(
        string file,
        SyntaxNode root,
        SemanticModel model,
        TypeResolutionContext resContext,
        bool projectAllowsUnsafe,
        bool isTestFile)
    {
        foreach (MethodDeclarationSyntax method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            IMethodSymbol? symbol = model.GetDeclaredSymbol(method);
            int line = method.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;

            bool hasLibraryImport = method.AttributeLists
                .SelectMany(static a => a.Attributes)
                .Any(static attr => attr.Name.ToString().Contains("LibraryImport", StringComparison.Ordinal));

            if (hasLibraryImport && !projectAllowsUnsafe)
            {
                yield return new IssueModel
                {
                    RuleId = "LIBIMPORT001",
                    IssueType = "Specialist-SymbolCompleteness",
                    Category = nameof(AuditDimension.CorrectnessAndLogic),
                    Severity = IssueSeverity.Critical,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"[LibraryImport] on '{method.Identifier.Text}' requires <AllowUnsafeBlocks>true</AllowUnsafeBlocks> in .csproj (prevents CS8795).",
                    CodeSnippet = method.Identifier.Text,
                    SuggestedFix = "Set <AllowUnsafeBlocks>true</AllowUnsafeBlocks> in the project file and retain the source-generated [LibraryImport] implementation.",
                    IsFixable = false
                };
            }

            if (symbol is not null && symbol.IsPartialDefinition)
            {
                bool requiresImplementation =
                    symbol.ReturnsByRef || symbol.ReturnsByRefReadonly ||
                    !symbol.ReturnsVoid ||
                    symbol.Parameters.Any(static p => p.RefKind != RefKind.None) ||
                    symbol.DeclaredAccessibility != Microsoft.CodeAnalysis.Accessibility.Private ||
                    (symbol.IsStatic && !symbol.ReturnsVoid);

                if (requiresImplementation && symbol.PartialImplementationPart is null && !hasLibraryImport)
                {
                    yield return new IssueModel
                    {
                        RuleId = "SYMBOL001",
                        IssueType = "Specialist-SymbolCompleteness",
                        Category = nameof(AuditDimension.CorrectnessAndLogic),
                        Severity = IssueSeverity.Critical,
                        FilePath = file,
                        LineNumber = line,
                        Description = $"Partial method '{symbol.Name}' requires an implementation (return type, ref/out, or accessibility demands it) but none was found.",
                        CodeSnippet = $"{method.ReturnType} {method.Identifier.Text}(...)",
                        SuggestedFix = "Implement the partial method body or adjust signature visibility.",
                        IsFixable = false
                    };
                }
            }

            if (!isTestFile && (method.Body is not null || method.ExpressionBody is not null))
            {
                ThrowExpressionSyntax? throwExpr = method.ExpressionBody?.Expression as ThrowExpressionSyntax;
                ThrowStatementSyntax? throwStmt = method.Body?.DescendantNodes().OfType<ThrowStatementSyntax>().FirstOrDefault();
                string? thrownText = throwExpr?.Expression.ToString() ?? throwStmt?.Expression?.ToString();

                if (thrownText is not null && thrownText.Contains("NotImplementedException", StringComparison.Ordinal))
                {
                    yield return new IssueModel
                    {
                        RuleId = "STUB002",
                        IssueType = "Specialist-SymbolCompleteness",
                        Category = nameof(AuditDimension.CorrectnessAndLogic),
                        Severity = IssueSeverity.Critical,
                        FilePath = file,
                        LineNumber = line,
                        Description = $"Unimplemented stub 'throw new NotImplementedException()' in production method '{method.Identifier.Text}'.",
                        CodeSnippet = thrownText,
                        SuggestedFix = "Provide concrete production implementation before shipping.",
                        IsFixable = false
                    };
                }
            }
        }

        foreach (IdentifierNameSyntax id in root.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            SymbolInfo symInfo = model.GetSymbolInfo(id);
            if (symInfo.CandidateReason != CandidateReason.Ambiguous)
                continue;

            string[] candidateNames =
            [
                .. symInfo.CandidateSymbols
                    .OfType<INamedTypeSymbol>()
                    .Select(static candidate => candidate.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                    .Distinct(StringComparer.Ordinal)
            ];
            if (candidateNames.Length == 0)
                continue;

            int line = id.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
            ResolvedType? resolved = AmbiguityResolver.Resolve(id, resContext);
            string description;
            string suggestedFix;
            if (resolved is not null)
            {
                string target = resolved.RequiresGlobalPrefix
                    ? $"global::{resolved.FullyQualifiedName}"
                    : resolved.FullyQualifiedName;
                description = $"Ambiguous type reference '{id.Identifier.ValueText}' (CS0104). Context suggests '{target}' (Confidence={resolved.Confidence}); verify the intended type.";
                suggestedFix = $"Verify intent, then qualify '{id.Identifier.ValueText}' as '{target}'.";
            }
            else
            {
                description = $"Ambiguous type reference '{id.Identifier.ValueText}' (CS0104). Candidates: {string.Join(", ", candidateNames)}. No candidate was selected automatically.";
                suggestedFix = "Choose the intended candidate and qualify the reference with its global namespace.";
            }

            yield return new IssueModel
            {
                RuleId = "AMBIG001",
                IssueType = "Specialist-Ambiguity",
                Category = nameof(AuditDimension.CorrectnessAndLogic),
                Severity = IssueSeverity.High,
                FilePath = file,
                LineNumber = line,
                Description = description,
                CodeSnippet = id.Parent?.ToString() ?? id.ToString(),
                SuggestedFix = suggestedFix,
                IsFixable = false
            };
        }
    }

    private static IEnumerable<IssueModel> RunSecuritySpecialist(
        string file,
        string source,
        SourceText sourceText,
        SyntaxNode root)
    {
        foreach (Match m in SafeMatches(WeakCryptoRegex, source))
        {
            if (IsInsideCommentTrivia(root, m.Index))
                continue;

            int line = sourceText.Lines.GetLineFromPosition(m.Index).LineNumber + 1;
            yield return new IssueModel
            {
                RuleId = "SEC-CRYPTO-001",
                IssueType = "Specialist-Security",
                Category = nameof(AuditDimension.Security),
                Severity = IssueSeverity.High,
                FilePath = file,
                LineNumber = line,
                Description = $"Weak cryptographic primitive '{m.Groups[1].Value}' detected (OWASP ASVS V6).",
                CodeSnippet = m.Value,
                SuggestedFix = "Replace MD5/SHA1/DES with SHA256/SHA512 or AES-GCM.",
                IsFixable = false
            };
        }

        foreach (Match m in SafeMatches(JwtNoneRegex, source))
        {
            if (IsInsideCommentTrivia(root, m.Index))
                continue;

            int line = sourceText.Lines.GetLineFromPosition(m.Index).LineNumber + 1;
            yield return new IssueModel
            {
                RuleId = "SEC-AUTH-002",
                IssueType = "Specialist-Security",
                Category = nameof(AuditDimension.Security),
                Severity = IssueSeverity.Critical,
                FilePath = file,
                LineNumber = line,
                Description = "JWT signature/lifetime validation disabled or 'alg: none' permitted.",
                CodeSnippet = m.Value,
                SuggestedFix = "Enforce ValidateLifetime = true and strong asymmetric/symmetric JWT signing.",
                IsFixable = false
            };
        }

        foreach (Match m in SafeMatches(SqlConcatRegex, source))
        {
            if (IsInsideCommentTrivia(root, m.Index))
                continue;

            int line = sourceText.Lines.GetLineFromPosition(m.Index).LineNumber + 1;
            yield return new IssueModel
            {
                RuleId = "SEC-INJ-001",
                IssueType = "Specialist-Security",
                Category = nameof(AuditDimension.Security),
                Severity = IssueSeverity.Critical,
                FilePath = file,
                LineNumber = line,
                Description = "Potential SQL Injection via interpolated/concatenated command text.",
                CodeSnippet = m.Value,
                SuggestedFix = "Use parameterized SQL queries (SqlParameter / FromSqlInterpolated).",
                IsFixable = false
            };
        }

        foreach (Match m in SafeMatches(PiiLogRegex, source))
        {
            if (IsInsideCommentTrivia(root, m.Index))
                continue;

            int line = sourceText.Lines.GetLineFromPosition(m.Index).LineNumber + 1;
            yield return new IssueModel
            {
                RuleId = "SEC-PII-001",
                IssueType = "Specialist-Security",
                Category = nameof(AuditDimension.Security),
                Severity = IssueSeverity.High,
                FilePath = file,
                LineNumber = line,
                Description = "Sensitive credential/PII identifier written to log sink.",
                CodeSnippet = m.Value,
                SuggestedFix = "Redact sensitive fields before logging.",
                IsFixable = false
            };
        }
    }

    private static List<Match> SafeMatches(Regex regex, string input)
    {
        List<Match>? results = null;
        try
        {
            foreach (Match match in regex.Matches(input))
            {
                results ??= [];
                results.Add(match);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Isolate catastrophic backtracking timeouts so remaining rules still execute
        }
        return results ?? [];
    }

    private static bool IsInsideCommentTrivia(SyntaxNode root, int position)
    {
        if (position < 0 || position >= root.FullSpan.End)
            return false;

        SyntaxTrivia trivia = root.FindTrivia(position, findInsideTrivia: true);
        return trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
               trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) ||
               trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) ||
               trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia);
    }

    private static IEnumerable<IssueModel> RunCorrectnessSpecialist(string file, SyntaxNode root, bool isTestFile)
    {
        if (!isTestFile)
        {
            foreach (PostfixUnaryExpressionSyntax bang in root.DescendantNodes()
                .OfType<PostfixUnaryExpressionSyntax>()
                .Where(static p => p.IsKind(SyntaxKind.SuppressNullableWarningExpression) &&
                                   p.Parent is MemberAccessExpressionSyntax))
            {
                int line = bang.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CORR-NULL-001",
                    IssueType = "Specialist-Correctness",
                    Category = nameof(AuditDimension.CorrectnessAndLogic),
                    Severity = IssueSeverity.Medium,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Null-forgiving dereference '{bang}' bypasses compile-time null-safety check.",
                    CodeSnippet = bang.Parent?.ToString() ?? bang.ToString(),
                    SuggestedFix = "Use null-conditional '?.' or explicit null guard instead of '!'.",
                    IsFixable = false
                };
            }
        }

        foreach (BinaryExpressionSyntax bin in root.DescendantNodes()
            .OfType<BinaryExpressionSyntax>()
            .Where(static b => b.IsKind(SyntaxKind.LessThanOrEqualExpression) &&
                               b.Left is IdentifierNameSyntax &&
                               b.Right is MemberAccessExpressionSyntax { Name.Identifier.Text: "Length" or "Count" }))
        {
            string indexName = ((IdentifierNameSyntax)bin.Left).Identifier.ValueText;
            SyntaxNode? scope = bin.Parent switch
            {
                ForStatementSyntax forStmt => forStmt.Statement,
                WhileStatementSyntax whileStmt => whileStmt.Statement,
                IfStatementSyntax ifStmt => ifStmt.Statement,
                _ => null
            };

            if (scope is null)
                continue;

            bool isUsedInIndexer = scope.DescendantNodes()
                .OfType<ElementAccessExpressionSyntax>()
                .Any(ea => ea.ArgumentList.Arguments.Any(arg =>
                    arg.Expression is IdentifierNameSyntax id &&
                    id.Identifier.ValueText == indexName));

            if (!isUsedInIndexer)
                continue;

            int line = bin.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
            yield return new IssueModel
            {
                RuleId = "CORR-BOUNDS-001",
                IssueType = "Specialist-Correctness",
                Category = nameof(AuditDimension.CorrectnessAndLogic),
                Severity = IssueSeverity.High,
                FilePath = file,
                LineNumber = line,
                Description = $"Potential off-by-one boundary condition '{bin}' (<= Length/Count risks IndexOutOfRangeException).",
                CodeSnippet = bin.ToString(),
                SuggestedFix = "Verify whether strict '<' should be used for 0-based indexing.",
                IsFixable = false
            };
        }
    }

    private static IEnumerable<IssueModel> RunPerformanceSpecialist(
        string file,
        SyntaxNode root,
        SemanticModel semanticModel)
    {
        foreach (InvocationExpressionSyntax inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            string? methodName = GetInvokedMethodName(inv.Expression);
            if (methodName is null || !NPlusOneCallNames.Contains(methodName))
                continue;

            if (!IsInsideLoop(inv))
                continue;

            int line = inv.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
            yield return new IssueModel
            {
                RuleId = "PERF-NPLUS1-001",
                IssueType = "Specialist-Performance",
                Category = nameof(AuditDimension.PerformanceAndScalability),
                Severity = IssueSeverity.High,
                FilePath = file,
                LineNumber = line,
                Description = $"Potential N+1 query / network round-trip inside loop: '{inv.Expression}'.",
                CodeSnippet = inv.ToString(),
                SuggestedFix = "Batch queries outside the loop (e.g., WHERE Id IN (...) or Task.WhenAll).",
                IsFixable = false
            };
        }

        foreach (AssignmentExpressionSyntax assign in root.DescendantNodes()
            .OfType<AssignmentExpressionSyntax>()
            .Where(static a => a.IsKind(SyntaxKind.AddAssignmentExpression)))
        {
            if (!IsInsideLoop(assign))
                continue;

            bool isStringRight = assign.Right is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } or InterpolatedStringExpressionSyntax;
            bool isStringLeft = semanticModel.GetTypeInfo(assign.Left).Type?.SpecialType == SpecialType.System_String;
            if (!isStringRight && !isStringLeft)
                continue;

            int line = assign.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
            yield return new IssueModel
            {
                RuleId = "PERF-STR-001",
                IssueType = "Specialist-Performance",
                Category = nameof(AuditDimension.PerformanceAndScalability),
                Severity = IssueSeverity.Medium,
                FilePath = file,
                LineNumber = line,
                Description = "Quadratic O(n²) string concatenation inside loop.",
                CodeSnippet = assign.ToString(),
                SuggestedFix = "Use System.Text.StringBuilder for loop accumulation.",
                IsFixable = false
            };
        }
    }

    private static bool IsInsideLoop(SyntaxNode node)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is LambdaExpressionSyntax or LocalFunctionStatementSyntax or AnonymousMethodExpressionSyntax)
                return false;

            if (current is CommonForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax)
                return true;
        }
        return false;
    }

    private static IEnumerable<IssueModel> RunMaintainabilityAndConstantsSpecialist(string file, SyntaxNode root)
    {
        foreach (MethodDeclarationSyntax method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            SyntaxNode executableNode = (SyntaxNode?)method.Body ?? (SyntaxNode?)method.ExpressionBody ?? method;
            FileLinePositionSpan span = executableNode.GetLocation().GetMappedLineSpan();
            int lineCount = span.EndLinePosition.Line - span.StartLinePosition.Line + 1;
            int line = method.Identifier.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;

            if (lineCount > MaxMethodLinesThreshold)
            {
                yield return new IssueModel
                {
                    RuleId = "MAINT-LEN-001",
                    IssueType = "Specialist-Maintainability",
                    Category = nameof(AuditDimension.MaintainabilityAndCodeHealth),
                    Severity = IssueSeverity.Medium,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Method '{method.Identifier.Text}' spans {lineCount} lines (threshold: {MaxMethodLinesThreshold}).",
                    CodeSnippet = $"{method.ReturnType} {method.Identifier.Text}(...)",
                    SuggestedFix = "Decompose into cohesive single-responsibility helper methods.",
                    IsFixable = false
                };
            }

            int maxNesting = ComputeMaxControlFlowNesting(executableNode);
            if (maxNesting > MaxNestingDepthThreshold)
            {
                yield return new IssueModel
                {
                    RuleId = "MAINT-NEST-001",
                    IssueType = "Specialist-Maintainability",
                    Category = nameof(AuditDimension.MaintainabilityAndCodeHealth),
                    Severity = IssueSeverity.Medium,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Method '{method.Identifier.Text}' has nesting depth {maxNesting} (threshold: {MaxNestingDepthThreshold}).",
                    CodeSnippet = $"{method.Identifier.Text} (nesting={maxNesting})",
                    SuggestedFix = "Flatten control flow using guard clauses and early returns.",
                    IsFixable = false
                };
            }
        }

        foreach (InvocationExpressionSyntax inv in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            string? target = GetInvokedMethodName(inv.Expression);
            if (target is "SendMessage" or "PostMessage" &&
                inv.ArgumentList.Arguments.Count >= 2 &&
                inv.ArgumentList.Arguments[1].Expression is LiteralExpressionSyntax lit &&
                TryParseIntLiteral(lit.Token.Text, out int msgCode) &&
                Win32ConstantCatalog.KnownWindowMessages.TryGetValue(msgCode, out string? enumMember))
            {
                int line = inv.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "ENUM001",
                    IssueType = "Specialist-Maintainability",
                    Category = nameof(AuditDimension.MaintainabilityAndCodeHealth),
                    Severity = IssueSeverity.Medium,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Magic Win32 constant '{lit.Token.Text}' in '{target}' should use named enum '{enumMember}'.",
                    CodeSnippet = inv.ToString(),
                    SuggestedFix = $"Replace '{lit.Token.Text}' with '{enumMember}'.",
                    IsFixable = false
                };
            }
        }

        Dictionary<string, List<LiteralExpressionSyntax>> stringOccurrences = new(StringComparer.Ordinal);
        foreach (LiteralExpressionSyntax lit in root.DescendantNodes()
            .OfType<LiteralExpressionSyntax>()
            .Where(static l => l.IsKind(SyntaxKind.StringLiteralExpression) &&
                               l.Parent is not AttributeArgumentSyntax &&
                               !l.Ancestors().OfType<AttributeArgumentSyntax>().Any() &&
                               l.Ancestors().OfType<FieldDeclarationSyntax>().All(static f => !f.Modifiers.Any(SyntaxKind.ConstKeyword))))
        {
            string val = lit.Token.ValueText;
            if (val.Length < 4 || string.IsNullOrWhiteSpace(val))
                continue;

            if (HttpUriPrefixes.Any(p => val.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            {
                int line = lit.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CONST001",
                    IssueType = "Specialist-Maintainability",
                    Category = nameof(AuditDimension.MaintainabilityAndCodeHealth),
                    Severity = IssueSeverity.Low,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Hardcoded URI literal '{val}' should be extracted to a named constant or configuration.",
                    CodeSnippet = lit.Token.Text,
                    SuggestedFix = "Extract to 'private const string EndpointUrl = ...' or externalize to configuration.",
                    IsFixable = false
                };
                continue;
            }

            if (!stringOccurrences.TryGetValue(val, out var list))
            {
                list = [];
                stringOccurrences[val] = list;
            }
            list.Add(lit);
        }

        foreach (var (val, locations) in stringOccurrences)
        {
            if (locations.Count >= RepeatedLiteralThreshold)
            {
                int line = locations[0].GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CONST001",
                    IssueType = "Specialist-Maintainability",
                    Category = nameof(AuditDimension.MaintainabilityAndCodeHealth),
                    Severity = IssueSeverity.Low,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"String literal \"{val}\" is repeated {locations.Count} times (threshold: {RepeatedLiteralThreshold}).",
                    CodeSnippet = $"\"{val}\"",
                    SuggestedFix = "Extract repeated literal into a named 'private const string' field.",
                    IsFixable = false
                };
            }
        }
    }

    private static IEnumerable<IssueModel> RunArchitectureSpecialist(string file, SyntaxNode root)
    {
        if (!IsDomainLayerPath(file))
            yield break;

        foreach (UsingDirectiveSyntax u in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            string ns = u.Name?.ToString() ?? string.Empty;
            if (ns.Contains("Windows.Forms", StringComparison.Ordinal) ||
                ns.Contains("EntityFramework", StringComparison.Ordinal) ||
                ns.Contains("SqlClient", StringComparison.Ordinal) ||
                ns.Contains("Infrastructure", StringComparison.Ordinal) ||
                ns.Contains(".Theme", StringComparison.Ordinal))
            {
                int line = u.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "ARCH-DEP-001",
                    IssueType = "Specialist-Architecture",
                    Category = nameof(AuditDimension.ArchitectureAndDesign),
                    Severity = IssueSeverity.High,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Clean Architecture layering violation: Domain/Model file imports '{ns}'.",
                    CodeSnippet = u.ToString(),
                    SuggestedFix = "Invert dependency via an interface in Core/Domain and implement in Infrastructure/UI.",
                    IsFixable = false
                };
            }
        }

        // CS1574 / ARCH-DEP-001: XML doc <see cref="Theme.*"/> coupling Core to UI layer
        foreach (SyntaxTrivia trivia in root.DescendantTrivia())
        {
            if (!trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) &&
                !trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                continue;
            }

            string docText = trivia.ToString();
            if (docText.Contains("cref=\"Theme.", StringComparison.Ordinal) ||
                docText.Contains("cref=\"BlackStarHydra360.Theme", StringComparison.Ordinal))
            {
                int line = trivia.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "CS1574",
                    IssueType = "Specialist-Architecture",
                    Category = nameof(AuditDimension.ArchitectureAndDesign),
                    Severity = IssueSeverity.High,
                    FilePath = file,
                    LineNumber = line,
                    Description = "XML doc comment <see cref=\"Theme.*\"/> couples Core layer to UI/Theme namespace (CS1574 / ARCH-DEP-001).",
                    CodeSnippet = docText.Trim(),
                    SuggestedFix = "Remove UI namespace cref from Core XML documentation.",
                    IsFixable = true
                };
            }
        }
    }

    private static bool IsDomainLayerPath(string filePath)
    {
        string? directory = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(directory))
            return false;

        string[] segments = directory.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string segment in segments)
        {
            if (DomainLayerSegmentNames.Contains(segment))
                return true;
        }
        return false;
    }

    private static IEnumerable<IssueModel> RunTestingSpecialist(string file, SyntaxNode root)
    {
        foreach (MethodDeclarationSyntax method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            bool isTestMethod = method.AttributeLists
                .SelectMany(static al => al.Attributes)
                .Any(static a => a.Name.ToString() is "Fact" or "Theory" or "Test" or "TestMethod" or "FactAttribute" or "TheoryAttribute");

            if (!isTestMethod || (method.Body is null && method.ExpressionBody is null))
                continue;

            int line = method.Identifier.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
            string bodyText = ((SyntaxNode?)method.Body ?? method.ExpressionBody!).ToString();

            bool hasAssertion = bodyText.Contains("Assert.", StringComparison.Ordinal) ||
                                bodyText.Contains(".Should()", StringComparison.Ordinal) ||
                                bodyText.Contains("Verify(", StringComparison.Ordinal) ||
                                bodyText.Contains("Received(", StringComparison.Ordinal);

            if (!hasAssertion)
            {
                yield return new IssueModel
                {
                    RuleId = "TEST-TAUT-001",
                    IssueType = "Specialist-Testing",
                    Category = nameof(AuditDimension.TestingAndVerification),
                    Severity = IssueSeverity.High,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Tautological test '{method.Identifier.Text}': contains no assertions and passes even on broken code.",
                    CodeSnippet = $"{method.Identifier.Text}()",
                    SuggestedFix = "Add concrete state/output assertions that fail when production behavior regresses.",
                    IsFixable = false
                };
            }

            int mockCount = SafeMatches(MockCreationRegex, bodyText).Count;
            if (mockCount >= OverMockingThreshold)
            {
                yield return new IssueModel
                {
                    RuleId = "TEST-MOCK-001",
                    IssueType = "Specialist-Testing",
                    Category = nameof(AuditDimension.TestingAndVerification),
                    Severity = IssueSeverity.Medium,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Over-mocked test '{method.Identifier.Text}' ({mockCount} mocks) may mask real integration bugs.",
                    CodeSnippet = $"{method.Identifier.Text} ({mockCount} mocks)",
                    SuggestedFix = "Replace pure data/collaborator mocks with real lightweight instances or integration tests.",
                    IsFixable = false
                };
            }
        }
    }

    private static IEnumerable<IssueModel> RunOperabilitySpecialist(string file, SyntaxNode root)
    {
        foreach (LiteralExpressionSyntax lit in root.DescendantNodes()
            .OfType<LiteralExpressionSyntax>()
            .Where(static l => l.IsKind(SyntaxKind.StringLiteralExpression)))
        {
            string val = lit.Token.ValueText;
            if (val.StartsWith("Server=", StringComparison.OrdinalIgnoreCase) ||
                val.StartsWith("Data Source=", StringComparison.OrdinalIgnoreCase) ||
                val.Contains("://localhost:", StringComparison.OrdinalIgnoreCase) ||
                val is "127.0.0.1" or "0.0.0.0")
            {
                int line = lit.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "OPS-CFG-001",
                    IssueType = "Specialist-Operability",
                    Category = nameof(AuditDimension.OperabilityAndObservability),
                    Severity = IssueSeverity.Medium,
                    FilePath = file,
                    LineNumber = line,
                    Description = "Hardcoded environment/connection configuration detected in source code.",
                    CodeSnippet = lit.Token.Text,
                    SuggestedFix = "Externalize to appsettings.json or validated environment variables.",
                    IsFixable = false
                };
            }
        }

        foreach (CatchClauseSyntax catchClause in root.DescendantNodes().OfType<CatchClauseSyntax>())
        {
            if (catchClause.Block.Statements.Count == 0 && !catchClause.Block.DescendantTrivia().Any(static t =>
                t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)) &&
                !RoslynAuditor.IsExpectedEmptyCatch(catchClause))
            {
                int line = catchClause.CatchKeyword.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "OPS-OBS-001",
                    IssueType = "Specialist-Operability",
                    Category = nameof(AuditDimension.OperabilityAndObservability),
                    Severity = IssueSeverity.High,
                    FilePath = file,
                    LineNumber = line,
                    Description = "Silent empty catch block swallows runtime failures with zero telemetry or diagnostic logging.",
                    CodeSnippet = catchClause.Declaration?.ToString() ?? "catch",
                    SuggestedFix = "Log the exception with structured context or rethrow if unrecoverable.",
                    IsFixable = false
                };
            }
        }
    }

    private static IEnumerable<IssueModel> RunDocumentationSpecialist(
        string file,
        SyntaxNode root,
        SemanticModel semanticModel,
        bool isTestFile)
    {
        if (isTestFile)
            yield break;

        foreach (TypeDeclarationSyntax typeDecl in root.DescendantNodes()
            .OfType<TypeDeclarationSyntax>()
            .Where(static t => t is ClassDeclarationSyntax or InterfaceDeclarationSyntax or RecordDeclarationSyntax &&
                               t.Modifiers.Any(SyntaxKind.PublicKeyword) &&
                               !t.Identifier.Text.EndsWith("Tests", StringComparison.Ordinal)))
        {
            INamedTypeSymbol? symbol = semanticModel.GetDeclaredSymbol(typeDecl);
            if (symbol is not null && !string.IsNullOrEmpty(symbol.GetDocumentationCommentXml()))
                continue;

            bool hasXmlDoc = typeDecl.GetLeadingTrivia()
                .Any(static t => t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) ||
                                 t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia));

            int publicMembers = typeDecl.Members.Count(static m =>
                m is MethodDeclarationSyntax or PropertyDeclarationSyntax &&
                (m.Modifiers.Any(SyntaxKind.PublicKeyword) || m.Parent is InterfaceDeclarationSyntax));

            if (!hasXmlDoc && publicMembers >= PublicMembersDocThreshold)
            {
                int line = typeDecl.Identifier.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                yield return new IssueModel
                {
                    RuleId = "DOC-API-001",
                    IssueType = "Specialist-Documentation",
                    Category = nameof(AuditDimension.DocumentationAndKnowledge),
                    Severity = IssueSeverity.Low,
                    FilePath = file,
                    LineNumber = line,
                    Description = $"Public API surface '{typeDecl.Identifier.Text}' ({publicMembers} public members) lacks XML summary documentation.",
                    CodeSnippet = $"public {typeDecl.Keyword.Text} {typeDecl.Identifier.Text}",
                    SuggestedFix = "Add /// <summary> XML documentation explaining responsibilities and invariants.",
                    IsFixable = false
                };
            }
        }
    }

    private static IEnumerable<IssueModel> RunRepoLevelDocsAndOpsCheck(string rootDir)
    {
        if (!IsProjectOrRepositoryRoot(rootDir))
            yield break;

        string readmePath = Path.Combine(rootDir, "README.md");
        if (!File.Exists(readmePath))
        {
            yield return new IssueModel
            {
                RuleId = "DOC-README-001",
                IssueType = "Specialist-Documentation",
                Category = nameof(AuditDimension.DocumentationAndKnowledge),
                Severity = IssueSeverity.Low,
                FilePath = rootDir,
                LineNumber = 1,
                Description = "Repository/project root is missing a README.md onboarding and architecture guide.",
                CodeSnippet = "Missing README.md",
                SuggestedFix = "Add README.md covering setup, build commands, and architecture overview.",
                IsFixable = false
            };
        }
    }

    private static bool IsProjectOrRepositoryRoot(string dirPath)
    {
        try
        {
            if (Directory.Exists(Path.Combine(dirPath, ".git")))
                return true;

            return Directory.EnumerateFiles(dirPath, "*.sln", SearchOption.TopDirectoryOnly).Any() ||
                   Directory.EnumerateFiles(dirPath, "*.slnx", SearchOption.TopDirectoryOnly).Any() ||
                   Directory.EnumerateFiles(dirPath, "*.csproj", SearchOption.TopDirectoryOnly).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryParseIntLiteral(string rawToken, out int value)
    {
        string cleaned = rawToken.Replace("_", string.Empty, StringComparison.Ordinal);
        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return int.TryParse(cleaned.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        return int.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static int ComputeMaxControlFlowNesting(SyntaxNode? node)
    {
        if (node is null)
            return 0;

        int maxDepth = 0;
        foreach (StatementSyntax stmt in node.DescendantNodes().OfType<StatementSyntax>())
        {
            if (!IsControlFlowNestingStatement(stmt))
                continue;

            int depth = 1;
            for (SyntaxNode? ancestor = stmt.Parent; ancestor is not null && ancestor != node; ancestor = ancestor.Parent)
            {
                if (ancestor is StatementSyntax ancestorStmt && IsControlFlowNestingStatement(ancestorStmt))
                    depth++;
            }

            if (depth > maxDepth)
                maxDepth = depth;
        }

        return maxDepth;
    }

    private static bool IsControlFlowNestingStatement(StatementSyntax stmt) => stmt switch
    {
        IfStatementSyntax ifStmt => ifStmt.Parent is not ElseClauseSyntax,
        CommonForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax or TryStatementSyntax or SwitchStatementSyntax => true,
        _ => false
    };
}