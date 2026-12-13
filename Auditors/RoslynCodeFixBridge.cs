using BlackStarHydra360.Backup;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Dynamically discovers and executes third-party Roslyn CodeFixProviders
/// from downloaded NuGet analyzer packs (Roslynator, SonarAnalyzer, StyleCop, .NET Analyzers, Meziantou)
/// with assembly version unification, .editorconfig/stylecop.json hydration, document-scope FixAll batching,
/// semantic verification, and faulty-provider quarantine.
/// </summary>
public static class RoslynCodeFixBridge
{
    private const string EmbeddedEditorConfig = """
        is_global = true
        csharp_using_directive_placement = outside_namespace:warning
        stylecop.ordering.usingDirectivesPlacement = outsideNamespace
        dotnet_sort_system_directives_first = true
        dotnet_style_qualification_for_field = false:warning
        dotnet_style_qualification_for_property = false:warning
        dotnet_style_qualification_for_method = false:warning
        dotnet_style_qualification_for_event = false:warning
        csharp_style_unused_value_expression_statement_preference = discard_variable:warning
        """;

    private static readonly ConcurrentDictionary<string, Lazy<CodeFixCatalog>> CachedCatalogByDir =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<Type, byte> QuarantinedProviders = new();

    private static readonly object DocumentCacheLock = new();
    private static CachedDocumentDiagnostics? _lastDocumentCache;

