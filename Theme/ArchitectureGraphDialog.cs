using BlackStarHydra360.Auditors;
using System.Globalization;
using System.Text;

namespace BlackStarHydra360.Theme;

/// <summary>
/// Interactive Clean Architecture layer & namespace dependency matrix visualizer
/// with circular reference detection, single-pass RTF rendering, and deterministic GDI cleanup.
/// </summary>
public sealed class ArchitectureGraphDialog : Form
{
    private readonly Font _headerFont;
    private readonly Label _headerLabel;
    private readonly RichTextBox _rtbGraph;
    private readonly Panel _footerPanel;
    private readonly Button _btnClose;

    /// <summary><!-- scaffold -->Scaffold documentation for constructor ArchitectureGraphDialog.</summary>
    /// <param name="projectDir"><!-- scaffold -->Scaffold documentation for string parameter projectDir.</param>
    /// <param name="report"><!-- scaffold -->Scaffold documentation for CleanArchitectureRefactor.DependencyGraphReport parameter report.</param>
    public ArchitectureGraphDialog(string projectDir, CleanArchitectureRefactor.DependencyGraphReport report)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDir);
        ArgumentNullException.ThrowIfNull(report);

        string cleanDir = Path.TrimEndingDirectorySeparator(projectDir.Trim());
        string projectName = Path.GetFileName(cleanDir);
        if (string.IsNullOrEmpty(projectName))
            projectName = cleanDir;

        SuspendLayout();

        _headerFont = new Font("Segoe UI Semibold", 10.5f, FontStyle.Regular, GraphicsUnit.Point);
        _headerLabel = new Label();
        _rtbGraph = new RichTextBox();
        _footerPanel = new Panel();
        _btnClose = new Button();

        try
        {
            Text = $"Hydra Architecture Dependency Graph — {projectName}";
            Size = new Size(980, 660);
            MinimumSize = new Size(640, 420);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            KeyPreview = true;
            CancelButton = _btnClose;
            DarkTheme.ApplyToForm(this);

            int cycleCount = report.CircularCycles.Count;
            int nodeCount = report.Nodes.Count;

            _headerLabel.Dock = DockStyle.Top;
            _headerLabel.Height = 44;
            _headerLabel.Padding = new Padding(12, 10, 12, 4);
            _headerLabel.ForeColor = cycleCount > 0 ? DarkTheme.AccentRedBright : DarkTheme.AccentGreen;
            _headerLabel.Font = _headerFont;
            _headerLabel.Text = cycleCount > 0
                ? string.Create(
                    CultureInfo.InvariantCulture,
                    $"⚠ Detected {cycleCount} circular / layer-violation dependency edge(s) across {nodeCount} namespaces")
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"✅ Clean Dependency Graph — 0 circular cycles detected across {nodeCount} namespaces");

            _rtbGraph.Dock = DockStyle.Fill;
            _rtbGraph.WordWrap = false;
            _rtbGraph.ReadOnly = true;
            _rtbGraph.DetectUrls = false;
            DarkTheme.ApplyToRichTextBox(_rtbGraph);
            _rtbGraph.Rtf = BuildGraphRtf(report);

            _footerPanel.Dock = DockStyle.Bottom;
            _footerPanel.Height = 46;
            _footerPanel.BackColor = DarkTheme.BackgroundSecondary;
            _footerPanel.Padding = new Padding(12, 8, 12, 8);

            _btnClose.Text = "Close Visualizer";
            _btnClose.Width = 140;
            _btnClose.Height = 30;
            _btnClose.Dock = DockStyle.Right;
            _btnClose.DialogResult = DialogResult.Cancel;
            DarkTheme.ApplyToButton(_btnClose);
            _btnClose.Click += OnCloseClicked;

            _footerPanel.Controls.Add(_btnClose);

            Controls.Add(_rtbGraph);
            Controls.Add(_headerLabel);
            Controls.Add(_footerPanel);
        }
        catch
        {
            _btnClose.Click -= OnCloseClicked;
            _btnClose.Dispose();
            _footerPanel.Dispose();
            _rtbGraph.Dispose();
            _headerLabel.Dispose();
            _headerFont.Dispose();
            throw;
        }
        finally
        {
            ResumeLayout(performLayout: false);
        }
    }

    private void OnCloseClicked(object? sender, EventArgs e) => Close();

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    /// <param name="disposing"><!-- scaffold -->Scaffold documentation for bool parameter disposing.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _btnClose.Click -= OnCloseClicked;
            _btnClose.Dispose();
            _footerPanel.Dispose();
            _rtbGraph.Dispose();
            _headerLabel.Dispose();
            _headerFont.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Builds the entire colored dependency matrix as a single RTF 1.5 payload so
    /// <see cref="RichTextBox"/> populates in one <c>EM_STREAMIN</c> pass without per-line Win32 message overhead.
    /// </summary>
    private static string BuildGraphRtf(CleanArchitectureRefactor.DependencyGraphReport report)
    {
        const int ColorCyan = 1;
        const int ColorBlue = 2;
        const int ColorDim = 3;
        const int ColorSecondary = 4;
        const int ColorRed = 5;

        HashSet<DirectedEdge> violatingEdges = BuildViolatingEdgeIndex(report);

        int estimatedCapacity = 512 + (report.Nodes.Count * 192) + (report.CircularCycles.Count * 96);
        StringBuilder rtf = new(estimatedCapacity);

        rtf.Append(@"{\rtf1\ansi\deff0");
        rtf.Append(@"{\fonttbl{\f0\fmodern\fprq1 Consolas;}}");
        rtf.Append(@"{\colortbl ;");
        AppendRtfColor(rtf, DarkTheme.AccentCyan);
        AppendRtfColor(rtf, DarkTheme.AccentBlue);
        AppendRtfColor(rtf, DarkTheme.TextDim);
        AppendRtfColor(rtf, DarkTheme.TextSecondary);
        AppendRtfColor(rtf, DarkTheme.AccentRedBright);
        rtf.Append('}');
        rtf.Append(@"\viewkind4\uc1\pard\f0\fs19 ");

        AppendColoredLine(rtf, ColorCyan, "=== NAMESPACE & CLEAN ARCHITECTURE LAYER DEPENDENCIES ===");
        rtf.Append(@"\par ");

        foreach (var node in report.Nodes.OrderBy(static n => n.Namespace, StringComparer.Ordinal))
        {
            string nodeHeader = string.Create(
                CultureInfo.InvariantCulture,
                $"[{node.Layer}] {node.Namespace} ({node.FileCount} file(s))");
            AppendColoredLine(rtf, ColorBlue, nodeHeader);

            if (node.Dependencies.Count is 0)
            {
                AppendColoredLine(rtf, ColorDim, "    +-- (no internal dependencies)");
            }
            else
            {
                foreach (string dep in node.Dependencies.OrderBy(static d => d, StringComparer.Ordinal))
                {
                    bool isViolation = violatingEdges.Contains(new DirectedEdge(node.Namespace, dep));
                    if (isViolation)
                    {
                        AppendColoredLine(rtf, ColorRed, $"    +-- [!] VIOLATION / CYCLE -> {dep}");
                    }
                    else
                    {
                        AppendColoredLine(rtf, ColorSecondary, $"    +-- -> {dep}");
                    }
                }
            }

            rtf.Append(@"\par ");
        }

        if (report.CircularCycles.Count > 0)
        {
            AppendColoredLine(rtf, ColorRed, "=== DETECTED CYCLES & LAYER INVERSIONS ===");
            foreach (string cycle in report.CircularCycles)
            {
                AppendColoredLine(rtf, ColorRed, $"  * {cycle}");
            }
        }

        rtf.Append('}');
        return rtf.ToString();
    }

    private static HashSet<DirectedEdge> BuildViolatingEdgeIndex(CleanArchitectureRefactor.DependencyGraphReport report)
    {
        HashSet<DirectedEdge> edges = [];
        if (report.CircularCycles.Count is 0)
            return edges;

        foreach (var node in report.Nodes)
        {
            foreach (string dep in node.Dependencies)
            {
                foreach (string cycle in report.CircularCycles)
                {
                    if (ContainsExactDirectedEdge(cycle, node.Namespace, dep))
                    {
                        edges.Add(new DirectedEdge(node.Namespace, dep));
                        break;
                    }
                }
            }
        }

        return edges;
    }

    private static bool ContainsExactDirectedEdge(string cycleText, string sourceNamespace, string targetNamespace)
    {
        if (string.IsNullOrEmpty(cycleText) ||
            string.IsNullOrEmpty(sourceNamespace) ||
            string.IsNullOrEmpty(targetNamespace))
        {
            return false;
        }

        // Match exact namespace token boundaries around "->" / "→" so "Core" does not falsely match "Core.Caching".
        int searchStart = 0;
        while (searchStart < cycleText.Length)
        {
            int srcIdx = cycleText.IndexOf(sourceNamespace, searchStart, StringComparison.Ordinal);
            if (srcIdx < 0)
                return false;

            int afterSrc = srcIdx + sourceNamespace.Length;
            bool leftBoundaryOk = srcIdx == 0 || !IsNamespaceChar(cycleText[srcIdx - 1]);
            bool rightBoundaryOk = afterSrc == cycleText.Length || !IsNamespaceChar(cycleText[afterSrc]);

            if (leftBoundaryOk && rightBoundaryOk)
            {
                int dstIdx = cycleText.IndexOf(targetNamespace, afterSrc, StringComparison.Ordinal);
                if (dstIdx > afterSrc)
                {
                    int afterDst = dstIdx + targetNamespace.Length;
                    bool dstLeftOk = !IsNamespaceChar(cycleText[dstIdx - 1]);
                    bool dstRightOk = afterDst == cycleText.Length || !IsNamespaceChar(cycleText[afterDst]);
                    if (dstLeftOk && dstRightOk)
                        return true;
                }
            }

            searchStart = afterSrc;
        }

        return false;
    }

    private static bool IsNamespaceChar(char c) => char.IsLetterOrDigit(c) || c is '.' or '_';

    private static void AppendRtfColor(StringBuilder rtf, Color color)
    {
        rtf.Append(
            CultureInfo.InvariantCulture,
            $@"\red{color.R}\green{color.G}\blue{color.B};");
    }

    private static void AppendColoredLine(StringBuilder rtf, int colorIndex, string text)
    {
        rtf.Append(CultureInfo.InvariantCulture, $@"\cf{colorIndex} ");
        AppendRtfEscaped(rtf, text);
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

    private readonly record struct DirectedEdge(string Source, string Target);
}