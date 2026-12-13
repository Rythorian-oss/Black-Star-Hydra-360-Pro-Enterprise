using BlackStarHydra360.Backup;
using BlackStarHydra360.Engine;
using BlackStarHydra360.Results;
using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace BlackStarHydra360.Theme;

/// <summary>
/// Custom dark-mode scrollable summary dialog with a pure black RichTextBox,
/// bold red headers, single-pass RTF rendering, and deterministic GDI/control cleanup.
/// </summary>
public sealed class RepairSummaryDialog : Form
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    /// <summary>
    /// Extensions this dialog is willing to reveal. The log path is derived from the output
    /// directory the operator typed, so anything that is not a repair report is refused rather
    /// than handed to a shell or a file association.
    /// </summary>
    private static readonly FrozenSet<string> RevealableReportExtensions = new[]
    {
        ".txt", ".log", ".json", ".md", ".csv", ".html", ".sarif"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly Color PureBlack = Color.FromArgb(8, 9, 12);
    private static readonly Color TopBannerBack = Color.FromArgb(16, 12, 14);
    private static readonly Color BottomBarBack = Color.FromArgb(14, 15, 20);
    private static readonly Color SecondaryButtonBack = Color.FromArgb(24, 26, 34);
    private static readonly Color SecondaryButtonBorder = Color.FromArgb(60, 65, 78);
    private static readonly Color DividerDarkRed = Color.FromArgb(75, 25, 25);

    private static readonly Color HeaderRed = Color.FromArgb(255, 65, 65);
    private static readonly Color CrimsonAccent = Color.FromArgb(220, 38, 38);
    private static readonly Color StubGreen = Color.FromArgb(74, 222, 128);
    private static readonly Color SecurityOrange = Color.FromArgb(251, 146, 60);
    private static readonly Color PathCyan = Color.FromArgb(56, 189, 248);
    private static readonly Color WarningAmber = Color.FromArgb(250, 204, 21);
    private static readonly Color DetailSilver = Color.FromArgb(215, 220, 228);

    private readonly Font _rtbBaseFont;
    private readonly Font _bannerFont;
    private readonly Font _primaryButtonFont;
    private readonly Font _secondaryButtonFont;

    private readonly Panel _topBanner;
    private readonly Label _lblBanner;
    private readonly RichTextBox _rtbSummary;
    private readonly Panel _bottomBar;
    private readonly Button _btnCopy;
    private readonly Button _btnOpenLog;
    private readonly Button _btnClose;
    private readonly string? _savedLogPath;

    private RepairSummaryDialog(
        string dialogTitle,
        string headline,
        string destinationSummary,
        string? savedLogPath,
        RepairSessionOutcome? sessionOutcome,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues)
    {
        ArgumentNullException.ThrowIfNull(dialogTitle);
        ArgumentNullException.ThrowIfNull(headline);
        ArgumentNullException.ThrowIfNull(destinationSummary);
        ArgumentNullException.ThrowIfNull(repairedActions);
        ArgumentNullException.ThrowIfNull(unrepairedIssues);

        _savedLogPath = savedLogPath;

        SuspendLayout();

        _rtbBaseFont = new Font("Consolas", 10f, FontStyle.Bold, GraphicsUnit.Point);
        _bannerFont = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Point);
        _primaryButtonFont = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
        _secondaryButtonFont = new Font("Segoe UI Semibold", 9f, FontStyle.Regular, GraphicsUnit.Point);

        _topBanner = new Panel();
        _lblBanner = new Label();
        _rtbSummary = new RichTextBox();
        _bottomBar = new Panel();
        _btnClose = new Button();
        _btnCopy = new Button();
        _btnOpenLog = new Button();

        try
        {
            Text = dialogTitle;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(920, 620);
            MinimumSize = new Size(680, 440);
            BackColor = PureBlack;
            ForeColor = HeaderRed;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;

            _rtbSummary.Dock = DockStyle.Fill;
            _rtbSummary.BackColor = PureBlack;
            _rtbSummary.ForeColor = HeaderRed;
            _rtbSummary.BorderStyle = BorderStyle.None;
            _rtbSummary.ReadOnly = true;
            _rtbSummary.WordWrap = false;
            _rtbSummary.DetectUrls = false;
            _rtbSummary.ScrollBars = RichTextBoxScrollBars.Both;
            _rtbSummary.Font = _rtbBaseFont;
            _rtbSummary.Padding = new Padding(14);

            _topBanner.Dock = DockStyle.Top;
            _topBanner.Height = 46;
            _topBanner.BackColor = TopBannerBack;
            _topBanner.Padding = new Padding(14, 10, 14, 8);

            _lblBanner.Dock = DockStyle.Fill;
            _lblBanner.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"★ {headline.ToUpperInvariant()}");
            _lblBanner.Font = _bannerFont;
            _lblBanner.ForeColor = HeaderRed;
            _lblBanner.TextAlign = ContentAlignment.MiddleLeft;
            _topBanner.Controls.Add(_lblBanner);

            _bottomBar.Dock = DockStyle.Bottom;
            _bottomBar.Height = 52;
            _bottomBar.BackColor = BottomBarBack;
            _bottomBar.Padding = new Padding(12, 9, 12, 9);

            _btnClose.Text = "Close";
            _btnClose.Width = 110;
            _btnClose.Height = 32;
            _btnClose.Dock = DockStyle.Right;
            _btnClose.DialogResult = DialogResult.Cancel;
            _btnClose.FlatStyle = FlatStyle.Flat;
            _btnClose.BackColor = CrimsonAccent;
            _btnClose.ForeColor = Color.White;
            _btnClose.Font = _primaryButtonFont;
            _btnClose.Cursor = Cursors.Hand;
            _btnClose.UseVisualStyleBackColor = false;
            _btnClose.FlatAppearance.BorderColor = HeaderRed;
            _btnClose.Click += OnCloseClicked;

            _btnCopy.Text = "📋 Copy Details";
            _btnCopy.Width = 140;
            _btnCopy.Height = 32;
            _btnCopy.Dock = DockStyle.Left;
            _btnCopy.FlatStyle = FlatStyle.Flat;
            _btnCopy.BackColor = SecondaryButtonBack;
            _btnCopy.ForeColor = DetailSilver;
            _btnCopy.Font = _secondaryButtonFont;
            _btnCopy.Cursor = Cursors.Hand;
            _btnCopy.UseVisualStyleBackColor = false;
            _btnCopy.FlatAppearance.BorderColor = SecondaryButtonBorder;
            _btnCopy.Click += OnCopyClicked;

            _btnOpenLog.Text = "📄 Open Log File";
            _btnOpenLog.Width = 150;
            _btnOpenLog.Height = 32;
            _btnOpenLog.Left = 160;
            _btnOpenLog.Top = 9;
            _btnOpenLog.FlatStyle = FlatStyle.Flat;
            _btnOpenLog.BackColor = SecondaryButtonBack;
            _btnOpenLog.ForeColor = PathCyan;
            _btnOpenLog.Font = _secondaryButtonFont;
            _btnOpenLog.Cursor = Cursors.Hand;
            _btnOpenLog.UseVisualStyleBackColor = false;
            _btnOpenLog.Visible = !string.IsNullOrWhiteSpace(_savedLogPath) && File.Exists(_savedLogPath);
            _btnOpenLog.FlatAppearance.BorderColor = SecondaryButtonBorder;
            _btnOpenLog.Click += OnOpenLogClicked;

            _bottomBar.Controls.Add(_btnClose);
            _bottomBar.Controls.Add(_btnOpenLog);
            _bottomBar.Controls.Add(_btnCopy);

            Controls.Add(_rtbSummary);
            Controls.Add(_topBanner);
            Controls.Add(_bottomBar);

            AcceptButton = _btnClose;
            CancelButton = _btnClose;

            _rtbSummary.Rtf = BuildSummaryRtf(
                headline,
                destinationSummary,
                _savedLogPath,
                sessionOutcome,
                repairedActions,
                unrepairedIssues);
            _rtbSummary.SelectionStart = 0;
            _rtbSummary.SelectionLength = 0;
        }
        catch
        {
            DisposeOwnedResources();
            throw;
        }
        finally
        {
            ResumeLayout(performLayout: false);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ShowSummary.</summary>
    /// <param name="owner"><!-- scaffold -->Scaffold documentation for IWin32Window? parameter owner.</param>
    /// <param name="dialogTitle"><!-- scaffold -->Scaffold documentation for string parameter dialogTitle.</param>
    /// <param name="headline"><!-- scaffold -->Scaffold documentation for string parameter headline.</param>
    /// <param name="destinationSummary"><!-- scaffold -->Scaffold documentation for string parameter destinationSummary.</param>
    /// <param name="savedLogPath"><!-- scaffold -->Scaffold documentation for string? parameter savedLogPath.</param>
    /// <param name="repairedActions"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;RepairActionLog&gt; parameter repairedActions.</param>
    /// <param name="unrepairedIssues"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;UnrepairedIssueLog&gt; parameter unrepairedIssues.</param>
    public static void ShowSummary(
        IWin32Window? owner,
        string dialogTitle,
        string headline,
        string destinationSummary,
        string? savedLogPath,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues)
    {
        ShowSummary(
            owner,
            dialogTitle,
            headline,
            destinationSummary,
            savedLogPath,
            repairedActions,
            unrepairedIssues,
            sessionOutcome: null);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ShowSummary.</summary>
    /// <param name="owner"><!-- scaffold -->Scaffold documentation for IWin32Window? parameter owner.</param>
    /// <param name="dialogTitle"><!-- scaffold -->Scaffold documentation for string parameter dialogTitle.</param>
    /// <param name="headline"><!-- scaffold -->Scaffold documentation for string parameter headline.</param>
    /// <param name="destinationSummary"><!-- scaffold -->Scaffold documentation for string parameter destinationSummary.</param>
    /// <param name="savedLogPath"><!-- scaffold -->Scaffold documentation for string? parameter savedLogPath.</param>
    /// <param name="repairedActions"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;RepairActionLog&gt; parameter repairedActions.</param>
    /// <param name="unrepairedIssues"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;UnrepairedIssueLog&gt; parameter unrepairedIssues.</param>
    /// <param name="sessionOutcome"><!-- scaffold -->Scaffold documentation for RepairSessionOutcome? parameter sessionOutcome.</param>
    public static void ShowSummary(
        IWin32Window? owner,
        string dialogTitle,
        string headline,
        string destinationSummary,
        string? savedLogPath,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues,
        RepairSessionOutcome? sessionOutcome)
    {
        using RepairSummaryDialog dlg = new(
            dialogTitle,
            headline,
            destinationSummary,
            savedLogPath,
            sessionOutcome,
            repairedActions,
            unrepairedIssues);

        if (owner is not null)
            dlg.ShowDialog(owner);
        else
            dlg.ShowDialog();
    }

    private void OnCloseClicked(object? sender, EventArgs e) => Close();

    private void OnCopyClicked(object? sender, EventArgs e)
    {
        string summaryText = _rtbSummary.Text;
        if (string.IsNullOrEmpty(summaryText))
            return;

        try
        {
            Clipboard.SetText(summaryText);
            _btnCopy.Text = "✓ Copied!";
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            AppLogger.Warning($"Clipboard unavailable while copying repair summary: {ex.Message}");
        }
    }

    private void OnOpenLogClicked(object? sender, EventArgs e)
    {
        string? logPath = _savedLogPath;
        if (string.IsNullOrWhiteSpace(logPath) || !File.Exists(logPath))
            return;

        // The path comes from the output directory the operator typed, so it is validated as a
        // repair report and revealed in Explorer. It is never passed to the shell, which would
        // resolve it as a command, an executable or an environment-variable expansion.
        if (!RevealableReportExtensions.Contains(Path.GetExtension(logPath)))
        {
            AppLogger.Warning($"Refused to open '{logPath}': not a recognised repair report extension.");
            return;
        }

        try
        {
            ProcessStartInfo revealInfo = new()
            {
                FileName = "explorer.exe",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            revealInfo.ArgumentList.Add("/select,");
            revealInfo.ArgumentList.Add(logPath);

            using Process? explorerProcess = Process.Start(revealInfo);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            AppLogger.Warning($"Unable to reveal '{logPath}' in Explorer: {ex.Message}");
        }
    }

    private void DisposeOwnedResources()
    {
        _btnClose.Click -= OnCloseClicked;
        _btnCopy.Click -= OnCopyClicked;
        _btnOpenLog.Click -= OnOpenLogClicked;

        _btnClose.Dispose();
        _btnCopy.Dispose();
        _btnOpenLog.Dispose();
        _bottomBar.Dispose();
        _lblBanner.Dispose();
        _topBanner.Dispose();
        _rtbSummary.Dispose();

        _rtbBaseFont.Dispose();
        _bannerFont.Dispose();
        _primaryButtonFont.Dispose();
        _secondaryButtonFont.Dispose();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    /// <param name="disposing"><!-- scaffold -->Scaffold documentation for bool parameter disposing.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeOwnedResources();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Builds the complete colored, bold/regular summary report as a single RTF 1.5 payload
    /// so <see cref="RichTextBox"/> populates in one <c>EM_STREAMIN</c> pass with zero GDI font allocations.
    /// </summary>
    private static string BuildSummaryRtf(
        string headline,
        string destinationSummary,
        string? savedLogPath,
        RepairSessionOutcome? sessionOutcome,
        IReadOnlyList<RepairActionLog> repairedActions,
        IReadOnlyList<UnrepairedIssueLog> unrepairedIssues)
    {
        const int ColorHeaderRed = 1;
        const int ColorCrimsonAccent = 2;
        const int ColorStubGreen = 3;
        const int ColorSecurityOrange = 4;
        const int ColorPathCyan = 5;
        const int ColorWarningAmber = 6;
        const int ColorDetailSilver = 7;
        const int ColorDividerDarkRed = 8;

        // Half-point font sizes in RTF (\fs20 = 10pt, \fs21 = 10.5pt, \fs22 = 11pt)
        const int Size10Pt = 20;
        const int Size105Pt = 21;
        const int Size11Pt = 22;

        RepairActionLog[] completedActions = repairedActions.Where(static action => !action.WasRolledBack).ToArray();
        RepairActionLog[] rolledBackActions = repairedActions.Where(static action => action.WasRolledBack).ToArray();

        int repairedFileCount = completedActions
            .Select(static a => a.DestinationFile)
            .Distinct(PathComparer)
            .Count();

        int unrepairedFileCount = unrepairedIssues
            .Select(static u => u.FilePath)
            .Distinct(PathComparer)
            .Count();

        int estimatedCapacity = 1024 + (repairedActions.Count * 220) + (unrepairedIssues.Count * 240);
        StringBuilder rtf = new(estimatedCapacity);

        rtf.Append(@"{\rtf1\ansi\deff0");
        rtf.Append(@"{\fonttbl{\f0\fmodern\fprq1 Consolas;}}");
        rtf.Append(@"{\colortbl ;");
        AppendRtfColor(rtf, HeaderRed);
        AppendRtfColor(rtf, CrimsonAccent);
        AppendRtfColor(rtf, StubGreen);
        AppendRtfColor(rtf, SecurityOrange);
        AppendRtfColor(rtf, PathCyan);
        AppendRtfColor(rtf, WarningAmber);
        AppendRtfColor(rtf, DetailSilver);
        AppendRtfColor(rtf, DividerDarkRed);
        rtf.Append('}');
        rtf.Append(@"\viewkind4\uc1\pard\f0\fs20 ");

        const string BannerRule = "================================================================================";
        const string SubRule = "  ==============================================================================";
        const string FileDivider = "  ------------------------------------------------------------------------------";

        AppendLineSpan(rtf, BannerRule, ColorCrimsonAccent, bold: true, Size10Pt);

        string titleStamp = string.Create(
            CultureInfo.InvariantCulture,
            $"  {headline}  [{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC]");
        AppendLineSpan(rtf, titleStamp, ColorHeaderRed, bold: true, Size11Pt);

        AppendLineSpan(rtf, BannerRule, ColorCrimsonAccent, bold: true, Size10Pt);
        AppendLineSpan(rtf, $"  {destinationSummary}", ColorPathCyan, bold: true, Size10Pt);

        if (!string.IsNullOrWhiteSpace(savedLogPath))
        {
            AppendLineSpan(rtf, $"  Evaluation Log  : {savedLogPath}", ColorStubGreen, bold: true, Size10Pt);
        }

        string appliedSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"  Applied Actions : {completedActions.Length} across {repairedFileCount} file(s)");
        AppendLineSpan(rtf, appliedSummary, ColorHeaderRed, bold: true, Size10Pt);

        string unrepairedSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"  Un-Repaired     : {unrepairedIssues.Count} across {unrepairedFileCount} file(s)");
        AppendLineSpan(rtf, unrepairedSummary, ColorWarningAmber, bold: true, Size10Pt);

        AppendLineSpan(rtf, "  REPAIR OUTCOME", ColorHeaderRed, bold: true, Size105Pt);
        if (sessionOutcome is null)
        {
            AppendLineSpan(rtf, "  Post-repair verification metrics were not supplied.", ColorWarningAmber, bold: true, Size10Pt);
        }
        else
        {
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Evaluated findings                 : {sessionOutcome.EvaluatedFindingCount:N0}"), ColorDetailSilver, bold: false, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Applied corrections                : {sessionOutcome.AppliedCorrectionCount:N0}"), ColorDetailSilver, bold: false, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Corrections verified by re-audit    : {sessionOutcome.VerifiedCorrectionCount:N0}"), ColorStubGreen, bold: true, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Target finding still present        : {sessionOutcome.StillPresentCorrectionCount:N0}"), ColorWarningAmber, bold: true, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Verification unavailable            : {sessionOutcome.VerificationUnavailableCorrectionCount:N0}"), ColorWarningAmber, bold: true, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Corrections rolled back             : {sessionOutcome.RolledBackCorrectionCount:N0}"), ColorWarningAmber, bold: true, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Correction accuracy (verified / applied): {sessionOutcome.VerifiedCorrectionCount:N0}/{sessionOutcome.AppliedCorrectionCount:N0} ({FormatPercent(sessionOutcome.ActualCorrectionAccuracyRatePercent)})"), ColorHeaderRed, bold: true, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Actual file correction rate         : {sessionOutcome.FilesWithVerifiedCorrections:N0}/{sessionOutcome.CorrectionCandidateFileCount:N0} ({FormatPercent(sessionOutcome.ActualFileCorrectionRatePercent)})"), ColorPathCyan, bold: true, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  90% file correction target          : {FormatTargetStatus(sessionOutcome.Meets90PercentFileCorrectionTarget)}"), ColorHeaderRed, bold: true, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Marked fixable (context only)       : {sessionOutcome.MarkedFixableFindingCount:N0}"), ColorDetailSilver, bold: false, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Marked-fixable corrections verified : {sessionOutcome.VerifiedMarkedFixableFindingCount:N0}"), ColorDetailSilver, bold: false, Size10Pt);
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Files modified / rolled back       : {sessionOutcome.ModifiedFileCount:N0} / {sessionOutcome.RolledBackFileCount:N0}"), ColorDetailSilver, bold: false, Size10Pt);
            string? recordedBuildVerificationSummary = sessionOutcome.BuildVerificationSummary;
            bool buildVerificationSummaryMissing = string.IsNullOrWhiteSpace(recordedBuildVerificationSummary);
            string buildVerificationSummary = buildVerificationSummaryMissing
                ? (sessionOutcome.ModifiedFileCount > 0
                    ? "ERROR: modified files have no recorded verification result."
                    : "Not run; no modified files required verification.")
                : recordedBuildVerificationSummary ?? string.Empty;
            int buildVerificationColor = buildVerificationSummaryMissing &&
                                        sessionOutcome.ModifiedFileCount > 0
                ? ColorWarningAmber
                : ColorDetailSilver;
            AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                $"  Build verification                : {buildVerificationSummary}"), buildVerificationColor, bold: false, Size10Pt);

            if (sessionOutcome.UnaccountedMarkedFixableFindingCount > 0)
            {
                AppendLineSpan(rtf, string.Create(CultureInfo.InvariantCulture,
                    $"  Findings without a terminal outcome: {sessionOutcome.UnaccountedMarkedFixableFindingCount:N0}"), ColorWarningAmber, bold: true, Size10Pt);
            }
        }

        AppendLineSpan(rtf, RepairSessionOutcome.FindingsDisclaimer, ColorWarningAmber, bold: false, Size10Pt);

        AppendLineSpan(rtf, BannerRule, ColorCrimsonAccent, bold: true, Size10Pt);
        rtf.Append(@"\par ");

        // SECTION 1: APPLIED
        string section1Header = string.Create(
            CultureInfo.InvariantCulture,
            $"  [1] APPLIED ACTIONS ({completedActions.Length})");
        AppendLineSpan(rtf, section1Header, ColorStubGreen, bold: true, Size105Pt);
        AppendLineSpan(rtf, SubRule, ColorCrimsonAccent, bold: true, Size10Pt);

        if (completedActions.Length == 0)
        {
            AppendLineSpan(rtf, "  No correction actions remained applied.", ColorDetailSilver, bold: true, Size10Pt);
            rtf.Append(@"\par ");
        }
        else
        {
            var groupedByFile = completedActions
                .GroupBy(static a => a.DestinationFile, PathComparer)
                .OrderBy(static g => g.Key, PathComparer);

            foreach (var fileGroup in groupedByFile)
            {
                AppendSpan(rtf, "  FILE: ", ColorHeaderRed, bold: true, Size10Pt);
                AppendLineSpan(rtf, fileGroup.Key, ColorPathCyan, bold: true, Size10Pt);
                AppendLineSpan(rtf, FileDivider, ColorDividerDarkRed, bold: false, Size10Pt);

                foreach (RepairActionLog item in fileGroup.OrderBy(static x => x.LineNumber))
                {
                    int ruleColorIndex = item.RuleId switch
                    {
                        "STUB001" or "RCS1079" or "MA0025" or "S1135" => ColorStubGreen,
                        _ when item.RuleId.StartsWith("SEC", StringComparison.OrdinalIgnoreCase) => ColorSecurityOrange,
                        _ => ColorHeaderRed
                    };

                    string timeAndLine = string.Create(
                        CultureInfo.InvariantCulture,
                        $"    [{item.Timestamp:HH:mm:ss}] Line {item.LineNumber,4} ");
                    AppendSpan(rtf, timeAndLine, ColorDetailSilver, bold: true, Size10Pt);
                    AppendSpan(rtf, $"[{item.RuleId}] ", ruleColorIndex, bold: true, Size10Pt);
                    AppendLineSpan(rtf, item.Summary, ColorHeaderRed, bold: true, Size10Pt);

                    if (!string.IsNullOrWhiteSpace(item.Detail))
                    {
                        AppendLineSpan(rtf, $"                      -> {item.Detail}", ColorDetailSilver, bold: false, Size10Pt);
                    }
                }

                rtf.Append(@"\par ");
            }
        }

        string rolledBackHeader = string.Create(
            CultureInfo.InvariantCulture,
            $"  [2] ROLLED-BACK ACTIONS ({rolledBackActions.Length})");
        AppendLineSpan(rtf, rolledBackHeader, ColorWarningAmber, bold: true, Size105Pt);
        AppendLineSpan(rtf, SubRule, ColorCrimsonAccent, bold: true, Size10Pt);

        if (rolledBackActions.Length == 0)
        {
            AppendLineSpan(rtf, "  No repair actions were rolled back.", ColorDetailSilver, bold: false, Size10Pt);
        }
        else
        {
            foreach (var fileGroup in rolledBackActions
                .GroupBy(static action => action.DestinationFile, PathComparer)
                .OrderBy(static group => group.Key, PathComparer))
            {
                AppendSpan(rtf, "  RESTORED FILE: ", ColorWarningAmber, bold: true, Size10Pt);
                AppendLineSpan(rtf, fileGroup.Key, ColorPathCyan, bold: true, Size10Pt);

                foreach (RepairActionLog item in fileGroup.OrderBy(static action => action.LineNumber))
                {
                    AppendLineSpan(rtf,
                        string.Create(CultureInfo.InvariantCulture, $"    [{item.RuleId}] {item.Summary}"),
                        ColorDetailSilver,
                        bold: false,
                        Size10Pt);
                }
            }
        }

        // SECTION 3: UN-REPAIRED FOR EVALUATION
        string section2Header = string.Create(
            CultureInfo.InvariantCulture,
            $"  [3] UN-REPAIRED ISSUES FOR EVALUATION ({unrepairedIssues.Count})");
        AppendLineSpan(rtf, section2Header, ColorWarningAmber, bold: true, Size105Pt);
        AppendLineSpan(rtf, SubRule, ColorCrimsonAccent, bold: true, Size10Pt);

        if (unrepairedIssues.Count == 0)
        {
            AppendLineSpan(rtf, "  No unresolved items were logged for this session.", ColorDetailSilver, bold: false, Size10Pt);
        }
        else
        {
            var byRule = unrepairedIssues
                .GroupBy(static u => new UnrepairedRuleGroupKey(u.RuleId, u.Category, u.SkipReason))
                .OrderByDescending(static g => g.Count())
                .ThenBy(static g => g.Key.RuleId, StringComparer.OrdinalIgnoreCase);

            foreach (var r in byRule)
            {
                string ruleBadge = string.Create(CultureInfo.InvariantCulture, $"    • [{r.Key.RuleId,-10}] ");
                string countBadge = string.Create(CultureInfo.InvariantCulture, $"({r.Count(),3}x) ");
                AppendSpan(rtf, ruleBadge, ColorWarningAmber, bold: true, Size10Pt);
                AppendSpan(rtf, countBadge, ColorDetailSilver, bold: true, Size10Pt);
                AppendLineSpan(rtf, $"{r.Key.Category} — {r.Key.SkipReason}", ColorHeaderRed, bold: true, Size10Pt);
            }

            rtf.Append(@"\par ");
            AppendLineSpan(rtf, "  Itemized Un-Repaired Locations:", ColorHeaderRed, bold: true, Size10Pt);

            foreach (UnrepairedIssueLog u in unrepairedIssues
                .OrderBy(static x => x.FilePath, PathComparer)
                .ThenBy(static x => x.LineNumber))
            {
                string stamp = string.Create(CultureInfo.InvariantCulture, $"    [{u.Timestamp:HH:mm:ss}] ");
                string location = string.Create(CultureInfo.InvariantCulture, $"{u.FilePath}:L{u.LineNumber}");

                AppendSpan(rtf, stamp, ColorDetailSilver, bold: false, Size10Pt);
                AppendSpan(rtf, $"[{u.RuleId}] ", ColorWarningAmber, bold: true, Size10Pt);
                AppendLineSpan(rtf, location, ColorPathCyan, bold: true, Size10Pt);
                AppendLineSpan(rtf, $"      Issue  : {u.Description}", ColorHeaderRed, bold: true, Size10Pt);
                AppendLineSpan(rtf, $"      Marked fixable: {(u.IsFixable ? "Yes" : "No")}", ColorDetailSilver, bold: false, Size10Pt);
                AppendLineSpan(rtf, $"      Reason : {u.SkipReason}", ColorDetailSilver, bold: false, Size10Pt);
            }
        }

        rtf.Append('}');
        return rtf.ToString();
    }

    private static string FormatPercent(double? percent) =>
        percent.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"{percent.Value:F1}%")
            : "N/A (zero denominator)";

    private static string FormatTargetStatus(bool? targetMet) => targetMet switch
    {
        true => "MET",
        false => "NOT MET",
        null => "N/A (no applied correction files)"
    };

    private static void AppendRtfColor(StringBuilder rtf, Color color)
    {
        rtf.Append(
            CultureInfo.InvariantCulture,
            $@"\red{color.R}\green{color.G}\blue{color.B};");
    }

    private static void AppendSpan(StringBuilder rtf, string text, int colorIndex, bool bold, int halfPointSize)
    {
        rtf.Append(CultureInfo.InvariantCulture, $@"\cf{colorIndex}\fs{halfPointSize}");
        rtf.Append(bold ? @"\b " : @"\b0 ");
        AppendRtfEscaped(rtf, text);
    }

    private static void AppendLineSpan(StringBuilder rtf, string text, int colorIndex, bool bold, int halfPointSize)
    {
        AppendSpan(rtf, text, colorIndex, bold, halfPointSize);
        rtf.Append(@"\par ");
    }

    private static void AppendRtfEscaped(StringBuilder rtf, string text)
    {
        foreach (char c in text)
        {
            switch (c)
            {
                case '\\':
                    rtf.Append(@"\\");
                    break;
                case '{':
                    rtf.Append(@"\{");
                    break;
                case '}':
                    rtf.Append(@"\}");
                    break;
                case '\r':
                    break;
                case '\n':
                    rtf.Append(@"\par ");
                    break;
                default:
                    if (c <= 0x7F)
                    {
                        rtf.Append(c);
                    }
                    else
                    {
                        rtf.Append(CultureInfo.InvariantCulture, $@"\u{(short)c}?");
                    }
                    break;
            }
        }
    }

    private readonly record struct UnrepairedRuleGroupKey(string RuleId, string Category, string SkipReason);
}