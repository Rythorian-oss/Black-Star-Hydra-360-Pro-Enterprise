using BlackStarHydra360.Backup;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Refactors C# MVVM projects into Clean Architecture structure and builds
/// interactive namespace/layer dependency &amp; circular cycle analysis reports.
/// </summary>
/// <remarks>
/// All user-facing output is produced with <see cref="CultureInfo.InvariantCulture"/>
/// and all file mutations use explicit UTF-8 (no BOM) to guarantee byte-deterministic
/// refactor output across locales and hosts.
/// </remarks>
public sealed class CleanArchitectureRefactor : IDisposable
{
    private const int MaxCycleDepth = 12;
    private const int MaxReportedCycles = 256;

    private static readonly FrozenDictionary<string, string> DirectoryMap =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Models"] = @"Core\Models",
            ["Interfaces"] = @"Core\Interfaces",
            ["Services"] = @"Infrastructure\Services",
            ["ViewModels"] = @"Presentation\ViewModels",
            ["Converters"] = @"Presentation\Converters",
            ["Views"] = @"Presentation\Views",
            ["Themes"] = @"Presentation\Resources\Themes",
            ["Images"] = @"Presentation\Resources\Images",
            ["Controls"] = @"Presentation\Views\Controls",
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> IgnoredDirectoryNames =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages", "TestResults"
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] RefactorFileExtensions = [".cs", ".xaml", ".csproj"];
    private static readonly string[] BuildCleanupFolders = ["bin", "obj"];
    private static readonly string[] RootMainWindowFiles = ["MainWindow.xaml", "MainWindow.xaml.cs"];
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly BackupManager _backupManager;
    private int _disposed;

    /// <summary><!-- scaffold -->Scaffold documentation for property Backups.</summary>
    public BackupManager Backups => _backupManager;

    /// <summary><!-- scaffold -->Scaffold documentation for constructor CleanArchitectureRefactor.</summary>
    public CleanArchitectureRefactor()
    {
        _backupManager = new BackupManager();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for class RefactorProgress.</summary>
    public sealed class RefactorProgress
    {
        /// <summary><!-- scaffold -->Scaffold documentation for property Phase.</summary>
        public string Phase { get; set; } = string.Empty;
        /// <summary><!-- scaffold -->Scaffold documentation for property Message.</summary>
        public string Message { get; set; } = string.Empty;
        /// <summary><!-- scaffold -->Scaffold documentation for property Current.</summary>
        public int Current { get; set; }
        /// <summary><!-- scaffold -->Scaffold documentation for property Total.</summary>
        public int Total { get; set; }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for record NamespaceDependencyNode.</summary>
    public sealed record NamespaceDependencyNode(
        string Namespace,
        string Layer,
        int FileCount,
        HashSet<string> Dependencies);

    /// <summary><!-- scaffold -->Scaffold documentation for record DependencyGraphReport.</summary>
    public sealed record DependencyGraphReport(
        List<NamespaceDependencyNode> Nodes,
        List<string> CircularCycles);

    /// <summary><!-- scaffold -->Scaffold documentation for method AnalyzeDependencyGraph.</summary>
    /// <param name="inputPath"><!-- scaffold -->Scaffold documentation for string parameter inputPath.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the DependencyGraphReport result.</returns>
    public static DependencyGraphReport AnalyzeDependencyGraph(string inputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);

        string projectPath = PathHelper.ResolveDirectory(inputPath);
        if (!Directory.Exists(projectPath))
        {
            throw new DirectoryNotFoundException(
                string.Create(CultureInfo.InvariantCulture, $"Directory not found: '{projectPath}'"));
        }

        List<string> csFiles = EnumerateCSharpSourceFiles(projectPath);

        Dictionary<string, HashSet<string>> edges = new(StringComparer.Ordinal);
        Dictionary<string, int> fileCounts = new(StringComparer.Ordinal);

        foreach (string file in csFiles)
        {
            SourceText sourceText;
            using (FileStream stream = new(
                file,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.SequentialScan))
            {
                sourceText = SourceText.From(stream, Encoding.UTF8, canBeEmbedded: false);
            }

            SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceText, path: file);
            if (tree.GetRoot() is not CompilationUnitSyntax cu)
                continue;

            List<BaseNamespaceDeclarationSyntax> declaredNamespaces =
            [
                .. cu.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>()
            ];

            if (declaredNamespaces.Count == 0)
            {
                AddNamespaceDependencies(edges, fileCounts, "(Global)", cu.Usings);
            }
            else
            {
                foreach (BaseNamespaceDeclarationSyntax nsDecl in declaredNamespaces)
                {
                    string nsName = nsDecl.Name.ToString();
                    AddNamespaceDependencies(edges, fileCounts, nsName, cu.Usings.Concat(nsDecl.Usings));
                }
            }
        }

        HashSet<string> projectNamespaces = new(edges.Keys, StringComparer.Ordinal);
        List<NamespaceDependencyNode> nodes = new(edges.Count);
        foreach (string namespaceName in edges.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            HashSet<string> internalDeps = new(
                edges[namespaceName].Where(projectNamespaces.Contains),
                StringComparer.Ordinal);

            nodes.Add(new NamespaceDependencyNode(
                namespaceName,
                ClassifyLayer(namespaceName),
                fileCounts[namespaceName],
                internalDeps));
        }

        Dictionary<string, List<string>> adjacency = nodes.ToDictionary(
            static n => n.Namespace,
            static n => n.Dependencies.OrderBy(static d => d, StringComparer.Ordinal).ToList(),
            StringComparer.Ordinal);

        HashSet<string> seenCycles = new(StringComparer.Ordinal);
        List<string> cycles = [];

        foreach (NamespaceDependencyNode startNode in nodes)
        {
            if (cycles.Count >= MaxReportedCycles)
                break;

            FindCyclesFromNode(startNode.Namespace, adjacency, seenCycles, cycles);
        }

        foreach (NamespaceDependencyNode node in nodes)
        {
            foreach (string dependency in node.Dependencies.OrderBy(static d => d, StringComparer.Ordinal))
            {
                string targetLayer = ClassifyLayer(dependency);
                if (string.Equals(node.Layer, "Core / Model", StringComparison.Ordinal) &&
                    (string.Equals(targetLayer, "Engine / Service", StringComparison.Ordinal) ||
                     string.Equals(targetLayer, "Presentation / UI", StringComparison.Ordinal)))
                {
                    string inversion = string.Create(CultureInfo.InvariantCulture,
                        $"Layer Inversion: [{node.Layer}] {node.Namespace} -> [{targetLayer}] {dependency}");
                    if (seenCycles.Add(inversion))
                        cycles.Add(inversion);
                }
            }
        }

        return new DependencyGraphReport(nodes, cycles);
    }

    private static List<string> EnumerateCSharpSourceFiles(string rootDir)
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

        results.Sort(StringComparer.OrdinalIgnoreCase);
        return results;
    }

    private static bool IsGeneratedCodeFile(string fileName) =>
        fileName.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase);

    private static void AddNamespaceDependencies(
        Dictionary<string, HashSet<string>> edges,
        Dictionary<string, int> fileCounts,
        string namespaceName,
        IEnumerable<UsingDirectiveSyntax> usings)
    {
        fileCounts[namespaceName] = fileCounts.GetValueOrDefault(namespaceName) + 1;
        if (!edges.TryGetValue(namespaceName, out HashSet<string>? targetSet))
        {
            targetSet = new HashSet<string>(StringComparer.Ordinal);
            edges[namespaceName] = targetSet;
        }

        foreach (UsingDirectiveSyntax u in usings)
        {
            if (u.Name is null)
                continue;

            string targetNamespace = u.Name.ToString();
            if (!string.Equals(namespaceName, targetNamespace, StringComparison.Ordinal))
                targetSet.Add(targetNamespace);
        }
    }

    private static void FindCyclesFromNode(
        string startNode,
        Dictionary<string, List<string>> adjacency,
        HashSet<string> seenCycles,
        List<string> cycles)
    {
        List<string> path = [startNode];
        HashSet<string> onPath = new(StringComparer.Ordinal) { startNode };

        void Dfs(string current)
        {
            if (cycles.Count >= MaxReportedCycles || path.Count > MaxCycleDepth)
                return;

            if (!adjacency.TryGetValue(current, out List<string>? neighbors))
                return;

            foreach (string next in neighbors)
            {
                if (cycles.Count >= MaxReportedCycles)
                    return;

                if (string.Equals(next, startNode, StringComparison.Ordinal))
                {
                    string formatted = path.Count == 2
                        ? string.Create(CultureInfo.InvariantCulture, $"Mutual Cycle: {path[0]} <-> {path[1]}")
                        : string.Create(CultureInfo.InvariantCulture,
                            $"Transitive Cycle: {string.Join(" -> ", path)} -> {startNode}");

                    if (seenCycles.Add(formatted))
                        cycles.Add(formatted);

                    continue;
                }

                // Restrict traversal to nodes >= startNode so each elementary cycle is emitted once
                if (string.CompareOrdinal(next, startNode) < 0 || !onPath.Add(next))
                    continue;

                path.Add(next);
                Dfs(next);
                path.RemoveAt(path.Count - 1);
                onPath.Remove(next);
            }
        }

        Dfs(startNode);
    }

    private static string ClassifyLayer(string namespaceName)
    {
        if (namespaceName.Contains("Theme", StringComparison.OrdinalIgnoreCase) ||
            namespaceName.Contains("View", StringComparison.OrdinalIgnoreCase) ||
            namespaceName.Contains("Presentation", StringComparison.OrdinalIgnoreCase) ||
            namespaceName.Contains("Control", StringComparison.OrdinalIgnoreCase) ||
            namespaceName.Contains("Converter", StringComparison.OrdinalIgnoreCase))
        {
            return "Presentation / UI";
        }

        if (namespaceName.Contains("Model", StringComparison.OrdinalIgnoreCase) ||
            namespaceName.Contains("Core", StringComparison.OrdinalIgnoreCase))
        {
            return "Core / Model";
        }

        if (namespaceName.Contains("Engine", StringComparison.OrdinalIgnoreCase) ||
            namespaceName.Contains("Auditor", StringComparison.OrdinalIgnoreCase) ||
            namespaceName.Contains("Infrastructure", StringComparison.OrdinalIgnoreCase) ||
            namespaceName.Contains("Service", StringComparison.OrdinalIgnoreCase))
        {
            return "Engine / Service";
        }

        return "Application";
    }

    private static bool IsInBuildArtifactFolder(ReadOnlySpan<char> path)
    {
        int start = 0;
        for (int i = 0; i <= path.Length; i++)
        {
            if (i == path.Length || path[i] == '\\' || path[i] == '/')
            {
                if (i > start)
                {
                    string segment = path[start..i].ToString();
                    if (IgnoredDirectoryNames.Contains(segment))
                        return true;
                }
                start = i + 1;
            }
        }
        return false;
    }

    private static bool HasRefactorExtension(string path)
    {
        foreach (string extension in RefactorFileExtensions)
        {
            if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method RunAsync.</summary>
    /// <param name="inputPath"><!-- scaffold -->Scaffold documentation for string parameter inputPath.</param>
    /// <param name="baseNamespace"><!-- scaffold -->Scaffold documentation for string? parameter baseNamespace.</param>
    /// <param name="whatIf"><!-- scaffold -->Scaffold documentation for bool parameter whatIf.</param>
    /// <param name="progress"><!-- scaffold -->Scaffold documentation for IProgress&lt;RefactorProgress&gt;? parameter progress.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;string&gt; result.</returns>
    public async Task<string> RunAsync(
        string inputPath,
        string? baseNamespace,
        bool whatIf,
        IProgress<RefactorProgress>? progress,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);

        string projectPath = PathHelper.ResolveDirectory(inputPath);

        if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
        {
            throw new DirectoryNotFoundException(string.Create(CultureInfo.InvariantCulture,
                $"Project directory not found: '{inputPath}' (resolved to '{projectPath}')"));
        }

        string resolvedNamespace = ResolveBaseNamespace(projectPath, baseNamespace);

        var sb = new StringBuilder(capacity: 4096);
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"⚡ Starting Universal Architectural Refactor for [{resolvedNamespace}]");
        sb.AppendLine(CultureInfo.InvariantCulture, $"   Path: {projectPath}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"   Mode: {(whatIf ? "DRY RUN (WhatIf)" : "LIVE")}");
        sb.AppendLine();

        await RunBackupPhaseAsync(sb, projectPath, whatIf, progress, ct).ConfigureAwait(false);
        RunStructurePhase(sb, projectPath, whatIf, progress);
        bool movedRootMainWindow = RunMigrationPhase(sb, projectPath, whatIf, progress, ct);
        await RunRewritePhaseAsync(sb, projectPath, resolvedNamespace, movedRootMainWindow, whatIf, progress, ct)
            .ConfigureAwait(false);
        RunCleanupPhase(sb, projectPath, whatIf, progress);

        progress?.Report(new RefactorProgress { Phase = "Complete", Message = "Refactoring complete!" });
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"🎉 SUCCESS: Clean Architecture refactoring complete for [{resolvedNamespace}]");
        sb.AppendLine("   New structure: Core (Domain) | Infrastructure (IO) | Presentation (UI)");
        if (!whatIf)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"   Backup at: {_backupManager.BackupRoot}");
        }
        sb.AppendLine("   Next Step: Open project in Visual Studio and Rebuild Solution");

        AppLogger.Info("CleanArchitectureRefactor completed successfully.");
        return sb.ToString();
    }

    private static string ResolveBaseNamespace(string projectPath, string? baseNamespace)
    {
        if (!string.IsNullOrWhiteSpace(baseNamespace))
            return baseNamespace;

        string csprojPath = Directory.EnumerateFiles(projectPath, "*.csproj")
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()
            ?? throw new FileNotFoundException("No .csproj file found in project directory.");

        string detected = Path.GetFileNameWithoutExtension(csprojPath)
            ?? throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"Unable to derive namespace from project file '{csprojPath}'."));

        AppLogger.Info(string.Create(CultureInfo.InvariantCulture,
            $"Auto-detected base namespace: {detected}"));
        return detected;
    }

    private async Task RunBackupPhaseAsync(
        StringBuilder sb,
        string projectPath,
        bool whatIf,
        IProgress<RefactorProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new RefactorProgress { Phase = "Backup", Message = "Creating safety backup..." });

        if (whatIf)
        {
            sb.AppendLine("📦 [WhatIf] Would create backup");
            return;
        }

        await Task.Run(() => _backupManager.BackupDirectory(projectPath), ct).ConfigureAwait(false);
        sb.AppendLine(CultureInfo.InvariantCulture, $"📦 Backup created at: {_backupManager.BackupRoot}");
    }

    private static void RunStructurePhase(
        StringBuilder sb,
        string projectPath,
        bool whatIf,
        IProgress<RefactorProgress>? progress)
    {
        progress?.Report(new RefactorProgress { Phase = "Structure", Message = "Building folder hierarchy..." });
        sb.AppendLine("📁 Building new enterprise folder hierarchy...");

        foreach (string newDir in DirectoryMap.Values)
        {
            string targetPath = Path.Combine(projectPath, newDir);
            if (Directory.Exists(targetPath))
                continue;

            if (!whatIf)
                Directory.CreateDirectory(targetPath);

            sb.AppendLine(CultureInfo.InvariantCulture, $"   + {newDir}");
        }
        sb.AppendLine();
    }

    private static bool RunMigrationPhase(
        StringBuilder sb,
        string projectPath,
        bool whatIf,
        IProgress<RefactorProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new RefactorProgress { Phase = "Migration", Message = "Migrating files to new sectors..." });
        sb.AppendLine("🚚 Migrating files...");

        int step = 0;
        int totalMaps = DirectoryMap.Count;

        foreach (var (oldFolder, newFolder) in DirectoryMap)
        {
            ct.ThrowIfCancellationRequested();
            step++;
            progress?.Report(new RefactorProgress
            {
                Phase = "Migration",
                Message = string.Create(CultureInfo.InvariantCulture,
                    $"Moving {oldFolder} → {newFolder}"),
                Current = step,
                Total = totalMaps,
            });

            string oldDir = Path.Combine(projectPath, oldFolder);
            string newDir = Path.Combine(projectPath, newFolder);

            if (!Directory.Exists(oldDir))
                continue;

            if (whatIf)
            {
                string[] files = Directory.GetFiles(oldDir, "*", SearchOption.AllDirectories);
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"   [WhatIf] {oldFolder} → {newFolder} ({files.Length} files)");
                continue;
            }

            int skippedCollisions = 0;

            foreach (string file in Directory.GetFiles(oldDir, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();

                string relativePath = Path.GetRelativePath(oldDir, file);
                string destination = Path.Combine(newDir, relativePath);
                string? destinationDir = Path.GetDirectoryName(destination);

                if (!string.IsNullOrEmpty(destinationDir))
                    Directory.CreateDirectory(destinationDir);

                // F-005: never destroy a pre-existing destination file during migration.
                if (File.Exists(destination))
                {
                    if (!string.Equals(
                        Path.GetFullPath(file),
                        Path.GetFullPath(destination),
                        StringComparison.OrdinalIgnoreCase))
                    {
                        skippedCollisions++;
                        AppLogger.Warning($"Skipped migration collision, existing file preserved: '{destination}'.");
                    }

                    continue;
                }

                File.Move(file, destination);
            }

            if (skippedCollisions > 0)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"   ✓ {oldFolder} → {newFolder} ({skippedCollisions} collision(s) skipped)");
            }
            else
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"   ✓ {oldFolder} → {newFolder}");
            }
        }

        bool movedRootMainWindow = MigrateRootMainWindow(sb, projectPath, whatIf, ct);
        sb.AppendLine();
        return movedRootMainWindow;
    }

    private static bool MigrateRootMainWindow(
        StringBuilder sb,
        string projectPath,
        bool whatIf,
        CancellationToken ct)
    {
        string viewsTargetDir = Path.Combine(projectPath, @"Presentation\Views");
        bool anyMoved = false;

        foreach (string rootFileName in RootMainWindowFiles)
        {
            ct.ThrowIfCancellationRequested();
            string sourcePath = Path.Combine(projectPath, rootFileName);
            if (!File.Exists(sourcePath))
                continue;

            string destinationPath = Path.Combine(viewsTargetDir, rootFileName);
            if (whatIf)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"   [WhatIf] {rootFileName} → Presentation\\Views\\{rootFileName}");
                if (string.Equals(rootFileName, "MainWindow.xaml", StringComparison.OrdinalIgnoreCase))
                    anyMoved = true;
                continue;
            }

            Directory.CreateDirectory(viewsTargetDir);
            if (File.Exists(destinationPath))
            {
                AppLogger.Warning($"Skipped migration collision, existing file preserved: '{destinationPath}'.");
                continue;
            }

            File.Move(sourcePath, destinationPath);
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"   ✓ {rootFileName} → Presentation\\Views\\{rootFileName}");

            if (string.Equals(rootFileName, "MainWindow.xaml", StringComparison.OrdinalIgnoreCase))
                anyMoved = true;
        }

        return anyMoved;
    }

    private static async Task RunRewritePhaseAsync(
        StringBuilder sb,
        string projectPath,
        string baseNamespace,
        bool movedRootMainWindow,
        bool whatIf,
        IProgress<RefactorProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new RefactorProgress { Phase = "Rewrite", Message = "Rewriting namespaces and paths..." });
        sb.AppendLine("📝 Rewriting namespaces, XAML paths, and .csproj bindings...");

        List<string> filesToProcess =
        [
            .. Directory.GetFiles(projectPath, "*.*", SearchOption.AllDirectories)
                .Where(static f => !IsInBuildArtifactFolder(f.AsSpan()) && HasRefactorExtension(f))
        ];

        FrozenDictionary<string, string> namespaceUpdates = BuildNamespaceUpdateMap(baseNamespace);
        bool hasPresentationMainWindow =
            movedRootMainWindow || File.Exists(Path.Combine(projectPath, @"Presentation\Views\MainWindow.xaml"));

        int fileStep = 0;
        int totalFiles = filesToProcess.Count;

        foreach (string file in filesToProcess)
        {
            ct.ThrowIfCancellationRequested();
            fileStep++;
            progress?.Report(new RefactorProgress
            {
                Phase = "Rewrite",
                Message = string.Create(CultureInfo.InvariantCulture,
                    $"Processing {Path.GetFileName(file)}"),
                Current = fileStep,
                Total = totalFiles,
            });

            if (whatIf)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"   [WhatIf] Would update: {Path.GetFileName(file)}");
                continue;
            }

            if (!File.Exists(file))
                continue;

            string content = await File.ReadAllTextAsync(file, Utf8NoBom, ct).ConfigureAwait(false);
            string original = content;

            foreach (var (pattern, replacement) in namespaceUpdates)
            {
                content = Regex.Replace(
                    content,
                    pattern,
                    replacement,
                    RegexOptions.CultureInvariant,
                    TimeSpan.FromSeconds(5));
            }

            if (string.Equals(Path.GetFileName(file), "App.xaml", StringComparison.OrdinalIgnoreCase))
            {
                content = content.Replace("StartupUri=\"Views/", "StartupUri=\"Presentation/Views/",
                    StringComparison.Ordinal);

                if (hasPresentationMainWindow)
                {
                    content = content.Replace("StartupUri=\"MainWindow.xaml\"",
                        "StartupUri=\"Presentation/Views/MainWindow.xaml\"",
                        StringComparison.Ordinal);
                }
            }

            if (file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                content = RewriteCsprojBindings(content, movedRootMainWindow);

            if (file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                content = RewriteXamlBindings(content);

            if (!string.Equals(content, original, StringComparison.Ordinal))
            {
                await WriteTextAtomicAsync(file, content, ct).ConfigureAwait(false);
                sb.AppendLine(CultureInfo.InvariantCulture, $"   ✓ Updated: {Path.GetFileName(file)}");
            }
        }
        sb.AppendLine();
    }

    private static FrozenDictionary<string, string> BuildNamespaceUpdateMap(string baseNamespace)
    {
        string escaped = Regex.Escape(baseNamespace);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$@"\b{escaped}\.Models\b"] = string.Create(CultureInfo.InvariantCulture, $"{baseNamespace}.Core.Models"),
            [$@"\b{escaped}\.Interfaces\b"] = string.Create(CultureInfo.InvariantCulture, $"{baseNamespace}.Core.Interfaces"),
            [$@"\b{escaped}\.Services\b"] = string.Create(CultureInfo.InvariantCulture, $"{baseNamespace}.Infrastructure.Services"),
            [$@"\b{escaped}\.ViewModels\b"] = string.Create(CultureInfo.InvariantCulture, $"{baseNamespace}.Presentation.ViewModels"),
            [$@"\b{escaped}\.Views\b"] = string.Create(CultureInfo.InvariantCulture, $"{baseNamespace}.Presentation.Views"),
            [$@"\b{escaped}\.Converters\b"] = string.Create(CultureInfo.InvariantCulture, $"{baseNamespace}.Presentation.Converters"),
            [$@"\b{escaped}\.Controls\b"] = string.Create(CultureInfo.InvariantCulture, $"{baseNamespace}.Presentation.Views.Controls"),
        }.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>
    /// F-006: write-temp, flush, atomic replace. A cancelled or crashed run leaves the
    /// original file untouched instead of a half-written one.
    /// </summary>
    private static async Task WriteTextAtomicAsync(string targetPath, string content, CancellationToken ct)
    {
        string? directory = Path.GetDirectoryName(targetPath);

        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        string tempPath = Path.Combine(
            directory ?? Environment.CurrentDirectory,
            "." + Path.GetFileName(targetPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            await using (FileStream stream = new(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await using StreamWriter writer = new(stream, Utf8NoBom, bufferSize: 4096, leaveOpen: true);
                await writer.WriteAsync(content.AsMemory(), ct).ConfigureAwait(false);
                await writer.FlushAsync(ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();

            if (File.Exists(targetPath))
                File.Replace(tempPath, targetPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            else
                File.Move(tempPath, targetPath);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning($"Could not remove staged temp file '{tempPath}'.", ex);
            }

            throw;
        }
    }

    private static string RewriteCsprojBindings(string content, bool movedRootMainWindow)
    {
        foreach (var (oldFolder, newFolder) in DirectoryMap)
        {
            string normalizedNew = newFolder.Replace('\\', '/');
            content = content.Replace($"Include=\"{oldFolder}\\", $"Include=\"{newFolder}\\",
                StringComparison.Ordinal);
            content = content.Replace($"Include=\"{oldFolder}/", $"Include=\"{normalizedNew}/",
                StringComparison.Ordinal);
        }

        if (movedRootMainWindow)
        {
            content = content.Replace("Include=\"MainWindow.xaml\"",
                "Include=\"Presentation\\Views\\MainWindow.xaml\"",
                StringComparison.Ordinal);
            content = content.Replace("Include=\"MainWindow.xaml.cs\"",
                "Include=\"Presentation\\Views\\MainWindow.xaml.cs\"",
                StringComparison.Ordinal);
        }

        return content;
    }

    private static string RewriteXamlBindings(string content)
    {
        foreach (var (oldFolder, newFolder) in DirectoryMap)
        {
            string normalizedNew = newFolder.Replace('\\', '/');
            content = content.Replace($"Source=\"{oldFolder}/", $"Source=\"{normalizedNew}/",
                StringComparison.Ordinal);
        }
        return content;
    }

    private static void RunCleanupPhase(
        StringBuilder sb,
        string projectPath,
        bool whatIf,
        IProgress<RefactorProgress>? progress)
    {
        if (whatIf)
            return;

        progress?.Report(new RefactorProgress { Phase = "Cleanup", Message = "Cleaning up stale directories..." });
        sb.AppendLine("🧹 Cleaning up stale directories...");

        foreach (string oldFolder in DirectoryMap.Keys)
        {
            string targetDir = Path.Combine(projectPath, oldFolder);
            if (Directory.Exists(targetDir) &&
                !Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories).Any())
            {
                Directory.Delete(targetDir, recursive: true);
                sb.AppendLine(CultureInfo.InvariantCulture, $"   - Removed empty: {oldFolder}");
            }
        }

        foreach (string buildFolder in BuildCleanupFolders)
        {
            string path = Path.Combine(projectPath, buildFolder);
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
                sb.AppendLine(CultureInfo.InvariantCulture, $"   - Purged: {buildFolder}");
            }
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method RollbackAll.</summary>
    /// <returns><!-- scaffold -->Scaffold documentation for the int result.</returns>
    public int RollbackAll() => _backupManager.RollbackAll();

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try
        {
            _backupManager.Dispose();
        }
        finally
        {
            GC.SuppressFinalize(this);
            AppLogger.Info("CleanArchitectureRefactor disposed.");
        }
    }
}