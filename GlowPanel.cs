using BlackStarHydra360.Theme;
using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace BlackStarHydra360;

/// <summary>
/// Panel with a soft anti-aliased glow border effect, geometry/brush caching for zero-allocation
/// steady-state <c>WM_PAINT</c> frames, and deterministic GDI handle disposal.
/// </summary>
public sealed class GlowPanel : Panel
{
    private const int GlowRingCount = 8;
    private const int BorderInset = 2;
    private const int BorderWidth = 1;

    private static readonly Color SheenTopColor = Color.FromArgb(6, 255, 255, 255);
    private static readonly Color SheenBottomColor = Color.FromArgb(0, 0, 0, 0);
    private static readonly Color InnerHairlineColor = Color.FromArgb(18, 255, 255, 255);

    private Color _glowColor = DarkTheme.GlowBlue;
    private int _cornerRadius = 8;

    // Cached GDI geometry (rebuilt only when ClientSize or CornerRadius changes)
    private Size _cachedGeometrySize = Size.Empty;
    private int _cachedGeometryRadius = -1;
    private GraphicsPath? _outerPath;
    private GraphicsPath? _innerPath;
    private GraphicsPath[]? _glowRingPaths;

    // Cached GDI pens & brushes (rebuilt only when GlowColor or BackColor changes)
    private Color _cachedPenGlowColor = Color.Empty;
    private Pen? _borderPen;
    private Pen? _innerHairlinePen;
    private Pen[]? _glowRingPens;

    private Color _cachedBgColor = Color.Empty;
    private SolidBrush? _bgBrush;

