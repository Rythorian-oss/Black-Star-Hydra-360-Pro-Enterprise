using BlackStarHydra360.Auditors;
using BlackStarHydra360.Backup;
using BlackStarHydra360.Cache;
using BlackStarHydra360.Engine;
using BlackStarHydra360.Mode;
using BlackStarHydra360.Model;
using BlackStarHydra360.Results;
using BlackStarHydra360.Theme;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace BlackStarHydra360;

/// <summary>
/// Main application form logic, runtime theming, and event handlers.
/// UI layout lives in MainForm.Designer.cs so the Visual Studio WinForms Designer works cleanly.
/// </summary>
public sealed partial class MainForm : Form
{
    private const int MaxConsoleLines = 1_500;
    private const int MaxPendingLogQueue = 4_096;
    private const int ConsoleFlushIntervalMs = 100;
    private const int MaxLogBatchPerTick = 512;
    private const uint WmSetRedraw = 0x000B;

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    private readonly AuditCacheManager _sharedCache = new();
    private readonly Font _tabFont = new("Segoe UI Semibold", 9f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly SolidBrush _tabStripBgBrush = new(DarkTheme.BackgroundPrimary);
    private readonly SolidBrush _tabSelectedBgBrush = new(DarkTheme.BackgroundElevated);
    private readonly SolidBrush _tabUnselectedBgBrush = new(DarkTheme.BackgroundSecondary);

    private readonly ConcurrentQueue<LogEntry> _pendingLogs = new();
    private readonly System.Windows.Forms.Timer _consoleFlushTimer = new() { Interval = ConsoleFlushIntervalMs };
    private int _pendingLogCount;
    private int _flushSignalPending;

    private AuditEngine? _auditEngine;
    private RepairEngine? _repairEngine;
    private CleanArchitectureRefactor? _refactorEngine;
    private AuditResult? _lastResult;
    private CancellationTokenSource? _cts;
    private int _operationInProgress;
    private int _resourcesDisposed;
    private int _startupRuleSyncStarted;

    /// <summary><!-- scaffold -->Scaffold documentation for constructor MainForm.</summary>
    public MainForm()
    {
        InitializeComponent();
        ApplyRuntimeThemeAndData();
        SetupEvents();
        UpdateActionButtonsFromPaths();
        SubscribeToLogger();
    }

    private void ApplyRuntimeThemeAndData()
    {
        DarkTheme.ApplyToForm(this);

        _header.GlowColor = DarkTheme.GlowBlue;
        _header.BackColor = DarkTheme.BackgroundSecondary;
        _lblTitle.Font = DarkTheme.Header;
        _lblTitle.ForeColor = DarkTheme.AccentBlue;
        _lblSub.ForeColor = DarkTheme.TextSecondary;

        _auditTab.BackColor = DarkTheme.BackgroundPrimary;
        _repairTab.BackColor = DarkTheme.BackgroundPrimary;
        _refactorTab.BackColor = DarkTheme.BackgroundPrimary;
        _consoleTab.BackColor = DarkTheme.BackgroundPrimary;

        DarkTheme.ApplyToLabel(_lblAuditPath);
        DarkTheme.ApplyToTextBox(_txtAuditPath);
        DarkTheme.ApplyToButton(_btnBrowseAudit);
        DarkTheme.ApplyToButton(_btnBrowseAuditFile);
        DarkTheme.ApplyToLabel(_lblMode);
        DarkTheme.ApplyToComboBox(_cmbMode);
        DarkTheme.ApplyToPrimaryButton(_btnScan);
        DarkTheme.ApplyToButton(_btnCancel);
        DarkTheme.ApplyToButton(_btnSyncRules);
        DarkTheme.ApplyToButton(_btnExportReport);
        DarkTheme.ApplyToButton(_btnFileSeverityGraph);
        DarkTheme.ApplyToComboBox(_cmbReportFormat);
        foreach (Label metricValue in new[]
                 {
                     _lblMetricFindingsValue,
                     _lblMetricRiskValue,
                     _lblMetricFilesValue,
                     _lblMetricCacheValue
                 })
        {
            metricValue.Font = DarkTheme.Header;
            metricValue.ForeColor = DarkTheme.TextPrimary;
        }

        foreach (Label metricCaption in new[]
                 {
                     _lblMetricFindingsCaption,
                     _lblMetricRiskCaption,
                     _lblMetricFilesCaption,
                     _lblMetricCacheCaption
                 })
        {
            DarkTheme.ApplyToLabel(metricCaption);
            metricCaption.ForeColor = DarkTheme.TextDim;
        }

        _metricFindingsCard.BackColor = DarkTheme.BackgroundSecondary;
        _metricRiskCard.BackColor = DarkTheme.BackgroundSecondary;
        _metricFilesCard.BackColor = DarkTheme.BackgroundSecondary;
        _metricCacheCard.BackColor = DarkTheme.BackgroundSecondary;

        _lblRepairInfo.ForeColor = DarkTheme.TextSecondary;
        DarkTheme.ApplyToLabel(_lblRepairOutput);
        DarkTheme.ApplyToTextBox(_txtRepairOutput);
        DarkTheme.ApplyToButton(_btnBrowseRepairOutput);
        DarkTheme.ApplyToButton(_btnClearRepairOutput);
        DarkTheme.ApplyToPrimaryButton(_btnFixAll);
        DarkTheme.ApplyToButton(_btnFixSelected);
        DarkTheme.ApplyToButton(_btnRollback);
        DarkTheme.ApplyToButton(_btnExportGitDiff);

        DarkTheme.ApplyToLabel(_lblRefactorPath);
        DarkTheme.ApplyToTextBox(_txtRefactorPath);
        DarkTheme.ApplyToButton(_btnBrowseRefactor);
        _chkWhatIf.ForeColor = DarkTheme.TextSecondary;
        DarkTheme.ApplyToPrimaryButton(_btnRefactor);
        DarkTheme.ApplyToButton(_btnDepGraph);
        DarkTheme.ApplyToButton(_btnHarmonize);
        _lblRefactorInfo.ForeColor = DarkTheme.TextDim;

        DarkTheme.ApplyToRichTextBox(_rtbConsole);
        _rtbConsole.DetectUrls = false;
        _rtbConsole.WordWrap = false;
        _rtbConsole.HideSelection = false;
        DarkTheme.ApplyToButton(_btnClearConsole);
        _progressMeter.BackColor = DarkTheme.BackgroundElevated;
        _progressMeter.ForeColor = DarkTheme.TextPrimary;
        _lblStatus.ForeColor = DarkTheme.TextSecondary;

        _cmbMode.Items.Clear();
        foreach (AuditMode mode in Enum.GetValues<AuditMode>())
            _cmbMode.Items.Add(mode.ToCanonicalName());
        _cmbMode.SelectedIndex = (int)AuditMode.Full;

        if (!_cmbReportFormat.Items.Contains("MD"))
            _cmbReportFormat.Items.Add("MD");
        if (!_cmbReportFormat.Items.Contains("SKILL.MD"))
            _cmbReportFormat.Items.Add("SKILL.MD");

        _cmbReportFormat.SelectedIndex = 0;

        StyleTabControl();
    }

    private void StyleTabControl()
    {
        _tabControl.DrawMode = TabDrawMode.OwnerDrawFixed;
        _tabControl.DrawItem += OnTabControlDrawItem;
    }

    private void OnTabControlDrawItem(object? sender, DrawItemEventArgs e)
    {
        if (Volatile.Read(ref _resourcesDisposed) != 0)
            return;
        if (sender is not TabControl tc || e.Index < 0 || e.Index >= tc.TabPages.Count)
            return;

        e.Graphics.FillRectangle(_tabStripBgBrush, e.Bounds);

        TabPage tab = tc.TabPages[e.Index];
        bool selected = e.Index == tc.SelectedIndex;
        SolidBrush bgBrush = selected ? _tabSelectedBgBrush : _tabUnselectedBgBrush;
        Color fg = selected ? DarkTheme.AccentBlue : DarkTheme.TextDim;

        e.Graphics.FillRectangle(bgBrush, e.Bounds);
        TextRenderer.DrawText(
            e.Graphics,
            tab.Text,
            _tabFont,
            e.Bounds,
            fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void SetupEvents()
    {
        _btnBrowseAudit.Click += OnBrowseAudit;
        _btnBrowseAuditFile.Click += OnBrowseAuditFile;
        _btnScan.Click += OnScan;
        _btnFileSeverityGraph.Click += OnViewFileSeverityGraph;
        _btnCancel.Click += OnCancel;
        _btnSyncRules.Click += OnSyncOnlineRules;
        Shown += OnMainFormShown;
        _btnExportReport.Click += OnExportReport;
        _txtAuditPath.TextChanged += OnAuditPathTextChanged;
        _txtAuditPath.KeyDown += OnAuditPathKeyDown;

        _dataGrid.CellDoubleClick += OnGridCellDoubleClick;

        _btnBrowseRepairOutput.Click += OnBrowseRepairOutput;
        _btnClearRepairOutput.Click += OnClearRepairOutputClicked;
        _btnFixAll.Click += OnFixAll;
        _btnFixSelected.Click += OnFixSelected;
        _btnRollback.Click += OnRollback;
        _btnExportGitDiff.Click += OnExportGitDiff;

        _btnBrowseRefactor.Click += OnBrowseRefactor;
        _btnRefactor.Click += OnRefactor;
        _btnDepGraph.Click += OnShowDependencyGraph;
        _btnHarmonize.Click += OnHarmonizeProject;
        _txtRefactorPath.TextChanged += OnRefactorPathTextChanged;
        _txtRefactorPath.KeyDown += OnRefactorPathKeyDown;

        _btnClearConsole.Click += OnClearConsoleClicked;
        _consoleFlushTimer.Tick += OnConsoleFlushTimerTick;

        FormClosing += OnFormClosing;
    }

    private void SubscribeToLogger()
    {
        AppLogger.LogEmitted += OnLogEmitted;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method OnHandleCreated.</summary>
    /// <param name="e"><!-- scaffold -->Scaffold documentation for EventArgs parameter e.</param>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SignalConsoleFlushNeeded();
    }

    private void UpdateActionButtonsFromPaths()
    {
        bool idle = Volatile.Read(ref _operationInProgress) == 0;
        bool auditValid = !string.IsNullOrWhiteSpace(PathHelper.SanitizePath(_txtAuditPath.Text));
        _btnScan.Enabled = auditValid && idle;

        bool refactorValid = !string.IsNullOrWhiteSpace(PathHelper.SanitizePath(_txtRefactorPath.Text));
        _btnRefactor.Enabled = refactorValid && idle;
        _btnDepGraph.Enabled = refactorValid && idle;
        _btnHarmonize.Enabled = refactorValid && idle;
    }

    private void OnAuditPathTextChanged(object? sender, EventArgs e) => UpdateActionButtonsFromPaths();

    private void OnViewFileSeverityGraph(object? sender, EventArgs e)
    {
        if (_lastResult is null || _lastResult.Issues.Count == 0)
            return;

        using FileSeverityGraphDialog dialog = new(_lastResult);
        dialog.ShowDialog(this);
    }

    private void UpdateAuditMetrics(AuditResult? result)
    {
        _lblMetricFindingsValue.Text = result?.TotalIssues.ToString("N0", CultureInfo.InvariantCulture) ?? "—";
        _lblMetricRiskValue.Text = result is null
            ? "—"
            : string.Create(CultureInfo.InvariantCulture, $"{result.CriticalCount:N0} / {result.HighCount:N0}");
        _lblMetricFilesValue.Text = result?.FilesScanned.ToString("N0", CultureInfo.InvariantCulture) ?? "—";
        _lblMetricCacheValue.Text = result?.CachedAnalyzerResultCount.ToString("N0", CultureInfo.InvariantCulture) ?? "—";

        _lblMetricFindingsValue.ForeColor = result is { TotalIssues: 0 }
            ? DarkTheme.AccentGreen
            : DarkTheme.TextPrimary;
        _lblMetricRiskValue.ForeColor = result is null
            ? DarkTheme.TextPrimary
            : result.CriticalCount > 0
                ? DarkTheme.AccentRedBright
                : result.HighCount > 0
                    ? DarkTheme.AccentOrange
                    : DarkTheme.AccentGreen;
        _lblMetricFilesValue.ForeColor = DarkTheme.AccentBlue;
        _lblMetricCacheValue.ForeColor = DarkTheme.AccentCyan;
    }

    private void OnAuditPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && _btnScan.Enabled)
        {
            e.SuppressKeyPress = true;
            OnScan(sender, EventArgs.Empty);
        }
    }

    private void OnRefactorPathTextChanged(object? sender, EventArgs e) => UpdateActionButtonsFromPaths();

    private void OnRefactorPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && _btnRefactor.Enabled)
        {
            e.SuppressKeyPress = true;
            OnRefactor(sender, EventArgs.Empty);
        }
    }

    private void OnClearRepairOutputClicked(object? sender, EventArgs e) => _txtRepairOutput.Clear();

    private void OnClearConsoleClicked(object? sender, EventArgs e)
    {
        _consoleFlushTimer.Stop();
        Interlocked.Exchange(ref _flushSignalPending, 0);

        while (_pendingLogs.TryDequeue(out _))
            Interlocked.Decrement(ref _pendingLogCount);

        if (_rtbConsole.IsDisposed)
            return;

        bool handleCreated = _rtbConsole.IsHandleCreated;
        if (handleCreated)
            SendMessage(_rtbConsole.Handle, WmSetRedraw, 0, 0);

        try
        {
            _rtbConsole.Clear();
        }
        finally
        {
            if (handleCreated)
            {
                SendMessage(_rtbConsole.Handle, WmSetRedraw, 1, 0);
                _rtbConsole.Invalidate();
            }
        }
    }

    private void OnLogEmitted(LogEntry entry)
    {
        if (Volatile.Read(ref _resourcesDisposed) != 0)
            return;

        int pendingCount = Interlocked.Increment(ref _pendingLogCount);
        _pendingLogs.Enqueue(entry);
        while (pendingCount > MaxPendingLogQueue && _pendingLogs.TryDequeue(out _))
            pendingCount = Interlocked.Decrement(ref _pendingLogCount);

        SignalConsoleFlushNeeded();
    }

    private void SignalConsoleFlushNeeded()
    {
        if (_pendingLogs.IsEmpty || Volatile.Read(ref _resourcesDisposed) != 0 ||
            IsDisposed || !IsHandleCreated)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _flushSignalPending, 1, 0) != 0)
            return;

        try
        {
            if (InvokeRequired)
                BeginInvoke(EnsureConsoleTimerRunning);
            else
                EnsureConsoleTimerRunning();
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _flushSignalPending, 0);
        }
    }

    private void EnsureConsoleTimerRunning()
    {
        if (Volatile.Read(ref _resourcesDisposed) != 0 || IsDisposed)
            return;

        if (!_consoleFlushTimer.Enabled)
            _consoleFlushTimer.Start();
    }

    private void OnConsoleFlushTimerTick(object? sender, EventArgs e)
    {
        FlushPendingLogs();

        if (_pendingLogs.IsEmpty)
        {
            _consoleFlushTimer.Stop();
            Interlocked.Exchange(ref _flushSignalPending, 0);

            if (!_pendingLogs.IsEmpty)
                SignalConsoleFlushNeeded();
        }
    }

    private void FlushPendingLogs()
    {
        if (_rtbConsole.IsDisposed || Volatile.Read(ref _resourcesDisposed) != 0)
            return;

        int pendingCount = Math.Max(0, Volatile.Read(ref _pendingLogCount));
        if (pendingCount == 0 && _pendingLogs.IsEmpty)
            return;

        List<LogEntry> batch = new(Math.Min(pendingCount, MaxLogBatchPerTick));
        while (batch.Count < MaxLogBatchPerTick && _pendingLogs.TryDequeue(out LogEntry? entry))
        {
            Interlocked.Decrement(ref _pendingLogCount);
            if (entry is not null)
                batch.Add(entry);
        }

        if (batch.Count == 0)
            return;

        bool handleCreated = _rtbConsole.IsHandleCreated;
        if (handleCreated)
            SendMessage(_rtbConsole.Handle, WmSetRedraw, 0, 0);

        try
        {
            int textLength = _rtbConsole.TextLength;
            if (textLength > 0)
            {
                int lineCount = _rtbConsole.GetLineFromCharIndex(textLength) + 1;
                if (lineCount > MaxConsoleLines)
                {
                    int cutIndex = _rtbConsole.GetFirstCharIndexFromLine(MaxConsoleLines / 2);
                    if (cutIndex > 0)
                    {
                        _rtbConsole.Select(0, cutIndex);
                        _rtbConsole.SelectedText = string.Empty;
                    }
                }
            }

            StringBuilder segmentBuffer = new(batch.Count * 96);
            int i = 0;
            while (i < batch.Count)
            {
                LogLevel currentLevel = batch[i].Level;
                segmentBuffer.Clear();

                while (i < batch.Count && batch[i].Level == currentLevel)
                {
                    segmentBuffer.AppendLine(batch[i].ToString());
                    i++;
                }

                Color color = currentLevel switch
                {
                    LogLevel.Error => DarkTheme.AccentRed,
                    LogLevel.Critical => DarkTheme.AccentRedBright,
                    LogLevel.Warning => DarkTheme.AccentOrange,
                    LogLevel.Info => DarkTheme.TextSecondary,
                    _ => DarkTheme.TextDim
                };

                _rtbConsole.SelectionStart = _rtbConsole.TextLength;
                _rtbConsole.SelectionLength = 0;
                _rtbConsole.SelectionColor = color;
                _rtbConsole.AppendText(segmentBuffer.ToString());
            }

            _rtbConsole.SelectionStart = _rtbConsole.TextLength;
            _rtbConsole.SelectionLength = 0;
            _rtbConsole.ScrollToCaret();
        }
        finally
        {
            if (handleCreated && !_rtbConsole.IsDisposed)
            {
                SendMessage(_rtbConsole.Handle, WmSetRedraw, 1, 0);
                _rtbConsole.Invalidate();
            }
        }
    }

    private void SetStatus(string text)
    {
        if (_lblStatus.IsDisposed || Volatile.Read(ref _resourcesDisposed) != 0)
            return;

        if (_lblStatus.InvokeRequired)
            _lblStatus.BeginInvoke(() => { if (!_lblStatus.IsDisposed) _lblStatus.Text = text; });
        else
            _lblStatus.Text = text;
    }

    private void SetProgress(int percent)
    {
        if (_progressMeter.IsDisposed || Volatile.Read(ref _resourcesDisposed) != 0)
            return;

        void Apply()
        {
            if (!_progressMeter.IsDisposed)
                _progressMeter.ProgressPercentage = Math.Clamp(percent, 0, 100);
        }

        if (_progressMeter.InvokeRequired)
            _progressMeter.BeginInvoke(Apply);
        else
            Apply();
    }

    private void SetProgressMeter(string text, int? percent = null)
    {
        if (_progressMeter.IsDisposed || Volatile.Read(ref _resourcesDisposed) != 0)
            return;

        void Apply()
        {
            if (_progressMeter.IsDisposed || _footerPanel.IsDisposed)
                return;

            _footerPanel.Visible = true;
            _progressMeter.Visible = true;
            _progressMeter.Text = text;
            _progressMeter.ProgressPercentage = percent;
            _progressMeter.Invalidate();
        }

        if (_progressMeter.InvokeRequired)
            _progressMeter.BeginInvoke(Apply);
        else
            Apply();
    }

    private CancellationToken BeginCancellableOperation()
    {
        CancellationTokenSource nextCts = new();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _cts, nextCts);
        if (previous is not null)
        {
            try { previous.Cancel(); }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Debug("Cancellation raced with operation cleanup.", ex);
            }
            finally { previous.Dispose(); }
        }
        return nextCts.Token;
    }

    private void EndCancellableOperation()
    {
        CancellationTokenSource? current = Interlocked.Exchange(ref _cts, null);
        current?.Dispose();
    }

    // ── Side-by-Side Diff & Inspection Preview on Double-Click ──────────────
    private async void OnGridCellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || _lastResult is null)
            return;

        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            return;

        CancellationToken ct = BeginCancellableOperation();
        try
        {
            List<IssueModel> selected = _dataGrid.GetSelectedIssues(_lastResult.Issues);
            IssueModel? targetIssue = selected.FirstOrDefault() ??
                                      (e.RowIndex < _lastResult.Issues.Count ? _lastResult.Issues[e.RowIndex] : null);

            if (targetIssue is null)
                return;

            _repairEngine ??= new RepairEngine(_sharedCache, _auditEngine);
            var (canPreview, originalCode, proposedCode, summary) =
                await _repairEngine.PreviewSingleIssueFixAsync(targetIssue, ct);

            if (string.IsNullOrEmpty(originalCode))
            {
                SetStatus($"Cannot preview [{targetIssue.RuleId}]: {summary}");
                return;
            }

            using UnifiedDiffDialog diffDialog = new(targetIssue, originalCode, proposedCode, summary, canPreview);
            if (diffDialog.ShowDialog(this) == DialogResult.OK && diffDialog.ApplyRequested && canPreview)
            {
                string outputDir = PathHelper.SanitizePath(_txtRepairOutput.Text);
                await _repairEngine.FixSelectedAsync(
                    [targetIssue],
                    progress: null,
                    _lastResult.TargetPath,
                    string.IsNullOrWhiteSpace(outputDir) ? null : outputDir,
                    runBuildVerification: true,
                    ct);

                _btnRollback.Enabled = string.IsNullOrWhiteSpace(outputDir);
                _btnExportGitDiff.Enabled = string.IsNullOrWhiteSpace(outputDir);
                SetStatus($"Applied single-issue fix [{targetIssue.RuleId}] to {Path.GetFileName(targetIssue.FilePath)}.");
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("Diff preview cancelled.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Diff preview failed on grid double-click.", ex);
            SetStatus($"Diff preview error: {ex.Message}");
        }
        finally
        {
            EndCancellableOperation();
            Interlocked.Exchange(ref _operationInProgress, 0);
            if (!IsDisposed)
                UpdateActionButtonsFromPaths();
        }
    }

    // Audit 
    private void OnBrowseAudit(object? sender, EventArgs e)
    {
        using FolderBrowserDialog dialog = new()
        {
            Description = "Select directory to audit",
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _txtAuditPath.Text = dialog.SelectedPath;
            UpdateActionButtonsFromPaths();
        }
    }

    private void OnBrowseAuditFile(object? sender, EventArgs e)
    {
        using OpenFileDialog dialog = new()
        {
            Title = "Select a single C# file to audit",
            Filter = "C# Source Files (*.cs)|*.cs|All Files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _txtAuditPath.Text = dialog.FileName;
            UpdateActionButtonsFromPaths();
        }
    }

    private async void OnMainFormShown(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _startupRuleSyncStarted, 1) != 0)
            return;

        await SyncOnlineRulesAsync(showCompletionDialog: false);
    }

    private async void OnSyncOnlineRules(object? sender, EventArgs e) =>
        await SyncOnlineRulesAsync(showCompletionDialog: true);

    private async Task SyncOnlineRulesAsync(bool showCompletionDialog)
    {
        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            return;

        CancellationToken ct = BeginCancellableOperation();
        _btnSyncRules.Enabled = false;
        _btnScan.Enabled = false;
        _btnCancel.Enabled = true;
        _btnCancel.Visible = true;
        SetStatus("Syncing online Grep regex packs & Roslyn NuGet analyzer libraries...");
        SetProgressMeter("RULE SYNC  •  Connecting to online rule libraries");

        try
        {
            _auditEngine ??= new AuditEngine(_sharedCache);
            Progress<string> statusProgress = new(message =>
            {
                string progressMessage = string.IsNullOrWhiteSpace(message) ? "Downloading rule data..." : message;
                SetStatus(progressMessage);
                SetProgressMeter($"RULE SYNC  •  {progressMessage}");
            });

            var (grepAdded, totalGrepRules, roslynPacks, totalRoslynRules) =
                await _auditEngine.SyncAllOnlineRuleLibrariesAsync(statusProgress, ct);

            string statusText = string.Create(
                CultureInfo.InvariantCulture,
                $"Rules synced — Grep rules: {totalGrepRules} | Roslyn NuGet rules: {totalRoslynRules}");
            SetStatus(statusText);
            SetProgressMeter(string.Create(
                CultureInfo.InvariantCulture,
                $"RULE SYNC COMPLETE  •  {totalGrepRules:N0} GREP RULES  •  {totalRoslynRules:N0} ROSLYN RULES"), 100);

            if (showCompletionDialog)
            {
                string body =
                    $"Online Rule Libraries Synced!\n\n" +
                    $"• Gitleaks rules loaded from the online pack: {grepAdded} (Total active Grep rules: {totalGrepRules})\n" +
                    $"• Roslyn NuGet analyzer packs available: {roslynPacks} of 6\n" +
                    $"• Total distinct external Roslyn diagnostics available: {totalRoslynRules}\n\n" +
                    "Grep and Roslyn scan supported source files up to 25 MiB per file; Roslyn analyzers run against discovered C# projects.";

                MessageBox.Show(this, body, "Rule Sync Complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("Online rule sync cancelled; local rules remain available.");
            SetProgressMeter("RULE SYNC CANCELLED  •  Local rules remain available", null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to sync online rules", ex);
            SetStatus($"Rule sync failed; using local rules: {ex.Message}");
            SetProgressMeter("RULE SYNC FAILED  •  Using local rules", null);
            if (showCompletionDialog)
            {
                MessageBox.Show(
                    this,
                    $"Could not download online rules; locally available rules remain active.\n\n{ex.Message}",
                    "Sync Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        finally
        {
            EndCancellableOperation();
            Interlocked.Exchange(ref _operationInProgress, 0);
            if (!IsDisposed)
            {
                _btnSyncRules.Enabled = true;
                _btnCancel.Enabled = false;
                _btnCancel.Visible = false;
                UpdateActionButtonsFromPaths();
            }
        }
    }

    private async void OnScan(object? sender, EventArgs e)
    {
        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            return;

        string cleanPath = PathHelper.SanitizePath(_txtAuditPath.Text);
        if (!string.Equals(_txtAuditPath.Text, cleanPath, StringComparison.Ordinal))
            _txtAuditPath.Text = cleanPath;

        if (string.IsNullOrWhiteSpace(cleanPath) || !Path.Exists(cleanPath))
        {
            Interlocked.Exchange(ref _operationInProgress, 0);
            UpdateActionButtonsFromPaths();
            MessageBox.Show(this, $"Target file or directory does not exist:\n{cleanPath}", "Invalid Path", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        AuditMode mode = _cmbMode.SelectedIndex >= 0
            ? (AuditMode)_cmbMode.SelectedIndex
            : AuditMode.Full;

        CancellationToken ct = BeginCancellableOperation();

        _btnScan.Enabled = false;
        _btnSyncRules.Enabled = false;
        _btnCancel.Enabled = true;
        _btnCancel.Visible = true;
        _btnExportReport.Enabled = false;
        _btnFileSeverityGraph.Enabled = false;
        _btnFixAll.Enabled = false;
        _btnFixSelected.Enabled = false;
        _dataGrid.ClearIssues();
        UpdateAuditMetrics(null);
        SetStatus("Starting full audit pipeline...");
        SetProgressMeter("AUDIT  •  Preparing deterministic checks", null);

        _auditEngine ??= new AuditEngine(_sharedCache);

        Progress<AuditProgress> progress = new(p =>
        {
            string phase = string.IsNullOrWhiteSpace(p.Phase) ? "Audit" : p.Phase;
            string message = string.IsNullOrWhiteSpace(p.Message) ? "Processing audit pipeline" : p.Message;
            string msg = string.Create(
                CultureInfo.InvariantCulture,
                $"{phase}: {message} ({p.IssuesFound} candidate findings)");
            SetStatus(msg);

            string fileName = string.IsNullOrWhiteSpace(p.CurrentFile)
                ? string.Empty
                : Path.GetFileName(p.CurrentFile);
            if (p.TotalFiles > 0)
            {
                int percent = (int)(p.FilesProcessed * 100.0 / p.TotalFiles);
                SetProgressMeter(
                    string.Create(CultureInfo.InvariantCulture, $"AUDIT  •  {p.FilesProcessed:N0}/{p.TotalFiles:N0} FILES  •  {fileName}"),
                    percent);
            }
            else if (p.FilesProcessed > 0)
            {
                SetProgressMeter(
                    string.Create(CultureInfo.InvariantCulture, $"AUDIT  •  {p.FilesProcessed:N0} FILES SCANNED  •  {fileName}"));
            }
            else
            {
                SetProgressMeter(string.Create(CultureInfo.InvariantCulture, $"AUDIT  •  {phase}  •  {message}"));
            }
        });

        try
        {
            _lastResult = await _auditEngine.RunAuditAsync(cleanPath, mode, progress, ct);

            _repairEngine ??= new RepairEngine(_sharedCache, _auditEngine);
            await using UsingPlacementSweepEngine usingSweep = new(
                sharedBackupManager: _repairEngine.Backups,
                sharedCache: _auditEngine.Cache);
            UsingSweepReport sweepReport = await usingSweep.SweepAsync(
                cleanPath,
                new UsingSweepOptions { RespectEditorConfig = true },
                ct: ct);
            if (sweepReport.ModifiedFileCount > 0)
            {
                _btnRollback.Enabled = true;
                SetStatus(
                    $"Corrected using placement in {sweepReport.ModifiedFileCount} audited C# file(s).");
                _lastResult = await _auditEngine.RunAuditAsync(cleanPath, mode, progress, ct);
            }
            else if (sweepReport.FailedFileCount > 0)
            {
                AppLogger.Warning(
                    $"Using-placement sweep reported {sweepReport.FailedFileCount} failed file(s) after audit.");
            }

            _dataGrid.LoadIssues(_lastResult.Issues);
            UpdateAuditMetrics(_lastResult);
            _btnFileSeverityGraph.Enabled = _lastResult.Issues.Count > 0;

            string verdictText = AuditEngine.FormatVerdict(_auditEngine.LastVerdict);
            string gateSummary = string.Join(" | ", _auditEngine.LastDeterministicGates.Select(static g =>
            {
                int parenIdx = g.GateName.IndexOf('(', StringComparison.Ordinal);
                string shortName = parenIdx > 0 ? g.GateName[..parenIdx].Trim() : g.GateName.Trim();
                return $"{shortName}: {g.Status}";
            }));

            SetStatus($"VERDICT: {verdictText} — {_lastResult.Summary}");
            SetProgressMeter(string.Create(
                CultureInfo.InvariantCulture,
                $"AUDIT COMPLETE  •  {_lastResult.FilesScanned:N0} FILES  •  {_lastResult.TotalIssues:N0} FINDINGS"), 100);
            _btnExportReport.Enabled = true;
            _btnFixAll.Enabled = _lastResult.FixableCount > 0;
            _btnFixSelected.Enabled = _lastResult.FixableCount > 0;

            string bulletGates = gateSummary.Replace(" | ", "\n• ", StringComparison.Ordinal);
            string dialogBody = string.Create(
                CultureInfo.InvariantCulture,
                $"Full-Spectrum Audit Complete — Verdict: {verdictText}\n\n" +
                $"Scope & Risk: {_auditEngine.LastContextProfile?.Scope} ({_auditEngine.LastContextProfile?.RiskTier} Risk)\n" +
                $"Deterministic Gates:\n• {bulletGates}\n\n" +
                $"Verified Findings: {_lastResult.TotalIssues} (Fixable: {_lastResult.FixableCount})\n" +
                $"Files Scanned: {_lastResult.FilesScanned}\n\n" +
                $"Tip: Double-click any row to inspect a side-by-side AST diff or manual-review view.");

            MessageBox.Show(
                this,
                dialogBody,
                $"Audit Verdict: {verdictText}",
                MessageBoxButtons.OK,
                _auditEngine.LastVerdict == AuditVerdict.Blocked ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Audit cancelled.");
            SetProgressMeter("AUDIT CANCELLED", null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Audit failed", ex);
            SetStatus($"Error: {ex.Message}");
            SetProgressMeter("AUDIT FAILED", null);
            MessageBox.Show(this, $"Audit error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            EndCancellableOperation();
            Interlocked.Exchange(ref _operationInProgress, 0);

            if (!IsDisposed)
            {
                _btnSyncRules.Enabled = true;
                _btnCancel.Enabled = false;
                _btnCancel.Visible = false;
                UpdateActionButtonsFromPaths();
            }
        }
    }

    private void OnCancel(object? sender, EventArgs e)
    {
        CancellationTokenSource? current = Volatile.Read(ref _cts);
        if (current is not null)
        {
            try { current.Cancel(); }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Debug("Cancellation raced with operation cleanup.", ex);
            }
        }
        SetStatus("Cancelling...");
    }

    private void OnExportReport(object? sender, EventArgs e)
    {
        if (_lastResult is null)
            return;

        string format = _cmbReportFormat.SelectedItem?.ToString() ?? "TXT";

        if (string.Equals(format, "SKILL.MD", StringComparison.Ordinal))
        {
            try
            {
                string skillPath = AuditEngine.ExportAgentSkillTemplate(_lastResult.TargetPath);
                MessageBox.Show(
                    this,
                    $"Exported agent audit skill specification to:\n{skillPath}",
                    "SKILL.md Exported",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Failed to export SKILL.md", ex);
                MessageBox.Show(this, $"Failed to export SKILL.md: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }

        string ext = string.Equals(format, "SARIF", StringComparison.Ordinal)
            ? "sarif.json"
            : format.ToLowerInvariant();
        string defaultFileName = string.Create(
            CultureInfo.InvariantCulture,
            $"hydra_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.{ext}");

        using SaveFileDialog dialog = new()
        {
            Title = "Save Audit Report",
            Filter = $"{format} Report|*.{ext}|All Files|*.*",
            FileName = defaultFileName
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _auditEngine ??= new AuditEngine(_sharedCache);
            string content = format switch
            {
                "JSON" => ReportGenerator.GenerateJsonReport(_lastResult),
                "HTML" => ReportGenerator.GenerateHtmlReport(_lastResult),
                "CSV" => ReportGenerator.GenerateCsvReport(_lastResult),
                "SARIF" => ReportGenerator.GenerateSarifReport(_lastResult),
                "MD" => _auditEngine.GenerateFullSpectrumMarkdownReport(_lastResult),
                _ => ReportGenerator.GenerateTextReport(_lastResult)
            };
            try
            {
                ReportGenerator.SaveReport(dialog.FileName, content);
                AppLogger.Info($"Audit report exported ({format}) -> {dialog.FileName}");
                MessageBox.Show(this, $"Report saved to:\n{dialog.FileName}", "Saved", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Failed to save audit report", ex);
                MessageBox.Show(this, $"Failed to save: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    // Repair 
    private void OnBrowseRepairOutput(object? sender, EventArgs e)
    {
        using FolderBrowserDialog dialog = new()
        {
            Description = "Select directory where corrected files and repair log will be saved",
            ShowNewFolderButton = true
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _txtRepairOutput.Text = dialog.SelectedPath;
    }

    private async void OnFixAll(object? sender, EventArgs e)
    {
        if (_lastResult is null)
            return;

        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            return;

        CancellationToken ct = BeginCancellableOperation();
        string outputDir = PathHelper.SanitizePath(_txtRepairOutput.Text);
        _txtRepairOutput.Text = outputDir;
        bool hasCustomOutput = !string.IsNullOrWhiteSpace(outputDir);

        _repairEngine ??= new RepairEngine(_sharedCache, _auditEngine);
        _btnFixAll.Enabled = false;
        _btnFixSelected.Enabled = false;
        _btnRollback.Enabled = false;
        _btnCancel.Enabled = true;
        _btnCancel.Visible = true;

        try
        {
            if (!hasCustomOutput)
            {
                var (isGit, _, isDirty, gitSummary) = await GitSafetyGuard.InspectRepositoryAsync(_lastResult.TargetPath, ct);
                if (isGit && isDirty)
                {
                    DialogResult stashPrompt = MessageBox.Show(
                        this,
                        $"Git Safety Warning: {gitSummary}\n\n" +
                        "Would you like to create a safety 'git stash' snapshot before applying in-place repairs?\n\n" +
                        "• Yes = Create Git Stash & Continue\n" +
                        "• No = Continue without Stash (File backups still active)\n" +
                        "• Cancel = Abort Repair",
                        "Git Repository Protection",
                        MessageBoxButtons.YesNoCancel,
                        MessageBoxIcon.Warning);

                    if (stashPrompt == DialogResult.Cancel)
                        return;

                    if (stashPrompt == DialogResult.Yes)
                    {
                        bool stashed = await GitSafetyGuard.CreatePreRepairStashAsync(_lastResult.TargetPath, ct);
                        SetStatus(stashed ? "Created pre-repair Git stash snapshot." : "Git stash skipped; proceeding with BackupManager.");
                    }
                }
            }

            SetStatus(hasCustomOutput
                ? $"Repairing & saving corrected files + evaluation log to '{outputDir}'..."
                : "Running 5-phase dependency repair + dotnet build verification...");
            SetProgressMeter(hasCustomOutput
                ? "REPAIR  •  Preparing corrected output copies"
                : "REPAIR  •  Creating backups and applying safe corrections");

            Progress<(int fixed_, int total, string current)> progress = new(p =>
            {
                string currentFile = Path.GetFileName(p.current);
                string statusText = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Correcting files: {p.fixed_}/{p.total} — {currentFile}");
                SetStatus(statusText);
                int percent = p.total > 0 ? (int)(p.fixed_ * 100.0 / p.total) : 0;
                SetProgressMeter(
                    string.Create(CultureInfo.InvariantCulture, $"REPAIR  •  {p.fixed_:N0}/{p.total:N0} CANDIDATE FILES MODIFIED  •  {currentFile}"),
                    percent);
            });

            List<string> savedFiles = await _repairEngine.FixAllAsync(
                _lastResult,
                progress,
                hasCustomOutput ? outputDir : null,
                runBuildVerification: true,
                ct);

            SetProgressMeter(string.Create(
                CultureInfo.InvariantCulture,
                $"REPAIR COMPLETE  •  {savedFiles.Count:N0} FILES MODIFIED  •  {FormatRepairOutcomeSummary(_repairEngine.LastSessionOutcome)}"), 100);

            string buildVerificationSummary = _repairEngine.LastBuildVerificationSummary ??
                ((_repairEngine.LastSessionOutcome?.ModifiedFileCount ?? 0) > 0
                    ? "ERROR: no build-verification result was recorded."
                    : "No modified files required build verification.");
            string buildInfo = $" | {buildVerificationSummary}";

            string destinationSummary = hasCustomOutput
                ? $"Output Directory: {outputDir} (Originals untouched){buildInfo}"
                : $"Modified In-Place | Backups: {_repairEngine.Backups.BackupRoot}{buildInfo}";

            if (hasCustomOutput)
            {
                SetStatus(string.Create(CultureInfo.InvariantCulture,
                    $"Saved {savedFiles.Count} modified files + log to: {outputDir} | {FormatRepairOutcomeSummary(_repairEngine.LastSessionOutcome)}{buildInfo}"));
            }
            else
            {
                SetStatus(string.Create(CultureInfo.InvariantCulture,
                    $"Modified {savedFiles.Count} files | {FormatRepairOutcomeSummary(_repairEngine.LastSessionOutcome)}{buildInfo}"));
                _btnRollback.Enabled = savedFiles.Count > 0;
                _btnExportGitDiff.Enabled = true;
            }

            string headline = string.Create(
                CultureInfo.InvariantCulture,
                $"Automatic Repair Session Complete ({savedFiles.Count} Files Modified)");

            RepairSummaryDialog.ShowSummary(
                this,
                "Black Star Hydra 360 — Repair & Evaluation Report",
                headline,
                destinationSummary,
                _repairEngine.LastReportLogPath,
                _repairEngine.LastSessionActions,
                _repairEngine.LastUnrepairedIssues,
                _repairEngine.LastSessionOutcome);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Repair cancelled.");
            SetProgressMeter("REPAIR CANCELLED", null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Repair failed", ex);
            SetStatus($"Repair error: {ex.Message}");
            SetProgressMeter("REPAIR FAILED", null);
            MessageBox.Show(this, $"Repair error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            EndCancellableOperation();
            Interlocked.Exchange(ref _operationInProgress, 0);

            if (!IsDisposed)
            {
                _btnFixAll.Enabled = _lastResult.FixableCount > 0;
                _btnFixSelected.Enabled = _lastResult.FixableCount > 0;
                _btnCancel.Enabled = false;
                _btnCancel.Visible = false;
                UpdateActionButtonsFromPaths();
            }
        }
    }

    private async void OnFixSelected(object? sender, EventArgs e)
    {
        if (_lastResult is null)
            return;

        List<IssueModel> selectedIssues = _dataGrid.GetSelectedIssues(_lastResult.Issues);
        if (selectedIssues.Count == 0)
        {
            MessageBox.Show(
                this,
                "Select rows in the Audit tab grid first (Ctrl+Click for multi-select).",
                "No Selection",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            return;

        CancellationToken ct = BeginCancellableOperation();
        string outputDir = PathHelper.SanitizePath(_txtRepairOutput.Text);
        _txtRepairOutput.Text = outputDir;
        bool hasCustomOutput = !string.IsNullOrWhiteSpace(outputDir);

        _repairEngine ??= new RepairEngine(_sharedCache, _auditEngine);
        _btnFixAll.Enabled = false;
        _btnFixSelected.Enabled = false;
        _btnCancel.Enabled = true;
        _btnCancel.Visible = true;
        SetStatus(hasCustomOutput
            ? string.Create(CultureInfo.InvariantCulture, $"Repairing {selectedIssues.Count} selected issues + saving log -> '{outputDir}'...")
            : string.Create(CultureInfo.InvariantCulture, $"Repairing {selectedIssues.Count} selected issues (custom mode)..."));
        SetProgressMeter(string.Create(CultureInfo.InvariantCulture, $"REPAIR  •  Preparing {selectedIssues.Count:N0} selected findings"));

        Progress<(int fixed_, int total, string current)> progress = new(p =>
        {
            string currentFile = Path.GetFileName(p.current);
            SetStatus(string.Create(
                CultureInfo.InvariantCulture,
                $"Correcting selected files: {p.fixed_}/{p.total} — {currentFile}"));
            int percent = p.total > 0 ? (int)(p.fixed_ * 100.0 / p.total) : 0;
            SetProgressMeter(
                string.Create(CultureInfo.InvariantCulture, $"REPAIR  •  {p.fixed_:N0}/{p.total:N0} CANDIDATE FILES MODIFIED  •  {currentFile}"),
                percent);
        });

        try
        {
            List<string> savedFiles = await _repairEngine.FixSelectedAsync(
                selectedIssues,
                progress,
                _lastResult.TargetPath,
                hasCustomOutput ? outputDir : null,
                runBuildVerification: true,
                ct);

            string destinationSummary = hasCustomOutput
                ? $"Output Directory: {outputDir} (Originals untouched)"
                : $"Modified In-Place | Backups: {_repairEngine.Backups.BackupRoot}";

            SetProgressMeter(string.Create(
                CultureInfo.InvariantCulture,
                $"REPAIR COMPLETE  •  {savedFiles.Count:N0} FILES MODIFIED  •  {FormatRepairOutcomeSummary(_repairEngine.LastSessionOutcome)}"), 100);
            if (hasCustomOutput)
            {
                SetStatus(string.Create(CultureInfo.InvariantCulture,
                    $"Saved {savedFiles.Count} modified files + log to: {outputDir} | {FormatRepairOutcomeSummary(_repairEngine.LastSessionOutcome)}"));
            }
            else
            {
                SetStatus(string.Create(CultureInfo.InvariantCulture,
                    $"Modified {savedFiles.Count} files | {FormatRepairOutcomeSummary(_repairEngine.LastSessionOutcome)}"));
                _btnRollback.Enabled = savedFiles.Count > 0;
                _btnExportGitDiff.Enabled = true;
            }

            string headline = string.Create(
                CultureInfo.InvariantCulture,
                $"Selected Repair Session Complete ({savedFiles.Count} Files Modified)");

            RepairSummaryDialog.ShowSummary(
                this,
                "Black Star Hydra 360 — Custom Repair & Evaluation Report",
                headline,
                destinationSummary,
                _repairEngine.LastReportLogPath,
                _repairEngine.LastSessionActions,
                _repairEngine.LastUnrepairedIssues,
                _repairEngine.LastSessionOutcome);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Selected repair cancelled.");
            SetProgressMeter("REPAIR CANCELLED", null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Custom repair failed", ex);
            SetStatus($"Error: {ex.Message}");
            SetProgressMeter("REPAIR FAILED", null);
        }
        finally
        {
            EndCancellableOperation();
            Interlocked.Exchange(ref _operationInProgress, 0);

            if (!IsDisposed)
            {
                _btnFixAll.Enabled = _lastResult.FixableCount > 0;
                _btnFixSelected.Enabled = _lastResult.FixableCount > 0;
                _btnCancel.Enabled = false;
                _btnCancel.Visible = false;
                UpdateActionButtonsFromPaths();
            }
        }
    }

    private static string FormatRepairOutcomeSummary(RepairSessionOutcome? outcome)
    {
        if (outcome is null)
            return "Repair outcome metrics unavailable";

        string correctionRate = outcome.ActualCorrectionAccuracyRatePercent is double accuracyRate
            ? string.Create(CultureInfo.InvariantCulture, $"{accuracyRate:F1}%")
            : "N/A";
        string fileRate = outcome.ActualFileCorrectionRatePercent is double correctionFileRate
            ? string.Create(CultureInfo.InvariantCulture, $"{correctionFileRate:F1}%")
            : "N/A";
        string fileTarget = outcome.Meets90PercentFileCorrectionTarget switch
        {
            true => "MET",
            false => "NOT MET",
            null => "N/A"
        };

        return string.Create(
            CultureInfo.InvariantCulture,
            $"verified corrections {outcome.VerifiedCorrectionCount:N0}/{outcome.AppliedCorrectionCount:N0} ({correctionRate}); actual file correction rate {outcome.FilesWithVerifiedCorrections:N0}/{outcome.CorrectionCandidateFileCount:N0} ({fileRate}), 90% target {fileTarget}; marked fixable {outcome.MarkedFixableFindingCount:N0} (context)");
    }

    private async void OnRollback(object? sender, EventArgs e)
    {
        if (_repairEngine is null || Volatile.Read(ref _operationInProgress) != 0)
            return;

        DialogResult confirm = MessageBox.Show(
            this,
            "Rollback ALL changes made during this repair session?\nThis restores all files to their pre-repair state.",
            "Confirm Rollback",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm != DialogResult.Yes ||
            Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
        {
            return;
        }

        CancellationToken ct = BeginCancellableOperation();
        _btnRollback.Enabled = false;
        _btnCancel.Enabled = true;
        _btnCancel.Visible = true;
        bool rollbackCompleted = false;

        try
        {
            SetStatus("Rolling back backed-up files...");
            SetProgressMeter("ROLLBACK  •  Restoring backed-up files");
            Progress<(int completed, int total, string current)> progress = new(p =>
            {
                string currentFile = Path.GetFileName(p.current);
                SetStatus(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Rollback targets: {p.completed}/{p.total} — {currentFile}"));
                int percent = p.total > 0 ? (int)(p.completed * 100.0 / p.total) : 0;
                SetProgressMeter(
                    string.Create(CultureInfo.InvariantCulture, $"ROLLBACK  •  {p.completed:N0}/{p.total:N0} TARGETS RESTORED  •  {currentFile}"),
                    percent);
            });

            int rolledBack = await _repairEngine.RollbackAllAsync(progress, ct);
            rollbackCompleted = true;
            SetStatus(string.Create(CultureInfo.InvariantCulture, $"Rolled back {rolledBack} files."));
            SetProgressMeter(string.Create(CultureInfo.InvariantCulture, $"ROLLBACK COMPLETE  •  {rolledBack:N0} TARGETS RESTORED"), 100);
            MessageBox.Show(
                this,
                string.Create(CultureInfo.InvariantCulture, $"Successfully rolled back {rolledBack} files."),
                "Rollback Complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Rollback cancelled.");
            SetProgressMeter("ROLLBACK CANCELLED", null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Rollback failed", ex);
            SetStatus($"Rollback error: {ex.Message}");
            SetProgressMeter("ROLLBACK FAILED", null);
            MessageBox.Show(this, $"Rollback error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            EndCancellableOperation();
            Interlocked.Exchange(ref _operationInProgress, 0);
            if (!IsDisposed)
            {
                _btnCancel.Enabled = false;
                _btnCancel.Visible = false;
                _btnRollback.Enabled = !rollbackCompleted && _repairEngine.Backups.BackupCount > 0;
                UpdateActionButtonsFromPaths();
            }
        }
    }

    private async void OnExportGitDiff(object? sender, EventArgs e)
    {
        string targetPath = _lastResult?.TargetPath ?? PathHelper.SanitizePath(_txtAuditPath.Text);
        if (string.IsNullOrWhiteSpace(targetPath))
            return;

        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            return;

        CancellationToken ct = BeginCancellableOperation();
        try
        {
            string defaultName = string.Create(
                CultureInfo.InvariantCulture,
                $"hydra_repairs_{DateTime.UtcNow:yyyyMMdd_HHmmss}.patch");

            using SaveFileDialog sfd = new()
            {
                Title = "Export Unified Git Diff Patch",
                Filter = "Git Patch File (*.patch)|*.patch|Diff File (*.diff)|*.diff",
                FileName = defaultName
            };

            if (sfd.ShowDialog(this) != DialogResult.OK)
                return;

            string? exported = await GitSafetyGuard.ExportGitDiffAsync(targetPath, sfd.FileName, ct);
            if (exported is not null)
            {
                MessageBox.Show(this, $"Git diff patch saved to:\n{exported}", "Git Diff Exported", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(this, "Target is not a Git repository or has no unstaged diff changes.", "No Git Diff", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("Git diff export cancelled.");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Git diff export failed.", ex);
            MessageBox.Show(this, $"Git diff export failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            EndCancellableOperation();
            Interlocked.Exchange(ref _operationInProgress, 0);
            if (!IsDisposed)
                UpdateActionButtonsFromPaths();
        }
    }

    // Refactor & Architecture Tools
    private void OnBrowseRefactor(object? sender, EventArgs e)
    {
        using FolderBrowserDialog dialog = new()
        {
            Description = "Select project directory (where .csproj lives)",
            ShowNewFolderButton = false
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _txtRefactorPath.Text = dialog.SelectedPath;
            UpdateActionButtonsFromPaths();
        }
    }

    private void OnShowDependencyGraph(object? sender, EventArgs e)
    {
        string resolvedDir = PathHelper.ResolveDirectory(_txtRefactorPath.Text);
        if (string.IsNullOrWhiteSpace(resolvedDir) || !Directory.Exists(resolvedDir))
            return;

        var graphReport = CleanArchitectureRefactor.AnalyzeDependencyGraph(resolvedDir);
        using ArchitectureGraphDialog dlg = new(resolvedDir, graphReport);
        dlg.ShowDialog(this);
    }

    private void OnHarmonizeProject(object? sender, EventArgs e)
    {
        string resolvedDir = PathHelper.ResolveDirectory(_txtRefactorPath.Text);
        if (string.IsNullOrWhiteSpace(resolvedDir) || !Directory.Exists(resolvedDir))
            return;

        bool whatIf = _chkWhatIf.Checked;
        string summary = ProjectHarmonizer.HarmonizeDirectory(resolvedDir, whatIf);
        AppLogger.Info(summary);
        _tabControl.SelectedIndex = 3;
        MessageBox.Show(this, summary, whatIf ? "Project Harmonize (Dry Run)" : "Project Harmonized", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async void OnRefactor(object? sender, EventArgs e)
    {
        if (Interlocked.CompareExchange(ref _operationInProgress, 1, 0) != 0)
            return;

        string resolvedDir = PathHelper.ResolveDirectory(_txtRefactorPath.Text);
        _txtRefactorPath.Text = resolvedDir;

        if (string.IsNullOrWhiteSpace(resolvedDir) || !Directory.Exists(resolvedDir))
        {
            Interlocked.Exchange(ref _operationInProgress, 0);
            UpdateActionButtonsFromPaths();
            MessageBox.Show(this, $"Project directory does not exist:\n{resolvedDir}", "Invalid Path", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        CancellationToken ct = BeginCancellableOperation();
        bool whatIf = _chkWhatIf.Checked;
        _refactorEngine ??= new CleanArchitectureRefactor();
        _btnRefactor.Enabled = false;
        _btnCancel.Enabled = true;
        _btnCancel.Visible = true;
        SetStatus(whatIf ? "Running dry-run refactor..." : "Running refactor (changes will be made)...");
        SetProgressMeter(whatIf ? "REFACTOR  •  Starting dry run" : "REFACTOR  •  Preparing changes");

        Progress<CleanArchitectureRefactor.RefactorProgress> progress = new(p =>
        {
            SetStatus($"{p.Phase}: {p.Message}");
            if (p.Total > 0)
            {
                int percent = p.Current * 100 / p.Total;
                SetProgressMeter(
                    string.Create(CultureInfo.InvariantCulture, $"REFACTOR  •  {p.Current:N0}/{p.Total:N0}  •  {p.Message}"),
                    percent);
            }
            else
            {
                SetProgressMeter($"REFACTOR  •  {p.Phase}  •  {p.Message}");
            }
        });

        try
        {
            string report = await _refactorEngine.RunAsync(resolvedDir, null, whatIf, progress, ct);
            _sharedCache.Clear();
            SetProgressMeter(whatIf ? "DRY RUN COMPLETE" : "REFACTOR COMPLETE", 100);
            AppLogger.Info(report);
            _tabControl.SelectedIndex = 3;

            if (!whatIf)
                _btnRollback.Enabled = true;

            MessageBox.Show(
                this,
                report,
                whatIf ? "Dry Run Complete" : "Refactor Complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            SetStatus("Refactor cancelled.");
            SetProgressMeter("REFACTOR CANCELLED", null);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Refactor failed", ex);
            SetStatus($"Refactor error: {ex.Message}");
            SetProgressMeter("REFACTOR FAILED", null);
            MessageBox.Show(this, $"Refactor error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            EndCancellableOperation();
            Interlocked.Exchange(ref _operationInProgress, 0);

            if (!IsDisposed)
            {
                _btnCancel.Enabled = false;
                _btnCancel.Visible = false;
                UpdateActionButtonsFromPaths();
            }
        }
    }

    // Cleanup (event unsubscription & cancellation; engine/cache/GDI disposal runs once in MainForm.Designer.cs Dispose(bool))
    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        AppLogger.LogEmitted -= OnLogEmitted;
        _consoleFlushTimer.Stop();

        CancellationTokenSource? current = Volatile.Read(ref _cts);
        if (current is not null)
        {
            try { current.Cancel(); }
            catch (ObjectDisposedException ex)
            {
                AppLogger.Debug("Form shutdown raced with operation cleanup.", ex);
            }
        }

        AppLogger.Info("Black Star Hydra 360 shutting down.");
    }

    private void DisposeManagedResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
            return;

        AppLogger.LogEmitted -= OnLogEmitted;
        FormClosing -= OnFormClosing;
        _consoleFlushTimer.Tick -= OnConsoleFlushTimerTick;
        _consoleFlushTimer.Stop();
        _consoleFlushTimer.Dispose();

        while (_pendingLogs.TryDequeue(out _))
            Interlocked.Decrement(ref _pendingLogCount);

        _tabControl.DrawItem -= OnTabControlDrawItem;

        _btnBrowseAudit.Click -= OnBrowseAudit;
        _btnBrowseAuditFile.Click -= OnBrowseAuditFile;
        _btnScan.Click -= OnScan;
        _btnFileSeverityGraph.Click -= OnViewFileSeverityGraph;
        _btnCancel.Click -= OnCancel;
        _btnSyncRules.Click -= OnSyncOnlineRules;
        Shown -= OnMainFormShown;
        _btnExportReport.Click -= OnExportReport;
        _txtAuditPath.TextChanged -= OnAuditPathTextChanged;
        _txtAuditPath.KeyDown -= OnAuditPathKeyDown;

        _dataGrid.CellDoubleClick -= OnGridCellDoubleClick;

        _btnBrowseRepairOutput.Click -= OnBrowseRepairOutput;
        _btnClearRepairOutput.Click -= OnClearRepairOutputClicked;
        _btnFixAll.Click -= OnFixAll;
        _btnFixSelected.Click -= OnFixSelected;
        _btnRollback.Click -= OnRollback;
        _btnExportGitDiff.Click -= OnExportGitDiff;

        _btnBrowseRefactor.Click -= OnBrowseRefactor;
        _btnRefactor.Click -= OnRefactor;
        _btnDepGraph.Click -= OnShowDependencyGraph;
        _btnHarmonize.Click -= OnHarmonizeProject;
        _txtRefactorPath.TextChanged -= OnRefactorPathTextChanged;
        _txtRefactorPath.KeyDown -= OnRefactorPathKeyDown;

        _btnClearConsole.Click -= OnClearConsoleClicked;

        EndCancellableOperation();

        _repairEngine?.Dispose();
        _auditEngine?.Dispose();
        _sharedCache.Dispose();

        _tabFont.Dispose();
        _tabStripBgBrush.Dispose();
        _tabSelectedBgBrush.Dispose();
        _tabUnselectedBgBrush.Dispose();
    }
}