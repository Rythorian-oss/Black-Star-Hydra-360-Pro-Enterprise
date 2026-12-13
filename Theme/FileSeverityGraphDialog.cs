using BlackStarHydra360.Core.Diagnostics;
using BlackStarHydra360.Model;
using BlackStarHydra360.Results;
using System.Globalization;

namespace BlackStarHydra360.Theme;

/// <summary><!-- scaffold -->Scaffold documentation for class FileSeverityGraphDialog.</summary>
public sealed class FileSeverityGraphDialog : Form
{
    /// <summary><!-- scaffold -->Scaffold documentation for record FileDistribution.</summary>
    internal sealed record FileDistribution(
        string DisplayPath,
        int[] SeverityCounts,
        int TotalCount,
        int SuppressedCount)
    {
        /// <summary><!-- scaffold -->Scaffold documentation for property ActiveCount.</summary>
        public int ActiveCount => TotalCount - SuppressedCount;

        /// <summary><!-- scaffold -->Scaffold documentation for method ToString.</summary>
        /// <returns><!-- scaffold -->Scaffold documentation for the string result.</returns>
        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"{DisplayPath} ({TotalCount:N0})");
    }

    private sealed class SeverityChart : Control
    {
        private static readonly IssueSeverity[] SeverityOrder = [.. IssueSeverityExtensions.ByUrgency];

        private static readonly Color[] SeverityColors =
        [
            DarkTheme.AccentRedBright,
            DarkTheme.AccentOrange,
            Color.FromArgb(226, 190, 86),
            Color.FromArgb(194, 164, 82),
            DarkTheme.AccentBlue,
            Color.FromArgb(122, 135, 157)
        ];

        private readonly Font _labelFont = new("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
        private readonly Font _smallFont = new("Segoe UI", 8f, FontStyle.Regular, GraphicsUnit.Point);
        private readonly Font _boldFont = new("Segoe UI Semibold", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        private FileDistribution? _distribution;

        public SeverityChart()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);
            BackColor = DarkTheme.BackgroundPrimary;
            AccessibleName = "Per-file finding counts by severity";
        }

        public void SetDistribution(FileDistribution? distribution)
        {
            _distribution = distribution;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            DrawLegend(graphics);
            DrawChart(graphics);
        }

        private void DrawLegend(Graphics graphics)
        {
            int columns = Math.Clamp((ClientSize.Width - 36) / 96, 1, SeverityOrder.Length);
            for (int index = 0; index < SeverityOrder.Length; index++)
            {
                int x = 18 + (index % columns) * 96;
                int y = 18 + (index / columns) * 20;
                using SolidBrush swatch = new(SeverityColors[index]);
                graphics.FillRectangle(swatch, x, y + 3, 10, 10);
                TextRenderer.DrawText(
                    graphics,
                    SeverityOrder[index].ToLabel(),
                    _smallFont,
                    new Rectangle(x + 15, y, 76, 17),
                    DarkTheme.TextSecondary,
                    TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                x += 96;
            }
        }

        private void DrawChart(Graphics graphics)
        {
            int labelWidth = 112;
            int barX = labelWidth + 26;
            int barWidth = Math.Max(80, ClientSize.Width - barX - 60);
            int headerY = 62;
            int chartTop = 90;
            int rowHeight = 48;
            int chartBottom = chartTop + rowHeight * SeverityOrder.Length - 8;
            int maxCount = _distribution?.SeverityCounts.Max() ?? 0;
            maxCount = Math.Max(1, maxCount);

            TextRenderer.DrawText(
                graphics,
                "SEVERITY",
                _boldFont,
                new Point(18, headerY),
                DarkTheme.TextDim,
                TextFormatFlags.NoPadding);
            TextRenderer.DrawText(
                graphics,
                "FINDINGS",
                _boldFont,
                new Point(barX, headerY),
                DarkTheme.TextDim,
                TextFormatFlags.NoPadding);
            TextRenderer.DrawText(
                graphics,
                "COUNT",
                _boldFont,
                new Rectangle(barX + barWidth + 10, headerY, 48, 16),
                DarkTheme.TextDim,
                TextFormatFlags.NoPadding);

            using Pen gridPen = new(DarkTheme.BorderColor, 1);
            HashSet<int> labeledTicks = [];
            for (int tick = 0; tick <= 4; tick++)
            {
                int x = barX + (barWidth * tick / 4);
                graphics.DrawLine(gridPen, x, chartTop - 5, x, chartBottom);
                int tickValue = maxCount * tick / 4;
                if (!labeledTicks.Add(tickValue))
                    continue;

                string tickLabel = tickValue.ToString("N0", CultureInfo.InvariantCulture);
                TextRenderer.DrawText(
                    graphics,
                    tickLabel,
                    _smallFont,
                    new Rectangle(x - 20, chartBottom + 5, 40, 16),
                    DarkTheme.TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            }

            for (int index = 0; index < SeverityOrder.Length; index++)
            {
                int y = chartTop + index * rowHeight;
                IssueSeverity severity = SeverityOrder[index];
                int count = _distribution is null ? 0 : _distribution.SeverityCounts[index];
                int fillWidth = count == 0 ? 0 : Math.Max(5, (int)Math.Round(barWidth * (double)count / maxCount));

                TextRenderer.DrawText(
                    graphics,
                    severity.ToLabel(),
                    _labelFont,
                    new Rectangle(18, y + 3, labelWidth - 12, 24),
                    DarkTheme.TextSecondary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                using SolidBrush trackBrush = new(DarkTheme.BackgroundElevated);
                using SolidBrush valueBrush = new(SeverityColors[index]);
                graphics.FillRectangle(trackBrush, barX, y + 7, barWidth, 16);
                if (fillWidth > 0)
                    graphics.FillRectangle(valueBrush, barX, y + 7, Math.Min(fillWidth, barWidth), 16);

                TextRenderer.DrawText(
                    graphics,
                    count.ToString("N0", CultureInfo.InvariantCulture),
                    _boldFont,
                    new Rectangle(barX + barWidth + 10, y + 4, 48, 22),
                    count > 0 ? DarkTheme.TextPrimary : DarkTheme.TextDim,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            if (_distribution is null)
            {
                TextRenderer.DrawText(
                    graphics,
                    "Select a file to view its severity profile.",
                    _labelFont,
                    new Rectangle(18, chartTop + rowHeight * SeverityOrder.Length + 32, ClientSize.Width - 36, 24),
                    DarkTheme.TextDim,
                    TextFormatFlags.NoPadding);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _labelFont.Dispose();
                _smallFont.Dispose();
                _boldFont.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private readonly FileDistribution[] _distributions;
    private readonly Font _dialogTitleFont = new("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Font _sectionFont = new("Segoe UI Semibold", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _filePathFont = new("Consolas", 9f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _summaryFont = new("Segoe UI Semibold", 9f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly ListBox _fileList = new();
    private readonly Label _selectedFileLabel = new();
    private readonly Label _selectedSummaryLabel = new();
    private readonly SeverityChart _chart = new();
    private readonly Button _closeButton = new();

    /// <summary><!-- scaffold -->Scaffold documentation for constructor FileSeverityGraphDialog.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    public FileSeverityGraphDialog(AuditResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _distributions = BuildDistributions(result);
        if (_distributions.Length == 0)
            throw new ArgumentException("The audit result contains no findings to graph.", nameof(result));

        SuspendLayout();
        try
        {
            Text = "Black Star Hydra - File Severity Graph";
            ClientSize = new Size(1080, 700);
            MinimumSize = new Size(900, 600);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            KeyPreview = true;
            BackColor = DarkTheme.BackgroundPrimary;
            ForeColor = DarkTheme.TextPrimary;
            DarkTheme.ApplyToForm(this);

            Button closeButton = _closeButton;
            CancelButton = closeButton;
            BuildLayout();

            _fileList.Items.AddRange(_distributions);
            _fileList.SelectedIndex = 0;
            _fileList.SelectedIndexChanged += OnFileSelectionChanged;
            _closeButton.Click += OnCloseClicked;
            UpdateSelection();
        }
        catch
        {
            _fileList.SelectedIndexChanged -= OnFileSelectionChanged;
            _closeButton.Click -= OnCloseClicked;
            DisposeOwnedFonts();
            throw;
        }
        finally
        {
            ResumeLayout(performLayout: true);
        }
    }

    private void BuildLayout()
    {
        Panel header = new()
        {
            Dock = DockStyle.Top,
            Height = 84,
            BackColor = DarkTheme.BackgroundSecondary,
            Padding = new Padding(22, 12, 22, 8)
        };
        Label title = new()
        {
            Dock = DockStyle.Top,
            Height = 34,
            Font = _dialogTitleFont,
            ForeColor = DarkTheme.TextPrimary,
            Text = "File severity profile"
        };
        Label subtitle = new()
        {
            Dock = DockStyle.Top,
            Height = 23,
            ForeColor = DarkTheme.TextSecondary,
            Text = "Explore the distribution of audit findings for every flagged file."
        };
        header.Controls.Add(subtitle);
        header.Controls.Add(title);

        TableLayoutPanel content = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(16, 14, 16, 10),
            BackColor = DarkTheme.BackgroundPrimary
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        Panel filePanel = new()
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BackgroundSecondary,
            Padding = new Padding(12)
        };
        Label fileHeader = new()
        {
            Dock = DockStyle.Top,
            Height = 28,
            Font = _sectionFont,
            ForeColor = DarkTheme.TextDim,
            Text = $"FLAGGED FILES  /  {_distributions.Length:N0}"
        };
        _fileList.AccessibleName = "Files with audit findings";
        _fileList.AccessibleDescription = "Select a file to inspect its severity distribution.";
        _fileList.Dock = DockStyle.Fill;
        _fileList.DrawMode = DrawMode.OwnerDrawFixed;
        _fileList.ItemHeight = 52;
        _fileList.IntegralHeight = false;
        _fileList.BorderStyle = BorderStyle.None;
        _fileList.BackColor = DarkTheme.BackgroundSecondary;
        _fileList.ForeColor = DarkTheme.TextPrimary;
        _fileList.Font = _filePathFont;
        _fileList.DrawItem += OnDrawFileItem;
        filePanel.Controls.Add(_fileList);
        filePanel.Controls.Add(fileHeader);

        Panel chartPanel = new()
        {
            Dock = DockStyle.Fill,
            BackColor = DarkTheme.BackgroundSecondary,
            Padding = new Padding(18, 12, 14, 12),
            Margin = new Padding(12, 0, 0, 0)
        };
        _selectedFileLabel.Dock = DockStyle.Top;
        _selectedFileLabel.Height = 30;
        _selectedFileLabel.Font = _summaryFont;
        _selectedFileLabel.ForeColor = DarkTheme.AccentCyan;
        _selectedFileLabel.AutoEllipsis = true;
        _selectedFileLabel.AccessibleName = "Selected file";

        _selectedSummaryLabel.Dock = DockStyle.Top;
        _selectedSummaryLabel.Height = 25;
        _selectedSummaryLabel.ForeColor = DarkTheme.TextSecondary;
        _selectedSummaryLabel.AccessibleName = "Finding and suppression counts";

        _chart.Dock = DockStyle.Fill;
        _chart.Margin = new Padding(0, 4, 0, 0);
        chartPanel.Controls.Add(_chart);
        chartPanel.Controls.Add(_selectedSummaryLabel);
        chartPanel.Controls.Add(_selectedFileLabel);
        content.Controls.Add(filePanel, 0, 0);
        content.Controls.Add(chartPanel, 1, 0);

        Panel footer = new()
        {
            Dock = DockStyle.Bottom,
            Height = 54,
            BackColor = DarkTheme.BackgroundSecondary,
            Padding = new Padding(16, 9, 16, 9)
        };
        Label footerNote = new()
        {
            Dock = DockStyle.Fill,
            ForeColor = DarkTheme.TextDim,
            Text = "Severity bars include active and suppressed findings; suppression counts are shown per file."
        };
        _closeButton.Text = "Close";
        _closeButton.Size = new Size(100, 34);
        _closeButton.Dock = DockStyle.Right;
        _closeButton.DialogResult = DialogResult.Cancel;
        _closeButton.AccessibleName = "Close file severity graph";
        DarkTheme.ApplyToButton(_closeButton);
        footer.Controls.Add(footerNote);
        footer.Controls.Add(_closeButton);

        Controls.Add(content);
        Controls.Add(header);
        Controls.Add(footer);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method BuildDistributions.</summary>
    /// <param name="result"><!-- scaffold -->Scaffold documentation for AuditResult parameter result.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the FileDistribution[] result.</returns>
    internal static FileDistribution[] BuildDistributions(AuditResult result)
    {
        string root = File.Exists(result.TargetPath)
            ? Path.GetDirectoryName(Path.GetFullPath(result.TargetPath)) ?? result.TargetPath
            : Path.GetFullPath(result.TargetPath);

        return result.Issues
            .GroupBy(
                static issue => CanonicalPathResolver.TryNormalize(issue.FilePath, out CanonicalPath canonical)
                    ? canonical.FullPath
                    : issue.FilePath,
                CanonicalPathResolver.Comparer)
            .Select(group =>
            {
                int[] severityCounts = new int[IssueSeverityExtensions.ByUrgency.Count];
                int suppressedCount = 0;
                foreach (IssueModel issue in group)
                {
                    int rank = issue.Severity.ToSortRank();
                    if ((uint)rank < (uint)severityCounts.Length)
                        severityCounts[rank]++;
                    if (issue.IsSuppressed)
                        suppressedCount++;
                }

                string relativePath = PathHelper.ToReportPath(root, group.Key);
                if (string.IsNullOrWhiteSpace(relativePath))
                    relativePath = string.IsNullOrWhiteSpace(group.Key) ? "Unknown file path" : group.Key;

                return new FileDistribution(relativePath, severityCounts, group.Count(), suppressedCount);
            })
            .OrderByDescending(static distribution => distribution.SeverityCounts[0] + distribution.SeverityCounts[1])
            .ThenByDescending(static distribution => distribution.TotalCount)
            .ThenBy(static distribution => distribution.DisplayPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private void OnDrawFileItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _distributions.Length)
            return;

        bool selected = (e.State & DrawItemState.Selected) != 0;
        Color background = selected ? DarkTheme.BackgroundElevated : DarkTheme.BackgroundSecondary;
        Color fileColor = selected ? DarkTheme.TextPrimary : DarkTheme.TextSecondary;
        Color countColor = selected ? DarkTheme.AccentCyan : DarkTheme.TextDim;
        using SolidBrush backgroundBrush = new(background);
        e.Graphics.FillRectangle(backgroundBrush, e.Bounds);

        FileDistribution item = _distributions[e.Index];
        string fileName = Path.GetFileName(item.DisplayPath);
        if (string.IsNullOrEmpty(fileName))
            fileName = item.DisplayPath;
        string directory = Path.GetDirectoryName(item.DisplayPath)?.Replace('\\', '/') ?? string.Empty;
        Rectangle nameBounds = new(e.Bounds.X + 12, e.Bounds.Y + 6, e.Bounds.Width - 96, 20);
        Rectangle countBounds = new(e.Bounds.Right - 78, e.Bounds.Y + 6, 62, 20);
        Rectangle pathBounds = new(e.Bounds.X + 12, e.Bounds.Y + 27, e.Bounds.Width - 24, 17);
        TextRenderer.DrawText(
            e.Graphics,
            fileName,
            _summaryFont,
            nameBounds,
            fileColor,
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(
            e.Graphics,
            item.TotalCount.ToString("N0", CultureInfo.InvariantCulture),
            _sectionFont,
            countBounds,
            countColor,
            TextFormatFlags.Right | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(
            e.Graphics,
            directory,
            _sectionFont,
            pathBounds,
            countColor,
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        if ((e.State & DrawItemState.Focus) != 0)
            e.DrawFocusRectangle();
    }

    private void OnFileSelectionChanged(object? sender, EventArgs e) => UpdateSelection();

    private void UpdateSelection()
    {
        if (_fileList.SelectedIndex < 0 || _fileList.SelectedIndex >= _distributions.Length)
        {
            _selectedFileLabel.Text = "No file selected";
            _selectedSummaryLabel.Text = string.Empty;
            _chart.SetDistribution(null);
            return;
        }

        FileDistribution distribution = _distributions[_fileList.SelectedIndex];
        _selectedFileLabel.Text = distribution.DisplayPath;
        _selectedSummaryLabel.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{distribution.TotalCount:N0} findings  |  {distribution.ActiveCount:N0} active  |  {distribution.SuppressedCount:N0} suppressed");
        _chart.SetDistribution(distribution);
    }

    private void OnCloseClicked(object? sender, EventArgs e) => Close();

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    /// <param name="disposing"><!-- scaffold -->Scaffold documentation for bool parameter disposing.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _fileList.DrawItem -= OnDrawFileItem;
            _fileList.SelectedIndexChanged -= OnFileSelectionChanged;
            _closeButton.Click -= OnCloseClicked;
        }

        base.Dispose(disposing);
        if (disposing)
            DisposeOwnedFonts();
    }

    private void DisposeOwnedFonts()
    {
        _dialogTitleFont.Dispose();
        _sectionFont.Dispose();
        _filePathFont.Dispose();
        _summaryFont.Dispose();
    }
}