    /// <summary><!-- scaffold -->Scaffold documentation for method InvalidateAnalyzerCache.</summary>
    /// <param name="analyzersDirectory"><!-- scaffold -->Scaffold documentation for string parameter analyzersDirectory.</param>
    public static void InvalidateAnalyzerCache(string analyzersDirectory)
    {
        if (string.IsNullOrWhiteSpace(analyzersDirectory))
            return;

        string targetDir = Path.GetFullPath(analyzersDirectory);
        if (CachedCatalogByDir.TryRemove(targetDir, out Lazy<CodeFixCatalog>? removed) && removed.IsValueCreated)
            removed.Value.Unload();

        QuarantinedProviders.Clear();
        lock (DocumentCacheLock)
        {
            _lastDocumentCache?.Dispose();
            _lastDocumentCache = null;
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method HasRegisteredProvider.</summary>
    /// <param name="diagnosticId"><!-- scaffold -->Scaffold documentation for string parameter diagnosticId.</param>
    /// <param name="analyzersDirectory"><!-- scaffold -->Scaffold documentation for string? parameter analyzersDirectory.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    public static bool HasRegisteredProvider(string diagnosticId, string? analyzersDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(diagnosticId))
            return false;

        CodeFixCatalog catalog = GetOrBuildCatalog(analyzersDirectory);
        if (!catalog.ProvidersByDiagnosticId.TryGetValue(diagnosticId, out ImmutableArray<CodeFixProvider> providers) ||
            providers.IsEmpty)
        {
            return false;
        }

        return !providers.All(static p => QuarantinedProviders.ContainsKey(p.GetType()));
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method TryApplyExternalCodeFixAsync.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <param name="sourceCode"><!-- scaffold -->Scaffold documentation for string parameter sourceCode.</param>
    /// <param name="diagnosticId"><!-- scaffold -->Scaffold documentation for string parameter diagnosticId.</param>
    /// <param name="lineNumber"><!-- scaffold -->Scaffold documentation for int parameter lineNumber.</param>
    /// <param name="metadataReferences"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;MetadataReference&gt; parameter metadataReferences.</param>
    /// <param name="analyzersDirectory"><!-- scaffold -->Scaffold documentation for string? parameter analyzersDirectory.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;(bool Applied, string FixedCode, string Summary)&gt; result.</returns>
    public static async Task<(bool Applied, string FixedCode, string Summary)> TryApplyExternalCodeFixAsync(
        string filePath,
        string sourceCode,
        string diagnosticId,
        int lineNumber,
        IReadOnlyList<MetadataReference> metadataReferences,
        string? analyzersDirectory = null,
        CancellationToken ct = default)
    {
        var (applied, fixedCode, summary, _, _) = await TryApplyExternalCodeFixWithMetricsAsync(
            filePath,
            sourceCode,
            diagnosticId,
            lineNumber,
            metadataReferences,
            analyzersDirectory,
            ct).ConfigureAwait(false);

        return (applied, fixedCode, summary);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method TryApplyExternalCodeFixWithMetricsAsync.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <param name="sourceCode"><!-- scaffold -->Scaffold documentation for string parameter sourceCode.</param>
    /// <param name="diagnosticId"><!-- scaffold -->Scaffold documentation for string parameter diagnosticId.</param>
    /// <param name="lineNumber"><!-- scaffold -->Scaffold documentation for int parameter lineNumber.</param>
    /// <param name="metadataReferences"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;MetadataReference&gt; parameter metadataReferences.</param>
    /// <param name="analyzersDirectory"><!-- scaffold -->Scaffold documentation for string? parameter analyzersDirectory.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;(bool Applied, string FixedCode, string Summary, int BeforeCount, int AfterCount)&gt; result.</returns>
    public static async Task<(bool Applied, string FixedCode, string Summary, int BeforeCount, int AfterCount)> TryApplyExternalCodeFixWithMetricsAsync(
        string filePath,
        string sourceCode,
        string diagnosticId,
        int lineNumber,
        IReadOnlyList<MetadataReference> metadataReferences,
        string? analyzersDirectory = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourceCode) || string.IsNullOrWhiteSpace(diagnosticId))
            return (false, sourceCode, string.Empty, 0, 0);

        CodeFixCatalog catalog = GetOrBuildCatalog(analyzersDirectory);

        if (!catalog.ProvidersByDiagnosticId.TryGetValue(diagnosticId, out ImmutableArray<CodeFixProvider> matchingProviders) ||
            matchingProviders.IsEmpty)
        {
            return (false, sourceCode, string.Empty, 0, 0);
        }

        if (matchingProviders.All(static p => QuarantinedProviders.ContainsKey(p.GetType())))
            return (false, sourceCode, string.Empty, 0, 0);

        if (!catalog.AnalyzersByDiagnosticId.TryGetValue(diagnosticId, out ImmutableArray<DiagnosticAnalyzer> analyzers) ||
            analyzers.IsEmpty)
        {
            return (false, sourceCode, string.Empty, 0, 0);
        }

        CachedDocumentDiagnostics docState = await GetOrCreateDocumentStateAsync(
            filePath,
            sourceCode,
            metadataReferences,
            ct).ConfigureAwait(false);

        if (docState.Document is null || docState.Compilation is null)
            return (false, sourceCode, string.Empty, 0, 0);

        ImmutableArray<Diagnostic> diagnostics = await docState.GetDiagnosticsForAnalyzersAsync(
            diagnosticId,
            analyzers,
            ct).ConfigureAwait(false);

        ImmutableArray<Diagnostic> matchingDiagnostics = diagnostics
            .Where(d => d.Id.Equals(diagnosticId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => Math.Abs((d.Location.GetLineSpan().StartLinePosition.Line + 1) - lineNumber))
            .ToImmutableArray();

        int beforeCount = matchingDiagnostics.Length;
        if (beforeCount == 0)
            return (false, sourceCode, string.Empty, 0, 0);

        ImmutableHashSet<string> baselineErrorIds = docState.Compilation.GetDiagnostics(ct)
            .Where(static d => d.Severity is DiagnosticSeverity.Error)
            .Select(static d => d.Id)
            .ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);

        if (docState.UsingPlacement is UsingDirectivePlacement.OutsideNamespace &&
            (diagnosticId.Equals("SA1200", StringComparison.OrdinalIgnoreCase) ||
             diagnosticId.Equals("IDE0065", StringComparison.OrdinalIgnoreCase)))
        {
            string normalized = UsingDirectiveHoister.Normalize(sourceCode, docState.UsingPlacement);
            if (string.Equals(normalized, sourceCode, StringComparison.Ordinal))
                return (false, sourceCode, string.Empty, beforeCount, beforeCount);

            Document normalizedDocument = docState.Document.WithText(SourceText.From(normalized));
            Compilation? normalizedCompilation = await normalizedDocument.Project
                .GetCompilationAsync(ct)
                .ConfigureAwait(false);
            if (normalizedCompilation is null)
                return (false, sourceCode, string.Empty, beforeCount, beforeCount);

            bool introducedNewCompilerError = normalizedCompilation.GetDiagnostics(ct)
                .Where(static d => d.Severity is DiagnosticSeverity.Error)
                .Any(d => !string.Equals(d.Id, "CS8795", StringComparison.OrdinalIgnoreCase) &&
                          !baselineErrorIds.Contains(d.Id));
            if (introducedNewCompilerError)
                return (false, sourceCode, string.Empty, beforeCount, beforeCount);

            ImmutableArray<DiagnosticAnalyzer> uniquePlacementAnalyzers = [.. analyzers.Distinct()];
            CompilationWithAnalyzers normalizedWithAnalyzers = normalizedCompilation.WithAnalyzers(
                uniquePlacementAnalyzers,
                normalizedDocument.Project.AnalyzerOptions);

            ImmutableArray<Diagnostic> postPlacementDiags = await normalizedWithAnalyzers
                .GetAnalyzerDiagnosticsAsync(ct)
                .ConfigureAwait(false);

            int afterPlacementCount = postPlacementDiags.Count(
                d => d.Id.Equals(diagnosticId, StringComparison.OrdinalIgnoreCase));
            if (afterPlacementCount >= beforeCount)
                return (false, sourceCode, string.Empty, beforeCount, beforeCount);

            return (
                true,
                normalized,
                "Hoisted using directives outside namespace declarations",
                beforeCount,
                afterPlacementCount);
        }

        Diagnostic targetDiag = matchingDiagnostics[0];

        foreach (CodeFixProvider provider in matchingProviders)
        {
            ct.ThrowIfCancellationRequested();
            Type providerType = provider.GetType();
            if (QuarantinedProviders.ContainsKey(providerType))
                continue;

            List<CodeAction> registeredActions = [];
            CodeFixContext context = new(
                docState.Document,
                targetDiag,
                (action, _) => registeredActions.Add(action),
                ct);

            try
            {
                await provider.RegisterCodeFixesAsync(context).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (QuarantinedProviders.TryAdd(providerType, 0))
                    AppLogger.Debug($"Quarantined CodeFixProvider '{providerType.Name}' after failure on {diagnosticId}: {ex.Message}");
                continue;
            }

            if (registeredActions.Count == 0)
                continue;

            List<CodeAction> candidateActions = [];

            // Prefer document-wide FixAll batching when multiple occurrences exist in the file
            FixAllProvider? fixAll = provider.GetFixAllProvider();
            CodeAction? primaryAction = registeredActions[0];
            if (matchingDiagnostics.Length > 1 &&
                fixAll is not null &&
                fixAll.GetSupportedFixAllScopes().Contains(FixAllScope.Document) &&
                primaryAction.EquivalenceKey is not null)
            {
                try
                {
                    FixAllContext fixAllContext = new(
                        docState.Document,
                        provider,
                        FixAllScope.Document,
                        primaryAction.EquivalenceKey,
                        [diagnosticId],
                        new PrecomputedDiagnosticProvider(matchingDiagnostics),
                        ct);

                    CodeAction? batchAction = await fixAll.GetFixAsync(fixAllContext).ConfigureAwait(false);
                    if (batchAction is not null)
                        candidateActions.Add(batchAction);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AppLogger.Debug($"FixAll batch skipped for '{providerType.Name}' on {diagnosticId}: {ex.Message}");
                }
            }

            candidateActions.AddRange(registeredActions);

            foreach (CodeAction action in candidateActions)
            {
                ct.ThrowIfCancellationRequested();
                ImmutableArray<CodeActionOperation> operations;
                try
                {
                    operations = await action.GetOperationsAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (QuarantinedProviders.TryAdd(providerType, 0))
                        AppLogger.Debug($"Quarantined CodeFixProvider '{providerType.Name}' during GetOperationsAsync: {ex.Message}");
                    break;
                }

                foreach (ApplyChangesOperation applyOp in operations.OfType<ApplyChangesOperation>())
                {
                    Document? changedDoc = applyOp.ChangedSolution.GetDocument(docState.DocumentId);
                    if (changedDoc is null)
                        continue;

                    SourceText newText = await changedDoc.GetTextAsync(ct).ConfigureAwait(false);
                    string candidate = newText.ToString();
                    if (candidate == sourceCode)
                        continue;

                    candidate = UsingDirectiveHoister.Normalize(candidate, docState.UsingPlacement);

                    Document verifiedDoc = changedDoc.WithText(SourceText.From(candidate));
                    Compilation? updatedCompilation = await verifiedDoc.Project.GetCompilationAsync(ct).ConfigureAwait(false);
                    if (updatedCompilation is null)
                        continue;

                    bool introducedNewCompilerError = updatedCompilation.GetDiagnostics(ct)
                        .Where(static d => d.Severity is DiagnosticSeverity.Error)
                        .Any(d => !string.Equals(d.Id, "CS8795", StringComparison.OrdinalIgnoreCase) &&
                                  !baselineErrorIds.Contains(d.Id));

                    if (introducedNewCompilerError)
                        continue;

                    ImmutableArray<DiagnosticAnalyzer> uniqueAnalyzers = [.. analyzers.Distinct()];
                    CompilationWithAnalyzers updatedWithAnalyzers = updatedCompilation.WithAnalyzers(
                        uniqueAnalyzers,
                        verifiedDoc.Project.AnalyzerOptions);

                    ImmutableArray<Diagnostic> postDiags = await updatedWithAnalyzers
                        .GetAnalyzerDiagnosticsAsync(ct)
                        .ConfigureAwait(false);

                    int afterCount = postDiags.Count(d => d.Id.Equals(diagnosticId, StringComparison.OrdinalIgnoreCase));
                    if (afterCount >= beforeCount)
                        continue;

                    int resolvedCount = beforeCount - afterCount;
                    string summary = resolvedCount > 1
                        ? $"NuGet CodeFix [{diagnosticId}] (FixAll x{resolvedCount}): {action.Title}"
                        : $"NuGet CodeFix [{diagnosticId}]: {action.Title}";

                    return (true, candidate, summary, beforeCount, afterCount);
                }
            }
        }

        return (false, sourceCode, string.Empty, beforeCount, beforeCount);
    }

    private static CodeFixCatalog GetOrBuildCatalog(string? analyzersDirectory)
    {
        string targetDir = Path.GetFullPath(
            analyzersDirectory ?? Path.Combine(AppContext.BaseDirectory, "Analyzers", "Roslyn"));

        return CachedCatalogByDir.GetOrAdd(
            targetDir,
            static dir => new Lazy<CodeFixCatalog>(
                () => BuildCatalog(dir),
                LazyThreadSafetyMode.ExecutionAndPublication)).Value;
    }

    private static async Task<CachedDocumentDiagnostics> GetOrCreateDocumentStateAsync(
        string filePath,
        string sourceCode,
        IReadOnlyList<MetadataReference> metadataReferences,
        CancellationToken ct)
    {
        lock (DocumentCacheLock)
        {
            if (_lastDocumentCache is not null &&
                string.Equals(_lastDocumentCache.FilePath, filePath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_lastDocumentCache.SourceCode, sourceCode, StringComparison.Ordinal))
            {
                return _lastDocumentCache;
            }
        }

        AdhocWorkspace workspace = new();
        ProjectId projectId = ProjectId.CreateNewId();
        string fullFilePath = Path.GetFullPath(filePath);
        string fileName = Path.GetFileName(fullFilePath);
        string projectDir = Path.GetDirectoryName(fullFilePath) ?? AppContext.BaseDirectory;
        DocumentId docId = DocumentId.CreateNewId(projectId, fileName);

        ProjectInfo projectInfo = ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "HydraCodeFixProject",
            "HydraCodeFixProject",
            LanguageNames.CSharp,
            filePath: Path.Combine(projectDir, "HydraCodeFixProject.csproj"),
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview),
            metadataReferences: metadataReferences);

