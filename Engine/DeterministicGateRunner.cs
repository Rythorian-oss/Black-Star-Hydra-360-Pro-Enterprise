using BlackStarHydra360.Backup;
using BlackStarHydra360.Model;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BlackStarHydra360.Engine;

/// <summary>
/// Phase 2 Deterministic Floor: executes ground-truth external tools (build, test runner,
/// dependency vulnerability scanner, gitleaks, semgrep) and records exit codes as non-overridable artifacts.
/// Tools that are unavailable in PATH are cached and recorded as UNCERTAIN—never a false PASS.
/// </summary>
public static class DeterministicGateRunner
{
    private const int MaxCapturedOutputChars = 1_048_576;

    private static readonly ConcurrentDictionary<string, bool> ToolAvailabilityCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex CompilerErrorRegex = new(
        @"^(?<file>[^(]+)\((?<line>\d+),\d+\):\s*error\s+(?<code>[A-Z]+\d+):\s*(?<msg>.+)$",
        RegexOptions.Multiline | RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(500));

    /// <summary><!-- scaffold -->Scaffold documentation for method RunAllGatesAsync.</summary>
    /// <param name="targetPath"><!-- scaffold -->Scaffold documentation for string parameter targetPath.</param>
    /// <param name="runFullBuildAndTests"><!-- scaffold -->Scaffold documentation for bool parameter runFullBuildAndTests.</param>
    /// <param name="statusProgress"><!-- scaffold -->Scaffold documentation for IProgress&lt;string&gt;? parameter statusProgress.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;(List&lt;DeterministicGateResult&gt; Gates, List&lt;IssueModel&gt; GroundTruthIssues)&gt; result.</returns>
    public static async Task<(List<DeterministicGateResult> Gates, List<IssueModel> GroundTruthIssues)> RunAllGatesAsync(
        string targetPath,
        bool runFullBuildAndTests,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        // FIX: was [with(capacity: 5)] — invalid C#. Capacity hint must use new(...).
        List<DeterministicGateResult> gates = new(capacity: 5);
        List<IssueModel> groundTruthIssues = [];

        string workingDir = Directory.Exists(targetPath)
            ? targetPath
            : Path.GetDirectoryName(targetPath) ?? Environment.CurrentDirectory;

        string? projectOrSln = FindNearestProjectOrSolution(workingDir);

        // 1. Build / Type-Safety Gate (dotnet build --no-restore)
        if (runFullBuildAndTests && projectOrSln is not null)
        {
            statusProgress?.Report("Gate 1/5: Running deterministic compiler/type gate (dotnet build)...");
            DeterministicGateResult buildGate = await RunProcessGateAsync(
                gateName: "Compiler & Type Safety (dotnet build)",
                fileName: "dotnet",
                arguments: ["build", projectOrSln, "--no-restore", "-v", "quiet", "-nologo"],
                workingDirectory: workingDir,
                isBlocking: true,
                timeoutMs: 60_000,
                ct).ConfigureAwait(false);

            gates.Add(buildGate);

            if (buildGate.Status == GateExecutionStatus.Fail
                && buildGate.ArtifactOutput is { Length: > 0 } buildOutput)
            {
                string projectDir = Path.GetDirectoryName(projectOrSln) ?? workingDir;

                try
                {
                    foreach (Match m in CompilerErrorRegex.Matches(buildOutput))
                    {
                        ct.ThrowIfCancellationRequested();

                        string rawFile = m.Groups["file"].Value.Trim();
                        if (rawFile.Length == 0)
                        {
                            continue;
                        }

                        string errFile;
                        try
                        {
                            errFile = Path.IsPathRooted(rawFile)
                                ? Path.GetFullPath(rawFile)
                                : Path.GetFullPath(Path.Combine(projectDir, rawFile));
                        }
                        catch (Exception pathEx) when (pathEx is ArgumentException
                                                        or NotSupportedException
                                                        or PathTooLongException)
                        {
                            AppLogger.Warning($"Skipping compiler error with unparseable path '{rawFile}'.", pathEx);
                            continue;
                        }

                        // CA1806 / IDE0059: return value of TryParse consumed.
                        // Contract: missing/non-numeric/<=0 → LineNumber = 1.
                        // InvariantCulture keeps parsing stable across locales.
                        int line = int.TryParse(
                                m.Groups["line"].Value,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out int parsedLine)
                            ? Math.Max(1, parsedLine)
                            : 1;

                        string code = m.Groups["code"].Value.Trim();
                        string msg = m.Groups["msg"].Value.Trim();

                        groundTruthIssues.Add(new IssueModel
                        {
                            RuleId = code,
                            IssueType = "Deterministic-Build",
                            Category = "Correctness & Type Safety",
                            Severity = IssueSeverity.Critical,
                            FilePath = errFile,
                            LineNumber = line,
                            Description = $"[GROUND TRUTH COMPILER ERROR] {msg}",
                            CodeSnippet = $"{code}: {msg}",
                            SuggestedFix = "Resolve compiler/type error before merging.",
                            IsFixable = code is "CS0246" or "CS0103" or "CS8632"
                        });
                    }
                }
                catch (RegexMatchTimeoutException ex)
                {
                    AppLogger.Warning(
                        "Compiler error regex timed out; some build errors may have been missed.",
                        ex);
                }
            }
        }
        else
        {
            gates.Add(new DeterministicGateResult
            {
                GateName = "Compiler & Type Safety (dotnet build)",
                ToolCommand = "dotnet build --no-restore",
                Status = GateExecutionStatus.Uncertain,
                ExitCode = -1,
                ArtifactOutput = projectOrSln is null
                    ? "UNCERTAIN: No .csproj or .sln located in target scope."
                    : "UNCERTAIN: Skipped full build gate in Fast mode.",
                IsGroundTruthBlocking = true
            });
        }

        // 2. Dynamic Behavior / Test Suite Gate (dotnet test)
        if (runFullBuildAndTests && projectOrSln is not null && HasTestProject(workingDir))
        {
            statusProgress?.Report("Gate 2/5: Running deterministic test suite (dotnet test)...");
            DeterministicGateResult testGate = await RunProcessGateAsync(
                gateName: "Dynamic Behavior & Test Suite (dotnet test)",
                fileName: "dotnet",
                arguments: ["test", projectOrSln, "--no-build", "-v", "minimal", "-nologo"],
                workingDirectory: workingDir,
                isBlocking: true,
                timeoutMs: 90_000,
                ct).ConfigureAwait(false);

            gates.Add(testGate);

            if (testGate.Status == GateExecutionStatus.Fail)
            {
                groundTruthIssues.Add(new IssueModel
                {
                    RuleId = "TEST-GATE-FAIL",
                    IssueType = "Deterministic-Test",
                    Category = "Testing & Verification",
                    Severity = IssueSeverity.High,
                    FilePath = projectOrSln,
                    LineNumber = 1,
                    Description = "[GROUND TRUTH TEST FAILURE] One or more automated tests failed during dotnet test.",
                    CodeSnippet = TruncateArtifact(testGate.ArtifactOutput, 240),
                    SuggestedFix = "Inspect failing test assertions and regressions before shipping.",
                    IsFixable = false
                });
            }
        }
        else
        {
            gates.Add(new DeterministicGateResult
            {
                GateName = "Dynamic Behavior & Test Suite (dotnet test)",
                ToolCommand = "dotnet test --no-build",
                Status = GateExecutionStatus.Uncertain,
                ExitCode = -1,
                ArtifactOutput = "UNCERTAIN: No test project detected or skipped in Fast mode.",
                IsGroundTruthBlocking = true
            });
        }

        // 3. Dependency Vulnerability Audit Gate (dotnet list package --vulnerable)
        if (projectOrSln is not null)
        {
            statusProgress?.Report("Gate 3/5: Auditing NuGet dependencies for known CVEs...");
            DeterministicGateResult depGate = await RunProcessGateAsync(
                gateName: "Dependency Audit (dotnet list package --vulnerable)",
                fileName: "dotnet",
                arguments: ["list", projectOrSln, "package", "--vulnerable"],
                workingDirectory: workingDir,
                isBlocking: true,
                timeoutMs: 30_000,
                ct).ConfigureAwait(false);

            bool hasVuln =
                depGate.ArtifactOutput.Contains("has the following vulnerable packages", StringComparison.OrdinalIgnoreCase) ||
                depGate.ArtifactOutput.Contains("Critical", StringComparison.OrdinalIgnoreCase) ||
                depGate.ArtifactOutput.Contains("High", StringComparison.OrdinalIgnoreCase);

            if (hasVuln)
            {
                depGate.Status = GateExecutionStatus.Fail;
                groundTruthIssues.Add(new IssueModel
                {
                    RuleId = "DEP-CVE-001",
                    IssueType = "Deterministic-Dependency",
                    Category = "Security",
                    Severity = IssueSeverity.Critical,
                    FilePath = projectOrSln,
                    LineNumber = 1,
                    Description = "[GROUND TRUTH DEPENDENCY CVE] Vulnerable NuGet package detected.",
                    CodeSnippet = TruncateArtifact(depGate.ArtifactOutput, 260),
                    SuggestedFix = "Upgrade vulnerable NuGet packages to patched versions.",
                    IsFixable = false
                });
            }

            gates.Add(depGate);
        }
        else
        {
            // FIX: missing skip path — previously gate 3 was silently omitted.
            gates.Add(new DeterministicGateResult
            {
                GateName = "Dependency Audit (dotnet list package --vulnerable)",
                ToolCommand = "dotnet list package --vulnerable",
                Status = GateExecutionStatus.Uncertain,
                ExitCode = -1,
                ArtifactOutput = "UNCERTAIN: No .csproj or .sln located in target scope.",
                IsGroundTruthBlocking = true
            });
        }

        // 4. External Secrets Scanner Gate (gitleaks if installed in PATH)
        statusProgress?.Report("Gate 4/5: Probing external secrets scanner (gitleaks)...");
        DeterministicGateResult gitleaksGate = await RunProcessGateAsync(
            gateName: "Secrets Scanner (gitleaks)",
            fileName: "gitleaks",
            arguments: ["detect", "--source", workingDir, "--no-git", "--exit-code", "1"],
            workingDirectory: workingDir,
            isBlocking: true,
            timeoutMs: 25_000,
            ct).ConfigureAwait(false);
        gates.Add(gitleaksGate);

        if (gitleaksGate.Status == GateExecutionStatus.Fail)
        {
            groundTruthIssues.Add(new IssueModel
            {
                RuleId = "GITLEAKS-GROUND-TRUTH",
                IssueType = "Deterministic-Secrets",
                Category = "Security",
                Severity = IssueSeverity.Critical,
                FilePath = targetPath,
                LineNumber = 1,
                Description = "[GROUND TRUTH SECRETS] Gitleaks detected committed secret material.",
                CodeSnippet = TruncateArtifact(gitleaksGate.ArtifactOutput, 240),
                SuggestedFix = "Revoke exposed credentials immediately and move secrets to environment variables or vault.",
                IsFixable = false
            });
        }

        // 5. External Taint / SAST Scanner Gate (semgrep if installed in PATH)
        statusProgress?.Report("Gate 5/5: Probing external taint/SAST analyzer (semgrep)...");
        DeterministicGateResult semgrepGate = await RunProcessGateAsync(
            gateName: "Taint & SAST Analyzer (semgrep)",
            fileName: "semgrep",
            arguments: ["scan", "--config", "auto", "--error", "--quiet", workingDir],
            workingDirectory: workingDir,
            isBlocking: true,
            timeoutMs: 35_000,
            ct).ConfigureAwait(false);
        gates.Add(semgrepGate);

        if (semgrepGate.Status == GateExecutionStatus.Fail)
        {
            groundTruthIssues.Add(new IssueModel
            {
                RuleId = "SEMGREP-GROUND-TRUTH",
                // FIX: was "Deterministic-SAIT" (typo — would be filtered out by IssueType filters).
                IssueType = "Deterministic-SAST",
                Category = "Security",
                Severity = IssueSeverity.Critical,
                FilePath = targetPath,
                LineNumber = 1,
                Description = "[GROUND TRUTH SAST] Semgrep reported confirmed security/taint findings.",
                CodeSnippet = TruncateArtifact(semgrepGate.ArtifactOutput, 240),
                SuggestedFix = "Remediate reported taint sink/source path.",
                IsFixable = false
            });
        }

        return (gates, groundTruthIssues);
    }

