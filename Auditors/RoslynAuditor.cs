using BlackStarHydra360.Backup;
using BlackStarHydra360.Cache;
using BlackStarHydra360.Core.Caching;
using BlackStarHydra360.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Parallel Roslyn AST &amp; SemanticModel auditor + Performance/Memory Auditor + External NuGet Analyzer Host
/// + Unfinished Code Stub Detector (STUB001) + C# Modernization &amp; Missing Symbol Detector (MOD001-MOD004).
/// </summary>
public sealed class RoslynAuditor(
    AuditCacheManager? sharedCache = null,
    HydraLayeredCache? sharedLayeredCache = null) : IDisposable
{
    private const long MaxAnalyzableFileBytes = 10 * 1024 * 1024;
    private const int FileStreamBufferSize = 16384;
    private const int MaxConcurrentPackageDownloads = 3;
    private const string SingleFileCacheOptionsHash = "roslyn-ast-v2-single";

    public event Action<IssueModel>? IssueFound;

    private readonly AuditCacheManager _cache = sharedCache ?? new AuditCacheManager();
    private readonly HydraLayeredCache? _layeredCache = sharedLayeredCache;
    private readonly bool _ownsCache = sharedCache is null;
    private int _disposed;

    private static readonly CSharpParseOptions DefaultParseOptions = new(LanguageVersion.Preview);
    private static readonly CSharpCompilationOptions DefaultCompilationOptions =
        new(OutputKind.DynamicallyLinkedLibrary);

    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();

    private static readonly object LoaderSync = new();
    private static CollectibleAnalyzerAssemblyLoader _activeAssemblyLoader = new();
    private static string _cachedAnalyzerKey = string.Empty;
    private static ImmutableArray<DiagnosticAnalyzer> _cachedAnalyzers = [];

    private static readonly CompilationWithAnalyzersOptions AnalyzerExecutionOptions = new(
        options: new AnalyzerOptions([]),
        onAnalyzerException: null,
        concurrentAnalysis: true,
        logAnalyzerExecutionTime: false);

    private static readonly string[] DefaultNuGetAnalyzerPackages =
    [
        "Roslynator.Analyzers",
        "SonarAnalyzer.CSharp",
        "Microsoft.CodeAnalysis.NetAnalyzers",
        "Meziantou.Analyzer",
        "StyleCop.Analyzers",
        "AsyncFixer"
    ];

    private static readonly FrozenSet<string> IgnoredDirectoryNames =
        new[] { "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages", "TestResults" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    /// <summary><!-- scaffold -->Scaffold documentation for property Cache.</summary>
    public AuditCacheManager Cache => _cache;

    private static HttpClient CreateSharedHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 8
        };

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(90)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BlackStarHydra360/1.0");
        return client;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method SyncOnlineRoslynAnalyzersAsync.</summary>
    /// <param name="analyzersDirectory"><!-- scaffold -->Scaffold documentation for string? parameter analyzersDirectory.</param>
    /// <param name="statusProgress"><!-- scaffold -->Scaffold documentation for IProgress&lt;string&gt;? parameter statusProgress.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;(int PackagesSynced, int TotalDiagnosticRules)&gt; result.</returns>
    public async Task<(int PackagesSynced, int TotalDiagnosticRules)> SyncOnlineRoslynAnalyzersAsync(
        string? analyzersDirectory = null,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

        string targetDir = analyzersDirectory ?? Path.Combine(AppContext.BaseDirectory, "Analyzers", "Roslyn");
        Directory.CreateDirectory(targetDir);

        int syncedCount = 0;
        int anyUpdated = 0;

        ParallelOptions downloadOptions = new()
        {
            MaxDegreeOfParallelism = MaxConcurrentPackageDownloads,
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(DefaultNuGetAnalyzerPackages, downloadOptions, async (packageId, token) =>
        {
            string lowerId = packageId.ToLowerInvariant();
            statusProgress?.Report($"Resolving latest {packageId} from NuGet...");

            try
            {
                string indexUrl = $"https://api.nuget.org/v3-flatcontainer/{lowerId}/index.json";
                string indexJson = await SharedHttpClient.GetStringAsync(indexUrl, token).ConfigureAwait(false);

                string? latestVersion = ResolveLatestStableVersion(indexJson);
                if (string.IsNullOrWhiteSpace(latestVersion))
                {
                    AppLogger.Warning($"No stable NuGet version found for '{packageId}'.");
                    return;
                }

                string packVersionDir = Path.Combine(targetDir, packageId, latestVersion);
                if (Directory.Exists(packVersionDir) &&
                    Directory.EnumerateFiles(packVersionDir, "*.dll").Any())
                {
                    Interlocked.Increment(ref syncedCount);
                    AppLogger.Info($"Roslyn NuGet pack already up-to-date: {packageId} v{latestVersion}");
                    return;
                }

                Directory.CreateDirectory(packVersionDir);
                statusProgress?.Report($"Downloading {packageId} v{latestVersion}...");

                string nupkgUrl = $"https://api.nuget.org/v3-flatcontainer/{lowerId}/{latestVersion}/{lowerId}.{latestVersion}.nupkg";
                using Stream responseStream = await SharedHttpClient.GetStreamAsync(nupkgUrl, token).ConfigureAwait(false);
                using MemoryStream ms = new();
                await responseStream.CopyToAsync(ms, token).ConfigureAwait(false);
                ms.Position = 0;

                using ZipArchive archive = new(ms, ZipArchiveMode.Read);

                bool extractedAny = false;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (entry.FullName.StartsWith("analyzers/", StringComparison.OrdinalIgnoreCase) &&
                        !entry.FullName.Contains("/vb/", StringComparison.OrdinalIgnoreCase) &&
                        entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                        !entry.Name.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        string destPath = Path.Combine(packVersionDir, entry.Name);
                        entry.ExtractToFile(destPath, overwrite: true);
                        extractedAny = true;
                    }
                }

                if (extractedAny)
                {
                    Interlocked.Increment(ref syncedCount);
                    Volatile.Write(ref anyUpdated, 1);
                    AppLogger.Info($"Synced Roslyn NuGet pack: {packageId} v{latestVersion}");
                }
                else
                {
                    AppLogger.Warning($"Package '{packageId}' v{latestVersion} contained no C# analyzer DLLs.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.Warning($"Failed to sync NuGet analyzer package '{packageId}': {ex.Message}", ex);
            }
        }).ConfigureAwait(false);

        if (Volatile.Read(ref anyUpdated) is not 0)
        {
            RotateAnalyzerAssemblyLoader();
            RoslynCodeFixBridge.InvalidateAnalyzerCache(targetDir);
        }

        _cache.Clear();
        int totalRules = CountLoadedExternalRules(targetDir);
        return (Volatile.Read(ref syncedCount), totalRules);
    }

    private static void RotateAnalyzerAssemblyLoader()
    {
        CollectibleAnalyzerAssemblyLoader previous;
        lock (LoaderSync)
        {
            previous = _activeAssemblyLoader;
            _activeAssemblyLoader = new CollectibleAnalyzerAssemblyLoader();
            _cachedAnalyzerKey = string.Empty;
            _cachedAnalyzers = [];
        }
        previous.Unload();
    }

    private static string? ResolveLatestStableVersion(string indexJson)
    {
        using JsonDocument doc = JsonDocument.Parse(indexJson);
        if (!doc.RootElement.TryGetProperty("versions", out JsonElement versionsElem) ||
            versionsElem.ValueKind is not JsonValueKind.Array)
        {
            return null;
        }

        string? latest = null;
        foreach (JsonElement item in versionsElem.EnumerateArray())
        {
            string? ver = item.GetString();
            if (!string.IsNullOrWhiteSpace(ver) && !ver.Contains('-', StringComparison.Ordinal))
            {
                latest = ver.ToLowerInvariant();
            }
        }
        return latest;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method GetActiveAnalyzerDlls.</summary>
    /// <param name="analyzersDirectory"><!-- scaffold -->Scaffold documentation for string? parameter analyzersDirectory.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string[] result.</returns>
    public static string[] GetActiveAnalyzerDlls(string? analyzersDirectory = null)
    {
        string targetDir = analyzersDirectory ?? Path.Combine(AppContext.BaseDirectory, "Analyzers", "Roslyn");
        if (!Directory.Exists(targetDir))
            return [];

        List<string> activeDlls = [];

        foreach (string packDir in Directory.EnumerateDirectories(targetDir))
        {
            string? latestValidVersionDir = Directory.EnumerateDirectories(packDir)
                .Where(static dir => Directory.EnumerateFiles(dir, "*.dll").Any())
                .Order(VersionDirectoryComparer.Instance)
                .FirstOrDefault();

            if (latestValidVersionDir is not null)
            {
                activeDlls.AddRange(Directory.EnumerateFiles(latestValidVersionDir, "*.dll"));
            }
            else
            {
                activeDlls.AddRange(Directory.EnumerateFiles(packDir, "*.dll"));
            }
        }

        activeDlls.AddRange(Directory.EnumerateFiles(targetDir, "*.dll", SearchOption.TopDirectoryOnly));
        return [.. activeDlls.Distinct(PathComparer)];
    }

    private sealed class VersionDirectoryComparer : IComparer<string>
    {
        public static VersionDirectoryComparer Instance { get; } = new();

        public int Compare(string? left, string? right)
        {
            string leftName = Path.GetFileName(left) ?? string.Empty;
            string rightName = Path.GetFileName(right) ?? string.Empty;
            bool leftValid = Version.TryParse(leftName, out Version? leftVersion);
            bool rightValid = Version.TryParse(rightName, out Version? rightVersion);

            if (leftValid && rightValid)
                return rightVersion!.CompareTo(leftVersion);
            if (leftValid != rightValid)
                return leftValid ? -1 : 1;
            return StringComparer.OrdinalIgnoreCase.Compare(rightName, leftName);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method CountLoadedExternalRules.</summary>
    /// <param name="analyzersDirectory"><!-- scaffold -->Scaffold documentation for string? parameter analyzersDirectory.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the int result.</returns>
    public static int CountLoadedExternalRules(string? analyzersDirectory = null)
    {
        string[] dlls = GetActiveAnalyzerDlls(analyzersDirectory);
        if (dlls.Length is 0)
            return 0;

        ImmutableArray<DiagnosticAnalyzer> analyzers = LoadAnalyzersFromDlls(dlls);

        return analyzers
            .SelectMany(static a => a.SupportedDiagnostics)
            .Select(static d => d.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
    }

    /// <summary>
    /// Fast in-memory AST + SemanticModel inspection without disk writes or external NuGet analyzer spin-up.
    /// </summary>
    public List<IssueModel> AnalyzeTextInMemory(
        string virtualFilePath,
        string sourceText,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        ct.ThrowIfCancellationRequested();

        SyntaxTree tree = CSharpSyntaxTree.ParseText(
            sourceText,
            DefaultParseOptions,
            path: virtualFilePath,
            cancellationToken: ct);

        CSharpCompilation compilation = CSharpCompilation.Create(
            "InMemoryAudit",
            [tree],
            _cache.SharedMetadataReferences,
            DefaultCompilationOptions);

        SemanticModel semanticModel = compilation.GetSemanticModel(tree);
        SyntaxNode root = tree.GetRoot(ct);

        List<IssueModel> issues = [];
        RunBuiltInChecks(root, semanticModel, projectTypeNamespaceMap: null, virtualFilePath, nullableProjectCache: null, issues);
        return issues;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method RunExternalAnalyzersOnTextAsync.</summary>
    /// <param name="virtualFilePath"><!-- scaffold -->Scaffold documentation for string parameter virtualFilePath.</param>
    /// <param name="sourceText"><!-- scaffold -->Scaffold documentation for string parameter sourceText.</param>
    /// <param name="analyzerDllPaths"><!-- scaffold -->Scaffold documentation for IEnumerable&lt;string&gt; parameter analyzerDllPaths.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public async Task<List<IssueModel>> RunExternalAnalyzersOnTextAsync(
        string virtualFilePath,
        string sourceText,
        IEnumerable<string> analyzerDllPaths,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

        ImmutableArray<DiagnosticAnalyzer> analyzers = LoadAnalyzersFromDlls(analyzerDllPaths);
        if (analyzers.IsEmpty)
            return [];

        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(
            sourceText,
            DefaultParseOptions,
            path: virtualFilePath,
            cancellationToken: ct);

        CSharpCompilation compilation = CSharpCompilation.Create(
            "InMemoryExternalAudit",
            [syntaxTree],
            _cache.SharedMetadataReferences,
            DefaultCompilationOptions);

        CompilationWithAnalyzers compilationWithAnalyzers = compilation.WithAnalyzers(analyzers, AnalyzerExecutionOptions);
        ImmutableArray<Diagnostic> diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync(ct).ConfigureAwait(false);

        List<IssueModel> issues = [];
        MapDiagnosticsToIssues(diagnostics, issues, emitEvents: false);
        return issues;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method AnalyzeTargetAsync.</summary>
    /// <param name="rawTargetPath"><!-- scaffold -->Scaffold documentation for string parameter rawTargetPath.</param>
    /// <param name="externalAnalyzerDllPaths"><!-- scaffold -->Scaffold documentation for IEnumerable&lt;string&gt;? parameter externalAnalyzerDllPaths.</param>
    /// <param name="progress"><!-- scaffold -->Scaffold documentation for IProgress&lt;(string file, int processed, int total)&gt;? parameter progress.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public async Task<List<IssueModel>> AnalyzeTargetAsync(
        string rawTargetPath,
        IEnumerable<string>? externalAnalyzerDllPaths = null,
        IProgress<(string file, int processed, int total)>? progress = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

        string cleanPath = PathHelper.SanitizePath(rawTargetPath);
        string[]? analyzerDlls = externalAnalyzerDllPaths?.ToArray();

        if (File.Exists(cleanPath))
        {
            string extension = Path.GetExtension(cleanPath);
            if (extension.Equals(".csproj", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase))
            {
                string projectDirectory = Path.GetDirectoryName(cleanPath) ?? Environment.CurrentDirectory;
                return await AnalyzeDirectoryWithOptionalExternalAsync(projectDirectory, analyzerDlls, progress, ct).ConfigureAwait(false);
            }

            if (!extension.Equals(".cs", StringComparison.OrdinalIgnoreCase) ||
                IsGeneratedCodeFile(cleanPath))
                return [];

            progress?.Report((cleanPath, 1, 1));
            List<IssueModel> issues = await AnalyzeFileAsync(cleanPath, semanticModel: null, projectTypeNamespaceMap: null, ct).ConfigureAwait(false);

            if (analyzerDlls is { Length: > 0 })
                issues.AddRange(await RunExternalAnalyzersOnSingleFileAsync(cleanPath, analyzerDlls, ct).ConfigureAwait(false));

            return issues;
        }

        if (Directory.Exists(cleanPath))
        {
            return await AnalyzeDirectoryWithOptionalExternalAsync(cleanPath, analyzerDlls, progress, ct).ConfigureAwait(false);
        }

        throw new FileNotFoundException($"Target path does not exist: '{cleanPath}'");
    }

    private async Task<List<IssueModel>> AnalyzeDirectoryWithOptionalExternalAsync(
        string dirPath,
        string[]? analyzerDlls,
        IProgress<(string file, int processed, int total)>? progress,
        CancellationToken ct)
    {
        (List<IssueModel> issues, CSharpCompilation? builtCompilation) =
            await AnalyzeDirectoryCoreAsync(dirPath, progress, ct).ConfigureAwait(false);

        if (analyzerDlls is { Length: > 0 } && builtCompilation is not null)
        {
            ImmutableArray<DiagnosticAnalyzer> analyzers = LoadAnalyzersFromDlls(analyzerDlls);
            if (!analyzers.IsEmpty)
            {
                CompilationWithAnalyzers compilationWithAnalyzers =
                    builtCompilation.WithAnalyzers(analyzers, AnalyzerExecutionOptions);
                ImmutableArray<Diagnostic> diagnostics =
                    await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync(ct).ConfigureAwait(false);
                MapDiagnosticsToIssues(diagnostics, issues, emitEvents: true);
            }
        }

        return issues;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method RunExternalAnalyzersOnSingleFileAsync.</summary>
    /// <param name="rawFilePath"><!-- scaffold -->Scaffold documentation for string parameter rawFilePath.</param>
    /// <param name="analyzerDllPaths"><!-- scaffold -->Scaffold documentation for IEnumerable&lt;string&gt; parameter analyzerDllPaths.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public async Task<List<IssueModel>> RunExternalAnalyzersOnSingleFileAsync(
        string rawFilePath,
        IEnumerable<string> analyzerDllPaths,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

        string filePath = PathHelper.SanitizePath(rawFilePath);
        List<IssueModel> issues = [];

        ImmutableArray<DiagnosticAnalyzer> analyzers = LoadAnalyzersFromDlls(analyzerDllPaths);
        if (analyzers.IsEmpty)
            return issues;

        SourceText sourceText = ReadSourceTextStreaming(filePath);
        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(
            sourceText,
            DefaultParseOptions,
            path: filePath,
            cancellationToken: ct);

        CSharpCompilation compilation = CSharpCompilation.Create(
            "SingleFileAudit",
            [syntaxTree],
            _cache.SharedMetadataReferences,
            DefaultCompilationOptions);

        CompilationWithAnalyzers compilationWithAnalyzers = compilation.WithAnalyzers(analyzers, AnalyzerExecutionOptions);
        ImmutableArray<Diagnostic> diagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync(ct).ConfigureAwait(false);

        MapDiagnosticsToIssues(diagnostics, issues, emitEvents: true);
        return issues;
    }

    private static ImmutableArray<DiagnosticAnalyzer> LoadAnalyzersFromDlls(IEnumerable<string> dllPaths)
    {
        List<string> validDlls = [.. dllPaths
            .Select(PathHelper.SanitizePath)
            .Where(File.Exists)
            .Distinct(PathComparer)
            .OrderBy(static p => p, PathComparer)];

        if (validDlls.Count == 0)
            return [];

        string cacheKey = string.Join('|', validDlls);

        lock (LoaderSync)
        {
            if (string.Equals(_cachedAnalyzerKey, cacheKey, StringComparison.Ordinal) && !_cachedAnalyzers.IsDefaultOrEmpty)
                return _cachedAnalyzers;

            ImmutableArray<DiagnosticAnalyzer>.Builder builder = ImmutableArray.CreateBuilder<DiagnosticAnalyzer>();
            HashSet<DiagnosticAnalyzer> seenAnalyzers = [];
            CollectibleAnalyzerAssemblyLoader loader = _activeAssemblyLoader;

            foreach (string dll in validDlls)
                loader.AddDependencyLocation(dll);

            foreach (string dll in validDlls)
            {
                try
                {
                    AnalyzerFileReference analyzerRef = new(dll, loader);
                    foreach (DiagnosticAnalyzer analyzer in analyzerRef.GetAnalyzersForAllLanguages())
                    {
                        if (seenAnalyzers.Add(analyzer))
                            builder.Add(analyzer);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warning($"Skipping non-analyzer or incompatible DLL '{Path.GetFileName(dll)}': {ex.Message}");
                }
            }

            _cachedAnalyzerKey = cacheKey;
            _cachedAnalyzers = builder.ToImmutable();
            return _cachedAnalyzers;
        }
    }

    private void MapDiagnosticsToIssues(ImmutableArray<Diagnostic> diagnostics, List<IssueModel> issues, bool emitEvents)
    {
        if (diagnostics.IsEmpty)
            return;

        Dictionary<SyntaxTree, SourceText> textByTree = [];
        Action<IssueModel>? issueHandler = emitEvents ? IssueFound : null;

        foreach (Diagnostic diag in diagnostics)
        {
            FileLinePositionSpan span = diag.Location.GetLineSpan();
            SyntaxTree? tree = diag.Location.SourceTree;
            string filePath = tree?.FilePath ?? "Unknown";

            string snippet = string.Empty;
            if (tree is not null)
            {
                if (!textByTree.TryGetValue(tree, out SourceText? text))
                {
                    text = tree.GetText();
                    textByTree[tree] = text;
                }
                snippet = text.GetSubText(diag.Location.SourceSpan).ToString().Truncate(80);
            }

            IssueModel issue = new()
            {
                RuleId = diag.Id,
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Column = span.StartLinePosition.Character + 1,
                Category = diag.Descriptor.Category,
                Description = diag.IsSuppressed
                    ? $"[SUPPRESSED] {diag.GetMessage(CultureInfo.InvariantCulture)}"
                    : diag.GetMessage(CultureInfo.InvariantCulture),
                Severity = diag.Severity switch
                {
                    DiagnosticSeverity.Error => IssueSeverity.Critical,
                    DiagnosticSeverity.Warning => IssueSeverity.Warning,
                    _ => IssueSeverity.Info
                },
                IsSuppressed = diag.IsSuppressed,
                CodeSnippet = snippet,
                SuggestedFix = string.IsNullOrWhiteSpace(diag.Descriptor.HelpLinkUri)
                    ? "Review Roslyn diagnostic rule."
                    : diag.Descriptor.HelpLinkUri,
                IsFixable = !diag.IsSuppressed,
                IssueType = "Roslyn-External"
            };

            issues.Add(issue);
            issueHandler?.Invoke(issue);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method AnalyzeFileAsync.</summary>
    /// <param name="rawFilePath"><!-- scaffold -->Scaffold documentation for string parameter rawFilePath.</param>
    /// <param name="semanticModel"><!-- scaffold -->Scaffold documentation for SemanticModel? parameter semanticModel.</param>
    /// <param name="projectTypeNamespaceMap"><!-- scaffold -->Scaffold documentation for IReadOnlyDictionary&lt;string, string&gt;? parameter projectTypeNamespaceMap.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public Task<List<IssueModel>> AnalyzeFileAsync(
        string rawFilePath,
        SemanticModel? semanticModel = null,
        IReadOnlyDictionary<string, string>? projectTypeNamespaceMap = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        string filePath = PathHelper.SanitizePath(rawFilePath);

        return Task.Run(() => AnalyzeFileCoreAsync(
            filePath,
            semanticModel,
            projectTypeNamespaceMap,
            nullableProjectCache: null,
            SingleFileCacheOptionsHash,
            ct), ct);
    }

    private async Task<List<IssueModel>> AnalyzeFileCoreAsync(
        string filePath,
        SemanticModel? semanticModel,
        IReadOnlyDictionary<string, string>? projectTypeNamespaceMap,
        ConcurrentDictionary<string, bool>? nullableProjectCache,
        string cacheOptionsHash,
        CancellationToken ct)
    {
        string cacheTag = $"RoslynAST:{cacheOptionsHash}";
        if (_cache.TryGetCachedIssues(filePath, cacheTag, out List<IssueModel> cached))
        {
            Action<IssueModel>? cachedHandler = IssueFound;
            if (cachedHandler is not null)
            {
                foreach (IssueModel issue in cached)
                    cachedHandler(issue);
            }
            return cached;
        }

        FileAuditCacheLookup persistentLookup = new(string.Empty, null);
        if (_layeredCache is not null)
        {
            persistentLookup = await _layeredCache.TryGetFileIssuesAsync(
                filePath,
                "RoslynAST",
                cacheOptionsHash,
                ct).ConfigureAwait(false);
            if (persistentLookup.Issues is { } persistentIssues)
            {
                List<IssueModel> restoredIssues = [.. persistentIssues];
                _cache.SetCachedIssues(filePath, cacheTag, restoredIssues);
                Action<IssueModel>? cachedHandler = IssueFound;
                if (cachedHandler is not null)
                {
                    foreach (IssueModel issue in restoredIssues)
                        cachedHandler(issue);
                }
                return restoredIssues;
            }
        }

        List<IssueModel> issues = [];
        try
        {
            ct.ThrowIfCancellationRequested();

            SyntaxTree tree;
            if (semanticModel is not null)
            {
                tree = semanticModel.SyntaxTree;
            }
            else
            {
                FileInfo info = new(filePath);
                if (!info.Exists || info.Length > MaxAnalyzableFileBytes)
                    return issues;

                SourceText sourceText = ReadSourceTextStreaming(filePath);
                tree = CSharpSyntaxTree.ParseText(
                    sourceText,
                    DefaultParseOptions,
                    path: filePath,
                    cancellationToken: ct);

                CSharpCompilation singleComp = CSharpCompilation.Create(
                    "SingleFileSemanticAudit",
                    [tree],
                    _cache.SharedMetadataReferences,
                    DefaultCompilationOptions);
                semanticModel = singleComp.GetSemanticModel(tree);
            }

            SyntaxNode root = tree.GetRoot(ct);
            RunBuiltInChecks(root, semanticModel, projectTypeNamespaceMap, filePath, nullableProjectCache, issues);

            _cache.SetCachedIssues(filePath, cacheTag, issues);
            if (_layeredCache is not null && !string.IsNullOrWhiteSpace(persistentLookup.ContentHash))
            {
                await _layeredCache.SetFileIssuesAsync(
                    filePath,
                    "RoslynAST",
                    cacheOptionsHash,
                    persistentLookup.ContentHash,
                    issues,
                    ct).ConfigureAwait(false);
            }

            Action<IssueModel>? issueHandler = IssueFound;
            if (issueHandler is not null)
            {
                foreach (IssueModel issue in issues)
                    issueHandler(issue);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warning($"RoslynAuditor could not analyze {filePath}", ex);
        }

        return issues;
    }

    private static void RunBuiltInChecks(
        SyntaxNode root,
        SemanticModel? semanticModel,
        IReadOnlyDictionary<string, string>? projectTypeNamespaceMap,
        string filePath,
        ConcurrentDictionary<string, bool>? nullableProjectCache,
        List<IssueModel> issues)
    {
        bool usesNullableAnnotations = false;

        // Single-pass AST traversal across all structural, security, stub, and modernization checks.
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            switch (node)
            {
                case ClassDeclarationSyntax cls:
                    CheckClassDeclarations(cls, semanticModel, filePath, issues);
                    break;

                case MethodDeclarationSyntax method:
                    CheckMethodDeclaration(method, filePath, issues);
                    break;

                case ConstructorDeclarationSyntax ctor:
                    CheckConstructorDeclaration(ctor, filePath, issues);
                    break;

                case FieldDeclarationSyntax field:
                    CheckPublicFieldDeclaration(field, filePath, issues);
                    break;

                case AssignmentExpressionSyntax assign:
                    CheckHardcodedSecretAssignment(assign, filePath, issues);
                    break;

                case VariableDeclaratorSyntax declarator:
                    CheckHardcodedSecretDeclarator(declarator, filePath, issues);
                    break;

                case CatchClauseSyntax cat:
                    CheckEmptyCatchBlock(cat, filePath, issues);
                    break;

                case ObjectCreationExpressionSyntax creation:
                    CheckOrphanTimerCreation(creation, filePath, issues);
                    break;

                case ThrowStatementSyntax throwStmt:
                    CheckNotImplementedThrowStatement(throwStmt, filePath, issues);
                    break;

                case ThrowExpressionSyntax throwExpr:
                    CheckNotImplementedThrowExpression(throwExpr, filePath, issues);
                    break;

                case NullableTypeSyntax:
                    usesNullableAnnotations = true;
                    break;

                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    usesNullableAnnotations = true;
                    break;
            }
        }

        CheckMissingExplicitUsings(root, semanticModel, projectTypeNamespaceMap, filePath, issues);
        CheckMissingNullableContext(root, filePath, usesNullableAnnotations, nullableProjectCache, issues);

        issues.AddRange(PerformanceMemoryAuditor.AnalyzeSyntaxRoot(root, filePath));
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method AnalyzeDirectoryAsync.</summary>
    /// <param name="rawDirPath"><!-- scaffold -->Scaffold documentation for string parameter rawDirPath.</param>
    /// <param name="progress"><!-- scaffold -->Scaffold documentation for IProgress&lt;(string file, int processed, int total)&gt;? parameter progress.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public async Task<List<IssueModel>> AnalyzeDirectoryAsync(
        string rawDirPath,
        IProgress<(string file, int processed, int total)>? progress,
        CancellationToken ct = default)
    {
        (List<IssueModel> issues, _) = await AnalyzeDirectoryCoreAsync(rawDirPath, progress, ct).ConfigureAwait(false);
        return issues;
    }

    private async Task<(List<IssueModel> Issues, CSharpCompilation? Compilation)> AnalyzeDirectoryCoreAsync(
        string rawDirPath,
        IProgress<(string file, int processed, int total)>? progress,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);

        string dirPath = PathHelper.SanitizePath(rawDirPath);
        if (!Directory.Exists(dirPath))
            throw new DirectoryNotFoundException($"Directory not found: '{dirPath}'");

        List<string> files = EnumerateCSharpFiles(dirPath, ct);
        if (files.Count == 0)
            return ([], null);

        int maxDegree = Math.Max(1, Environment.ProcessorCount);
        ParallelOptions parallelOpts = new()
        {
            MaxDegreeOfParallelism = maxDegree,
            CancellationToken = ct
        };

        ConcurrentDictionary<string, SyntaxTree> treesByPath = new(PathComparer);
        await Parallel.ForEachAsync(files, parallelOpts, (file, token) =>
        {
            token.ThrowIfCancellationRequested();
            FileInfo fi = new(file);
            if (fi.Exists && fi.Length <= MaxAnalyzableFileBytes)
            {
                SourceText sourceText = ReadSourceTextStreaming(file);
                treesByPath[file] = CSharpSyntaxTree.ParseText(
                    sourceText,
                    DefaultParseOptions,
                    path: file,
                    cancellationToken: token);
            }
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        CSharpCompilation projectCompilation = CSharpCompilation.Create(
            "HydraDirectoryCompilation",
            treesByPath.Values,
            _cache.SharedMetadataReferences,
            DefaultCompilationOptions);

        IReadOnlyDictionary<string, string> projectSymbolMap =
            RoslynExtendedRuleFixer.BuildProjectTypeNamespaceMap(projectCompilation);

        ConcurrentDictionary<string, bool> nullableProjectCache = new(PathComparer);
        string projectCacheOptionsHash = ComputeProjectCacheOptionsHash(treesByPath.Values);
        ConcurrentBag<IssueModel> allIssues = [];
        int processedCount = 0;

        await Parallel.ForEachAsync(files, parallelOpts, async (file, token) =>
        {
            SemanticModel? model = treesByPath.TryGetValue(file, out SyntaxTree? st)
                ? projectCompilation.GetSemanticModel(st)
                : null;

            List<IssueModel> fileIssues = await AnalyzeFileCoreAsync(
                file,
                model,
                projectSymbolMap,
                nullableProjectCache,
                projectCacheOptionsHash,
                token).ConfigureAwait(false);

            foreach (IssueModel issue in fileIssues)
                allIssues.Add(issue);

            int current = Interlocked.Increment(ref processedCount);
            progress?.Report((file, current, files.Count));
        }).ConfigureAwait(false);

        foreach (IssueModel deadAssetIssue in DeadAssetAuditor.ScanDirectory(dirPath, ct))
        {
            allIssues.Add(deadAssetIssue);
            IssueFound?.Invoke(deadAssetIssue);
        }

        List<IssueModel> ordered = [.. allIssues.OrderBy(static i => i.FilePath, PathComparer).ThenBy(static i => i.LineNumber)];
        AppLogger.Info($"RoslynAuditor parallel scan found {ordered.Count} issues across {files.Count} files.");
        return (ordered, projectCompilation);
    }

    private static string ComputeProjectCacheOptionsHash(IEnumerable<SyntaxTree> syntaxTrees)
    {
        StringBuilder fingerprint = new("roslyn-ast-v2-project\n");
        foreach (SyntaxTree tree in syntaxTrees.OrderBy(static item => item.FilePath, PathComparer))
        {
            fingerprint.Append(tree.FilePath)
                .Append('\0')
                .Append(Convert.ToHexString(tree.GetText().GetChecksum().AsSpan()))
                .Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint.ToString())));
    }

    private static SourceText ReadSourceTextStreaming(string filePath)
    {
        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            FileStreamBufferSize,
            FileOptions.SequentialScan);

        return SourceText.From(stream, Encoding.UTF8, canBeEmbedded: false);
    }

    private static bool IsGeneratedCodeFile(string filePath)
    {
        string fileName = Path.GetFileName(filePath);
        return fileName.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> EnumerateCSharpFiles(string rootDir, CancellationToken ct)
    {
        List<string> results = [];
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        Stack<string> pending = new();
        pending.Push(rootDir);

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
                else if (name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
                         !IsGeneratedCodeFile(name))
                {
                    results.Add(entry);
                }
            }
        }

        return results;
    }

    private static void CheckMissingExplicitUsings(
        SyntaxNode root,
        SemanticModel? semanticModel,
        IReadOnlyDictionary<string, string>? projectTypeNamespaceMap,
        string filePath,
        List<IssueModel> issues)
    {
        if (root is not CompilationUnitSyntax compUnit)
            return;

        HashSet<string> existingUsings = new(StringComparer.Ordinal);
        foreach (UsingDirectiveSyntax u in compUnit.Usings)
        {
            if (u.Name is not null && u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
                existingUsings.Add(u.Name.ToString());
        }

        foreach (BaseNamespaceDeclarationSyntax nsDecl in compUnit.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>())
        {
            foreach (UsingDirectiveSyntax u in nsDecl.Usings)
            {
                if (u.Name is not null && u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
                    existingUsings.Add(u.Name.ToString());
            }
        }

        IReadOnlyDictionary<string, string> missingMap = RoslynExtendedRuleFixer.DetectRequiredMissingUsings(
            compUnit,
            existingUsings,
            semanticModel,
            projectTypeNamespaceMap);

        if (missingMap.Count is 0)
            return;

        string missingList = string.Join(", ", missingMap.Values.Distinct(StringComparer.Ordinal).OrderBy(static n => n, StringComparer.Ordinal));
        string triggerSymbols = string.Join(", ", missingMap.Keys.Take(5));
        int insertLine = compUnit.Usings.LastOrDefault()?.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1 ?? 1;

        issues.Add(new IssueModel
        {
            RuleId = "MOD001",
            FilePath = filePath,
            LineNumber = Math.Max(1, insertLine),
            Column = 1,
            Category = "Imports & Usings",
            Description = $"Missing explicit using directive(s): {missingList} (required by {triggerSymbols}).",
            Severity = IssueSeverity.Warning,
            CodeSnippet = missingList.Truncate(80),
            SuggestedFix = $"Insert explicit using directives ({missingList}).",
            IsFixable = true,
            IssueType = "Roslyn"
        });
    }

    private static void CheckClassDeclarations(
        ClassDeclarationSyntax cls,
        SemanticModel? semanticModel,
        string filePath,
        List<IssueModel> issues)
    {
        bool isPartial = cls.Modifiers.Any(SyntaxKind.PartialKeyword);

        if (!isPartial)
        {
            CheckMissingDisposePatternOnClass(cls, filePath, issues);

            List<MissingFieldCandidate> missingFields = RoslynExtendedRuleFixer.DetectMissingFieldsInClass(cls, semanticModel);
            foreach (MissingFieldCandidate missing in missingFields)
            {
                issues.Add(new IssueModel
                {
                    RuleId = "MOD002",
                    FilePath = filePath,
                    LineNumber = missing.FirstReferenceLine,
                    Column = 1,
                    Category = "Code Completion",
                    Description = $"Missing field declaration '{missing.ModifierPrefix} {missing.InferredType} {missing.FieldName};' in class '{cls.Identifier.Text}'.",
                    Severity = IssueSeverity.Warning,
                    CodeSnippet = $"{missing.ModifierPrefix} {missing.InferredType} {missing.FieldName};",
                    SuggestedFix = $"Insert field '{missing.FieldName}' into '{cls.Identifier.Text}'.",
                    IsFixable = true,
                    IssueType = "Roslyn"
                });
            }
        }

        if (RoslynExtendedRuleFixer.CanConvertToPrimaryConstructor(cls, out ConstructorDeclarationSyntax? ctor) && ctor is not null)
        {
            FileLinePositionSpan span = ctor.Identifier.GetLocation().GetMappedLineSpan();
            issues.Add(new IssueModel
            {
                RuleId = "MOD003",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Column = span.StartLinePosition.Character + 1,
                Category = "Modern C#",
                Description = $"Class '{cls.Identifier.Text}' can use a C# 12 primary constructor ({ctor.ParameterList.Parameters.Count} parameter(s)).",
                Severity = IssueSeverity.Info,
                CodeSnippet = $"{cls.Identifier.Text}{ctor.ParameterList}",
                SuggestedFix = "Convert constructor to primary constructor and wire backing fields.",
                IsFixable = true,
                IssueType = "Roslyn"
            });
        }
    }

    private static void CheckMissingNullableContext(
        SyntaxNode root,
        string filePath,
        bool usesNullableAnnotations,
        ConcurrentDictionary<string, bool>? nullableProjectCache,
        List<IssueModel> issues)
    {
        if (!usesNullableAnnotations || IsProjectNullableEnabled(filePath, nullableProjectCache))
            return;

        bool hasNullableDirective = root.DescendantTrivia()
            .Any(static t => t.IsKind(SyntaxKind.NullableDirectiveTrivia) &&
                             t.ToString().Contains("enable", StringComparison.OrdinalIgnoreCase));

        if (hasNullableDirective)
            return;

        issues.Add(new IssueModel
        {
            RuleId = "MOD004",
            FilePath = filePath,
            LineNumber = 1,
            Column = 1,
            Category = "Nullable Safety",
            Description = "File uses nullable annotations ('?' / '!') without '#nullable enable' or <Nullable>enable</Nullable>.",
            Severity = IssueSeverity.Warning,
            CodeSnippet = "#nullable enable",
            SuggestedFix = "Insert '#nullable enable' directive at top of file.",
            IsFixable = true,
            IssueType = "Roslyn"
        });
    }

    private static bool IsProjectNullableEnabled(
        string filePath,
        ConcurrentDictionary<string, bool>? cache)
    {
        string? startDir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(startDir))
            return false;

        if (cache is not null && cache.TryGetValue(startDir, out bool cachedResult))
            return cachedResult;

        bool result = false;
        List<string> visitedDirs = [];

        try
        {
            string? dir = startDir;
            while (!string.IsNullOrEmpty(dir))
            {
                if (cache is not null && cache.TryGetValue(dir, out bool ancestorCached))
                {
                    result = ancestorCached;
                    break;
                }

                visitedDirs.Add(dir);

                string? csproj = Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly)
                    .OrderBy(static p => p, PathComparer)
                    .FirstOrDefault();
                if (csproj is not null && TryReadNullableSetting(csproj, out bool csprojNullable))
                {
                    result = csprojNullable;
                    break;
                }

                string propsPath = Path.Combine(dir, "Directory.Build.props");
                if (File.Exists(propsPath) && TryReadNullableSetting(propsPath, out bool propsNullable))
                {
                    result = propsNullable;
                    break;
                }

                dir = Path.GetDirectoryName(dir);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warning($"Unable to inspect .csproj for nullable settings near '{filePath}': {ex.Message}");
        }

        if (cache is not null)
        {
            foreach (string visited in visitedDirs)
                cache.TryAdd(visited, result);
        }

        return result;
    }

    private static bool TryReadNullableSetting(string xmlFilePath, out bool isEnabled)
    {
        isEnabled = false;
        XDocument doc = XDocument.Load(xmlFilePath);
        XElement? root = doc.Root;
        if (root is null)
            return false;

        XNamespace ns = root.Name.Namespace;
        XElement? effectiveNullable = root.Elements(ns + "PropertyGroup")
            .Where(static pg => !pg.HasAttributes)
            .SelectMany(pg => pg.Elements(ns + "Nullable"))
            .LastOrDefault();

        if (effectiveNullable is null)
            return false;

        string value = effectiveNullable.Value.Trim();
        if (string.Equals(value, "enable", StringComparison.OrdinalIgnoreCase))
        {
            isEnabled = true;
            return true;
        }

        if (string.Equals(value, "disable", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "warnings", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "annotations", StringComparison.OrdinalIgnoreCase))
        {
            isEnabled = false;
            return true;
        }

        return false;
    }

    private static void CheckNotImplementedThrowStatement(ThrowStatementSyntax throwStmt, string filePath, List<IssueModel> issues)
    {
        if (throwStmt.Expression is ObjectCreationExpressionSyntax obj &&
            GetSimpleTypeName(obj.Type) is "NotImplementedException")
        {
            FileLinePositionSpan span = throwStmt.GetLocation().GetLineSpan();
            string memberName = GetEnclosingMemberName(throwStmt);
            issues.Add(new IssueModel
            {
                RuleId = "STUB001",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Column = span.StartLinePosition.Character + 1,
                Category = "Unfinished Code",
                Description = $"Unfinished stub in '{memberName}': throws NotImplementedException.",
                Severity = IssueSeverity.Warning,
                CodeSnippet = throwStmt.ToString().Truncate(80),
                SuggestedFix = "Synthesize deterministic Roslyn implementation.",
                IsFixable = true,
                IssueType = "Roslyn"
            });
        }
    }

    private static void CheckNotImplementedThrowExpression(ThrowExpressionSyntax throwExpr, string filePath, List<IssueModel> issues)
    {
        if (throwExpr.Expression is ObjectCreationExpressionSyntax obj &&
            GetSimpleTypeName(obj.Type) is "NotImplementedException")
        {
            FileLinePositionSpan span = throwExpr.GetLocation().GetLineSpan();
            string memberName = GetEnclosingMemberName(throwExpr);
            issues.Add(new IssueModel
            {
                RuleId = "STUB001",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Column = span.StartLinePosition.Character + 1,
                Category = "Unfinished Code",
                Description = $"Unfinished expression stub in '{memberName}': throws NotImplementedException.",
                Severity = IssueSeverity.Warning,
                CodeSnippet = throwExpr.ToString().Truncate(80),
                SuggestedFix = "Synthesize deterministic Roslyn implementation.",
                IsFixable = true,
                IssueType = "Roslyn"
            });
        }
    }

    private static void CheckMethodDeclaration(MethodDeclarationSyntax method, string filePath, List<IssueModel> issues)
    {
        bool isAsync = method.Modifiers.Any(SyntaxKind.AsyncKeyword);

        if (isAsync &&
            method.ReturnType is PredefinedTypeSyntax pts &&
            pts.Keyword.IsKind(SyntaxKind.VoidKeyword) &&
            !IsEventHandler(method))
        {
            FileLinePositionSpan span = method.GetLocation().GetLineSpan();
            issues.Add(new IssueModel
            {
                RuleId = "QUAL103",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Category = "Code Quality",
                Description = $"Roslyn: async void method '{method.Identifier.Text}' — exceptions will crash the process.",
                Severity = IssueSeverity.Warning,
                CodeSnippet = method.ToString().Truncate(100),
                SuggestedFix = "Return Task instead of void for async methods.",
                IsFixable = false,
                IssueType = "Roslyn"
            });
        }

        if (method.Body is { Statements.Count: 0 } body &&
            !method.Modifiers.Any(SyntaxKind.AbstractKeyword) &&
            !method.Modifiers.Any(SyntaxKind.ExternKeyword) &&
            !IsEventHandler(method))
        {
            bool hasTodoComment = body.DescendantTrivia().Any(static t =>
                (t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia)) &&
                (t.ToString().Contains("TODO", StringComparison.OrdinalIgnoreCase) ||
                 t.ToString().Contains("FIXME", StringComparison.OrdinalIgnoreCase) ||
                 t.ToString().Contains("WIP", StringComparison.OrdinalIgnoreCase) ||
                 t.ToString().Contains("HACK", StringComparison.OrdinalIgnoreCase)));

            if (hasTodoComment)
            {
                FileLinePositionSpan span = method.Identifier.GetLocation().GetLineSpan();
                issues.Add(new IssueModel
                {
                    RuleId = "STUB001",
                    FilePath = filePath,
                    LineNumber = span.StartLinePosition.Line + 1,
                    Column = span.StartLinePosition.Character + 1,
                    Category = "Unfinished Code",
                    Description = $"Unfinished TODO method stub '{method.Identifier.Text}()' has no implementation.",
                    Severity = IssueSeverity.Warning,
                    CodeSnippet = method.Identifier.Text + method.ParameterList,
                    SuggestedFix = "Synthesize deterministic Roslyn implementation.",
                    IsFixable = true,
                    IssueType = "Roslyn"
                });
            }
        }
    }

    private static void CheckConstructorDeclaration(ConstructorDeclarationSyntax ctor, string filePath, List<IssueModel> issues)
    {
        if (ctor.Body is { Statements.Count: 0 } && ctor.ParameterList.Parameters.Count > 0 && ctor.Initializer is null)
        {
            FileLinePositionSpan span = ctor.Identifier.GetLocation().GetLineSpan();
            issues.Add(new IssueModel
            {
                RuleId = "STUB001",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Column = span.StartLinePosition.Character + 1,
                Category = "Unfinished Code",
                Description = $"Unfinished constructor '{ctor.Identifier.Text}' ignores its {ctor.ParameterList.Parameters.Count} parameter(s).",
                Severity = IssueSeverity.Warning,
                CodeSnippet = ctor.Identifier.Text + ctor.ParameterList,
                SuggestedFix = "Auto-assign constructor parameters to matching class fields/properties.",
                IsFixable = true,
                IssueType = "Roslyn"
            });
        }
    }

    private static string GetEnclosingMemberName(SyntaxNode node)
    {
        for (SyntaxNode? current = node.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case MethodDeclarationSyntax m:
                    return m.Identifier.Text;
                case PropertyDeclarationSyntax p:
                    return p.Identifier.Text;
                case ConstructorDeclarationSyntax c:
                    return c.Identifier.Text;
            }
        }
        return "Member";
    }

    private static string GetSimpleTypeName(TypeSyntax typeSyntax) =>
        typeSyntax switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            QualifiedNameSyntax qn => qn.Right.Identifier.Text,
            AliasQualifiedNameSyntax aq => aq.Name.Identifier.Text,
            GenericNameSyntax gn => gn.Identifier.Text,
            _ => string.Empty
        };

    private static bool IsSensitiveIdentifierName(string name) =>
        name.Contains("password", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("token", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("apikey", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("api_key", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("privatekey", StringComparison.OrdinalIgnoreCase);

    private static bool IsRedactedOrEmptySecret(string value) =>
        string.IsNullOrWhiteSpace(value) ||
        value.Contains("[REDACTED", StringComparison.OrdinalIgnoreCase);

    private static void CheckHardcodedSecretAssignment(AssignmentExpressionSyntax assign, string filePath, List<IssueModel> issues)
    {
        if (assign.Right is not LiteralExpressionSyntax lit ||
            !lit.IsKind(SyntaxKind.StringLiteralExpression))
        {
            return;
        }

        string leftName = assign.Left switch
        {
            IdentifierNameSyntax id => id.Identifier.Text,
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
            ImplicitElementAccessSyntax => string.Empty,
            _ => assign.Left.ToString()
        };

        if (!IsSensitiveIdentifierName(leftName) || IsRedactedOrEmptySecret(lit.Token.ValueText))
            return;

        FileLinePositionSpan span = lit.GetLocation().GetLineSpan();
        issues.Add(new IssueModel
        {
            RuleId = "SEC101",
            FilePath = filePath,
            LineNumber = span.StartLinePosition.Line + 1,
            Column = span.StartLinePosition.Character + 1,
            Category = "Security Risk",
            Description = $"Roslyn confirmed: hardcoded secret in '{leftName}' — value: {lit.Token.ValueText.Truncate(30)}",
            Severity = IssueSeverity.Critical,
            CodeSnippet = lit.ToString(),
            SuggestedFix = "Replace with secure configuration or environment variable.",
            IsFixable = true,
            IssueType = "Roslyn"
        });
    }

    private static void CheckHardcodedSecretDeclarator(VariableDeclaratorSyntax declarator, string filePath, List<IssueModel> issues)
    {
        if (declarator.Initializer?.Value is not LiteralExpressionSyntax lit ||
            !lit.IsKind(SyntaxKind.StringLiteralExpression))
        {
            return;
        }

        string varName = declarator.Identifier.Text;
        if (!IsSensitiveIdentifierName(varName) || IsRedactedOrEmptySecret(lit.Token.ValueText))
            return;

        FileLinePositionSpan span = lit.GetLocation().GetLineSpan();
        issues.Add(new IssueModel
        {
            RuleId = "SEC101",
            FilePath = filePath,
            LineNumber = span.StartLinePosition.Line + 1,
            Column = span.StartLinePosition.Character + 1,
            Category = "Security Risk",
            Description = $"Roslyn confirmed: hardcoded secret in '{varName}' — value: {lit.Token.ValueText.Truncate(30)}",
            Severity = IssueSeverity.Critical,
            CodeSnippet = lit.ToString(),
            SuggestedFix = "Replace with secure configuration or environment variable.",
            IsFixable = true,
            IssueType = "Roslyn"
        });
    }

    private static void CheckEmptyCatchBlock(CatchClauseSyntax cat, string filePath, List<IssueModel> issues)
    {
        if (cat.Block is { Statements.Count: 0 } &&
            !HasComment(cat.Block) &&
            !IsExpectedEmptyCatch(cat))
        {
            FileLinePositionSpan span = cat.GetLocation().GetLineSpan();
            issues.Add(new IssueModel
            {
                RuleId = "QUAL101",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Category = "Error Handling",
                Description = "Roslyn confirmed: empty catch block — exceptions silently swallowed.",
                Severity = IssueSeverity.Critical,
                CodeSnippet = cat.ToString().Truncate(80),
                SuggestedFix = "Log the exception or add proper error handling.",
                IsFixable = true,
                IssueType = "Roslyn"
            });
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method IsExpectedEmptyCatch.</summary>
    /// <param name="cat"><!-- scaffold -->Scaffold documentation for CatchClauseSyntax parameter cat.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    internal static bool IsExpectedEmptyCatch(CatchClauseSyntax cat) =>
        cat.Filter is not null ||
        cat.Declaration is not null &&
        GetSimpleTypeName(cat.Declaration.Type).Equals("ObjectDisposedException", StringComparison.Ordinal);

    private static void CheckMissingDisposePatternOnClass(ClassDeclarationSyntax cls, string filePath, List<IssueModel> issues)
    {
        if (cls.BaseList is null)
            return;

        bool implementsDisposable = false;
        bool implementsAsyncDisposable = false;

        foreach (BaseTypeSyntax baseType in cls.BaseList.Types)
        {
            string simpleName = GetSimpleTypeName(baseType.Type);
            if (simpleName is "IDisposable")
                implementsDisposable = true;
            else if (simpleName is "IAsyncDisposable")
                implementsAsyncDisposable = true;
        }

        if (!implementsDisposable && !implementsAsyncDisposable)
            return;

        bool hasDispose = false;
        bool hasDisposeAsync = false;

        foreach (MethodDeclarationSyntax method in cls.Members.OfType<MethodDeclarationSyntax>())
        {
            string methodName = method.Identifier.Text;
            if (methodName is "Dispose")
                hasDispose = true;
            else if (methodName is "DisposeAsync")
                hasDisposeAsync = true;
        }

        if (implementsDisposable && !hasDispose)
        {
            FileLinePositionSpan span = cls.Identifier.GetLocation().GetMappedLineSpan();
            issues.Add(new IssueModel
            {
                RuleId = "LEAK101",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Category = "Memory Leak",
                Description = $"Roslyn confirmed: class '{cls.Identifier.Text}' implements IDisposable but has no Dispose method.",
                Severity = IssueSeverity.Critical,
                CodeSnippet = $"class {cls.Identifier.Text} : IDisposable",
                SuggestedFix = "Implement IDisposable.Dispose() with proper resource cleanup.",
                IsFixable = false,
                IssueType = "Roslyn"
            });
        }

        if (implementsAsyncDisposable && !hasDisposeAsync)
        {
            FileLinePositionSpan span = cls.Identifier.GetLocation().GetMappedLineSpan();
            issues.Add(new IssueModel
            {
                RuleId = "LEAK101",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Category = "Memory Leak",
                Description = $"Roslyn confirmed: class '{cls.Identifier.Text}' implements IAsyncDisposable but has no DisposeAsync method.",
                Severity = IssueSeverity.Critical,
                CodeSnippet = $"class {cls.Identifier.Text} : IAsyncDisposable",
                SuggestedFix = "Implement IAsyncDisposable.DisposeAsync() with proper async resource cleanup.",
                IsFixable = false,
                IssueType = "Roslyn"
            });
        }
    }

    private static bool IsEventHandler(MethodDeclarationSyntax method)
    {
        if (method.ParameterList.Parameters.Count is not 2)
            return false;

        TypeSyntax? secondParamType = method.ParameterList.Parameters[1].Type;
        if (secondParamType is NullableTypeSyntax nullableType)
            secondParamType = nullableType.ElementType;

        return secondParamType is not null &&
               GetSimpleTypeName(secondParamType).EndsWith("EventArgs", StringComparison.Ordinal);
    }

    private static void CheckPublicFieldDeclaration(FieldDeclarationSyntax field, string filePath, List<IssueModel> issues)
    {
        if (field.Modifiers.Any(SyntaxKind.PublicKeyword) &&
            !field.Modifiers.Any(SyntaxKind.ConstKeyword) &&
            !field.Modifiers.Any(SyntaxKind.StaticKeyword))
        {
            FileLinePositionSpan span = field.GetLocation().GetLineSpan();
            string names = string.Join(", ", field.Declaration.Variables.Select(static v => v.Identifier.Text));
            issues.Add(new IssueModel
            {
                RuleId = "QUAL104",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Category = "Code Quality",
                Description = $"Roslyn: public field(s) '{names}' should be properties.",
                Severity = IssueSeverity.Info,
                CodeSnippet = field.ToString().Truncate(80),
                SuggestedFix = "Use properties instead of public fields for encapsulation.",
                IsFixable = false,
                IssueType = "Roslyn"
            });
        }
    }

    private static void CheckOrphanTimerCreation(ObjectCreationExpressionSyntax creation, string filePath, List<IssueModel> issues)
    {
        if (GetSimpleTypeName(creation.Type) is "Timer" &&
            creation.Parent is not AssignmentExpressionSyntax and not VariableDeclaratorSyntax)
        {
            FileLinePositionSpan span = creation.GetLocation().GetLineSpan();
            issues.Add(new IssueModel
            {
                RuleId = "LEAK103",
                FilePath = filePath,
                LineNumber = span.StartLinePosition.Line + 1,
                Category = "Memory Leak",
                Description = "Roslyn: Timer created but not stored — cannot be disposed.",
                Severity = IssueSeverity.Warning,
                CodeSnippet = creation.ToString().Truncate(60),
                SuggestedFix = "Store timer reference and dispose it in Dispose().",
                IsFixable = false,
                IssueType = "Roslyn"
            });
        }
    }

    private static bool HasComment(SyntaxNode node) =>
        node.DescendantTrivia().Any(static t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
                                                t.IsKind(SyntaxKind.MultiLineCommentTrivia));

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            return;

        if (_ownsCache)
            _cache.Dispose();

        GC.SuppressFinalize(this);
    }

    private sealed class CollectibleAnalyzerAssemblyLoader : AssemblyLoadContext, IAnalyzerAssemblyLoader
    {
        private readonly ConcurrentDictionary<string, string> _dependencyPaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Assembly> _loadedBySimpleName = new(StringComparer.OrdinalIgnoreCase);

        public CollectibleAnalyzerAssemblyLoader()
            : base(name: $"HydraAnalyzerContext_{Guid.NewGuid():N}", isCollectible: true)
        {
            foreach (Assembly asm in Default.Assemblies)
            {
                if (asm.GetName().Name is { } name && !string.IsNullOrWhiteSpace(name))
                    _loadedBySimpleName.TryAdd(name, asm);
            }
        }

        public void AddDependencyLocation(string fullPath)
        {
            string fileName = Path.GetFileNameWithoutExtension(fullPath);
            if (!string.IsNullOrWhiteSpace(fileName))
                _dependencyPaths.TryAdd(fileName, fullPath);
        }

        public Assembly LoadFromPath(string fullPath)
        {
            string simpleName = Path.GetFileNameWithoutExtension(fullPath);

            if (_loadedBySimpleName.TryGetValue(simpleName, out Assembly? existing))
                return existing;

            return _loadedBySimpleName.GetOrAdd(simpleName, _ =>
            {
                try
                {
                    return LoadFromAssemblyPath(fullPath);
                }
                catch (FileLoadException)
                {
                    Assembly? hostAssembly = Default.Assemblies
                        .FirstOrDefault(a => string.Equals(a.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase));

                    if (hostAssembly is not null)
                        return hostAssembly;

                    throw;
                }
            });
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string simpleName = assemblyName.Name ?? string.Empty;
            if (string.IsNullOrWhiteSpace(simpleName))
                return null;

            if (_loadedBySimpleName.TryGetValue(simpleName, out Assembly? existing))
                return existing;

            if (_dependencyPaths.TryGetValue(simpleName, out string? path) && File.Exists(path))
                return LoadFromPath(path);

            return null;
        }
    }
}

/// <summary><!-- scaffold -->Scaffold documentation for class StringExtensions.</summary>
internal static class StringExtensions
{
    /// <summary><!-- scaffold -->Scaffold documentation for method Truncate.</summary>
    /// <param name="s"><!-- scaffold -->Scaffold documentation for string parameter s.</param>
    /// <param name="max"><!-- scaffold -->Scaffold documentation for int parameter max.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
    public static string Truncate(this string s, int max) =>
        s.Length <= max ? s : s[..max] + "...";
}