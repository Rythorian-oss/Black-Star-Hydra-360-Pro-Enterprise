#nullable enable
using BlackStarHydra360.Theme;

namespace BlackStarHydra360;

partial class MainForm
{
    private System.ComponentModel.IContainer? components = null;

    private TabControl _tabControl = null!;
    private TabPage _auditTab = null!;
    private TabPage _repairTab = null!;
    private TabPage _refactorTab = null!;
    private TabPage _consoleTab = null!;

    private GlowPanel _header = null!;
    private Label _lblTitle = null!;
    private Label _lblSub = null!;
    private TableLayoutPanel _footerPanel = null!;
    private Label _lblStatus = null!;
    private ProgressMeterControl _progressMeter = null!;

    // Audit tab
    private Label _lblAuditPath = null!;
    private TextBox _txtAuditPath = null!;
    private Button _btnBrowseAudit = null!;
    private Button _btnBrowseAuditFile = null!;
    private Label _lblMode = null!;
    private ComboBox _cmbMode = null!;
    private Button _btnScan = null!;
    private Button _btnCancel = null!;
    private Button _btnSyncRules = null!;
    private Button _btnExportReport = null!;
    private Button _btnFileSeverityGraph = null!;
    private ComboBox _cmbReportFormat = null!;
    private TableLayoutPanel _auditMetricsPanel = null!;
    private Panel _metricFindingsCard = null!;
    private Panel _metricRiskCard = null!;
    private Panel _metricFilesCard = null!;
    private Panel _metricCacheCard = null!;
    private Label _lblMetricFindingsValue = null!;
    private Label _lblMetricRiskValue = null!;
    private Label _lblMetricFilesValue = null!;
    private Label _lblMetricCacheValue = null!;
    private Label _lblMetricFindingsCaption = null!;
    private Label _lblMetricRiskCaption = null!;
    private Label _lblMetricFilesCaption = null!;
    private Label _lblMetricCacheCaption = null!;
    private AuditDataGridView _dataGrid = null!;

    // Repair tab
    private Label _lblRepairInfo = null!;
    private Label _lblRepairOutput = null!;
    private TextBox _txtRepairOutput = null!;
    private Button _btnBrowseRepairOutput = null!;
    private Button _btnClearRepairOutput = null!;
    private Button _btnFixAll = null!;
    private Button _btnFixSelected = null!;
    private Button _btnRollback = null!;
    private Button _btnExportGitDiff = null!;

    // Refactor tab
    private Label _lblRefactorPath = null!;
    private TextBox _txtRefactorPath = null!;
    private Button _btnBrowseRefactor = null!;
    private CheckBox _chkWhatIf = null!;
    private Button _btnRefactor = null!;
    private Button _btnDepGraph = null!;
    private Button _btnHarmonize = null!;
    private Label _lblRefactorInfo = null!;

