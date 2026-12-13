using System.Drawing.Drawing2D;

namespace BlackStarHydra360.Theme;

/// <summary><!-- scaffold -->Scaffold documentation for class ProgressMeterControl.</summary>
public sealed class ProgressMeterControl : Control
{
    private int? _progressPercentage;
    private readonly Font _meterFont;

    /// <summary><!-- scaffold -->Scaffold documentation for constructor ProgressMeterControl.</summary>
    public ProgressMeterControl()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint,
            true);

        BackColor = Color.FromArgb(25, 29, 35);
        ForeColor = Color.FromArgb(218, 226, 236);
        _meterFont = new Font("Segoe UI Semibold", 9f, FontStyle.Regular, GraphicsUnit.Point);
        Font = _meterFont;
        AccessibleRole = AccessibleRole.ProgressBar;
        AccessibleName = "Audit progress meter";
        Size = new Size(520, 34);
        Text = "READY  •  Awaiting audit";
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property ProgressPercentage.</summary>
    public int? ProgressPercentage
    {
        get => _progressPercentage;
        set
        {
            int? next = value is null ? null : Math.Clamp(value.Value, 0, 100);
            if (_progressPercentage == next)
                return;

            _progressPercentage = next;
            Invalidate();
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method OnPaint.</summary>
    /// <param name="e"><!-- scaffold -->Scaffold documentation for PaintEventArgs parameter e.</param>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;

        Rectangle bounds = ClientRectangle;
        bounds.Inflate(-1, -1);
        using GraphicsPath panelPath = CreateRoundedRectangle(bounds, 9);
        using SolidBrush panelBrush = new(BackColor);
        using Pen borderPen = new(Color.FromArgb(53, 65, 78));
        graphics.FillPath(panelBrush, panelPath);
        graphics.DrawPath(borderPen, panelPath);

        const int meterSize = 20;
        Rectangle meterBounds = new(9, (Height - meterSize) / 2, meterSize, meterSize);
        using Pen trackPen = new(Color.FromArgb(65, 78, 93), 2.5f);
        graphics.DrawArc(trackPen, meterBounds, -90, 360);

        using Pen progressPen = new(Color.FromArgb(56, 152, 236), 2.5f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        float sweepAngle = _progressPercentage is { } percentage
            ? percentage * 3.6f
            : 100f;
        graphics.DrawArc(progressPen, meterBounds, -90, sweepAngle);

        string displayText = string.IsNullOrWhiteSpace(Text) ? "Working..." : Text;
        Rectangle textBounds = new(meterBounds.Right + 10, 0, Math.Max(0, Width - meterBounds.Right - 19), Height);
        TextRenderer.DrawText(
            graphics,
            displayText,
            Font,
            textBounds,
            ForeColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private static GraphicsPath CreateRoundedRectangle(Rectangle rectangle, int radius)
    {
        int diameter = radius * 2;
        GraphicsPath path = new();
        path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    /// <param name="disposing"><!-- scaffold -->Scaffold documentation for bool parameter disposing.</param>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _meterFont.Dispose();
    }
}