    private static bool IsToolOnPath(string toolName) =>
        ToolAvailabilityCache.GetOrAdd(toolName, static name =>
        {
            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathEnv))
                return false;

            string[] extensions = OperatingSystem.IsWindows()
                ? [".exe", ".cmd", ".bat", ""]
                : [""];

            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmedDir = dir.Trim().Trim('"');
                if (string.IsNullOrEmpty(trimmedDir))
                    continue;

                foreach (string ext in extensions)
                {
                    try
                    {
                        if (File.Exists(Path.Combine(trimmedDir, name + ext)))
                            return true;
                    }
                    catch (Exception)
                    {
                        // Ignore malformed PATH segments.
                    }
                }
            }
            return false;
        });

    private static async Task<DeterministicGateResult> RunProcessGateAsync(
        string gateName,
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        bool isBlocking,
        int timeoutMs,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMs);
        ArgumentNullException.ThrowIfNull(arguments);

        // Arguments are passed through ArgumentList so a path containing a quote, a space or a
        // switch-like fragment is never re-parsed as part of the command line.
        string toolCommand = FormatToolCommand(fileName, arguments);

        if (!IsToolOnPath(fileName))
        {
            return new DeterministicGateResult
            {
                GateName = gateName,
                ToolCommand = toolCommand,
                Status = GateExecutionStatus.Uncertain,
                ArtifactOutput = $"UNCERTAIN: Tool '{fileName}' not found on system PATH.",
                Duration = TimeSpan.Zero,
                IsGroundTruthBlocking = isBlocking
            };
        }

        var sw = Stopwatch.StartNew();
        try
        {
            ProcessStartInfo startInfo = new()
            {
                FileName = fileName,
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (string argument in arguments)
                startInfo.ArgumentList.Add(argument);

            using Process proc = new()
            {
                StartInfo = startInfo
            };

            if (!proc.Start())
            {
                return new DeterministicGateResult
                {
                    GateName = gateName,
                    ToolCommand = toolCommand,
                    Status = GateExecutionStatus.Uncertain,
                    ArtifactOutput = $"UNCERTAIN: Could not start '{fileName}'.",
                    Duration = sw.Elapsed,
                    IsGroundTruthBlocking = isBlocking
                };
            }

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            Task<string> stdOutTask = ReadBoundedOutputAsync(proc.StandardOutput, timeoutCts.Token);
            Task<string> stdErrTask = ReadBoundedOutputAsync(proc.StandardError, timeoutCts.Token);

            try
            {
                await Task.WhenAll(
                    proc.WaitForExitAsync(timeoutCts.Token),
                    stdOutTask,
                    stdErrTask).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch (Exception killEx) when (killEx is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
                {
                    AppLogger.Warning($"Failed to terminate cancelled gate '{fileName}'.", killEx);
                }

                try
                {
                    await Task.WhenAll(stdOutTask, stdErrTask)
                        .WaitAsync(TimeSpan.FromMilliseconds(500), CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception) when (ct.IsCancellationRequested || timeoutCts.IsCancellationRequested)
                {
                    // Observe pipe-drain completion after terminating the process.
                }

                if (ct.IsCancellationRequested)
                    throw;

                AppLogger.Warning($"Deterministic gate '{gateName}' timed out after {timeoutMs}ms.");
                return new DeterministicGateResult
                {
                    GateName = gateName,
                    ToolCommand = toolCommand,
                    Status = GateExecutionStatus.Uncertain,
                    ArtifactOutput = $"UNCERTAIN: Tool timed out after {timeoutMs}ms.",
                    Duration = sw.Elapsed,
                    IsGroundTruthBlocking = isBlocking
                };
            }

            string combined = $"{await stdOutTask.ConfigureAwait(false)}\n{await stdErrTask.ConfigureAwait(false)}".Trim();
            sw.Stop();

            return new DeterministicGateResult
            {
                GateName = gateName,
                ToolCommand = toolCommand,
                Status = proc.ExitCode == 0 ? GateExecutionStatus.Pass : GateExecutionStatus.Fail,
                ExitCode = proc.ExitCode,
                ArtifactOutput = string.IsNullOrWhiteSpace(combined) ? $"Exit code {proc.ExitCode}" : combined,
                Duration = sw.Elapsed,
                IsGroundTruthBlocking = isBlocking
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            AppLogger.Warning(
                $"Deterministic gate '{gateName}' failed to execute ({ex.Message}); recorded as UNCERTAIN.",
                ex);
            return new DeterministicGateResult
            {
                GateName = gateName,
                ToolCommand = toolCommand,
                Status = GateExecutionStatus.Uncertain,
                ArtifactOutput = $"UNCERTAIN: Tool '{fileName}' execution error ({ex.Message}).",
                Duration = sw.Elapsed,
                IsGroundTruthBlocking = isBlocking
            };
        }
    }

    /// <summary>
    ///     Renders the command for display and for the session report. Quoting here is cosmetic: the
    ///     process is launched through <see cref="ProcessStartInfo.ArgumentList"/>, which applies the
    ///     platform escaping rules to every argument.
    /// </summary>
    private static string FormatToolCommand(string fileName, IReadOnlyList<string> arguments)
    {
        if (arguments.Count == 0)
            return fileName;

        StringBuilder command = new(fileName, fileName.Length + (arguments.Count * 12));
        foreach (string argument in arguments)
        {
            command.Append(' ');
            if (argument.Contains(' '))
                command.Append('"').Append(argument).Append('"');
            else
                command.Append(argument);
        }

        return command.ToString();
    }

    private static string? FindNearestProjectOrSolution(string startDir)
    {
        DirectoryInfo dir;
        try
        {
            dir = new DirectoryInfo(startDir);
            if (!dir.Exists)
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            AppLogger.Warning($"Could not open '{startDir}' while searching for a project or solution.", ex);
            return null;
        }

        DirectoryInfo? cursor = dir;
        while (cursor is not null)
        {
            try
            {
                FileInfo? sln = cursor.GetFiles("*.sln").FirstOrDefault();
                if (sln is not null) return sln.FullName;

                FileInfo? csproj = cursor.GetFiles("*.csproj").FirstOrDefault();
                if (csproj is not null) return csproj.FullName;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException
                                        or DirectoryNotFoundException
                                        or IOException)
            {
                AppLogger.Warning(
                    $"Could not enumerate '{cursor.FullName}' while searching for a project or solution.",
                    ex);
            }

            cursor = cursor.Parent;
        }
        return null;
    }

    private static bool HasTestProject(string rootDir)
    {
        try
        {
            // FIX: was p.Contains("Test") — matched "Latest", "Contest", "Manifest", etc.
            // Now requires the file stem to end with "Test" / "Tests" or contain ".Test" / ".Tests".
            return Directory.EnumerateFiles(rootDir, "*.csproj", SearchOption.AllDirectories)
                .Any(p =>
                {
                    string stem = Path.GetFileNameWithoutExtension(p);
                    return stem.EndsWith("Test", StringComparison.OrdinalIgnoreCase)
                        || stem.EndsWith("Tests", StringComparison.OrdinalIgnoreCase)
                        || stem.Contains(".Test", StringComparison.OrdinalIgnoreCase)
                        || stem.Contains(".Tests", StringComparison.OrdinalIgnoreCase);
                });
        }
        catch (Exception ex)
        {
            AppLogger.Warning($"Could not enumerate test projects in '{rootDir}'.", ex);
            return false;
        }
    }

    private static async Task<string> ReadBoundedOutputAsync(StreamReader reader, CancellationToken ct)
    {
        char[] buffer = ArrayPool<char>.Shared.Rent(8192);
        StringBuilder output = new(MaxCapturedOutputChars);
        bool truncated = false;

        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
            {
                int remaining = MaxCapturedOutputChars - output.Length;
                if (remaining > 0)
                    output.Append(buffer, 0, Math.Min(read, remaining));
                if (read > remaining)
                    truncated = true;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }

        if (truncated)
            output.AppendLine().Append("[Process output truncated after 1 MiB per stream]");

        return output.ToString();
    }

    private static string TruncateArtifact(string? text, int maxLen)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }
        return text.Length <= maxLen ? text : text[..maxLen] + "...";
    }
}