using BlackStarHydra360.Core.Enums;
using BlackStarHydra360.Model;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace BlackStarHydra360.Theme;

/// <summary>
/// Side-by-side syntax-highlighted diff preview dialog for inspecting proposed Roslyn repairs
/// (or inspecting exact source context for manual-review findings) before writing changes to disk.
/// Uses single-pass RTF 1.5 rendering, zero-.Lines scrolling, and deterministic GDI/control disposal.
/// </summary>
public sealed class UnifiedDiffDialog : Form
{
    private const string DialogTitlePrefix = "Hydra Diff Preview";
    private const string BeforeHeader = "BEFORE (Original Source)";
    private const string AfterHeaderFix = "AFTER (Proposed Roslyn AST Fix)";
    private const string AfterHeaderAudit = "MANUAL REVIEW (No Automated AST Rewrite — Target Line Highlighted)";
    private const string ApplyButtonText = "⚡ Apply This Fix Now";
    private const string AuditButtonText = "Manual Fix Only";
    private const string CloseButtonText = "Close Preview";
    private const string UiFontFamily = "Segoe UI Semibold";

    private const int DefaultDialogWidth = 1160;
    private const int DefaultDialogHeight = 720;
    private const int MinDialogWidth = 860;
    private const int MinDialogHeight = 520;
    private const int DefaultSplitterDistance = 570;
    private const int HeaderHeight = 52;
    private const int PaneHeaderHeight = 26;
    private const int FooterHeight = 48;
    private const int ApplyButtonWidth = 180;
    private const int CloseButtonWidth = 130;
    private const int ActionButtonHeight = 32;

    private static readonly Color BeforeRemovedBack = Color.FromArgb(48, 18, 22);
    private static readonly Color BeforeTargetBack = Color.FromArgb(46, 36, 16);
    private static readonly Color AfterAddedBack = Color.FromArgb(16, 44, 28);
    private static readonly Color AfterTargetBack = Color.FromArgb(16, 36, 48);

    private readonly int _focusLine;
    private readonly bool _hasAutomatedFix;
    private readonly int _initialTargetLine;

    private readonly RichTextBox _rtbBefore;
    private readonly RichTextBox _rtbAfter;
    private readonly Label _lblBeforeHeader;
    private readonly Label _lblAfterHeader;
    private readonly SplitContainer _splitContainer;
    private readonly Label _lblHeader;
    private readonly Panel _footerPanel;
    private readonly Button _btnApply;
    private readonly Button _btnClose;

    private readonly Font _headerFont;
    private readonly Font _paneFont;

    /// <summary><!-- scaffold -->Scaffold documentation for property ApplyRequested.</summary>
    public bool ApplyRequested { get; private set; }

