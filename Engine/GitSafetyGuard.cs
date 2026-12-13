using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BlackStarHydra360.Engine;

/// <summary>
/// Git-aware safety helper for detecting uncommitted working trees,
/// creating pre-repair stashes, and streaming unified git diffs atomically.
/// </summary>
/// <remarks>
/// <para><b>Process & Lock Hygiene:</b> Uses <see cref="ProcessStartInfo.ArgumentList"/>,
/// enforces a bounded execution timeout, and kills the child process tree on cancellation or timeout
/// so orphaned <c>git</c> processes never leave behind stale <c>.git/index.lock</c> files.</para>
/// <para><b>LOH & File I/O Hygiene:</b> <see cref="ExportGitDiffAsync"/> streams <c>git diff</c>
/// directly from stdout to a same-volume temp file and commits atomically via <see cref="File.Move(string, string, bool)"/>
/// without buffering multi-megabyte diffs onto the Large Object Heap.</para>
/// </remarks>
public static class GitSafetyGuard
{
    /// <summary><!-- scaffold -->Scaffold documentation for field DefaultGitTimeout.</summary>
    private static readonly TimeSpan DefaultGitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DiffExportTimeout = TimeSpan.FromMinutes(2);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary><!-- scaffold -->Scaffold documentation for method InspectRepositoryAsync.</summary>
    /// <param name="targetPath"><!-- scaffold -->Scaffold documentation for string parameter targetPath.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;(bool IsGitRepo, string BranchName, bool HasUncommittedChanges, string StatusSummary)&gt; result.</returns>
    public static async Task<(bool IsGitRepo, string BranchName, bool HasUncommittedChanges, string StatusSummary)> InspectRepositoryAsync(
        string targetPath,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        string? repoRoot = FindGitRoot(targetPath);
        if (repoRoot is null)
            return (false, string.Empty, false, "Not a Git repository.");

        var (branchExit, branchRaw) = await RunGitCommandAsync(
            repoRoot,
            ["rev-parse", "--abbrev-ref", "HEAD"],
            DefaultGitTimeout,
            ct).ConfigureAwait(false);

        string branch = branchExit is 0 && !string.IsNullOrWhiteSpace(branchRaw)
            ? branchRaw.Trim()
            : "HEAD (unborn)";

        var (statusExit, status) = await RunGitCommandAsync(
            repoRoot,
            ["status", "--porcelain"],
            DefaultGitTimeout,
            ct).ConfigureAwait(false);

        if (statusExit is not 0)
            return (true, branch, false, $"Branch '{branch}' status unavailable (git exit code {statusExit}).");

        int changedCount = CountNonEmptyLines(status);
        bool dirty = changedCount > 0;

        string summary = dirty
            ? string.Create(CultureInfo.InvariantCulture, $"Branch '{branch}' has {changedCount} uncommitted file(s).")
            : $"Branch '{branch}' working tree is clean.";

        return (true, branch, dirty, summary);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method CreatePreRepairStashAsync.</summary>
    /// <param name="targetPath"><!-- scaffold -->Scaffold documentation for string parameter targetPath.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;bool&gt; result.</returns>
    public static async Task<bool> CreatePreRepairStashAsync(string targetPath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        string? repoRoot = FindGitRoot(targetPath);
        if (repoRoot is null)
            return false;

        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"hydra-pre-repair-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}");

        var (exitCode, _) = await RunGitCommandAsync(
            repoRoot,
            ["stash", "push", "-u", "-m", message],
            DefaultGitTimeout,
            ct).ConfigureAwait(false);

        return exitCode is 0;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ExportGitDiffAsync.</summary>
    /// <param name="targetPath"><!-- scaffold -->Scaffold documentation for string parameter targetPath.</param>
    /// <param name="outputDiffFilePath"><!-- scaffold -->Scaffold documentation for string parameter outputDiffFilePath.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;string?&gt; result.</returns>
    public static async Task<string?> ExportGitDiffAsync(
        string targetPath,
        string outputDiffFilePath,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDiffFilePath);

        string? repoRoot = FindGitRoot(targetPath);
        if (repoRoot is null)
            return null;

        string cleanOutputPath = Path.GetFullPath(PathHelper.SanitizePath(outputDiffFilePath));
        string? outputDir = Path.GetDirectoryName(cleanOutputPath);
        if (!string.IsNullOrEmpty(outputDir))
            Directory.CreateDirectory(outputDir);

        string tempPath = string.Create(
            CultureInfo.InvariantCulture,
            $"{cleanOutputPath}.{Guid.NewGuid():N}.tmp");

        ProcessStartInfo psi = CreateGitStartInfo(repoRoot, ["diff", "--no-color"]);

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DiffExportTimeout);
        CancellationToken effectiveCt = timeoutCts.Token;

