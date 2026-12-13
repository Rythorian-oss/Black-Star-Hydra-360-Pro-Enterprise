using BlackStarHydra360.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Cross-references C# types, WinForms Designer/Resource files, and NuGet PackageReferences
/// to detect unreferenced types, orphaned designer/resource files, and unused packages.
/// </summary>
public static class DeadAssetAuditor
{
    private const long MaxFileSizeBytes = 10 * 1024 * 1024;
    private const long MaxProjectFileChars = 2 * 1024 * 1024;
    private const int ReadBufferSize = 16_384;

    private static readonly FrozenDictionary<string, string[]> PackageNamespaceHints =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Newtonsoft.Json"] = ["Newtonsoft.Json"],
            ["Dapper"] = ["Dapper"],
            ["Serilog"] = ["Serilog"],
            ["Polly"] = ["Polly"],
            ["AutoMapper"] = ["AutoMapper"],
            ["FluentValidation"] = ["FluentValidation"],
            ["MediatR"] = ["MediatR"],
            ["Humanizer"] = ["Humanizer"],
            ["Humanizer.Core"] = ["Humanizer"],
            ["CsvHelper"] = ["CsvHelper"],
            ["Bogus"] = ["Bogus"],
            ["Moq"] = ["Moq"],
            ["NSubstitute"] = ["NSubstitute"],
            ["FluentAssertions"] = ["FluentAssertions"],
            ["BenchmarkDotNet"] = ["BenchmarkDotNet"],
            ["StackExchange.Redis"] = ["StackExchange.Redis"],
            ["Azure.Identity"] = ["Azure.Identity"],
            ["Azure.Storage.Blobs"] = ["Azure.Storage.Blobs"],
            ["Microsoft.EntityFrameworkCore"] = ["Microsoft.EntityFrameworkCore"],
            ["Microsoft.CodeAnalysis.CSharp"] = ["Microsoft.CodeAnalysis"],
            ["Microsoft.Build.Locator"] = ["Microsoft.Build.Locator"],
            ["NAudio"] = ["NAudio"],
            ["Microsoft.ML.OnnxRuntime"] = ["Microsoft.ML.OnnxRuntime"]
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> IgnoredDirectoryNames =
        new[] { "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages", "TestResults" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> GeneratedFileSuffixes =
        new[] { ".g.cs", ".g.i.cs", ".designer.cs", ".assemblyinfo.cs", ".assemblyattributes.cs" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> EntryOrWellKnownTypeNames =
        new[] { "Program", "MainForm", "Form1", "Startup", "App" }
            .ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> IgnoredBaseTypeSuffixes =
        new[]
        {
            "Attribute", "Form", "UserControl", "Control", "Component",
            "Page", "Window", "Exception", "DbContext", "ControllerBase",
            "Controller", "BackgroundService", "Profile", "Hub"
        }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> TestOrDiAttributeNames =
        new[]
        {
            "TestClass", "TestClassAttribute",
            "TestFixture", "TestFixtureAttribute",
            "GeneratedCode", "GeneratedCodeAttribute",
            "CompilerGenerated", "CompilerGeneratedAttribute",
            "ExcludeFromCodeCoverage", "ExcludeFromCodeCoverageAttribute"
        }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    private static readonly XmlReaderSettings SecureXmlReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxProjectFileChars,
        IgnoreComments = true,
        IgnoreWhitespace = true
    };

    private readonly record struct DeclaredTypeInfo(
        string TypeName,
        string TypeKeyword,
        string FilePath,
        int Line,
        bool HasSameFileReference);

    private sealed record FileAnalysisResult(
        string FilePath,
        HashSet<string> ReferencedIdentifiers,
        HashSet<string> ReferencedNamespaces,
        List<DeclaredTypeInfo> DeclaredTypes);

    /// <summary><!-- scaffold -->Scaffold documentation for method ScanDirectory.</summary>
    /// <param name="rootDir"><!-- scaffold -->Scaffold documentation for string parameter rootDir.</param>
    /// <param name="cancellationToken"><!-- scaffold -->Scaffold documentation for CancellationToken parameter cancellationToken.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the List&lt;IssueModel&gt; result.</returns>
    public static List<IssueModel> ScanDirectory(string rootDir, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDir);
        return ScanDirectoryCore(rootDir, onIssueFound: null, cancellationToken);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ScanDirectoryAsync.</summary>
    /// <param name="rootDir"><!-- scaffold -->Scaffold documentation for string parameter rootDir.</param>
    /// <param name="onIssueFound"><!-- scaffold -->Scaffold documentation for Action&lt;IssueModel&gt;? parameter onIssueFound.</param>
    /// <param name="cancellationToken"><!-- scaffold -->Scaffold documentation for CancellationToken parameter cancellationToken.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public static Task<List<IssueModel>> ScanDirectoryAsync(
        string rootDir,
        Action<IssueModel>? onIssueFound = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDir);
        return Task.Run(() => ScanDirectoryCore(rootDir, onIssueFound, cancellationToken), cancellationToken);
    }

    private static List<IssueModel> ScanDirectoryCore(
        string rootDir,
        Action<IssueModel>? onIssueFound,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(rootDir))
            return [];

        List<string> csFiles = [];
        List<string> resxFiles = [];
        List<string> csprojFiles = [];
        HashSet<string> existingCsPaths = new(PathComparer);

        EnumerateProjectFiles(rootDir, csFiles, resxFiles, csprojFiles, existingCsPaths, cancellationToken);

        csFiles.Sort(PathComparer);
        resxFiles.Sort(PathComparer);
        csprojFiles.Sort(PathComparer);

        List<IssueModel> issues = [];
        object callbackSync = new();

        void EmitIssue(IssueModel issue)
        {
            issues.Add(issue);
            if (onIssueFound is not null)
            {
                lock (callbackSync)
                {
                    onIssueFound(issue);
                }
            }
        }

        // 1. Orphaned WinForms/WPF .Designer.cs files
        foreach (string csFile in csFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!csFile.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase))
                continue;

            string baseCs = string.Concat(csFile.AsSpan(0, csFile.Length - ".Designer.cs".Length), ".cs");
            if (!existingCsPaths.Contains(baseCs))
            {
                string fileName = Path.GetFileName(csFile);
                EmitIssue(new IssueModel
                {
                    RuleId = "DEAD001",
                    FilePath = csFile,
                    LineNumber = 1,
                    Column = 1,
                    Category = "Dead Code / Assets",
                    Description = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Orphaned designer file '{fileName}' has no matching code-behind '{Path.GetFileName(baseCs)}'."),
                    Severity = IssueSeverity.Warning,
                    CodeSnippet = fileName,
                    SuggestedFix = "Remove orphaned .Designer.cs file or restore its parent form/control.",
                    IsFixable = false,
                    IssueType = "Roslyn"
                });
            }
        }

        // 2. Orphaned .resx resource files (supporting BCP-47 satellite culture suffixes)
        foreach (string resxFile in resxFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fileNameNoExt = Path.GetFileNameWithoutExtension(resxFile);
            if (fileNameNoExt.Equals("Resources", StringComparison.OrdinalIgnoreCase))
                continue;

            string baseTypeName = StripCultureSuffix(fileNameNoExt);
            string dir = Path.GetDirectoryName(resxFile) ?? string.Empty;
            string matchingCs = Path.Combine(dir, baseTypeName + ".cs");
            string matchingDesignerCs = Path.Combine(dir, baseTypeName + ".Designer.cs");

            if (!existingCsPaths.Contains(matchingCs) && !existingCsPaths.Contains(matchingDesignerCs))
            {
                string resxName = Path.GetFileName(resxFile);
                EmitIssue(new IssueModel
                {
                    RuleId = "DEAD002",
                    FilePath = resxFile,
                    LineNumber = 1,
                    Column = 1,
                    Category = "Dead Code / Assets",
                    Description = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Orphaned resource file '{resxName}' has no matching '{baseTypeName}.cs'."),
                    Severity = IssueSeverity.Info,
                    CodeSnippet = resxName,
                    SuggestedFix = "Delete unused .resx resource file.",
                    IsFixable = false,
                    IssueType = "Roslyn"
                });
            }
        }

        // 3. Bounded-parallel Roslyn syntax analysis across C# files
        ConcurrentBag<FileAnalysisResult> fileResults = [];
        ParallelOptions parallelOptions = new()
        {
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount),
            CancellationToken = cancellationToken
        };

        Parallel.ForEach(csFiles, parallelOptions, csPath =>
        {
            FileAnalysisResult? result = AnalyzeCSharpFile(csPath, cancellationToken);
            if (result is not null)
                fileResults.Add(result);
        });

        FileAnalysisResult[] orderedResults =
        [
            .. fileResults.OrderBy(static r => r.FilePath, PathComparer)
        ];

        Dictionary<string, int> crossFileReferenceCounts = new(StringComparer.Ordinal);
        HashSet<string> referencedNamespacesAndQualifiers = new(StringComparer.Ordinal);
        List<DeclaredTypeInfo> allDeclaredTypes = [];

        foreach (FileAnalysisResult result in orderedResults)
        {
            foreach (string id in result.ReferencedIdentifiers)
            {
                crossFileReferenceCounts[id] = crossFileReferenceCounts.GetValueOrDefault(id) + 1;
            }

            referencedNamespacesAndQualifiers.UnionWith(result.ReferencedNamespaces);
            allDeclaredTypes.AddRange(result.DeclaredTypes);
        }

        // 4. Unreferenced C# types (neither referenced in another file nor outside their own declaration in the same file)
        foreach (DeclaredTypeInfo info in allDeclaredTypes)
        {
            if (info.HasSameFileReference)
                continue;

            if (crossFileReferenceCounts.GetValueOrDefault(info.TypeName) == 0)
            {
                EmitIssue(new IssueModel
                {
                    RuleId = "DEAD003",
                    FilePath = info.FilePath,
                    LineNumber = info.Line,
                    Column = 1,
                    Category = "Dead Code / Assets",
                    Description = string.Create(
                        CultureInfo.InvariantCulture,
                        $"{info.TypeKeyword} '{info.TypeName}' is never referenced in '{Path.GetFileName(info.FilePath)}' or any other scanned file."),
                    Severity = IssueSeverity.Info,
                    CodeSnippet = string.Create(CultureInfo.InvariantCulture, $"{info.TypeKeyword.ToLowerInvariant()} {info.TypeName}"),
                    SuggestedFix = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Verify whether '{info.TypeName}' is dead code or instantiated dynamically via DI/reflection."),
                    IsFixable = false,
                    IssueType = "Roslyn"
                });
            }
        }

        // 5. Unused NuGet PackageReference entries in .csproj files
        foreach (string csproj in csprojFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InspectProjectPackages(csproj, referencedNamespacesAndQualifiers, EmitIssue);
        }

        issues.Sort(static (a, b) =>
        {
            int pathCmp = PathComparer.Compare(a.FilePath, b.FilePath);
            if (pathCmp != 0)
                return pathCmp;

            int lineCmp = a.LineNumber.CompareTo(b.LineNumber);
            if (lineCmp != 0)
                return lineCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(a.RuleId, b.RuleId);
        });

        return issues;
    }

    private static FileAnalysisResult? AnalyzeCSharpFile(string csPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        SourceText sourceText;
        try
        {
            FileInfo fileInfo = new(csPath);
            if (!fileInfo.Exists || fileInfo.Length is 0 or > MaxFileSizeBytes)
                return null;

            using FileStream stream = new(
                csPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: ReadBufferSize,
                FileOptions.SequentialScan);

            sourceText = SourceText.From(stream, Encoding.UTF8, canBeEmbedded: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText, path: csPath, cancellationToken: cancellationToken);
        SyntaxNode root = tree.GetRoot(cancellationToken);

        HashSet<string> referencedIdentifiers = new(StringComparer.Ordinal);
        HashSet<string> referencedNamespaces = new(StringComparer.Ordinal);
        HashSet<SyntaxToken> declarationOnlyTokens = [];

        bool isGenerated = IsGeneratedFileName(Path.GetFileName(csPath)) || IsAutoGeneratedSyntaxTree(root);
        List<BaseTypeDeclarationSyntax> candidateDeclarations = [];

        if (!isGenerated)
        {
            foreach (BaseTypeDeclarationSyntax typeDecl in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                if (typeDecl is not (ClassDeclarationSyntax or RecordDeclarationSyntax or StructDeclarationSyntax or InterfaceDeclarationSyntax or EnumDeclarationSyntax))
                    continue;

                declarationOnlyTokens.Add(typeDecl.Identifier);

                if (typeDecl is TypeDeclarationSyntax complexType)
                {
                    foreach (ConstructorDeclarationSyntax ctor in complexType.Members.OfType<ConstructorDeclarationSyntax>())
                        declarationOnlyTokens.Add(ctor.Identifier);

                    foreach (DestructorDeclarationSyntax dtor in complexType.Members.OfType<DestructorDeclarationSyntax>())
                        declarationOnlyTokens.Add(dtor.Identifier);
                }

                if (ShouldAuditTypeDeclaration(typeDecl))
                    candidateDeclarations.Add(typeDecl);
            }
        }

        if (root is CompilationUnitSyntax cu)
        {
            foreach (UsingDirectiveSyntax u in cu.Usings)
                CollectUsingNamespaces(u, referencedNamespaces);
        }

        foreach (SyntaxNodeOrToken nodeOrToken in root.DescendantNodesAndTokens())
        {
            if (nodeOrToken.IsToken)
            {
                SyntaxToken tok = nodeOrToken.AsToken();
                if (tok.IsKind(SyntaxKind.IdentifierToken) && !declarationOnlyTokens.Contains(tok))
                    referencedIdentifiers.Add(tok.Text);
            }
            else
            {
                SyntaxNode? node = nodeOrToken.AsNode();
                if (node is BaseNamespaceDeclarationSyntax nsDecl)
                {
                    referencedNamespaces.Add(nsDecl.Name.ToString());
                    foreach (UsingDirectiveSyntax u in nsDecl.Usings)
                        CollectUsingNamespaces(u, referencedNamespaces);
                }
                else if (node is QualifiedNameSyntax qn)
                {
                    referencedNamespaces.Add(qn.Left.ToString());
                }
                else if (node is MemberAccessExpressionSyntax ma &&
                         ma.Expression is MemberAccessExpressionSyntax innerMa)
                {
                    referencedNamespaces.Add(innerMa.ToString());
                }
            }
        }

        List<DeclaredTypeInfo> declaredTypes = [];
        foreach (BaseTypeDeclarationSyntax typeDecl in candidateDeclarations)
        {
            string typeName = typeDecl.Identifier.Text;
            int line = typeDecl.Identifier.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
            bool hasSameFileRef = referencedIdentifiers.Contains(typeName);
            string typeKeyword = typeDecl switch
            {
                RecordDeclarationSyntax rec when rec.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword) => "Record struct",
                RecordDeclarationSyntax => "Record",
                StructDeclarationSyntax => "Struct",
                InterfaceDeclarationSyntax => "Interface",
                EnumDeclarationSyntax => "Enum",
                _ => "Class"
            };

            declaredTypes.Add(new DeclaredTypeInfo(typeName, typeKeyword, csPath, line, hasSameFileRef));
        }

        return new FileAnalysisResult(csPath, referencedIdentifiers, referencedNamespaces, declaredTypes);
    }

    private static void CollectUsingNamespaces(UsingDirectiveSyntax usingDirective, HashSet<string> namespaces)
    {
        if (usingDirective.Name is null)
            return;

        string fullName = usingDirective.Name.ToString();
        namespaces.Add(fullName);

        // For `using static Namespace.Type;`, also record the containing namespace `Namespace`
        if (usingDirective.StaticKeyword.IsKind(SyntaxKind.StaticKeyword))
        {
            int lastDot = fullName.LastIndexOf('.');
            if (lastDot > 0)
                namespaces.Add(fullName[..lastDot]);
        }
    }

    private static bool ShouldAuditTypeDeclaration(BaseTypeDeclarationSyntax typeDecl)
    {
        string typeName = typeDecl.Identifier.Text;
        if (string.IsNullOrEmpty(typeName) || EntryOrWellKnownTypeNames.Contains(typeName))
            return false;

        if (typeDecl.Modifiers.Any(SyntaxKind.PartialKeyword) ||
            typeDecl.Modifiers.Any(SyntaxKind.StaticKeyword) ||
            typeDecl.Modifiers.Any(SyntaxKind.AbstractKeyword))
        {
            return false;
        }

        foreach (AttributeListSyntax attrList in typeDecl.AttributeLists)
        {
            foreach (AttributeSyntax attr in attrList.Attributes)
            {
                string attrSimpleName = GetRightmostIdentifier(attr.Name);
                if (TestOrDiAttributeNames.Contains(attrSimpleName))
                    return false;
            }
        }

        if (HasIgnoredBaseType(typeDecl))
            return false;

        return true;
    }

    private static void InspectProjectPackages(
        string csprojPath,
        HashSet<string> referencedNamespacesAndQualifiers,
        Action<IssueModel> emitIssue)
    {
        XDocument doc;
        try
        {
            using FileStream stream = new(
                csprojPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: ReadBufferSize,
                FileOptions.SequentialScan);

            using XmlReader reader = XmlReader.Create(stream, SecureXmlReaderSettings);
            doc = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return;
        }

        string csprojName = Path.GetFileName(csprojPath);
        foreach (XElement pkg in doc.Descendants("PackageReference"))
        {
            string? include = pkg.Attribute("Include")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(include))
                continue;

            if (IsBuildOrAnalyzerOnlyPackage(pkg))
                continue;

            if (!PackageNamespaceHints.TryGetValue(include, out string[]? namespaces))
                continue;

            bool used = namespaces.Any(ns =>
                referencedNamespacesAndQualifiers.Any(r =>
                    r.Equals(ns, StringComparison.Ordinal) ||
                    (r.StartsWith(ns, StringComparison.Ordinal) && r.Length > ns.Length && r[ns.Length] == '.')));

            if (!used)
            {
                int lineNumber = pkg is IXmlLineInfo lineInfo && lineInfo.HasLineInfo()
                    ? lineInfo.LineNumber
                    : 1;

                emitIssue(new IssueModel
                {
                    RuleId = "DEAD004",
                    FilePath = csprojPath,
                    LineNumber = lineNumber,
                    Column = 1,
                    Category = "Dead Code / Assets",
                    Description = string.Create(
                        CultureInfo.InvariantCulture,
                        $"NuGet package '{include}' in '{csprojName}' has no matching using directives or qualified namespace usages in source files."),
                    Severity = IssueSeverity.Info,
                    CodeSnippet = string.Create(CultureInfo.InvariantCulture, $"<PackageReference Include=\"{include}\" />"),
                    SuggestedFix = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Remove unused PackageReference '{include}' if not loaded dynamically."),
                    IsFixable = false,
                    IssueType = "Roslyn"
                });
            }
        }
    }

    private static bool IsBuildOrAnalyzerOnlyPackage(XElement pkg)
    {
        string? privateAssets = pkg.Attribute("PrivateAssets")?.Value ?? pkg.Element("PrivateAssets")?.Value;
        if (!string.IsNullOrWhiteSpace(privateAssets) &&
            privateAssets.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? includeAssets = pkg.Attribute("IncludeAssets")?.Value ?? pkg.Element("IncludeAssets")?.Value;
        if (!string.IsNullOrWhiteSpace(includeAssets) &&
            !includeAssets.Contains("compile", StringComparison.OrdinalIgnoreCase) &&
            !includeAssets.Contains("runtime", StringComparison.OrdinalIgnoreCase) &&
            !includeAssets.Contains("all", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static void EnumerateProjectFiles(
        string rootDir,
        List<string> csFiles,
        List<string> resxFiles,
        List<string> csprojFiles,
        HashSet<string> existingCsPaths,
        CancellationToken cancellationToken)
    {
        EnumerationOptions options = new()
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        Stack<string> pendingDirs = new();
        pendingDirs.Push(rootDir);

        while (pendingDirs.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string currentDir = pendingDirs.Pop();

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(currentDir, "*", options);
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
                        pendingDirs.Push(entry);
                    continue;
                }

                if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    csFiles.Add(entry);
                    existingCsPaths.Add(entry);
                }
                else if (name.EndsWith(".resx", StringComparison.OrdinalIgnoreCase))
                {
                    resxFiles.Add(entry);
                }
                else if (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    csprojFiles.Add(entry);
                }
            }
        }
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

            if (trivia.ToString().Contains("<auto-generated", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool HasIgnoredBaseType(BaseTypeDeclarationSyntax typeDecl)
    {
        if (typeDecl.BaseList is null)
            return false;

        foreach (BaseTypeSyntax baseType in typeDecl.BaseList.Types)
        {
            string baseIdentifier = GetRightmostIdentifier(baseType.Type);
            if (string.IsNullOrEmpty(baseIdentifier))
                continue;

            foreach (string suffix in IgnoredBaseTypeSuffixes)
            {
                if (baseIdentifier.EndsWith(suffix, StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    private static string GetRightmostIdentifier(TypeSyntax typeSyntax) => typeSyntax switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        GenericNameSyntax gen => gen.Identifier.ValueText,
        QualifiedNameSyntax qn => GetRightmostIdentifier(qn.Right),
        AliasQualifiedNameSyntax aqn => GetRightmostIdentifier(aqn.Name),
        _ => string.Empty
    };

    private static string StripCultureSuffix(string fileNameWithoutExtension)
    {
        int dotIdx = fileNameWithoutExtension.LastIndexOf('.');
        if (dotIdx <= 0)
            return fileNameWithoutExtension;

        ReadOnlySpan<char> suffix = fileNameWithoutExtension.AsSpan(dotIdx + 1);
        return IsBcp47CultureTag(suffix)
            ? fileNameWithoutExtension[..dotIdx]
            : fileNameWithoutExtension;
    }

    private static bool IsBcp47CultureTag(ReadOnlySpan<char> candidate)
    {
        if (candidate.Length is < 2 or > 15)
            return false;

        int dashIdx = candidate.IndexOf('-');
        ReadOnlySpan<char> primaryLang = dashIdx >= 0 ? candidate[..dashIdx] : candidate;
        if (primaryLang.Length is < 2 or > 3)
            return false;

        for (int i = 0; i < primaryLang.Length; i++)
        {
            if (!char.IsAsciiLetter(primaryLang[i]))
                return false;
        }

        if (dashIdx < 0)
            return true;

        ReadOnlySpan<char> remainder = candidate[(dashIdx + 1)..];
        if (remainder.IsEmpty)
            return false;

        int subtagCount = 0;
        int start = 0;
        for (int i = 0; i <= remainder.Length; i++)
        {
            if (i < remainder.Length && remainder[i] != '-')
                continue;

            ReadOnlySpan<char> subtag = remainder[start..i];
            if (subtag.Length is < 2 or > 8)
                return false;

            for (int j = 0; j < subtag.Length; j++)
            {
                if (!char.IsAsciiLetterOrDigit(subtag[j]))
                    return false;
            }

            subtagCount++;
            if (subtagCount > 3)
                return false;

            start = i + 1;
        }

        return true;
    }
}