    /// <summary><!-- scaffold -->Scaffold documentation for constructor UnifiedDiffDialog.</summary>
    /// <param name="issue"><!-- scaffold -->Scaffold documentation for IssueModel parameter issue.</param>
    /// <param name="originalCode"><!-- scaffold -->Scaffold documentation for string parameter originalCode.</param>
    /// <param name="proposedCode"><!-- scaffold -->Scaffold documentation for string parameter proposedCode.</param>
    /// <param name="fixSummary"><!-- scaffold -->Scaffold documentation for string parameter fixSummary.</param>
    /// <param name="hasAutomatedFix"><!-- scaffold -->Scaffold documentation for bool parameter hasAutomatedFix.</param>
    public UnifiedDiffDialog(
        IssueModel issue,
        string originalCode,
        string proposedCode,
        string fixSummary,
        bool hasAutomatedFix = true)
    {
        ArgumentNullException.ThrowIfNull(issue);
        ArgumentNullException.ThrowIfNull(originalCode);
        ArgumentNullException.ThrowIfNull(proposedCode);
        ArgumentNullException.ThrowIfNull(fixSummary);

        _focusLine = issue.LineNumber;
        _hasAutomatedFix = hasAutomatedFix;

        SuspendLayout();

        _headerFont = new Font(UiFontFamily, 9.5f, FontStyle.Regular, GraphicsUnit.Point);
        _paneFont = new Font(UiFontFamily, 9f, FontStyle.Regular, GraphicsUnit.Point);

        try
        {
            string fileName = Path.GetFileName(issue.FilePath);
            Text = string.Create(
                CultureInfo.InvariantCulture,
                $"{DialogTitlePrefix} — [{issue.RuleId}] {fileName} (Line {_focusLine})");
            Size = new Size(DefaultDialogWidth, DefaultDialogHeight);
            MinimumSize = new Size(MinDialogWidth, MinDialogHeight);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            DarkTheme.ApplyToForm(this);

            _lblHeader = BuildHeader(issue, fixSummary);
            _rtbBefore = CreateCodeBox();
            _rtbAfter = CreateCodeBox();
            _lblBeforeHeader = CreatePaneHeader(BeforeHeader, DarkTheme.AccentRedBright);
            _lblAfterHeader = CreatePaneHeader(
                _hasAutomatedFix ? AfterHeaderFix : AfterHeaderAudit,
                _hasAutomatedFix ? DarkTheme.AccentGreen : DarkTheme.AccentOrange);
            _splitContainer = BuildSplit(_rtbBefore, _lblBeforeHeader, _rtbAfter, _lblAfterHeader);
            _footerPanel = BuildFooter(out _btnApply, out _btnClose);

            AcceptButton = _hasAutomatedFix ? _btnApply : _btnClose;
            CancelButton = _btnClose;

            // Order matters for WinForms dock layout: Fill first, then Top, then Bottom.
            Controls.Add(_splitContainer);
            Controls.Add(_lblHeader);
            Controls.Add(_footerPanel);

            _initialTargetLine = RenderSideBySideDiff(originalCode, proposedCode, _focusLine, _hasAutomatedFix);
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

    /// <summary><!-- scaffold -->Scaffold documentation for method OnShown.</summary>
    /// <param name="e"><!-- scaffold -->Scaffold documentation for EventArgs parameter e.</param>
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ScrollToLine(_rtbBefore, _initialTargetLine);
        ScrollToLine(_rtbAfter, _initialTargetLine);
    }

    private Label BuildHeader(IssueModel issue, string fixSummary) =>
        new()
        {
            Dock = DockStyle.Top,
            Height = HeaderHeight,
            Padding = new Padding(12, 8, 12, 4),
            ForeColor = _hasAutomatedFix ? DarkTheme.AccentCyan : DarkTheme.AccentOrange,
            Font = _headerFont,
            Text = $"Rule [{issue.RuleId}] • {fixSummary}\nFile: {issue.FilePath}",
        };

    private static SplitContainer BuildSplit(
        RichTextBox before,
        Label beforeHeader,
        RichTextBox after,
        Label afterHeader)
    {
        SplitContainer split = new()
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterDistance = DefaultSplitterDistance,
            BackColor = DarkTheme.BorderColor,
        };

        split.Panel1.Controls.Add(before);
        split.Panel1.Controls.Add(beforeHeader);

        split.Panel2.Controls.Add(after);
        split.Panel2.Controls.Add(afterHeader);

        return split;
    }

    private Panel BuildFooter(out Button apply, out Button close)
    {
        Panel footer = new()
        {
            Dock = DockStyle.Bottom,
            Height = FooterHeight,
            BackColor = DarkTheme.BackgroundSecondary,
            Padding = new Padding(12, 8, 12, 8),
        };

        apply = new Button
        {
            Text = _hasAutomatedFix ? ApplyButtonText : AuditButtonText,
            Width = ApplyButtonWidth,
            Height = ActionButtonHeight,
            Dock = DockStyle.Right,
            Enabled = _hasAutomatedFix,
        };
        if (_hasAutomatedFix) DarkTheme.ApplyToPrimaryButton(apply);
        else DarkTheme.ApplyToButton(apply);
        apply.Click += OnApplyClicked;

        close = new Button
        {
            Text = CloseButtonText,
            Width = CloseButtonWidth,
            Height = ActionButtonHeight,
            Dock = DockStyle.Right,
            DialogResult = DialogResult.Cancel,
        };
        DarkTheme.ApplyToButton(close);
        close.Click += OnCloseClicked;

        footer.Controls.Add(apply);
        footer.Controls.Add(close);
        return footer;
    }

