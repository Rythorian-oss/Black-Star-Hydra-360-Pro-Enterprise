using BlackStarHydra360.Auditors;
using BlackStarHydra360.Backup;
using BlackStarHydra360.Cache;
using BlackStarHydra360.Diagnostics;
using BlackStarHydra360.Engine;
using BlackStarHydra360.Mode;
using BlackStarHydra360.Results;
using BlackStarHydra360.Theme;
using System.Globalization;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace BlackStarHydra360;

/// <summary><!-- scaffold -->Scaffold documentation for class Program.</summary>
internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (HasCliFlags(args))
        {
            try
            {
                return RunHeadlessCliAsync(args).GetAwaiter().GetResult();
            }
            finally
            {
                DarkTheme.ReleaseSharedResources();
            }
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        Application.ThreadException += OnApplicationThreadException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        AppLogger.Info("★ Black Star Hydra 360 Pro Audit starting up ★");

        try
        {
            using MainForm mainForm = new();
            Application.Run(mainForm);
            return 0;
        }
        catch (Exception ex)
        {
            AppLogger.Critical("Fatal error during application run", ex);
            MessageBox.Show(
                $"Critical error: {ex.Message}",
                "Black Star Hydra 360",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return 2;
        }
        finally
        {
            Application.ThreadException -= OnApplicationThreadException;
            AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
            DarkTheme.ReleaseSharedResources();
        }
    }

    private static bool HasCliFlags(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static void OnApplicationThreadException(object sender, ThreadExceptionEventArgs e)
    {
        AppLogger.Critical("Unhandled UI thread exception", e.Exception);
        MessageBox.Show(
            $"An unexpected error occurred:\n\n{e.Exception.Message}\n\nSee log for details.",
            "Black Star Hydra 360 — Error",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Exception? ex = e.ExceptionObject as Exception;
        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"Unhandled domain exception (terminating={e.IsTerminating})");
        AppLogger.Critical(message, ex);
    }

    private static async Task<int> RunHeadlessCliAsync(string[] args)
    {
        using CancellationTokenSource cliCts = new();
        void OnCancelKeyPress(object? _, ConsoleCancelEventArgs cancelArgs)
        {
            cancelArgs.Cancel = true;
            try { cliCts.Cancel(); }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Debug("CLI cancellation arrived after shutdown.", ex);
            }
            Console.Error.WriteLine("[Hydra CLI] Cancellation requested — terminating active operations...");
        }

        Console.CancelKeyPress += OnCancelKeyPress;
        try
        {
            if (HasFlag(args, "--invariants"))
            {
                IReadOnlyList<InvariantResult> invariants = CorrectnessInvariantChecks.RunAll();
                foreach (InvariantResult invariant in invariants)
                    Console.WriteLine(invariant);

                Console.WriteLine(CorrectnessInvariantChecks.Summarize(invariants));
                return invariants.All(static invariant => invariant.Passed) ? 0 : 1;
            }

            string? replayJournal = GetArgValue(args, "--replay");
            if (!string.IsNullOrWhiteSpace(replayJournal))
            {
                string? snapshotRoot = GetArgValue(args, "--snapshot");
                string? replayOutput = GetArgValue(args, "--replay-output");
                if (string.IsNullOrWhiteSpace(snapshotRoot) || string.IsNullOrWhiteSpace(replayOutput))
                {
                    Console.Error.WriteLine("[Hydra CLI] --replay requires both --snapshot <baseline-directory> and --replay-output <new-directory>.");
                    return 2;
                }

                try
                {
                    RepairReplayResult replayResult = await RepairReplayVerifier.ReplayAsync(
                        replayJournal,
                        snapshotRoot,
                        replayOutput,
                        cliCts.Token).ConfigureAwait(false);
                    Console.WriteLine($"[Hydra CLI] {replayResult.Summary}");
                    return replayResult.Passed ? 0 : 1;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
                {
                    Console.Error.WriteLine($"[Hydra CLI] Replay failed: {ex.Message}");
                    return 2;
                }
            }

            string? auditTarget = GetArgValue(args, "--audit");
            string? sarifOut = GetArgValue(args, "--sarif");
            string? harmonizeTarget = GetArgValue(args, "--harmonize");
            bool runFix = HasFlag(args, "--fix");

            if (!string.IsNullOrWhiteSpace(harmonizeTarget))
            {
                string cleanHarmonizeDir = PathHelper.ResolveDirectory(harmonizeTarget);
                if (!Directory.Exists(cleanHarmonizeDir))
                {
                    Console.Error.WriteLine($"[Hydra CLI] Harmonize directory not found: {cleanHarmonizeDir}");
                    return 2;
                }

                string report = ProjectHarmonizer.HarmonizeDirectory(cleanHarmonizeDir, whatIf: false);
                Console.WriteLine(report);
            }

            if (string.IsNullOrWhiteSpace(auditTarget))
            {
                if (string.IsNullOrWhiteSpace(harmonizeTarget))
                {
                    Console.WriteLine("Black Star Hydra 360 CLI Usage:");
                    Console.WriteLine("  BlackStarHydra360.exe --audit <path> [--fix] [--sarif <output.sarif.json>] [--harmonize <dir>]");
                    Console.WriteLine("  BlackStarHydra360.exe --invariants");
                    Console.WriteLine("  BlackStarHydra360.exe --replay <actions.jsonl> --snapshot <baseline-dir> --replay-output <new-dir>");
                    return 1;
                }
                return 0;
            }

            string cleanTarget = PathHelper.SanitizePath(auditTarget);
            if (cleanTarget.Length == 0 || !Path.Exists(cleanTarget))
            {
                Console.Error.WriteLine($"[Hydra CLI] Audit target does not exist: {cleanTarget}");
                return 2;
            }

            using AuditCacheManager cache = new();
            using AuditEngine auditEngine = new(cache);

            Console.WriteLine($"[Hydra CLI] Auditing: {cleanTarget}");
            AuditResult result = await auditEngine
                .RunAuditAsync(cleanTarget, AuditMode.Full, progress: null, cliCts.Token)
                .ConfigureAwait(false);
            using BackupManager sweepBackups = new();
            await using UsingPlacementSweepEngine usingSweep = new(
                sharedBackupManager: sweepBackups,
                sharedCache: cache);
            UsingSweepReport sweepReport = await usingSweep.SweepAsync(
                cleanTarget,
                new UsingSweepOptions { RespectEditorConfig = true },
                ct: cliCts.Token).ConfigureAwait(false);
            if (sweepReport.ModifiedFileCount > 0)
            {
                Console.WriteLine(
                    $"[Hydra CLI] Corrected using placement in {sweepReport.ModifiedFileCount} audited C# file(s).");
                Console.WriteLine($"[Hydra CLI] Sweep backups: {sweepBackups.BackupRoot}");
                result = await auditEngine
                    .RunAuditAsync(cleanTarget, AuditMode.Full, progress: null, cliCts.Token)
                    .ConfigureAwait(false);
            }
            if (sweepReport.FailedFileCount > 0)
                Console.Error.WriteLine($"[Hydra CLI] Using-placement sweep failed for {sweepReport.FailedFileCount} file(s).");

            Console.WriteLine($"[Hydra CLI] {result.Summary}");

            if (!string.IsNullOrWhiteSpace(sarifOut))
            {
                string cleanSarifPath = PathHelper.SanitizePath(sarifOut);
                string sarifJson = ReportGenerator.GenerateSarifReport(result);
                await ReportGenerator
                    .SaveReportAsync(cleanSarifPath, sarifJson, cliCts.Token)
                    .ConfigureAwait(false);
                Console.WriteLine($"[Hydra CLI] SARIF 2.1.0 report written to: {cleanSarifPath}");
            }

            if (runFix && result.FixableCount > 0)
            {
                using RepairEngine repairEngine = new(cache, auditEngine);
                List<string> modifiedFiles = await repairEngine
                    .FixAllAsync(
                        result,
                        progress: null,
                        outputDirectory: null,
                        runBuildVerification: true,
                        cliCts.Token)
                    .ConfigureAwait(false);

                RepairSessionOutcome? repairOutcome = repairEngine.LastSessionOutcome;
                string actualFileRate = repairOutcome?.ActualFileCorrectionRatePercent is double rate
                    ? string.Create(CultureInfo.InvariantCulture, $"{rate:F1}%")
                    : "N/A";
                string targetStatus = repairOutcome?.Meets90PercentFileCorrectionTarget switch
                {
                    true => "MET",
                    false => "NOT MET",
                    null => "N/A"
                };

                string fixSummary = string.Create(
                    CultureInfo.InvariantCulture,
                    $"[Hydra CLI] Modified {modifiedFiles.Count} file(s). Actual file correction rate: {actualFileRate}. 90% target: {targetStatus}. {repairEngine.LastBuildVerificationSummary}");
                Console.WriteLine(fixSummary);
            }

            return result.CriticalCount > 0 ? 1 : 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("[Hydra CLI] Operation cancelled.");
            return 130;
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKeyPress;
        }
    }

    private static bool HasFlag(string[] args, string flag)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg.Equals(flag, StringComparison.OrdinalIgnoreCase))
            {
                return i + 1 < args.Length ? args[i + 1] : null;
            }

            if (arg.StartsWith(flag, StringComparison.OrdinalIgnoreCase) &&
                arg.Length > flag.Length &&
                arg[flag.Length] == '=')
            {
                return arg[(flag.Length + 1)..];
            }
        }
        return null;
    }
}