    // Console tab
    private RichTextBox _rtbConsole = null!;
    private Button _btnClearConsole = null!;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeManagedResources();
            components?.Dispose();
        }
        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code

    private void InitializeComponent()
    {
        DataGridViewCellStyle dataGridViewCellStyle1 = new DataGridViewCellStyle();
        DataGridViewCellStyle dataGridViewCellStyle2 = new DataGridViewCellStyle();
        DataGridViewCellStyle dataGridViewCellStyle3 = new DataGridViewCellStyle();
        DataGridViewCellStyle dataGridViewCellStyle4 = new DataGridViewCellStyle();
        System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(MainForm));
        _header = new GlowPanel();
        _lblTitle = new Label();
        _lblSub = new Label();
        _tabControl = new TabControl();
        _auditTab = new TabPage();
        _lblAuditPath = new Label();
        _txtAuditPath = new TextBox();
        _btnBrowseAudit = new Button();
        _btnBrowseAuditFile = new Button();
        _lblMode = new Label();
        _cmbMode = new ComboBox();
        _btnScan = new Button();
        _btnCancel = new Button();
        _btnSyncRules = new Button();
        _btnFileSeverityGraph = new Button();
        _btnExportReport = new Button();
        _cmbReportFormat = new ComboBox();
        _auditMetricsPanel = new TableLayoutPanel();
        _metricFindingsCard = new Panel();
        _metricRiskCard = new Panel();
        _metricFilesCard = new Panel();
        _metricCacheCard = new Panel();
        _dataGrid = new AuditDataGridView();
        dataGridViewTextBoxColumn1 = new DataGridViewTextBoxColumn();
        dataGridViewTextBoxColumn2 = new DataGridViewTextBoxColumn();
        dataGridViewTextBoxColumn3 = new DataGridViewTextBoxColumn();
        dataGridViewTextBoxColumn4 = new DataGridViewTextBoxColumn();
        dataGridViewTextBoxColumn5 = new DataGridViewTextBoxColumn();
        dataGridViewTextBoxColumn6 = new DataGridViewTextBoxColumn();
        dataGridViewTextBoxColumn7 = new DataGridViewTextBoxColumn();
        dataGridViewTextBoxColumn8 = new DataGridViewTextBoxColumn();
        _repairTab = new TabPage();
        _lblRepairInfo = new Label();
        _lblRepairOutput = new Label();
        _txtRepairOutput = new TextBox();
        _btnBrowseRepairOutput = new Button();
        _btnClearRepairOutput = new Button();
        _btnFixAll = new Button();
        _btnFixSelected = new Button();
        _btnRollback = new Button();
        _btnExportGitDiff = new Button();
        _refactorTab = new TabPage();
        _lblRefactorPath = new Label();
        _txtRefactorPath = new TextBox();
        _btnBrowseRefactor = new Button();
        _chkWhatIf = new CheckBox();
        _btnRefactor = new Button();
        _btnDepGraph = new Button();
        _btnHarmonize = new Button();
        _lblRefactorInfo = new Label();
        _consoleTab = new TabPage();
        _rtbConsole = new RichTextBox();
        _btnClearConsole = new Button();
        _lblMetricFindingsValue = new Label();
        _lblMetricRiskValue = new Label();
        _lblMetricFilesValue = new Label();
        _lblMetricCacheValue = new Label();
        _lblMetricFindingsCaption = new Label();
        _lblMetricRiskCaption = new Label();
        _lblMetricFilesCaption = new Label();
        _lblMetricCacheCaption = new Label();
        _footerPanel = new TableLayoutPanel();
        _progressMeter = new ProgressMeterControl();
        _lblStatus = new Label();
        _header.SuspendLayout();
        _tabControl.SuspendLayout();
        _auditTab.SuspendLayout();
        _auditMetricsPanel.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)_dataGrid).BeginInit();
        _repairTab.SuspendLayout();
        _refactorTab.SuspendLayout();
        _consoleTab.SuspendLayout();
        _footerPanel.SuspendLayout();
        SuspendLayout();
        // 
        // _header
        // 
        _header.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _header.BackColor = Color.FromArgb(24, 26, 32);
        _header.Controls.Add(_lblTitle);
        _header.Controls.Add(_lblSub);
        _header.GlowColor = Color.FromArgb(0, 122, 204);
        _header.Location = new Point(10, 10);
        _header.Name = "_header";
        _header.Size = new Size(1160, 70);
        _header.TabIndex = 0;
        // 
        // _lblTitle
        // 
        _lblTitle.BackColor = Color.Transparent;
        _lblTitle.ForeColor = Color.FromArgb(56, 152, 236);
        _lblTitle.Location = new Point(20, 10);
        _lblTitle.Name = "_lblTitle";
        _lblTitle.Size = new Size(400, 35);
        _lblTitle.TabIndex = 0;
        _lblTitle.Text = "★ BLACK STAR HYDRA 360";
        // 
        // _lblSub
        // 
        _lblSub.BackColor = Color.Transparent;
        _lblSub.ForeColor = Color.Gray;
        _lblSub.Location = new Point(22, 40);
        _lblSub.Name = "_lblSub";
        _lblSub.Size = new Size(650, 20);
        _lblSub.TabIndex = 1;
        _lblSub.Text = "Enterprise code health  •  deterministic gates  •  verified repair";
        // 
        // _tabControl
        // 
        _tabControl.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _tabControl.Controls.Add(_auditTab);
        _tabControl.Controls.Add(_repairTab);
        _tabControl.Controls.Add(_refactorTab);
        _tabControl.Controls.Add(_consoleTab);
        _tabControl.Location = new Point(10, 90);
        _tabControl.Name = "_tabControl";
        _tabControl.Padding = new Point(20, 8);
        _tabControl.SelectedIndex = 0;
        _tabControl.Size = new Size(1160, 630);
        _tabControl.TabIndex = 1;
        // 
        // _auditTab
        // 
        _auditTab.BackColor = Color.FromArgb(18, 20, 24);
        _auditTab.Controls.Add(_lblAuditPath);
        _auditTab.Controls.Add(_txtAuditPath);
        _auditTab.Controls.Add(_btnBrowseAudit);
        _auditTab.Controls.Add(_btnBrowseAuditFile);
        _auditTab.Controls.Add(_lblMode);
        _auditTab.Controls.Add(_cmbMode);
        _auditTab.Controls.Add(_btnScan);
        _auditTab.Controls.Add(_btnCancel);
        _auditTab.Controls.Add(_btnSyncRules);
        _auditTab.Controls.Add(_btnFileSeverityGraph);
        _auditTab.Controls.Add(_btnExportReport);
        _auditTab.Controls.Add(_cmbReportFormat);
        _auditTab.Controls.Add(_auditMetricsPanel);
        _auditTab.Controls.Add(_dataGrid);
        _auditTab.Location = new Point(4, 34);
        _auditTab.Name = "_auditTab";
        _auditTab.Padding = new Padding(10);
        _auditTab.Size = new Size(1152, 592);
        _auditTab.TabIndex = 0;
        _auditTab.Text = "Audit";
        // 
        // _lblAuditPath
        // 
        _lblAuditPath.Location = new Point(10, 15);
        _lblAuditPath.Name = "_lblAuditPath";
        _lblAuditPath.Size = new Size(90, 25);
        _lblAuditPath.TabIndex = 0;
        _lblAuditPath.Text = "Target Path:";
        // 
        // _txtAuditPath
        // 
        _txtAuditPath.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _txtAuditPath.Location = new Point(105, 13);
        _txtAuditPath.Name = "_txtAuditPath";
        _txtAuditPath.PlaceholderText = "Paste folder or single .cs file path (quotes supported)...";
        _txtAuditPath.Size = new Size(630, 23);
        _txtAuditPath.TabIndex = 1;
        // 
        // _btnBrowseAudit
        // 
        _btnBrowseAudit.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnBrowseAudit.Location = new Point(745, 11);
        _btnBrowseAudit.Name = "_btnBrowseAudit";
        _btnBrowseAudit.Size = new Size(90, 30);
        _btnBrowseAudit.TabIndex = 2;
        _btnBrowseAudit.Text = "📁 Folder...";
        // 
        // _btnBrowseAuditFile
        // 
        _btnBrowseAuditFile.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnBrowseAuditFile.Location = new Point(840, 11);
        _btnBrowseAuditFile.Name = "_btnBrowseAuditFile";
        _btnBrowseAuditFile.Size = new Size(80, 30);
        _btnBrowseAuditFile.TabIndex = 3;
        _btnBrowseAuditFile.Text = "📄 File...";
        // 
        // _lblMode
        // 
        _lblMode.Location = new Point(10, 50);
        _lblMode.Name = "_lblMode";
        _lblMode.Size = new Size(50, 25);
        _lblMode.TabIndex = 4;
        _lblMode.Text = "Mode:";
        // 
        // _cmbMode
        // 
        _cmbMode.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbMode.Location = new Point(65, 48);
        _cmbMode.Name = "_cmbMode";
        _cmbMode.Size = new Size(180, 23);
        _cmbMode.TabIndex = 5;
        // 
        // _btnScan
        // 
        _btnScan.Enabled = false;
        _btnScan.Location = new Point(260, 46);
        _btnScan.Name = "_btnScan";
        _btnScan.Size = new Size(120, 30);
        _btnScan.TabIndex = 6;
        _btnScan.Text = "▶ Run Audit";
        // 
        // _btnCancel
        // 
        _btnCancel.Enabled = false;
        _btnCancel.Location = new Point(390, 46);
        _btnCancel.Name = "_btnCancel";
        _btnCancel.Size = new Size(90, 30);
        _btnCancel.TabIndex = 7;
        _btnCancel.Text = "✕ Cancel";
        _btnCancel.Visible = false;
        // 
        // _btnSyncRules
        // 
        _btnSyncRules.Location = new Point(490, 46);
        _btnSyncRules.Name = "_btnSyncRules";
        _btnSyncRules.Size = new Size(155, 30);
        _btnSyncRules.TabIndex = 8;
        _btnSyncRules.Text = "🌐 Sync Online Rules";
        // 
        // _btnFileSeverityGraph
        // 
        _btnFileSeverityGraph.AccessibleName = "View file severity graph";
        _btnFileSeverityGraph.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnFileSeverityGraph.Enabled = false;
        _btnFileSeverityGraph.Location = new Point(650, 46);
        _btnFileSeverityGraph.Name = "_btnFileSeverityGraph";
        _btnFileSeverityGraph.Size = new Size(165, 30);
        _btnFileSeverityGraph.TabIndex = 9;
        _btnFileSeverityGraph.Text = "File Severity Graph";
        // 
        // _btnExportReport
        // 
        _btnExportReport.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnExportReport.Enabled = false;
        _btnExportReport.Location = new Point(825, 46);
        _btnExportReport.Name = "_btnExportReport";
        _btnExportReport.Size = new Size(120, 30);
        _btnExportReport.TabIndex = 10;
        _btnExportReport.Text = "📄 Export Report";
        // 
        // _cmbReportFormat
        // 
        _cmbReportFormat.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _cmbReportFormat.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbReportFormat.Items.AddRange(new object[] { "TXT", "JSON", "HTML", "CSV", "SARIF" });
        _cmbReportFormat.Location = new Point(955, 48);
        _cmbReportFormat.Name = "_cmbReportFormat";
        _cmbReportFormat.Size = new Size(100, 23);
        _cmbReportFormat.TabIndex = 11;
        // 
        // _auditMetricsPanel
        // 
        _auditMetricsPanel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _auditMetricsPanel.ColumnCount = 4;
        _auditMetricsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
        _auditMetricsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
        _auditMetricsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
        _auditMetricsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
        _auditMetricsPanel.Controls.Add(_metricFindingsCard, 0, 0);
        _auditMetricsPanel.Controls.Add(_metricRiskCard, 1, 0);
        _auditMetricsPanel.Controls.Add(_metricFilesCard, 2, 0);
        _auditMetricsPanel.Controls.Add(_metricCacheCard, 3, 0);
        _auditMetricsPanel.Location = new Point(10, 86);
        _auditMetricsPanel.Name = "_auditMetricsPanel";
        _auditMetricsPanel.RowCount = 1;
        _auditMetricsPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _auditMetricsPanel.Size = new Size(1132, 64);
        _auditMetricsPanel.TabIndex = 11;
        // 
        // _metricFindingsCard
        // 
        _metricFindingsCard.Location = new Point(0, 0);
        _metricFindingsCard.Margin = new Padding(0, 0, 8, 0);
        _metricFindingsCard.Name = "_metricFindingsCard";
        _metricFindingsCard.Size = new Size(200, 64);
        _metricFindingsCard.TabIndex = 0;
        // 
        // _metricRiskCard
        // 
        _metricRiskCard.Location = new Point(287, 0);
        _metricRiskCard.Margin = new Padding(4, 0, 8, 0);
        _metricRiskCard.Name = "_metricRiskCard";
        _metricRiskCard.Size = new Size(200, 64);
        _metricRiskCard.TabIndex = 1;
        // 
        // _metricFilesCard
        // 
        _metricFilesCard.Location = new Point(570, 0);
        _metricFilesCard.Margin = new Padding(4, 0, 8, 0);
        _metricFilesCard.Name = "_metricFilesCard";
        _metricFilesCard.Size = new Size(200, 64);
        _metricFilesCard.TabIndex = 2;
        // 
        // _metricCacheCard
        // 
        _metricCacheCard.Location = new Point(853, 0);
        _metricCacheCard.Margin = new Padding(4, 0, 0, 0);
        _metricCacheCard.Name = "_metricCacheCard";
        _metricCacheCard.Size = new Size(200, 64);
        _metricCacheCard.TabIndex = 3;
        // 
        // _dataGrid
        // 
        _dataGrid.AllowUserToAddRows = false;
        _dataGrid.AllowUserToDeleteRows = false;
        _dataGrid.AllowUserToResizeRows = false;
        dataGridViewCellStyle1.BackColor = Color.FromArgb(18, 21, 31);
        _dataGrid.AlternatingRowsDefaultCellStyle = dataGridViewCellStyle1;
        _dataGrid.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _dataGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _dataGrid.BackgroundColor = Color.FromArgb(8, 9, 14);
        _dataGrid.BorderStyle = BorderStyle.None;
        _dataGrid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        _dataGrid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        dataGridViewCellStyle2.Alignment = DataGridViewContentAlignment.MiddleLeft;
        dataGridViewCellStyle2.BackColor = Color.FromArgb(36, 41, 58);
        dataGridViewCellStyle2.Font = new Font("Segoe UI Semibold", 8.5F);
        dataGridViewCellStyle2.ForeColor = Color.FromArgb(162, 172, 190);
        dataGridViewCellStyle2.Padding = new Padding(6, 0, 0, 0);
        dataGridViewCellStyle2.SelectionBackColor = SystemColors.Highlight;
        dataGridViewCellStyle2.SelectionForeColor = SystemColors.HighlightText;
        dataGridViewCellStyle2.WrapMode = DataGridViewTriState.True;
        _dataGrid.ColumnHeadersDefaultCellStyle = dataGridViewCellStyle2;
        _dataGrid.ColumnHeadersHeight = 36;
        _dataGrid.Columns.AddRange(new DataGridViewColumn[] { dataGridViewTextBoxColumn1, dataGridViewTextBoxColumn2, dataGridViewTextBoxColumn3, dataGridViewTextBoxColumn4, dataGridViewTextBoxColumn5, dataGridViewTextBoxColumn6, dataGridViewTextBoxColumn7, dataGridViewTextBoxColumn8 });
        dataGridViewCellStyle3.Alignment = DataGridViewContentAlignment.MiddleLeft;
        dataGridViewCellStyle3.BackColor = Color.FromArgb(8, 9, 14);
        dataGridViewCellStyle3.Font = new Font("Consolas", 8.5F);
        dataGridViewCellStyle3.ForeColor = Color.FromArgb(226, 230, 240);
        dataGridViewCellStyle3.Padding = new Padding(6, 4, 6, 4);
        dataGridViewCellStyle3.SelectionBackColor = Color.FromArgb(36, 41, 58);
        dataGridViewCellStyle3.SelectionForeColor = Color.FromArgb(226, 230, 240);
        dataGridViewCellStyle3.WrapMode = DataGridViewTriState.False;
        _dataGrid.DefaultCellStyle = dataGridViewCellStyle3;
        _dataGrid.EnableHeadersVisualStyles = false;
        _dataGrid.GridColor = Color.FromArgb(48, 54, 72);
        _dataGrid.Location = new Point(10, 160);
        _dataGrid.Name = "_dataGrid";
        _dataGrid.ReadOnly = true;
        _dataGrid.RowHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        dataGridViewCellStyle4.Alignment = DataGridViewContentAlignment.MiddleLeft;
        dataGridViewCellStyle4.BackColor = Color.FromArgb(18, 21, 31);
        dataGridViewCellStyle4.Font = new Font("Segoe UI", 9F);
        dataGridViewCellStyle4.ForeColor = Color.FromArgb(96, 106, 128);
        dataGridViewCellStyle4.SelectionBackColor = SystemColors.Highlight;
        dataGridViewCellStyle4.SelectionForeColor = SystemColors.HighlightText;
        dataGridViewCellStyle4.WrapMode = DataGridViewTriState.True;
        _dataGrid.RowHeadersDefaultCellStyle = dataGridViewCellStyle4;
        _dataGrid.RowHeadersWidth = 36;
        _dataGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _dataGrid.Size = new Size(1132, 420);
        _dataGrid.TabIndex = 12;
        _dataGrid.VirtualMode = true;
        // 
        // dataGridViewTextBoxColumn1
        // 
        dataGridViewTextBoxColumn1.FillWeight = 4F;
        dataGridViewTextBoxColumn1.HeaderText = "✓";
        dataGridViewTextBoxColumn1.MinimumWidth = 30;
        dataGridViewTextBoxColumn1.Name = "dataGridViewTextBoxColumn1";
        dataGridViewTextBoxColumn1.ReadOnly = true;
        // 
        // dataGridViewTextBoxColumn2
        // 
        dataGridViewTextBoxColumn2.FillWeight = 6F;
        dataGridViewTextBoxColumn2.HeaderText = "Line";
        dataGridViewTextBoxColumn2.MinimumWidth = 50;
        dataGridViewTextBoxColumn2.Name = "dataGridViewTextBoxColumn2";
        dataGridViewTextBoxColumn2.ReadOnly = true;
        // 
        // dataGridViewTextBoxColumn3
        // 
        dataGridViewTextBoxColumn3.FillWeight = 8F;
        dataGridViewTextBoxColumn3.HeaderText = "Rule ID";
        dataGridViewTextBoxColumn3.MinimumWidth = 70;
        dataGridViewTextBoxColumn3.Name = "dataGridViewTextBoxColumn3";
        dataGridViewTextBoxColumn3.ReadOnly = true;
        // 
        // dataGridViewTextBoxColumn4
        // 
        dataGridViewTextBoxColumn4.FillWeight = 12F;
        dataGridViewTextBoxColumn4.HeaderText = "Category";
        dataGridViewTextBoxColumn4.MinimumWidth = 100;
        dataGridViewTextBoxColumn4.Name = "dataGridViewTextBoxColumn4";
        dataGridViewTextBoxColumn4.ReadOnly = true;
        // 
        // dataGridViewTextBoxColumn5
        // 
        dataGridViewTextBoxColumn5.FillWeight = 40F;
        dataGridViewTextBoxColumn5.HeaderText = "Description";
        dataGridViewTextBoxColumn5.MinimumWidth = 200;
        dataGridViewTextBoxColumn5.Name = "dataGridViewTextBoxColumn5";
        dataGridViewTextBoxColumn5.ReadOnly = true;
        // 
        // dataGridViewTextBoxColumn6
        // 
        dataGridViewTextBoxColumn6.FillWeight = 10F;
        dataGridViewTextBoxColumn6.HeaderText = "Severity";
        dataGridViewTextBoxColumn6.MinimumWidth = 70;
        dataGridViewTextBoxColumn6.Name = "dataGridViewTextBoxColumn6";
        dataGridViewTextBoxColumn6.ReadOnly = true;
        // 
        // dataGridViewTextBoxColumn7
        // 
        dataGridViewTextBoxColumn7.FillWeight = 6F;
        dataGridViewTextBoxColumn7.HeaderText = "Type";
        dataGridViewTextBoxColumn7.MinimumWidth = 50;
        dataGridViewTextBoxColumn7.Name = "dataGridViewTextBoxColumn7";
        dataGridViewTextBoxColumn7.ReadOnly = true;
        // 
        // dataGridViewTextBoxColumn8
        // 
        dataGridViewTextBoxColumn8.FillWeight = 14F;
        dataGridViewTextBoxColumn8.HeaderText = "File";
        dataGridViewTextBoxColumn8.MinimumWidth = 100;
        dataGridViewTextBoxColumn8.Name = "dataGridViewTextBoxColumn8";
        dataGridViewTextBoxColumn8.ReadOnly = true;
        // 
        // _repairTab
        // 
        _repairTab.BackColor = Color.FromArgb(18, 20, 24);
        _repairTab.Controls.Add(_lblRepairInfo);
        _repairTab.Controls.Add(_lblRepairOutput);
        _repairTab.Controls.Add(_txtRepairOutput);
        _repairTab.Controls.Add(_btnBrowseRepairOutput);
        _repairTab.Controls.Add(_btnClearRepairOutput);
        _repairTab.Controls.Add(_btnFixAll);
        _repairTab.Controls.Add(_btnFixSelected);
        _repairTab.Controls.Add(_btnRollback);
        _repairTab.Controls.Add(_btnExportGitDiff);
        _repairTab.Location = new Point(4, 34);
        _repairTab.Name = "_repairTab";
        _repairTab.Padding = new Padding(10);
        _repairTab.Size = new Size(1152, 592);
        _repairTab.TabIndex = 1;
        _repairTab.Text = "Repair & Rollback";
        // 
        // _lblRepairInfo
        // 
        _lblRepairInfo.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _lblRepairInfo.Location = new Point(10, 15);
        _lblRepairInfo.Name = "_lblRepairInfo";
        _lblRepairInfo.Size = new Size(1100, 45);
        _lblRepairInfo.TabIndex = 0;
        _lblRepairInfo.Text = resources.GetString("_lblRepairInfo.Text");
        // 
        // _lblRepairOutput
        // 
        _lblRepairOutput.Location = new Point(10, 72);
        _lblRepairOutput.Name = "_lblRepairOutput";
        _lblRepairOutput.Size = new Size(135, 25);
        _lblRepairOutput.TabIndex = 1;
        _lblRepairOutput.Text = "Save Corrected To:";
        // 
        // _txtRepairOutput
        // 
        _txtRepairOutput.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _txtRepairOutput.Location = new Point(150, 70);
        _txtRepairOutput.Name = "_txtRepairOutput";
        _txtRepairOutput.PlaceholderText = "(Optional) Choose output folder for repaired files — leave empty to repair in-place with backup...";
        _txtRepairOutput.Size = new Size(760, 23);
        _txtRepairOutput.TabIndex = 2;
        // 
        // _btnBrowseRepairOutput
        // 
        _btnBrowseRepairOutput.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnBrowseRepairOutput.Location = new Point(920, 68);
        _btnBrowseRepairOutput.Name = "_btnBrowseRepairOutput";
        _btnBrowseRepairOutput.Size = new Size(125, 30);
        _btnBrowseRepairOutput.TabIndex = 3;
        _btnBrowseRepairOutput.Text = "📁 Select Folder...";
        // 
        // _btnClearRepairOutput
        // 
        _btnClearRepairOutput.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnClearRepairOutput.Location = new Point(1055, 68);
        _btnClearRepairOutput.Name = "_btnClearRepairOutput";
        _btnClearRepairOutput.Size = new Size(80, 30);
        _btnClearRepairOutput.TabIndex = 4;
        _btnClearRepairOutput.Text = "✕ Clear";
        // 
        // _btnFixAll
        // 
        _btnFixAll.Enabled = false;
        _btnFixAll.Location = new Point(10, 115);
        _btnFixAll.Name = "_btnFixAll";
        _btnFixAll.Size = new Size(220, 40);
        _btnFixAll.TabIndex = 5;
        _btnFixAll.Text = "🔧 Fix All (Automatic Mode)";
        // 
        // _btnFixSelected
        // 
        _btnFixSelected.Enabled = false;
        _btnFixSelected.Location = new Point(245, 115);
        _btnFixSelected.Name = "_btnFixSelected";
        _btnFixSelected.Size = new Size(220, 40);
        _btnFixSelected.TabIndex = 6;
        _btnFixSelected.Text = "🎯 Fix Selected (Custom Mode)";
        // 
        // _btnRollback
        // 
        _btnRollback.Enabled = false;
        _btnRollback.Location = new Point(480, 115);
        _btnRollback.Name = "_btnRollback";
        _btnRollback.Size = new Size(200, 40);
        _btnRollback.TabIndex = 7;
        _btnRollback.Text = "↩ Rollback All Changes";
        // 
        // _btnExportGitDiff
        // 
        _btnExportGitDiff.Enabled = false;
        _btnExportGitDiff.Location = new Point(695, 115);
        _btnExportGitDiff.Name = "_btnExportGitDiff";
        _btnExportGitDiff.Size = new Size(200, 40);
        _btnExportGitDiff.TabIndex = 8;
        _btnExportGitDiff.Text = "\U0001fa79 Export Git Diff Patch";
        // 
        // _refactorTab
        // 
        _refactorTab.BackColor = Color.FromArgb(18, 20, 24);
        _refactorTab.Controls.Add(_lblRefactorPath);
        _refactorTab.Controls.Add(_txtRefactorPath);
        _refactorTab.Controls.Add(_btnBrowseRefactor);
        _refactorTab.Controls.Add(_chkWhatIf);
        _refactorTab.Controls.Add(_btnRefactor);
        _refactorTab.Controls.Add(_btnDepGraph);
        _refactorTab.Controls.Add(_btnHarmonize);
        _refactorTab.Controls.Add(_lblRefactorInfo);
        _refactorTab.Location = new Point(4, 34);
        _refactorTab.Name = "_refactorTab";
        _refactorTab.Padding = new Padding(10);
        _refactorTab.Size = new Size(1152, 592);
        _refactorTab.TabIndex = 2;
        _refactorTab.Text = "Refactor";
        // 
        // _lblRefactorPath
        // 
        _lblRefactorPath.Location = new Point(10, 15);
        _lblRefactorPath.Name = "_lblRefactorPath";
        _lblRefactorPath.Size = new Size(100, 25);
        _lblRefactorPath.TabIndex = 0;
        _lblRefactorPath.Text = "Project Path:";
        // 
        // _txtRefactorPath
        // 
        _txtRefactorPath.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _txtRefactorPath.Location = new Point(115, 13);
        _txtRefactorPath.Name = "_txtRefactorPath";
        _txtRefactorPath.PlaceholderText = "Paste project directory or .csproj/.cs file path...";
        _txtRefactorPath.Size = new Size(700, 23);
        _txtRefactorPath.TabIndex = 1;
        // 
        // _btnBrowseRefactor
        // 
        _btnBrowseRefactor.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _btnBrowseRefactor.Location = new Point(825, 11);
        _btnBrowseRefactor.Name = "_btnBrowseRefactor";
        _btnBrowseRefactor.Size = new Size(90, 30);
        _btnBrowseRefactor.TabIndex = 2;
        _btnBrowseRefactor.Text = "📁 Browse...";
        // 
        // _chkWhatIf
        // 
        _chkWhatIf.Checked = true;
        _chkWhatIf.CheckState = CheckState.Checked;
        _chkWhatIf.Location = new Point(10, 50);
        _chkWhatIf.Name = "_chkWhatIf";
        _chkWhatIf.Size = new Size(340, 25);
        _chkWhatIf.TabIndex = 3;
        _chkWhatIf.Text = "Dry Run (WhatIf) — preview only, no changes";
        // 
        // _btnRefactor
        // 
        _btnRefactor.Enabled = false;
        _btnRefactor.Location = new Point(360, 48);
        _btnRefactor.Name = "_btnRefactor";
        _btnRefactor.Size = new Size(150, 30);
        _btnRefactor.TabIndex = 4;
        _btnRefactor.Text = "🏗 Run Refactor";
        // 
        // _btnDepGraph
        // 
        _btnDepGraph.Enabled = false;
        _btnDepGraph.Location = new Point(520, 48);
        _btnDepGraph.Name = "_btnDepGraph";
        _btnDepGraph.Size = new Size(210, 30);
        _btnDepGraph.TabIndex = 5;
        _btnDepGraph.Text = "🕸 Dependency & Cycle Graph";
        // 
        // _btnHarmonize
        // 
        _btnHarmonize.Enabled = false;
        _btnHarmonize.Location = new Point(740, 48);
        _btnHarmonize.Name = "_btnHarmonize";
        _btnHarmonize.Size = new Size(235, 30);
        _btnHarmonize.TabIndex = 6;
        _btnHarmonize.Text = "⚙ Harmonize .csproj & .editorconfig";
        // 
        // _lblRefactorInfo
        // 
        _lblRefactorInfo.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _lblRefactorInfo.Location = new Point(10, 90);
        _lblRefactorInfo.Name = "_lblRefactorInfo";
        _lblRefactorInfo.Size = new Size(1100, 60);
        _lblRefactorInfo.TabIndex = 7;
        _lblRefactorInfo.Text = resources.GetString("_lblRefactorInfo.Text");
        // 
        // _consoleTab
        // 
        _consoleTab.BackColor = Color.FromArgb(18, 20, 24);
        _consoleTab.Controls.Add(_rtbConsole);
        _consoleTab.Controls.Add(_btnClearConsole);
        _consoleTab.Location = new Point(4, 34);
        _consoleTab.Name = "_consoleTab";
        _consoleTab.Size = new Size(1152, 592);
        _consoleTab.TabIndex = 3;
        _consoleTab.Text = "Activity";
        // 
        // _rtbConsole
        // 
        _rtbConsole.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _rtbConsole.Location = new Point(10, 10);
        _rtbConsole.Name = "_rtbConsole";
        _rtbConsole.Size = new Size(1132, 530);
        _rtbConsole.TabIndex = 0;
        _rtbConsole.Text = "";
        // 
        // _btnClearConsole
        // 
        _btnClearConsole.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        _btnClearConsole.Location = new Point(10, 550);
        _btnClearConsole.Name = "_btnClearConsole";
        _btnClearConsole.Size = new Size(120, 30);
        _btnClearConsole.TabIndex = 1;
        _btnClearConsole.Text = "Clear Console";
        // 
        // _lblMetricFindingsValue
        // 
        _lblMetricFindingsValue.Location = new Point(0, 0);
        _lblMetricFindingsValue.Name = "_lblMetricFindingsValue";
        _lblMetricFindingsValue.Size = new Size(100, 23);
        _lblMetricFindingsValue.TabIndex = 0;
        // 
        // _lblMetricRiskValue
        // 
        _lblMetricRiskValue.Location = new Point(0, 0);
        _lblMetricRiskValue.Name = "_lblMetricRiskValue";
        _lblMetricRiskValue.Size = new Size(100, 23);
        _lblMetricRiskValue.TabIndex = 0;
        // 
        // _lblMetricFilesValue
        // 
        _lblMetricFilesValue.Location = new Point(0, 0);
        _lblMetricFilesValue.Name = "_lblMetricFilesValue";
        _lblMetricFilesValue.Size = new Size(100, 23);
        _lblMetricFilesValue.TabIndex = 0;
        // 
        // _lblMetricCacheValue
        // 
        _lblMetricCacheValue.Location = new Point(0, 0);
        _lblMetricCacheValue.Name = "_lblMetricCacheValue";
        _lblMetricCacheValue.Size = new Size(100, 23);
        _lblMetricCacheValue.TabIndex = 0;
        // 
        // _lblMetricFindingsCaption
        // 
        _lblMetricFindingsCaption.Location = new Point(0, 0);
        _lblMetricFindingsCaption.Name = "_lblMetricFindingsCaption";
        _lblMetricFindingsCaption.Size = new Size(100, 23);
        _lblMetricFindingsCaption.TabIndex = 0;
        // 
        // _lblMetricRiskCaption
        // 
        _lblMetricRiskCaption.Location = new Point(0, 0);
        _lblMetricRiskCaption.Name = "_lblMetricRiskCaption";
        _lblMetricRiskCaption.Size = new Size(100, 23);
        _lblMetricRiskCaption.TabIndex = 0;
        // 
        // _lblMetricFilesCaption
        // 
        _lblMetricFilesCaption.Location = new Point(0, 0);
        _lblMetricFilesCaption.Name = "_lblMetricFilesCaption";
        _lblMetricFilesCaption.Size = new Size(100, 23);
        _lblMetricFilesCaption.TabIndex = 0;
        // 
        // _lblMetricCacheCaption
        // 
        _lblMetricCacheCaption.Location = new Point(0, 0);
        _lblMetricCacheCaption.Name = "_lblMetricCacheCaption";
        _lblMetricCacheCaption.Size = new Size(100, 23);
        _lblMetricCacheCaption.TabIndex = 0;
        // 
        // _footerPanel
        // 
        _footerPanel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _footerPanel.BackColor = Color.FromArgb(18, 21, 31);
        _footerPanel.ColumnCount = 2;
        _footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46F));
        _footerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54F));
        _footerPanel.Controls.Add(_progressMeter, 0, 0);
        _footerPanel.Controls.Add(_lblStatus, 1, 0);
        _footerPanel.Location = new Point(0, 720);
        _footerPanel.Name = "_footerPanel";
        _footerPanel.RowCount = 1;
        _footerPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        _footerPanel.Size = new Size(1184, 51);
        _footerPanel.TabIndex = 2;
        // 
        // _progressMeter
        // 
        _progressMeter.AccessibleName = "Audit and repair progress";
        _progressMeter.AccessibleRole = AccessibleRole.ProgressBar;
        _progressMeter.BackColor = Color.FromArgb(25, 29, 35);
        _progressMeter.Dock = DockStyle.Fill;
        _progressMeter.Font = new Font("Segoe UI Semibold", 9F);
        _progressMeter.ForeColor = Color.FromArgb(218, 226, 236);
        _progressMeter.Location = new Point(10, 8);
        _progressMeter.Margin = new Padding(10, 8, 6, 8);
        _progressMeter.Name = "_progressMeter";
        _progressMeter.ProgressPercentage = null;
        _progressMeter.Size = new Size(528, 35);
        _progressMeter.TabIndex = 0;
        _progressMeter.Text = "READY  •  Awaiting audit";
        // 
        // _lblStatus
        // 
        _lblStatus.AutoEllipsis = true;
        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.Location = new Point(550, 8);
        _lblStatus.Margin = new Padding(6, 8, 10, 8);
        _lblStatus.Name = "_lblStatus";
        _lblStatus.Size = new Size(624, 35);
        _lblStatus.TabIndex = 1;
        _lblStatus.Text = "Ready — paste any folder or single .cs file path, or click Browse.";
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        // 
        // MainForm
        // 
        ClientSize = new Size(1184, 781);
        Controls.Add(_header);
        Controls.Add(_tabControl);
        Controls.Add(_footerPanel);
        Icon = (Icon)resources.GetObject("$this.Icon");
        MinimumSize = new Size(1200, 820);
        Name = "MainForm";
        StartPosition = FormStartPosition.CenterScreen;
        Text = "★ Black Star Hydra 360 Pro Audit";
        _header.ResumeLayout(false);
        _tabControl.ResumeLayout(false);
        _auditTab.ResumeLayout(false);
        _auditTab.PerformLayout();
        _auditMetricsPanel.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)_dataGrid).EndInit();
        _repairTab.ResumeLayout(false);
        _repairTab.PerformLayout();
        _refactorTab.ResumeLayout(false);
        _refactorTab.PerformLayout();
        _consoleTab.ResumeLayout(false);
        _footerPanel.ResumeLayout(false);
        ResumeLayout(false);
    }

    private static void ConfigureMetricCard(
        Panel card,
        Label value,
        Label caption,
        string initialValue,
        string captionText,
        string accessibleName)
    {
        card.AccessibleName = accessibleName;
        card.BackColor = Color.FromArgb(18, 21, 31);
        card.Dock = DockStyle.Fill;
        card.Padding = new Padding(12, 4, 8, 3);

        value.AccessibleName = accessibleName + " value";
        value.Dock = DockStyle.Top;
        value.Height = 34;
        value.Text = initialValue;
        value.TextAlign = ContentAlignment.MiddleLeft;

        caption.AccessibleName = accessibleName + " label";
        caption.Dock = DockStyle.Bottom;
        caption.Height = 18;
        caption.Text = captionText;
        caption.TextAlign = ContentAlignment.MiddleLeft;

        card.Controls.Add(value);
        card.Controls.Add(caption);
    }

    #endregion

    private DataGridViewTextBoxColumn dataGridViewTextBoxColumn1;
    private DataGridViewTextBoxColumn dataGridViewTextBoxColumn2;
    private DataGridViewTextBoxColumn dataGridViewTextBoxColumn3;
    private DataGridViewTextBoxColumn dataGridViewTextBoxColumn4;
    private DataGridViewTextBoxColumn dataGridViewTextBoxColumn5;
    private DataGridViewTextBoxColumn dataGridViewTextBoxColumn6;
    private DataGridViewTextBoxColumn dataGridViewTextBoxColumn7;
    private DataGridViewTextBoxColumn dataGridViewTextBoxColumn8;
}