using BlackStarHydra360.Backup;
using BlackStarHydra360.Model;
using BlackStarHydra360.Theme;
using System.Globalization;

namespace BlackStarHydra360;

/// <summary>
/// Virtualized DataGridView for audit findings with color-coded severity and shared GDI resources.
/// Rows resolve directly from the flat issue list, avoiding per-finding row and cell allocations.
/// </summary>
public sealed class AuditDataGridView : DataGridView
{
    private const string ColSelect = "Select";
    private const string ColLineNumber = "LineNumber";
    private const string ColRuleId = "RuleId";
    private const string ColCategory = "Category";
    private const string ColDescription = "Description";
    private const string ColSeverity = "Severity";
    private const string ColType = "Type";
    private const string ColFile = "File";

    private static readonly Color CriticalBadgeBack = Color.FromArgb(48, 22, 24);
    private static readonly Color WarningBadgeBack = Color.FromArgb(46, 34, 16);

    private readonly Font _cellFont;
    private readonly Font _headerFont;
    private readonly Font _severityBadgeFont;

    private readonly DataGridViewCellStyle _criticalSeverityStyle;
    private readonly DataGridViewCellStyle _warningSeverityStyle;
    private readonly DataGridViewCellStyle _infoSeverityStyle;

    private ToolTip? _toolTip;
    private IReadOnlyList<IssueModel> _issues = Array.Empty<IssueModel>();
    private readonly Dictionary<string, int> _dataErrorCounts = new(StringComparer.Ordinal);
    private int _lastTooltipRowIndex = -1;

