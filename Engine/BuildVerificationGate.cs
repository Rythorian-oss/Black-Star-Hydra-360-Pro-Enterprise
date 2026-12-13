using BlackStarHydra360.Backup;
using System.Collections.Frozen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BlackStarHydra360.Engine;

/// <summary>
/// Runs a post-repair build check (in-place or via an isolated shadow copy when writing to a
/// detached output directory) and rolls back any modified files that introduce compile errors.
/// </summary>
public static partial class BuildVerificationGate
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    private static readonly FrozenSet<string> ExcludedShadowDirs = new[]
    {
        "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Upper bound for a single build verification. A restore-triggered build, a locked output
    /// folder or a stalled package feed must not leave the repair session waiting forever.
    /// </summary>
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(5);

    private static readonly Regex MsBuildErrorRegex = new(
        @"^\s*(?<file>[^\r\n]+?)\((?<line>\d+),(?<col>\d+)\):\s*error\s+(?<code>[A-Z]+\d+)\s*:\s*(?<message>[^\r\n]*)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(500));

    private sealed record BuildError(string FilePath, string ComparisonPath, string Code, string Message);

    /// <summary><!-- scaffold -->Scaffold documentation for method VerifyAndRollbackBrokenFilesAsync.</summary>
    /// <param name="targetRootPath"><!-- scaffold -->Scaffold documentation for string parameter targetRootPath.</param>
    /// <param name="modifiedFiles"><!-- scaffold -->Scaffold documentation for IEnumerable&lt;string&gt; parameter modifiedFiles.</param>
    /// <param name="backupManager"><!-- scaffold -->Scaffold documentation for BackupManager parameter backupManager.</param>
    /// <param name="sourceToDestinationFiles"><!-- scaffold -->Scaffold documentation for IReadOnlyDictionary&lt;string, string&gt;? parameter sourceToDestinationFiles.</param>
    /// <param name="requireProjectBuild"><!-- scaffold -->Scaffold documentation for bool parameter requireProjectBuild.</param>
    /// <param name="baselineBuildOutput"><!-- scaffold -->Scaffold documentation for string? parameter baselineBuildOutput.</param>
    /// <param name="baselineSyntaxErrorCountBySource"><!-- scaffold -->Scaffold documentation for IReadOnlyDictionary&lt;string, int&gt;? parameter baselineSyntaxErrorCountBySource.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;(bool BuildSucceeded, List&lt;string&gt; RolledBackFiles, string Summary)&gt; result.</returns>
    public static async Task<(bool BuildSucceeded, List<string> RolledBackFiles, string Summary)> VerifyAndRollbackBrokenFilesAsync(
        string targetRootPath,
        IEnumerable<string> modifiedFiles,
        BackupManager backupManager,
        IReadOnlyDictionary<string, string>? sourceToDestinationFiles = null,
        bool requireProjectBuild = false,
        string? baselineBuildOutput = null,
        IReadOnlyDictionary<string, int>? baselineSyntaxErrorCountBySource = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(modifiedFiles);
        ArgumentNullException.ThrowIfNull(backupManager);

        List<string> candidateFiles =
        [
            .. modifiedFiles
                .Where(static f => !string.IsNullOrWhiteSpace(f))
                .Select(Path.GetFullPath)
                .Distinct(PathComparer)
        ];

        if (candidateFiles.Count == 0)
            return (true, [], "No modified files required build verification.");

        string sanitizedRoot = string.IsNullOrWhiteSpace(targetRootPath)
            ? string.Empty
            : Path.GetFullPath(targetRootPath);

        string? directProjectOrSolution = FindProjectOrSolution(sanitizedRoot);
        string? originProject = directProjectOrSolution
            ?? sourceToDestinationFiles?.Keys
                .Select(FindOriginProjectForDetachedFile)
                .FirstOrDefault(static path => path is not null)
            ?? candidateFiles
                .Select(FindOriginProjectForDetachedFile)
                .FirstOrDefault(static path => path is not null);

        if (originProject is not null)
        {
            string originProjectDir = Path.GetDirectoryName(originProject) ?? string.Empty;
            if (!string.IsNullOrEmpty(originProjectDir) && Directory.Exists(originProjectDir))
            {
                if (sourceToDestinationFiles is null || sourceToDestinationFiles.Count == 0)
                {
                    if (PathComparer.Equals(originProject, directProjectOrSolution))
                    {
                        return await VerifyAgainstProjectAsync(
                            directProjectOrSolution,
                            projectRootDir: originProjectDir,
                            shadowRootDir: null,
                            candidateFiles,
                            backupManager,
                            shadowFileToDestination: null,
                            baselineBuildOutput,
                            ct).ConfigureAwait(false);
                    }
                }

                string shadowRoot = Path.Combine(
                    Path.GetTempPath(),
                    "HydraShadowBuild",
                    Guid.NewGuid().ToString("N"));

                try
                {
                    CopyDirectoryFiltered(originProjectDir, shadowRoot);
                    Dictionary<string, string> shadowFileToDestination;
                    if (sourceToDestinationFiles is { Count: > 0 })
                    {
                        if (!TryOverlaySourceMappings(
                                originProjectDir,
                                shadowRoot,
                                sourceToDestinationFiles,
                                out shadowFileToDestination))
                        {
                            List<string> rolledBack = RollBackCandidates(
                                candidateFiles,
                                backupManager,
                                deleteUnbackedCandidates: sourceToDestinationFiles is { Count: > 0 });
                            return (false, rolledBack, "Build verification FAILED: modified output files could not be mapped safely into the source project.");
                        }
                    }
                    else
                    {
                        OverlayModifiedFilesIntoShadow(sanitizedRoot, shadowRoot, candidateFiles);
                        shadowFileToDestination = [];
                    }

                    string relativeProjectPath = Path.GetRelativePath(originProjectDir, originProject);
                    string shadowProjectPath = Path.Combine(shadowRoot, relativeProjectPath);
                    return await VerifyAgainstProjectAsync(
                        shadowProjectPath,
                        projectRootDir: originProjectDir,
                        shadowRootDir: shadowRoot,
                        candidateFiles,
                        backupManager,
                        shadowFileToDestination,
                        baselineBuildOutput,
                        ct).ConfigureAwait(false);
                }
                finally
                {
                    TryDeleteDirectory(shadowRoot);
                }
            }
        }

        if (requireProjectBuild)
        {
            List<string> rolledBack = RollBackCandidates(
                candidateFiles,
                backupManager,
                deleteUnbackedCandidates: sourceToDestinationFiles is { Count: > 0 });
            return (false, rolledBack, "Build verification FAILED: no source project or solution was available for a required project build.");
        }

        // Fallback when auditing standalone .cs files with no .csproj/.sln
        return await VerifyStandaloneSyntaxAsync(
            candidateFiles,
            backupManager,
            sourceToDestinationFiles,
            baselineSyntaxErrorCountBySource,
            deleteUnbackedCandidates: sourceToDestinationFiles is { Count: > 0 },
            ct).ConfigureAwait(false);
    }

    private static async Task<(bool BuildSucceeded, List<string> RolledBackFiles, string Summary)> VerifyAgainstProjectAsync(
        string buildTargetPath,
        string projectRootDir,
        string? shadowRootDir,
        List<string> candidateFiles,
        BackupManager backupManager,
        IReadOnlyDictionary<string, string>? shadowFileToDestination,
        string? baselineBuildOutput,
        CancellationToken ct)
    {
        (int exitCode, string output) = await RunDotnetBuildAsync(buildTargetPath, noRestore: true, ct).ConfigureAwait(false);

        if (exitCode != 0 && output.Contains("NETSDK1004", StringComparison.OrdinalIgnoreCase))
        {
            (exitCode, output) = await RunDotnetBuildAsync(buildTargetPath, noRestore: false, ct).ConfigureAwait(false);
        }

        string modeTag = shadowRootDir is null ? "in-place" : "shadow-workspace";
        string targetName = Path.GetFileName(buildTargetPath);

        if (exitCode == 0)
        {
            return (
                true,
                [],
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Build verification PASSED ({modeTag}: {targetName}, {candidateFiles.Count} file(s) verified)."));
        }

        List<BuildError> currentErrors = ParseBuildErrors(output, projectRootDir, shadowRootDir);
        List<BuildError> baselineErrors = baselineBuildOutput is null
            ? []
            : ParseBuildErrors(baselineBuildOutput, projectRootDir, shadowRootDir: null);
        List<BuildError> newErrors = baselineBuildOutput is null
            ? currentErrors
            : FindNewBuildErrors(currentErrors, baselineErrors);

        if (baselineErrors.Count > 0 && newErrors.Count == 0)
        {
            string retainedSummary = currentErrors.Count > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"Build remains failing ({modeTag}: {targetName}) with {currentErrors.Count} baseline compiler error(s); no new compiler errors were introduced, so repairs were retained.")
                : $"Build remains failing ({modeTag}: {targetName}) for a non-compiler reason; no new compiler errors were introduced, so repairs were retained.";
            AppLogger.Warning($"{retainedSummary}\n{TruncateBuildOutput(output)}");
            return (false, [], retainedSummary);
        }

        HashSet<string> brokenCandidates = MapErrorsToCandidateFiles(
            newErrors,
            candidateFiles,
            shadowFileToDestination);

        if (brokenCandidates.Count == 0)
        {
            string inconclusiveSummary = string.Create(
                CultureInfo.InvariantCulture,
                $"Build verification could not attribute the failure to a modified file ({modeTag}: {targetName}, exit={exitCode}); changes were retained after per-file syntax checks.");
            AppLogger.Warning($"{inconclusiveSummary}\n{TruncateBuildOutput(output)}");
            return (false, [], inconclusiveSummary);
        }

        List<string> rolledBack = RollBackCandidates(
            brokenCandidates,
            backupManager,
            deleteUnbackedCandidates: shadowFileToDestination is { Count: > 0 });

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"Build verification FAILED ({modeTag}: {targetName}, exit={exitCode}); rolled back {rolledBack.Count}/{brokenCandidates.Count} file(s).");

        AppLogger.Warning($"{summary}\n{TruncateBuildOutput(output)}");
        return (false, rolledBack, summary);
    }

    private static async Task<(bool BuildSucceeded, List<string> RolledBackFiles, string Summary)> VerifyStandaloneSyntaxAsync(
        List<string> candidateFiles,
        BackupManager backupManager,
        IReadOnlyDictionary<string, string>? sourceToDestinationFiles,
        IReadOnlyDictionary<string, int>? baselineSyntaxErrorCountBySource,
        bool deleteUnbackedCandidates,
        CancellationToken ct)
    {
        List<string> rolledBack = [];
        CSharpParseOptions parseOptions = new(LanguageVersion.Preview);

        foreach (string file in candidateFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                continue;

            string text = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
            SyntaxTree tree = CSharpSyntaxTree.ParseText(text, parseOptions, path: file, cancellationToken: ct);
            string sourceFile = file;
            if (sourceToDestinationFiles is not null)
            {
                foreach ((string source, string destination) in sourceToDestinationFiles)
                {
                    if (PathComparer.Equals(destination, file))
                    {
                        sourceFile = source;
                        break;
                    }
                }
            }

            int baselineErrorCount = baselineSyntaxErrorCountBySource is not null &&
                                     baselineSyntaxErrorCountBySource.TryGetValue(sourceFile, out int recordedCount)
                ? recordedCount
                : 0;

            if (!HasSyntaxRegression(tree, baselineErrorCount, ct))
                continue;

            if (backupManager.RollbackFile(file))
            {
                rolledBack.Add(file);
            }
            else if (deleteUnbackedCandidates && File.Exists(file))
            {
                File.Delete(file);
                rolledBack.Add(file);
            }
        }

        bool succeeded = rolledBack.Count == 0;
        string summary = succeeded
            ? $"Syntax regression verification PASSED (standalone: {candidateFiles.Count} file(s); baseline errors preserved)."
            : $"Syntax regression verification FAILED; rolled back {rolledBack.Count} file(s).";

        return (succeeded, rolledBack, summary);
    }

    private static async Task<(int ExitCode, string Output)> RunDotnetBuildAsync(
        string buildTargetPath,
        bool noRestore,
        CancellationToken ct)
    {
        string workingDir = Path.GetDirectoryName(buildTargetPath) ?? Environment.CurrentDirectory;
        ProcessStartInfo startInfo = new()
        {
            FileName = "dotnet",
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add(buildTargetPath);
        if (noRestore)
            startInfo.ArgumentList.Add("--no-restore");
        startInfo.ArgumentList.Add("-nologo");
        startInfo.ArgumentList.Add("-v:minimal");

        using Process? process = Process.Start(startInfo);
        if (process is null)
            return (-1, "Failed to launch 'dotnet build' process.");

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(BuildTimeout);

        Task<string> stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        Task<string> stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stop the child before any rollback runs: an orphaned MSBuild keeps the candidate
            // files open and makes restoring a backup fail with a sharing violation.
            TerminateBuildProcess(process);
            await DrainBuildOutputAsync(stdOutTask, stdErrTask).ConfigureAwait(false);

            if (ct.IsCancellationRequested)
                throw;

            string timeoutMessage = string.Create(
                CultureInfo.InvariantCulture,
                $"'dotnet build' exceeded the {BuildTimeout.TotalMinutes:F0}-minute verification budget and was terminated.");
            AppLogger.Warning(timeoutMessage);
            return (-2, timeoutMessage);
        }

        string stdOut = await stdOutTask.ConfigureAwait(false);
        string stdErr = await stdErrTask.ConfigureAwait(false);

        string combined = string.IsNullOrWhiteSpace(stdErr)
            ? stdOut
            : $"{stdOut}{Environment.NewLine}{stdErr}";

        return (process.ExitCode, combined);
    }

    private static void TerminateBuildProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or Win32Exception)
        {
            AppLogger.Warning("Failed to terminate the 'dotnet build' process tree.", ex);
        }
    }

    private static async Task DrainBuildOutputAsync(Task<string> stdOutTask, Task<string> stdErrTask)
    {
        try
        {
            // A terminated process can leave inherited pipe handles open, so the drain is
            // bounded rather than awaited unconditionally.
            await Task.WhenAll(stdOutTask, stdErrTask)
                .WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException or ObjectDisposedException)
        {
            AppLogger.Debug($"Build output drain did not complete after termination: {ex.Message}");
        }
    }

    private static List<BuildError> ParseBuildErrors(
        string buildOutput,
        string projectRootDir,
        string? shadowRootDir)
    {
        List<BuildError> errors = [];
        string effectiveBaseDir = shadowRootDir ?? projectRootDir;

        foreach (Match match in MsBuildErrorRegex.Matches(buildOutput))
        {
            string rawFilePath = match.Groups["file"].Value.Trim();
            if (string.IsNullOrEmpty(rawFilePath))
                continue;

            string resolvedPath = Path.IsPathRooted(rawFilePath)
                ? Path.GetFullPath(rawFilePath)
                : Path.GetFullPath(Path.Combine(effectiveBaseDir, rawFilePath));
            string comparisonPath = resolvedPath;

            if (shadowRootDir is not null)
            {
                string shadowPrefix = Path.EndsInDirectorySeparator(shadowRootDir)
                    ? shadowRootDir
                    : shadowRootDir + Path.DirectorySeparatorChar;
                if (resolvedPath.StartsWith(shadowPrefix, PathComparison))
                {
                    string relativePath = Path.GetRelativePath(shadowRootDir, resolvedPath);
                    comparisonPath = Path.GetFullPath(Path.Combine(projectRootDir, relativePath));
                }
            }

            errors.Add(new BuildError(
                resolvedPath,
                comparisonPath,
                match.Groups["code"].Value.Trim(),
                NormalizeBuildErrorMessage(match.Groups["message"].Value)));
        }

        return errors;
    }

    private static string NormalizeBuildErrorMessage(string message)
    {
        string normalized = message.Trim();
        if (!normalized.EndsWith(".csproj]", StringComparison.OrdinalIgnoreCase))
            return normalized;

        int suffixStart = normalized.LastIndexOf(" [", StringComparison.Ordinal);
        if (suffixStart < 0)
            return normalized;

        string projectPath = normalized[(suffixStart + 2)..^1];
        bool rootedProjectPath = Path.IsPathRooted(projectPath) ||
            (projectPath.Length >= 3 &&
             char.IsAsciiLetter(projectPath[0]) &&
             projectPath[1] == ':' &&
             projectPath[2] is '\\' or '/') ||
            projectPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            projectPath.StartsWith("//", StringComparison.Ordinal);

        return rootedProjectPath
            ? normalized[..suffixStart].TrimEnd()
            : normalized;
    }

    private static bool IsSameBuildError(BuildError left, BuildError right) =>
        PathComparer.Equals(left.ComparisonPath, right.ComparisonPath) &&
        left.Code.Equals(right.Code, StringComparison.OrdinalIgnoreCase) &&
        left.Message.Equals(right.Message, StringComparison.Ordinal);

    private static List<BuildError> FindNewBuildErrors(
        IReadOnlyCollection<BuildError> currentErrors,
        IReadOnlyCollection<BuildError> baselineErrors)
    {
        List<BuildError> unmatchedBaselineErrors = [.. baselineErrors];
        List<BuildError> newErrors = [];
        foreach (BuildError currentError in currentErrors)
        {
            int baselineIndex = unmatchedBaselineErrors.FindIndex(
                baselineError => IsSameBuildError(currentError, baselineError));
            if (baselineIndex >= 0)
                unmatchedBaselineErrors.RemoveAt(baselineIndex);
            else
                newErrors.Add(currentError);
        }

        return newErrors;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method HasNewCompilerErrors.</summary>
    /// <param name="currentBuildOutput"><!-- scaffold -->Scaffold documentation for string parameter currentBuildOutput.</param>
    /// <param name="baselineBuildOutput"><!-- scaffold -->Scaffold documentation for string parameter baselineBuildOutput.</param>
    /// <param name="projectRootDir"><!-- scaffold -->Scaffold documentation for string parameter projectRootDir.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    internal static bool HasNewCompilerErrors(
        string currentBuildOutput,
        string baselineBuildOutput,
        string projectRootDir)
    {
        List<BuildError> currentErrors = ParseBuildErrors(currentBuildOutput, projectRootDir, shadowRootDir: null);
        List<BuildError> baselineErrors = ParseBuildErrors(baselineBuildOutput, projectRootDir, shadowRootDir: null);
        return FindNewBuildErrors(currentErrors, baselineErrors).Count > 0;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method HasSyntaxRegression.</summary>
    /// <param name="syntaxTree"><!-- scaffold -->Scaffold documentation for SyntaxTree parameter syntaxTree.</param>
    /// <param name="baselineErrorCount"><!-- scaffold -->Scaffold documentation for int parameter baselineErrorCount.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the bool result.</returns>
    internal static bool HasSyntaxRegression(
        SyntaxTree syntaxTree,
        int baselineErrorCount,
        CancellationToken ct = default) =>
        syntaxTree.GetDiagnostics(ct).Count(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) >
        baselineErrorCount;

    private static HashSet<string> MapErrorsToCandidateFiles(
        IReadOnlyCollection<BuildError> errors,
        List<string> candidateFiles,
        IReadOnlyDictionary<string, string>? shadowFileToDestination)
    {
        HashSet<string> matched = new(PathComparer);
        foreach (BuildError error in errors)
        {
            if (shadowFileToDestination is not null &&
                shadowFileToDestination.TryGetValue(error.FilePath, out string? destinationFile))
            {
                matched.Add(destinationFile);
            }

            foreach (string candidate in candidateFiles)
            {
                if (PathComparer.Equals(candidate, error.FilePath))
                    matched.Add(candidate);
            }
        }

        return matched;
    }

    private static string? FindProjectOrSolution(string startPath)
    {
        if (string.IsNullOrWhiteSpace(startPath))
            return null;

        if (File.Exists(startPath))
        {
            if (startPath.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
                startPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) ||
                startPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                return startPath;
            }

            string? fileDir = Path.GetDirectoryName(startPath);
            return fileDir is null ? null : FindProjectOrSolution(fileDir);
        }

        string currentDir = startPath;
        for (int depth = 0; depth < 5 && Directory.Exists(currentDir); depth++)
        {
            string? sln = Directory.EnumerateFiles(currentDir, "*.sln").FirstOrDefault()
                ?? Directory.EnumerateFiles(currentDir, "*.slnx").FirstOrDefault();
            if (sln is not null)
                return sln;

            string? csproj = Directory.EnumerateFiles(currentDir, "*.csproj").FirstOrDefault();
            if (csproj is not null)
                return csproj;

            string? parent = Path.GetDirectoryName(currentDir);
            if (string.IsNullOrEmpty(parent) || PathComparer.Equals(parent, currentDir))
                break;

            currentDir = parent;
        }

        return null;
    }

    private static string? FindOriginProjectForDetachedFile(string detachedFilePath)
    {
        string? dir = Path.GetDirectoryName(detachedFilePath);
        return dir is null ? null : FindProjectOrSolution(dir);
    }

    private static void CopyDirectoryFiltered(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);

        foreach (string file in Directory.EnumerateFiles(sourceDir))
        {
            string destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (string subDir in Directory.EnumerateDirectories(sourceDir))
        {
            string dirName = Path.GetFileName(subDir);
            if (ExcludedShadowDirs.Contains(dirName))
                continue;

            CopyDirectoryFiltered(subDir, Path.Combine(destinationDir, dirName));
        }
    }

    private static void OverlayModifiedFilesIntoShadow(
        string outputRootDir,
        string shadowRootDir,
        List<string> candidateFiles)
    {
        foreach (string candidate in candidateFiles)
        {
            if (!File.Exists(candidate))
                continue;

            string relativePath = !string.IsNullOrEmpty(outputRootDir)
                ? Path.GetRelativePath(outputRootDir, candidate)
                : Path.GetFileName(candidate);

            if (relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
                relativePath = Path.GetFileName(candidate);

            string shadowDest = Path.Combine(shadowRootDir, relativePath);
            string? shadowDestDir = Path.GetDirectoryName(shadowDest);
            if (!string.IsNullOrEmpty(shadowDestDir))
                Directory.CreateDirectory(shadowDestDir);

            File.Copy(candidate, shadowDest, overwrite: true);
        }
    }

    private static bool TryOverlaySourceMappings(
        string sourceRootDir,
        string shadowRootDir,
        IReadOnlyDictionary<string, string> sourceToDestinationFiles,
        out Dictionary<string, string> shadowFileToDestination)
    {
        shadowFileToDestination = new(PathComparer);
        string sourceRootFullPath = Path.GetFullPath(sourceRootDir);
        string sourceRootPrefix = Path.EndsInDirectorySeparator(sourceRootFullPath)
            ? sourceRootFullPath
            : sourceRootFullPath + Path.DirectorySeparatorChar;

        foreach ((string sourceFile, string destinationFile) in sourceToDestinationFiles)
        {
            string sourceFullPath = Path.GetFullPath(sourceFile);
            if (!sourceFullPath.StartsWith(sourceRootPrefix, PathComparison) ||
                !File.Exists(destinationFile))
            {
                return false;
            }

            string relativePath = Path.GetRelativePath(sourceRootFullPath, sourceFullPath);
            if (Path.IsPathRooted(relativePath) ||
                relativePath.Equals("..", StringComparison.Ordinal) ||
                relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                return false;
            }

            string shadowFile = Path.GetFullPath(Path.Combine(shadowRootDir, relativePath));
            string? shadowDirectory = Path.GetDirectoryName(shadowFile);
            if (!string.IsNullOrEmpty(shadowDirectory))
                Directory.CreateDirectory(shadowDirectory);

            File.Copy(destinationFile, shadowFile, overwrite: true);
            shadowFileToDestination[shadowFile] = Path.GetFullPath(destinationFile);
        }

        return shadowFileToDestination.Count == sourceToDestinationFiles.Count;
    }

    private static List<string> RollBackCandidates(
        IEnumerable<string> candidates,
        BackupManager backupManager,
        bool deleteUnbackedCandidates = false)
    {
        List<string> rolledBack = [];
        foreach (string candidate in candidates)
        {
            if (backupManager.RollbackFile(candidate))
            {
                rolledBack.Add(candidate);
            }
            else if (deleteUnbackedCandidates && File.Exists(candidate))
            {
                File.Delete(candidate);
                rolledBack.Add(candidate);
            }
        }

        return rolledBack;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Debug($"Could not clean up shadow build folder '{path}': {ex.Message}");
        }
    }

    private static string TruncateBuildOutput(string output)
    {
        const int maxChars = 1500;
        return output.Length <= maxChars
            ? output
            : string.Concat(output.AsSpan(0, maxChars), "\n... [truncated]");
    }
}