        Solution solution = workspace.CurrentSolution
            .AddProject(projectInfo)
            .AddDocument(docId, fileName, SourceText.From(sourceCode), filePath: fullFilePath);

        solution = UsingDirectiveHoister.AddEditorConfigDocuments(
            solution,
            projectId,
            fullFilePath,
            EmbeddedEditorConfig);

        string? styleCopJsonPath = FindNearestAncestorFile(projectDir, "stylecop.json");
        if (styleCopJsonPath is not null)
        {
            string styleCopText = await File.ReadAllTextAsync(styleCopJsonPath, ct).ConfigureAwait(false);
            DocumentId styleCopDocId = DocumentId.CreateNewId(projectId, "stylecop.json");
            solution = solution.AddAdditionalDocument(
                styleCopDocId,
                "stylecop.json",
                SourceText.From(styleCopText),
                filePath: styleCopJsonPath);
        }

        Document? document = workspace.TryApplyChanges(solution)
            ? workspace.CurrentSolution.GetDocument(docId)
            : null;

        UsingDirectivePlacement usingPlacement = document is not null
            ? await UsingDirectiveHoister.GetPlacementForDocumentAsync(document, fullFilePath, ct).ConfigureAwait(false)
            : UsingDirectivePlacement.OutsideNamespace;