    /// <summary><!-- scaffold -->Scaffold documentation for constructor GlowPanel.</summary>
    public GlowPanel()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        UpdateStyles();
        BackColor = DarkTheme.BackgroundSecondary;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property GlowColor.</summary>
    [Browsable(true)]
    [Category("Appearance")]
    [Description("The accent color used to render the border and multi-ring outer glow.")]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
    public Color GlowColor
    {
        get => _glowColor;
        set
        {
            if (_glowColor == value)
                return;

            _glowColor = value;
            InvalidatePenCache();
            Invalidate();
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property CornerRadius.</summary>
    [Browsable(true)]
    [Category("Appearance")]
    [Description("Corner radius in pixels for the rounded glow border.")]
    [DefaultValue(8)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
    public int CornerRadius
    {
        get => _cornerRadius;
        set
        {
            int clamped = Math.Max(0, value);
            if (_cornerRadius == clamped)
                return;

            _cornerRadius = clamped;
            InvalidateGeometryCache();
            Invalidate();
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method OnBackColorChanged.</summary>
    /// <param name="e"><!-- scaffold -->Scaffold documentation for EventArgs parameter e.</param>
    protected override void OnBackColorChanged(EventArgs e)
    {
        base.OnBackColorChanged(e);
        InvalidateBackgroundBrush();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method OnSizeChanged.</summary>
    /// <param name="e"><!-- scaffold -->Scaffold documentation for EventArgs parameter e.</param>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        InvalidateGeometryCache();
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method OnPaintBackground.</summary>
    /// <param name="e"><!-- scaffold -->Scaffold documentation for PaintEventArgs parameter e.</param>
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // Opaque background is painted directly in OnPaint to eliminate double fill-rate overdraw.
        if (BackColor.A < 255)
        {
            base.OnPaintBackground(e);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method OnPaint.</summary>
    /// <param name="e"><!-- scaffold -->Scaffold documentation for PaintEventArgs parameter e.</param>
    protected override void OnPaint(PaintEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        Rectangle clientRect = ClientRectangle;
        if (clientRect.Width <= 0 || clientRect.Height <= 0)
            return;

        Graphics g = e.Graphics;
        SolidBrush bgBrush = EnsureBackgroundBrush();
        g.FillRectangle(bgBrush, clientRect);

        Rectangle rect = clientRect;
        rect.Inflate(-BorderInset, -BorderInset);
        if (rect.Width <= 2 || rect.Height <= 2)
            return;

        SmoothingMode prevSmoothing = g.SmoothingMode;
        PixelOffsetMode prevPixelOffset = g.PixelOffsetMode;

        try
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            EnsureGeometryCache(rect);
            EnsurePenCache();

            if (_outerPath is not null)
            {
                using LinearGradientBrush fillBrush = new(
                    rect,
                    SheenTopColor,
                    SheenBottomColor,
                    LinearGradientMode.Vertical);
                g.FillPath(fillBrush, _outerPath);

                if (_borderPen is not null)
                    g.DrawPath(_borderPen, _outerPath);
            }

            if (_innerPath is not null && _innerHairlinePen is not null)
            {
                g.DrawPath(_innerHairlinePen, _innerPath);
            }

            if (_glowRingPaths is not null && _glowRingPens is not null)
            {
                for (int i = 0; i < GlowRingCount; i++)
                {
                    g.DrawPath(_glowRingPens[i], _glowRingPaths[i]);
                }
            }
        }
        finally
        {
            g.SmoothingMode = prevSmoothing;
            g.PixelOffsetMode = prevPixelOffset;
        }
    }

    private SolidBrush EnsureBackgroundBrush()
    {
        if (_bgBrush is not null && _cachedBgColor == BackColor)
            return _bgBrush;

        _bgBrush?.Dispose();
        _cachedBgColor = BackColor;
        _bgBrush = new SolidBrush(BackColor);
        return _bgBrush;
    }

    private void EnsureGeometryCache(Rectangle rect)
    {
        if (_outerPath is not null &&
            _cachedGeometrySize == rect.Size &&
            _cachedGeometryRadius == _cornerRadius)
        {
            return;
        }

        InvalidateGeometryCache();

        _outerPath = CreateRoundedRectPath(rect, _cornerRadius);

        Rectangle innerRect = rect;
        innerRect.Inflate(-1, -1);
        if (innerRect.Width > 0 && innerRect.Height > 0)
        {
            _innerPath = CreateRoundedRectPath(innerRect, Math.Max(0, _cornerRadius - 1));
        }

        GraphicsPath[] rings = new GraphicsPath[GlowRingCount];
        try
        {
            for (int i = 0; i < GlowRingCount; i++)
            {
                int ringOffset = i + 1;
                Rectangle glowRect = rect;
                glowRect.Inflate(ringOffset, ringOffset);
                rings[i] = CreateRoundedRectPath(glowRect, _cornerRadius + ringOffset);
            }
        }
        catch
        {
            for (int i = 0; i < rings.Length; i++)
                rings[i]?.Dispose();
            throw;
        }

        _glowRingPaths = rings;
        _cachedGeometrySize = rect.Size;
        _cachedGeometryRadius = _cornerRadius;
    }

    private void EnsurePenCache()
    {
        if (_borderPen is not null && _cachedPenGlowColor == _glowColor)
            return;

        InvalidatePenCache();

        _borderPen = new Pen(_glowColor, BorderWidth);
        _innerHairlinePen = new Pen(InnerHairlineColor, 1f);

        Pen[] pens = new Pen[GlowRingCount];
        try
        {
            for (int i = 0; i < GlowRingCount; i++)
            {
                int ringIndex = i + 1;
                float alpha = 255f * (1f - (ringIndex / (float)GlowRingCount)) * 0.15f;
                int clampedAlpha = Math.Clamp((int)alpha, 0, 255);
                Color fadeColor = Color.FromArgb(clampedAlpha, _glowColor);
                pens[i] = new Pen(fadeColor, 1f);
            }
        }
        catch
        {
            for (int i = 0; i < pens.Length; i++)
                pens[i]?.Dispose();
            throw;
        }

        _glowRingPens = pens;
        _cachedPenGlowColor = _glowColor;
    }

    private static GraphicsPath CreateRoundedRectPath(Rectangle bounds, int radius)
    {
        GraphicsPath path = new();
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return path;

        int maxRadius = Math.Min(bounds.Width, bounds.Height) / 2;
        int effectiveRadius = Math.Clamp(radius, 0, maxRadius);
        if (effectiveRadius <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

        int d = effectiveRadius * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void InvalidateGeometryCache()
    {
        _outerPath?.Dispose();
        _outerPath = null;

        _innerPath?.Dispose();
        _innerPath = null;

        if (_glowRingPaths is not null)
        {
            for (int i = 0; i < _glowRingPaths.Length; i++)
            {
                _glowRingPaths[i]?.Dispose();
            }
            _glowRingPaths = null;
        }

        _cachedGeometrySize = Size.Empty;
        _cachedGeometryRadius = -1;
    }

    private void InvalidatePenCache()
    {
        _borderPen?.Dispose();
        _borderPen = null;

        _innerHairlinePen?.Dispose();
        _innerHairlinePen = null;

        if (_glowRingPens is not null)
        {
            for (int i = 0; i < _glowRingPens.Length; i++)
            {
                _glowRingPens[i]?.Dispose();
            }
            _glowRingPens = null;
        }

        _cachedPenGlowColor = Color.Empty;
    }

    private void InvalidateBackgroundBrush()
    {
        _bgBrush?.Dispose();
        _bgBrush = null;
        _cachedBgColor = Color.Empty;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    /// <param name="disposing"><!-- scaffold -->Scaffold documentation for bool parameter disposing.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            InvalidateGeometryCache();
            InvalidatePenCache();
            InvalidateBackgroundBrush();
        }

        base.Dispose(disposing);
    }
}