    /// <summary><!-- scaffold -->Scaffold documentation for constructor AuditDataGridView.</summary>
    public AuditDataGridView()
    {
        SuspendLayout();

        _cellFont = new Font("Consolas", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        _headerFont = new Font("Segoe UI Semibold", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        _severityBadgeFont = new Font("Segoe UI Semibold", 8.0f, FontStyle.Regular, GraphicsUnit.Point);

        _criticalSeverityStyle = new DataGridViewCellStyle
        {
            Font = _severityBadgeFont,
            Alignment = DataGridViewContentAlignment.MiddleCenter,
            BackColor = CriticalBadgeBack,
            ForeColor = DarkTheme.AccentRedBright
        };

        _warningSeverityStyle = new DataGridViewCellStyle
        {
            Font = _severityBadgeFont,
            Alignment = DataGridViewContentAlignment.MiddleCenter,
            BackColor = WarningBadgeBack,
            ForeColor = DarkTheme.AccentOrange
        };

        _infoSeverityStyle = new DataGridViewCellStyle
        {
            Font = _severityBadgeFont,
            Alignment = DataGridViewContentAlignment.MiddleCenter,
            BackColor = DarkTheme.BackgroundTertiary,
            ForeColor = DarkTheme.TextDim
        };

        try
        {
            _toolTip = new ToolTip
            {
                IsBalloon = false,
                ShowAlways = true,
                ToolTipTitle = "Issue Details",
                BackColor = DarkTheme.BackgroundSecondary,
                ForeColor = DarkTheme.TextPrimary
            };

            SetupStyle();
            SetupColumns();
            VirtualMode = true;

            CellValueNeeded += OnCellValueNeeded;
            CellFormatting += OnCellFormatting;
            DataError += OnDataError;
            CellMouseEnter += OnCellMouseEnter;
            CellMouseLeave += OnCellMouseLeave;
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

    private void SetupStyle()
    {
        EnableHeadersVisualStyles = false;
        BackgroundColor = DarkTheme.BackgroundPrimary;
        GridColor = DarkTheme.BorderColor;
        DefaultCellStyle.BackColor = DarkTheme.BackgroundPrimary;
        DefaultCellStyle.ForeColor = DarkTheme.TextPrimary;
        DefaultCellStyle.SelectionBackColor = DarkTheme.BackgroundElevated;
        DefaultCellStyle.SelectionForeColor = DarkTheme.TextPrimary;
        DefaultCellStyle.Font = _cellFont;
        DefaultCellStyle.Padding = new Padding(6, 4, 6, 4);

        ColumnHeadersDefaultCellStyle.BackColor = DarkTheme.BackgroundElevated;
        ColumnHeadersDefaultCellStyle.ForeColor = DarkTheme.TextSecondary;
        ColumnHeadersDefaultCellStyle.Font = _headerFont;
        ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;
        ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
        ColumnHeadersHeight = 36;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;

        RowHeadersDefaultCellStyle.BackColor = DarkTheme.BackgroundSecondary;
        RowHeadersDefaultCellStyle.ForeColor = DarkTheme.TextDim;
        RowHeadersWidth = 36;
        RowTemplate.Height = 30;
        AlternatingRowsDefaultCellStyle.BackColor = DarkTheme.BackgroundSecondary;

        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        MultiSelect = true; // Allow multi-select for custom repair mode
        BorderStyle = BorderStyle.None;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        DoubleBuffered = true;
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        AllowUserToAddRows = false;
        AllowUserToDeleteRows = false;
        AllowUserToResizeRows = false;
        ReadOnly = true;
    }

    private void SetupColumns()
    {
        Columns.Clear();
        Columns.AddRange(
            CreateTextColumn(ColSelect, "✓", 30, 4),
            CreateTextColumn(ColLineNumber, "Line", 50, 6),
            CreateTextColumn(ColRuleId, "Rule ID", 70, 8),
            CreateTextColumn(ColCategory, "Category", 100, 12),
            CreateTextColumn(ColDescription, "Description", 200, 40),
            CreateTextColumn(ColSeverity, "Severity", 70, 10),
            CreateTextColumn(ColType, "Type", 50, 6),
            CreateTextColumn(ColFile, "File", 100, 14));
    }

    private static DataGridViewTextBoxColumn CreateTextColumn(string name, string headerText, int width, float fillWeight) =>
        new()
        {
            Name = name,
            HeaderText = headerText,
            Width = width,
            MinimumWidth = width,
            FillWeight = fillWeight,
            ReadOnly = true,
            ValueType = typeof(string)
        };

    /// <summary><!-- scaffold -->Scaffold documentation for method AddIssue.</summary>
    /// <param name="issue"><!-- scaffold -->Scaffold documentation for IssueModel parameter issue.</param>
    public void AddIssue(IssueModel issue)
    {
        ArgumentNullException.ThrowIfNull(issue);

        List<IssueModel> mutableIssues = _issues as List<IssueModel> ?? [.. _issues];
        mutableIssues.Add(issue);
        _issues = mutableIssues;
        RowCount = mutableIssues.Count;
        if (mutableIssues.Count > 0)
            InvalidateRow(mutableIssues.Count - 1);
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method LoadIssues.</summary>
    /// <param name="issues"><!-- scaffold -->Scaffold documentation for IReadOnlyList&lt;IssueModel&gt; parameter issues.</param>
    public void LoadIssues(IReadOnlyList<IssueModel> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        for (int i = 0; i < issues.Count; i++)
        {
            if (issues[i] is null)
                throw new ArgumentException("Issues collection contains a null entry.", nameof(issues));
        }

        SuspendLayout();
        try
        {
            _lastTooltipRowIndex = -1;
            _toolTip?.Hide(this);
            _issues = issues as List<IssueModel> ?? [.. issues];
            RowCount = _issues.Count;
            Invalidate();
        }
        finally
        {
            ResumeLayout(performLayout: true);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ClearIssues.</summary>
    public void ClearIssues()
    {
        _lastTooltipRowIndex = -1;
        _toolTip?.Hide(this);
        _issues = Array.Empty<IssueModel>();
        RowCount = 0;
        Invalidate();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property IssueCount.</summary>
    public int IssueCount => _issues.Count;

    /// <summary>Returns the issues represented by the currently selected virtual rows.</summary>
    public List<IssueModel> GetSelectedIssues()
    {
        List<IssueModel> selected = new(SelectedRows.Count);
        foreach (DataGridViewRow row in SelectedRows)
        {
            if (row.Index >= 0 && row.Index < _issues.Count)
                selected.Add(_issues[row.Index]);
        }
        return selected;
    }

    /// <summary>Returns the selected findings by their virtual row indices.</summary>
    public List<IssueModel> GetSelectedIssues(IReadOnlyList<IssueModel> allIssues)
    {
        ArgumentNullException.ThrowIfNull(allIssues);

        List<IssueModel> selected = new(SelectedRows.Count);
        foreach (DataGridViewRow row in SelectedRows)
        {
            if (row.Index >= 0 && row.Index < allIssues.Count)
                selected.Add(allIssues[row.Index]);
        }
        return selected;
    }

    private void OnCellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _issues.Count ||
            e.ColumnIndex < 0 || e.ColumnIndex >= Columns.Count)
        {
            e.Value = string.Empty;
            return;
        }

        IssueModel issue = _issues[e.RowIndex];
        e.Value = Columns[e.ColumnIndex].Name switch
        {
            ColSelect => issue.IsFixable ? "🔧" : string.Empty,
            ColLineNumber => issue.LineNumber.ToString(CultureInfo.InvariantCulture),
            ColRuleId => issue.RuleId,
            ColCategory => issue.Category,
            ColDescription => issue.Description,
            ColSeverity => issue.SeverityLabel,
            ColType => issue.IssueType,
            ColFile => Path.GetFileName(issue.FilePath) ?? string.Empty,
            _ => string.Empty
        };
    }

    private void OnCellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _issues.Count ||
            e.ColumnIndex < 0 || e.ColumnIndex >= Columns.Count || e.CellStyle is null)
        {
            return;
        }

        IssueSeverity severity = _issues[e.RowIndex].Severity;
        string columnName = Columns[e.ColumnIndex].Name;
        if (columnName == ColSeverity)
        {
            e.CellStyle = severity switch
            {
                IssueSeverity.Critical or IssueSeverity.High => _criticalSeverityStyle,
                IssueSeverity.Warning or IssueSeverity.Medium => _warningSeverityStyle,
                _ => _infoSeverityStyle
            };
        }
        else if (columnName == ColLineNumber)
        {
            e.CellStyle.ForeColor = severity switch
            {
                IssueSeverity.Critical or IssueSeverity.High => DarkTheme.AccentRedBright,
                IssueSeverity.Warning or IssueSeverity.Medium => DarkTheme.AccentOrange,
                _ => DarkTheme.TextDim
            };
        }
        else
        {
            e.CellStyle.ForeColor = severity is IssueSeverity.Critical or IssueSeverity.High or
                IssueSeverity.Warning or IssueSeverity.Medium
                ? DarkTheme.TextSecondary
                : DarkTheme.TextDim;
        }

        e.FormattingApplied = true;
    }

    private void OnDataError(object? sender, DataGridViewDataErrorEventArgs e)
    {
        string columnName = e.ColumnIndex >= 0 && e.ColumnIndex < Columns.Count
            ? Columns[e.ColumnIndex].Name
            : "<unknown>";
        string exceptionType = e.Exception?.GetType().FullName ?? "<none>";
        string exceptionMessage = e.Exception?.Message ?? "No exception details were provided by DataGridView.";
        string errorKey = string.Create(
            CultureInfo.InvariantCulture,
            $"{columnName}|{e.Context}|{exceptionType}");

        _dataErrorCounts.TryGetValue(errorKey, out int occurrenceCount);
        _dataErrorCounts[errorKey] = occurrenceCount + 1;

        string diagnostic = string.Create(
            CultureInfo.InvariantCulture,
            $"DataGridView error at row {e.RowIndex}, column {e.ColumnIndex} ('{columnName}'), context '{e.Context}': {exceptionMessage}");
        if (occurrenceCount == 0)
            AppLogger.Error(diagnostic, e.Exception);

        if (e.RowIndex >= 0 && e.RowIndex < Rows.Count &&
            e.ColumnIndex >= 0 && e.ColumnIndex < Columns.Count)
        {
            DataGridViewCell cell = Rows[e.RowIndex].Cells[e.ColumnIndex];
            cell.ErrorText = exceptionMessage.Length <= 512
                ? exceptionMessage
                : string.Concat(exceptionMessage.AsSpan(0, 509), "...");
        }

        e.ThrowException = false;
        e.Cancel = true;
    }

    private void OnCellMouseEnter(object? sender, DataGridViewCellEventArgs e)
    {
        if (_toolTip is null || e.RowIndex < 0 || e.RowIndex >= _issues.Count)
            return;

        if (e.RowIndex == _lastTooltipRowIndex)
            return;

        _lastTooltipRowIndex = e.RowIndex;
        IssueModel issue = _issues[e.RowIndex];
        string desc = issue.Description;
        if (string.IsNullOrEmpty(desc))
            return;

        string cat = issue.Category;
        string sev = issue.SeverityLabel;

        Point clientPos = PointToClient(Cursor.Position);
        int x = Math.Clamp(clientPos.X + 14, 0, Math.Max(0, ClientSize.Width - 20));
        int y = Math.Clamp(clientPos.Y + 18, 0, Math.Max(0, ClientSize.Height - 20));

        _toolTip.ToolTipTitle = $"{sev} — {cat}";
        _toolTip.Show(desc, this, x, y, 3000);
    }

    private void OnCellMouseLeave(object? sender, DataGridViewCellEventArgs e)
    {
        _lastTooltipRowIndex = -1;
        _toolTip?.Hide(this);
    }

    private void DisposeOwnedResources()
    {
        CellValueNeeded -= OnCellValueNeeded;
        CellFormatting -= OnCellFormatting;
        DataError -= OnDataError;
        foreach ((string errorKey, int count) in _dataErrorCounts)
        {
            if (count > 1)
                AppLogger.Warning($"Repeated DataGridView data error occurred {count} times (signature: {errorKey}).");
        }
        _dataErrorCounts.Clear();
        CellMouseEnter -= OnCellMouseEnter;
        CellMouseLeave -= OnCellMouseLeave;

        _toolTip?.Dispose();
        _toolTip = null;

        _cellFont.Dispose();
        _headerFont.Dispose();
        _severityBadgeFont.Dispose();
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