        if (document is not null &&
            styleCopJsonPath is null &&
            usingPlacement is UsingDirectivePlacement.OutsideNamespace or UsingDirectivePlacement.InsideNamespace)
        {
            string placementToken = usingPlacement is UsingDirectivePlacement.InsideNamespace
                ? "insideNamespace"
                : "outsideNamespace";
            string syntheticStyleCopJson = $$"""
                {
                  "$schema": "https://raw.githubusercontent.com/DotNetAnalyzers/StyleCopAnalyzers/master/StyleCop.Analyzers/StyleCop.Analyzers/Settings/stylecop.schema.json",
                  "settings": {
                    "orderingRules": {
                      "usingDirectivesPlacement": "{{placementToken}}"
                    }
                  }
                }
                """;
            DocumentId syntheticStyleCopId = DocumentId.CreateNewId(projectId, "stylecop.json");
            Solution hydratedSolution = workspace.CurrentSolution.AddAdditionalDocument(
                syntheticStyleCopId,
                "stylecop.json",
                SourceText.From(syntheticStyleCopJson),
                filePath: Path.Combine(projectDir, "stylecop.json"));

            if (workspace.TryApplyChanges(hydratedSolution))
                document = workspace.CurrentSolution.GetDocument(docId);
        }

        Compilation? compilation = document is not null
            ? await document.Project.GetCompilationAsync(ct).ConfigureAwait(false)
            : null;