    private void OnApplyClicked(object? sender, EventArgs e)
    {
        ApplyRequested = true;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void OnCloseClicked(object? sender, EventArgs e)
    {
        DialogResult = DialogResult.Cancel;
        Close();
    }

    private Label CreatePaneHeader(string title, Color accent) =>
        new()
        {
            Dock = DockStyle.Top,
            Height = PaneHeaderHeight,
            BackColor = DarkTheme.BackgroundElevated,
            ForeColor = accent,
            Font = _paneFont,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(8, 0, 0, 0),
            Text = title,
        };

    private static RichTextBox CreateCodeBox()
    {
        RichTextBox rtb = new()
        {
            Dock = DockStyle.Fill,
            WordWrap = false,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Both,
        };
        DarkTheme.ApplyToRichTextBox(rtb);
        return rtb;
    }

    private int RenderSideBySideDiff(string before, string after, int focusLine, bool hasAutomatedFix)
    {
        List<Range> oldRanges = CollectLineRanges(before.AsSpan());
        List<Range> newRanges = CollectLineRanges(after.AsSpan());

        ReadOnlySpan<char> beforeSpan = before.AsSpan();
        ReadOnlySpan<char> afterSpan = after.AsSpan();

        Dictionary<string, int> oldCounts = BuildLineFrequencyMap(beforeSpan, oldRanges);
        Dictionary<string, int> newCounts = BuildLineFrequencyMap(afterSpan, newRanges);

        // Compute net unmatched line budgets so duplicate lines (such as '}' or 'return;') are highlighted accurately
        Dictionary<string, int> remainingInNewForOld = new(newCounts, StringComparer.Ordinal);
        Dictionary<string, int> remainingInOldForNew = new(oldCounts, StringComparer.Ordinal);

        int firstDiffLine = -1;
        int focusZeroBased = Math.Max(0, focusLine - 1);

        _rtbBefore.Rtf = BuildPaneRtf(
            beforeSpan,
            oldRanges,
            counterpartBudget: remainingInNewForOld,
            hasAutomatedFix,
            focusZeroBased,
            ref firstDiffLine,
            defaultBack: _rtbBefore.BackColor,
            diffFore: DarkTheme.AccentRedBright,
            targetFore: DarkTheme.AccentOrange,
            diffBack: BeforeRemovedBack,
            targetBack: BeforeTargetBack);

        _rtbAfter.Rtf = BuildPaneRtf(
            afterSpan,
            newRanges,
            counterpartBudget: remainingInOldForNew,
            hasAutomatedFix,
            focusZeroBased,
            ref firstDiffLine,
            defaultBack: _rtbAfter.BackColor,
            diffFore: DarkTheme.AccentGreen,
            targetFore: DarkTheme.AccentCyan,
            diffBack: AfterAddedBack,
            targetBack: AfterTargetBack);

        return firstDiffLine >= 0 ? firstDiffLine : focusZeroBased;
    }

    private static Dictionary<string, int> BuildLineFrequencyMap(ReadOnlySpan<char> source, List<Range> ranges)
    {
        Dictionary<string, int> map = new(ranges.Count, StringComparer.Ordinal);
        foreach (Range r in ranges)
        {
            ReadOnlySpan<char> trimmedSpan = source[r].TrimEnd('\r').Trim();
            if (trimmedSpan.Length == 0)
                continue;

            string trimmed = trimmedSpan.ToString();
            map[trimmed] = map.TryGetValue(trimmed, out int count) ? count + 1 : 1;
        }
        return map;
    }

    private static List<Range> CollectLineRanges(ReadOnlySpan<char> text)
    {
        int estimatedLines = Math.Max(16, (text.Length / 40) + 1);
        List<Range> ranges = new(estimatedLines);
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                ranges.Add(new Range(start, i));
                start = i + 1;
            }
        }
        if (start <= text.Length)
            ranges.Add(new Range(start, text.Length));
        return ranges;
    }

    /// <summary>
    /// Builds the entire syntax/diff-highlighted code pane as a single RTF 1.5 string
    /// so <see cref="RichTextBox"/> populates in a single <c>EM_STREAMIN</c> pass.
    /// </summary>
    private static string BuildPaneRtf(
        ReadOnlySpan<char> source,
        List<Range> ranges,
        Dictionary<string, int> counterpartBudget,
        bool hasAutomatedFix,
        int focusZeroBased,
        ref int firstDiffLine,
        Color defaultBack,
        Color diffFore,
        Color targetFore,
        Color diffBack,
        Color targetBack)
    {
        // Color table indices (1-based in RTF)
        const int ForeDimIndex = 1;
        const int ForeDiffIndex = 2;
        const int ForeTargetIndex = 3;
        const int BackDefaultIndex = 4;
        const int BackDiffIndex = 5;
        const int BackTargetIndex = 6;

        int estimatedCapacity = 256 + source.Length + (ranges.Count * 36);
        StringBuilder rtf = new(estimatedCapacity);

        rtf.Append(@"{\rtf1\ansi\deff0");
        rtf.Append(@"{\fonttbl{\f0\fmodern\fprq1 Consolas;}}");
        rtf.Append(@"{\colortbl ;");
        AppendRtfColor(rtf, DarkTheme.TextDim);
        AppendRtfColor(rtf, diffFore);
        AppendRtfColor(rtf, targetFore);
        AppendRtfColor(rtf, defaultBack);
        AppendRtfColor(rtf, diffBack);
        AppendRtfColor(rtf, targetBack);
        rtf.Append('}');
        rtf.Append(@"\viewkind4\uc1\pard\f0\fs17 ");

        for (int i = 0; i < ranges.Count; i++)
        {
            ReadOnlySpan<char> rawLine = source[ranges[i]].TrimEnd('\r');
            ReadOnlySpan<char> trimmedSpan = rawLine.Trim();
            bool isTarget = !hasAutomatedFix && i == focusZeroBased;

            bool isHighlighted = false;
            if (hasAutomatedFix && trimmedSpan.Length > 0)
            {
                string trimmedKey = trimmedSpan.ToString();
                if (counterpartBudget.TryGetValue(trimmedKey, out int remaining) && remaining > 0)
                {
                    counterpartBudget[trimmedKey] = remaining - 1;
                }
                else
                {
                    isHighlighted = true;
                }
            }

            if (isHighlighted && firstDiffLine < 0)
                firstDiffLine = i;

            int foreIdx = isHighlighted ? ForeDiffIndex : isTarget ? ForeTargetIndex : ForeDimIndex;
            int backIdx = isHighlighted ? BackDiffIndex : isTarget ? BackTargetIndex : BackDefaultIndex;

            rtf.Append(CultureInfo.InvariantCulture, $@"\cf{foreIdx}\highlight{backIdx} ");
            rtf.Append(CultureInfo.InvariantCulture, $"{i + 1,4} | ");
            AppendRtfEscaped(rtf, rawLine);
            rtf.Append(@"\par ");
        }

        rtf.Append('}');
        return rtf.ToString();
    }

    private static void AppendRtfColor(StringBuilder rtf, Color color)
    {
        rtf.Append(
            CultureInfo.InvariantCulture,
            $@"\red{color.R}\green{color.G}\blue{color.B};");
    }

    private static void AppendRtfEscaped(StringBuilder rtf, ReadOnlySpan<char> text)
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
                case '\n':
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

    /// <summary>
    /// Scrolls <paramref name="rtb"/> to <paramref name="lineIndex"/> without invoking <c>rtb.Lines</c>
    /// (which would allocate a full document <see cref="string"/> array on the heap).
    /// </summary>
    private static void ScrollToLine(RichTextBox rtb, int lineIndex)
    {
        int textLength = rtb.TextLength;
        if (textLength <= 0)
            return;

        int maxLine = Math.Max(0, rtb.GetLineFromCharIndex(textLength));
        int clamped = Math.Clamp(lineIndex, 0, maxLine);
        int contextStartLine = Math.Max(0, clamped - 4);
        int charIndex = rtb.GetFirstCharIndexFromLine(contextStartLine);
        if (charIndex >= 0)
        {
            rtb.SelectionStart = charIndex;
            rtb.SelectionLength = 0;
            rtb.ScrollToCaret();
        }
    }

    private void DisposeOwnedResources()
    {
        if (_btnApply is not null)
        {
            _btnApply.Click -= OnApplyClicked;
            _btnApply.Dispose();
        }

        if (_btnClose is not null)
        {
            _btnClose.Click -= OnCloseClicked;
            _btnClose.Dispose();
        }

        _footerPanel?.Dispose();
        _lblBeforeHeader?.Dispose();
        _lblAfterHeader?.Dispose();
        _rtbBefore?.Dispose();
        _rtbAfter?.Dispose();
        _splitContainer?.Dispose();
        _lblHeader?.Dispose();

        _headerFont.Dispose();
        _paneFont.Dispose();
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
}

/// <summary>Isolated native interop surface — placed after <see cref="UnifiedDiffDialog"/> so the WinForms designer resolves the Form first.</summary>
internal static partial class NativeMethods
{
    private const string User32Dll = "user32.dll";
    private const string SendMessageEntryPoint = "SendMessageW";

    [LibraryImport(User32Dll, EntryPoint = SendMessageEntryPoint)]
    private static partial nint SendMessage(nint hWnd, WindowMessage msg, nint wParam, nint lParam);

    /// <summary>Batches control redraws. Safe to call on a control that has no handle yet.</summary>
    internal static void SetRedraw(Control control, bool enable)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (!control.IsHandleCreated)
            return;

        _ = SendMessage(
            control.Handle,
            WindowMessage.SetRedraw,
            enable ? (nint)RedrawState.Enable : (nint)RedrawState.Disable,
            0);

        if (enable)
            control.Invalidate();
    }
}