        try
        {
            using Process? proc = Process.Start(psi);
            if (proc is null)
                return null;

            long bytesWritten = 0;
            try
            {
                Task<string> stderrTask = proc.StandardError.ReadToEndAsync(effectiveCt);

                await using (FileStream outStream = new(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 16384,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await proc.StandardOutput.BaseStream
                        .CopyToAsync(outStream, bufferSize: 16384, effectiveCt)
                        .ConfigureAwait(false);
                    await outStream.FlushAsync(effectiveCt).ConfigureAwait(false);
                    bytesWritten = outStream.Length;
                }

                await proc.WaitForExitAsync(effectiveCt).ConfigureAwait(false);
                _ = await stderrTask.ConfigureAwait(false);
            }
            catch
            {
                TryTerminateProcessTree(proc);
                throw;
            }

            if (proc.ExitCode is not 0 || bytesWritten is 0)
            {
                TryDeleteFile(tempPath);
                return null;
            }

            File.Move(tempPath, cleanOutputPath, overwrite: true);
            return cleanOutputPath;
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempPath);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            TryDeleteFile(tempPath);
            return null;
        }
    }

    private static string? FindGitRoot(string rawPath)
    {
        string clean = PathHelper.SanitizePath(rawPath);
        string? dir = File.Exists(clean) ? Path.GetDirectoryName(clean) : clean;

        while (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            // Path.Exists handles both standard .git directories and worktree/submodule .git files.
            if (Path.Exists(Path.Combine(dir, ".git")))
                return dir;

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    private static ProcessStartInfo CreateGitStartInfo(string workingDir, ReadOnlySpan<string> args)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "git",
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        // Prevent interactive credential/editor prompts from hanging headless processes.
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        return psi;
    }

    private static async Task<(int ExitCode, string Output)> RunGitCommandAsync(
        string workingDir,
        string[] args,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        CancellationToken effectiveCt = timeoutCts.Token;

        try
        {
            ProcessStartInfo psi = CreateGitStartInfo(workingDir, args);
            using Process? proc = Process.Start(psi);
            if (proc is null)
                return (-1, string.Empty);

            try
            {
                Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(effectiveCt);
                Task<string> stderrTask = proc.StandardError.ReadToEndAsync(effectiveCt);

                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                await proc.WaitForExitAsync(effectiveCt).ConfigureAwait(false);

                return (proc.ExitCode, await stdoutTask.ConfigureAwait(false));
            }
            catch
            {
                TryTerminateProcessTree(proc);
                throw;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timed out internally rather than caller cancellation.
            return (-1, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        {
            return (-1, string.Empty);
        }
    }

    private static int CountNonEmptyLines(ReadOnlySpan<char> text)
    {
        int count = 0;
        bool hasContentOnLine = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\n' or '\r')
            {
                if (hasContentOnLine)
                {
                    count++;
                    hasContentOnLine = false;
                }
            }
            else if (!char.IsWhiteSpace(c))
            {
                hasContentOnLine = true;
            }
        }

        if (hasContentOnLine)
            count++;

        return count;
    }

    private static void TryTerminateProcessTree(Process proc)
    {
        try
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or Win32Exception)
        {
            // Process already exited or cannot be signaled.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of temp artifacts.
        }
    }
}