        CachedDocumentDiagnostics created = new(
            filePath,
            sourceCode,
            workspace,
            docId,
            document,
            compilation,
            usingPlacement);

        lock (DocumentCacheLock)
        {
            _lastDocumentCache?.Dispose();
            _lastDocumentCache = created;
        }

        return created;
    }

    private static string? FindNearestAncestorFile(string startDirectory, string fileName)
    {
        string? dir = startDirectory;
        while (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            string candidate = Path.Combine(dir, fileName);
            if (File.Exists(candidate))
                return candidate;

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    private static CodeFixCatalog BuildCatalog(string analyzersDir)
    {
        if (!Directory.Exists(analyzersDir))
            return CodeFixCatalog.Empty;

        string[] dlls = RoslynAuditor.GetActiveAnalyzerDlls(analyzersDir);
        if (dlls.Length == 0)
            return CodeFixCatalog.Empty;

        AnalyzerCodeFixLoadContext loadContext = new(dlls);
        Dictionary<string, List<CodeFixProvider>> providersById = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<DiagnosticAnalyzer>> analyzersById = new(StringComparer.OrdinalIgnoreCase);

        foreach (string dll in dlls)
        {
            try
            {
                Assembly asm = loadContext.LoadFromAssemblyPath(Path.GetFullPath(dll));
                foreach (Type type in GetLoadableTypes(asm))
                {
                    if (type.IsAbstract || type.ContainsGenericParameters)
                        continue;

                    if (typeof(CodeFixProvider).IsAssignableFrom(type))
                    {
                        try
                        {
                            if (Activator.CreateInstance(type) is CodeFixProvider provider)
                            {
                                foreach (string id in provider.FixableDiagnosticIds)
                                {
                                    if (!providersById.TryGetValue(id, out List<CodeFixProvider>? list))
                                    {
                                        list = [];
                                        providersById[id] = list;
                                    }
                                    list.Add(provider);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Debug($"Skipped CodeFixProvider '{type.FullName}' during activation: {ex.Message}");
                        }
                    }
                    else if (typeof(DiagnosticAnalyzer).IsAssignableFrom(type))
                    {
                        try
                        {
                            if (Activator.CreateInstance(type) is DiagnosticAnalyzer analyzer)
                            {
                                foreach (DiagnosticDescriptor descriptor in analyzer.SupportedDiagnostics)
                                {
                                    if (!analyzersById.TryGetValue(descriptor.Id, out List<DiagnosticAnalyzer>? list))
                                    {
                                        list = [];
                                        analyzersById[descriptor.Id] = list;
                                    }
                                    if (!list.Contains(analyzer))
                                        list.Add(analyzer);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Debug($"Skipped DiagnosticAnalyzer '{type.FullName}' during activation: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Debug($"Skipped analyzer assembly '{Path.GetFileName(dll)}': {ex.Message}");
            }
        }

        ImmutableDictionary<string, ImmutableArray<CodeFixProvider>> finalProviders = providersById
            .Where(kvp => analyzersById.ContainsKey(kvp.Key))
            .ToImmutableDictionary(
                static kvp => kvp.Key,
                static kvp => kvp.Value.ToImmutableArray(),
                StringComparer.OrdinalIgnoreCase);

        ImmutableDictionary<string, ImmutableArray<DiagnosticAnalyzer>> finalAnalyzers = analyzersById
            .Where(kvp => finalProviders.ContainsKey(kvp.Key))
            .ToImmutableDictionary(
                static kvp => kvp.Key,
                static kvp => kvp.Value.ToImmutableArray(),
                StringComparer.OrdinalIgnoreCase);

        return new CodeFixCatalog(loadContext, finalProviders, finalAnalyzers);
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(static t => t is not null)!;
        }
    }

    private sealed class PrecomputedDiagnosticProvider(ImmutableArray<Diagnostic> diagnostics)
        : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(
            Document document,
            CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>([]);

        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(
            Project project,
            CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);
    }

    private sealed class AnalyzerCodeFixLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, string> _packAssemblyPaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Assembly> _hostAssembliesByName;

        public AnalyzerCodeFixLoadContext(IEnumerable<string> analyzerDllPaths)
            : base("HydraExternalCodeFixContext", isCollectible: true)
        {
            _hostAssembliesByName = new ConcurrentDictionary<string, Assembly>(
                Default.Assemblies
                    .Where(static a => !string.IsNullOrWhiteSpace(a.GetName().Name))
                    .GroupBy(static a => a.GetName().Name!, StringComparer.OrdinalIgnoreCase)
                    .Select(static g => new KeyValuePair<string, Assembly>(g.Key, g.First())),
                StringComparer.OrdinalIgnoreCase);

            foreach (string dll in analyzerDllPaths)
            {
                string? dir = Path.GetDirectoryName(dll);
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    continue;

                foreach (string siblingDll in Directory.EnumerateFiles(dir, "*.dll"))
                {
                    string name = Path.GetFileNameWithoutExtension(siblingDll);
                    _packAssemblyPaths.TryAdd(name, siblingDll);
                }
            }
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string? simpleName = assemblyName.Name;
            if (string.IsNullOrWhiteSpace(simpleName))
                return null;

            if (_hostAssembliesByName.TryGetValue(simpleName, out Assembly? hostAssembly))
                return hostAssembly;

            string baseDirCandidate = Path.Combine(AppContext.BaseDirectory, $"{simpleName}.dll");
            if (File.Exists(baseDirCandidate))
            {
                try
                {
                    Assembly loadedHost = Default.LoadFromAssemblyPath(baseDirCandidate);
                    _hostAssembliesByName[simpleName] = loadedHost;
                    return loadedHost;
                }
                catch
                {
                    // Fall through to pack directory resolution
                }
            }

            if (_packAssemblyPaths.TryGetValue(simpleName, out string? packPath) && File.Exists(packPath))
                return LoadFromAssemblyPath(packPath);

            return null;
        }
    }

    private sealed class CodeFixCatalog(
        AnalyzerCodeFixLoadContext? loadContext,
        ImmutableDictionary<string, ImmutableArray<CodeFixProvider>> providersByDiagnosticId,
        ImmutableDictionary<string, ImmutableArray<DiagnosticAnalyzer>> analyzersByDiagnosticId)
    {
        public static CodeFixCatalog Empty { get; } = new(
            null,
            ImmutableDictionary<string, ImmutableArray<CodeFixProvider>>.Empty,
            ImmutableDictionary<string, ImmutableArray<DiagnosticAnalyzer>>.Empty);

        public ImmutableDictionary<string, ImmutableArray<CodeFixProvider>> ProvidersByDiagnosticId { get; } = providersByDiagnosticId;
        public ImmutableDictionary<string, ImmutableArray<DiagnosticAnalyzer>> AnalyzersByDiagnosticId { get; } = analyzersByDiagnosticId;

        public void Unload() => loadContext?.Unload();
    }

    private sealed class CachedDocumentDiagnostics(
        string filePath,
        string sourceCode,
        AdhocWorkspace workspace,
        DocumentId documentId,
        Document? document,
        Compilation? compilation,
        UsingDirectivePlacement usingPlacement) : IDisposable
    {
        private readonly ConcurrentDictionary<string, ImmutableArray<Diagnostic>> _diagnosticsByRuleId =
            new(StringComparer.OrdinalIgnoreCase);

        public string FilePath { get; } = filePath;
        public string SourceCode { get; } = sourceCode;
        public DocumentId DocumentId { get; } = documentId;
        public Document? Document { get; } = document;
        public Compilation? Compilation { get; } = compilation;
        public UsingDirectivePlacement UsingPlacement { get; } = usingPlacement;

        public async Task<ImmutableArray<Diagnostic>> GetDiagnosticsForAnalyzersAsync(
            string diagnosticId,
            ImmutableArray<DiagnosticAnalyzer> analyzers,
            CancellationToken ct)
        {
            if (_diagnosticsByRuleId.TryGetValue(diagnosticId, out ImmutableArray<Diagnostic> cached))
                return cached;

            if (Compilation is null)
                return [];

            ImmutableArray<DiagnosticAnalyzer> uniqueAnalyzers = [.. analyzers.Distinct()];
            CompilationWithAnalyzers withAnalyzers = Document is not null
                ? Compilation.WithAnalyzers(uniqueAnalyzers, Document.Project.AnalyzerOptions)
                : Compilation.WithAnalyzers(uniqueAnalyzers);

            ImmutableArray<Diagnostic> computed = await withAnalyzers.GetAnalyzerDiagnosticsAsync(ct).ConfigureAwait(false);
            _diagnosticsByRuleId[diagnosticId] = computed;
            return computed;
        }

        public void Dispose() => workspace.Dispose();
    }
}