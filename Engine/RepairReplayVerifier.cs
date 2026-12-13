using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BlackStarHydra360.Engine;

/// <summary><!-- scaffold -->Scaffold documentation for record RepairReplayResult.</summary>
public sealed record RepairReplayResult(bool Passed, int ReplayedEditCount, int ReplayedFileCount, string Summary);

/// <summary><!-- scaffold -->Scaffold documentation for class RepairReplayVerifier.</summary>
public static class RepairReplayVerifier
{
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    /// <summary><!-- scaffold -->Scaffold documentation for method ReplayAsync.</summary>
    /// <param name="journalPath"><!-- scaffold -->Scaffold documentation for string parameter journalPath.</param>
    /// <param name="snapshotRoot"><!-- scaffold -->Scaffold documentation for string parameter snapshotRoot.</param>
    /// <param name="outputRoot"><!-- scaffold -->Scaffold documentation for string parameter outputRoot.</param>
    /// <param name="cancellationToken"><!-- scaffold -->Scaffold documentation for CancellationToken parameter cancellationToken.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;RepairReplayResult&gt; result.</returns>
    public static async Task<RepairReplayResult> ReplayAsync(
        string journalPath,
        string snapshotRoot,
        string outputRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(journalPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputRoot);

        string fullJournalPath = Path.GetFullPath(journalPath);
        string fullSnapshotRoot = Path.GetFullPath(snapshotRoot);
        string fullOutputRoot = Path.GetFullPath(outputRoot);
        if (!File.Exists(fullJournalPath))
            throw new FileNotFoundException("Repair action journal was not found.", fullJournalPath);
        if (!Directory.Exists(fullSnapshotRoot))
            throw new DirectoryNotFoundException($"Replay snapshot directory was not found: '{fullSnapshotRoot}'.");
        if (PathComparer.Equals(fullSnapshotRoot, fullOutputRoot))
            throw new InvalidOperationException("Replay output must not overwrite the supplied snapshot directory.");

        List<RepairActionLog> actions = [];
        foreach (string line in await File.ReadAllLinesAsync(fullJournalPath, cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line))
                continue;

            RepairActionLog? action = JsonSerializer.Deserialize<RepairActionLog>(line);
            if (action is null)
                throw new InvalidDataException($"The action journal contains an empty record: '{fullJournalPath}'.");
            actions.Add(action);
        }

        if (actions.Count == 0)
            throw new InvalidDataException($"The action journal contains no edit records: '{fullJournalPath}'.");

        actions.Sort(static (left, right) => left.Sequence.CompareTo(right.Sequence));
        if (actions.Any(static action => action.Sequence <= 0) ||
            actions.Select(static action => action.Sequence).Distinct().Count() != actions.Count)
        {
            throw new InvalidDataException("Action journal sequence numbers must be positive and unique.");
        }

        Directory.CreateDirectory(fullOutputRoot);
        int replayedEdits = 0;
        int replayedFiles = 0;

        foreach (IGrouping<string, RepairActionLog> fileActions in actions.GroupBy(
                     static action => action.SourceFile,
                     PathComparer))
        {
            cancellationToken.ThrowIfCancellationRequested();
            RepairActionLog firstAction = fileActions.First();
            if (string.IsNullOrWhiteSpace(firstAction.AuditRootPath) ||
                string.IsNullOrWhiteSpace(firstAction.SourceFile))
            {
                throw new InvalidDataException($"Action {firstAction.Sequence} does not identify its source root and file.");
            }

            string sourceRoot = Path.GetFullPath(firstAction.AuditRootPath);
            string sourceFile = Path.GetFullPath(firstAction.SourceFile);
            foreach (RepairActionLog action in fileActions)
            {
                if (!PathComparer.Equals(Path.GetFullPath(action.AuditRootPath), sourceRoot))
                    throw new InvalidDataException($"Action {action.Sequence} changes audit roots within one file journal.");
            }

            string relativePath = Path.GetRelativePath(sourceRoot, sourceFile);
            if (Path.IsPathRooted(relativePath) ||
                relativePath.Equals("..", StringComparison.Ordinal) ||
                relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Journal source '{sourceFile}' is outside its recorded audit root.");
            }

            string snapshotFile = ResolveContainedPath(fullSnapshotRoot, relativePath);
            if (!File.Exists(snapshotFile))
                throw new FileNotFoundException($"Replay snapshot is missing '{relativePath}'.", snapshotFile);

            string baseline = await File.ReadAllTextAsync(snapshotFile, cancellationToken).ConfigureAwait(false);
            string current = baseline;
            bool fileWasRolledBack = false;
            foreach (RepairActionLog action in fileActions.OrderBy(static action => action.Sequence))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.Equals(HashContent(current), action.BeforeContentSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Replay hash mismatch before action {action.Sequence} for '{relativePath}'.");
                }

                if (action.EditSpans.Count != 1)
                    throw new InvalidDataException($"Action {action.Sequence} must contain exactly one replayable edit span.");

                RepairEditSpan span = action.EditSpans[0];
                if (span.OldStart < 0 ||
                    span.OldLength < 0 ||
                    span.OldStart > current.Length - span.OldLength ||
                    span.NewStart != span.OldStart ||
                    span.NewLength != span.InsertedText.Length)
                {
                    throw new InvalidDataException($"Action {action.Sequence} contains an invalid edit span.");
                }

                current = current.Remove(span.OldStart, span.OldLength).Insert(span.OldStart, span.InsertedText);
                if (!string.Equals(HashContent(current), action.AfterContentSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Replay hash mismatch after action {action.Sequence} for '{relativePath}'.");

                fileWasRolledBack |= action.WasRolledBack;
                replayedEdits++;
            }

            string outputFile = ResolveContainedPath(fullOutputRoot, relativePath);
            if (File.Exists(outputFile))
                throw new IOException($"Replay output already exists and will not be overwritten: '{outputFile}'.");

            string? outputDirectory = Path.GetDirectoryName(outputFile);
            if (!string.IsNullOrEmpty(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            string replayedContent = fileWasRolledBack ? baseline : current;
            await File.WriteAllTextAsync(
                outputFile,
                replayedContent,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken).ConfigureAwait(false);
            replayedFiles++;
        }

        string summary = $"Replay verified {replayedEdits} edit(s) across {replayedFiles} file(s); output: {fullOutputRoot}";
        return new RepairReplayResult(true, replayedEdits, replayedFiles, summary);
    }

    private static string ResolveContainedPath(string root, string relativePath)
    {
        string fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        string rootPrefix = Path.EndsInDirectorySeparator(root)
            ? root
            : root + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPrefix, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Replay path escapes its output root: '{relativePath}'.");
        }

        return fullPath;
    }

    private static string HashContent(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
