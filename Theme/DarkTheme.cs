using System.Runtime.Loader;

namespace BlackStarHydra360.Theme;

/// <summary>
/// Dark theme color palette and control styling helpers with zero-leak shared GDI font management
/// and clean <see cref="AssemblyLoadContext"/> unloading support.
/// </summary>
public static class DarkTheme
{
    // Backgrounds
    /// <summary><!-- scaffold -->Scaffold documentation for field BackgroundPrimary.</summary>
    public static readonly Color BackgroundPrimary = Color.FromArgb(8, 9, 14);
    /// <summary><!-- scaffold -->Scaffold documentation for field BackgroundSecondary.</summary>
    public static readonly Color BackgroundSecondary = Color.FromArgb(18, 21, 31);
    /// <summary><!-- scaffold -->Scaffold documentation for field BackgroundTertiary.</summary>
    public static readonly Color BackgroundTertiary = Color.FromArgb(28, 32, 46);
    /// <summary><!-- scaffold -->Scaffold documentation for field BackgroundElevated.</summary>
    public static readonly Color BackgroundElevated = Color.FromArgb(36, 41, 58);
    /// <summary><!-- scaffold -->Scaffold documentation for field RichTextBoxBackground.</summary>
    public static readonly Color RichTextBoxBackground = Color.FromArgb(5, 6, 10);
    /// <summary><!-- scaffold -->Scaffold documentation for field BorderColor.</summary>
    public static readonly Color BorderColor = Color.FromArgb(48, 54, 72);
    /// <summary><!-- scaffold -->Scaffold documentation for field BorderColorBright.</summary>
    public static readonly Color BorderColorBright = Color.FromArgb(70, 78, 102);
    /// <summary><!-- scaffold -->Scaffold documentation for field ButtonHoverBackground.</summary>
    public static readonly Color ButtonHoverBackground = Color.FromArgb(48, 54, 76);

    // Accents
    /// <summary><!-- scaffold -->Scaffold documentation for field AccentRed.</summary>
    public static readonly Color AccentRed = Color.FromArgb(196, 52, 64);
    /// <summary><!-- scaffold -->Scaffold documentation for field AccentRedBright.</summary>
    public static readonly Color AccentRedBright = Color.FromArgb(226, 74, 88);
    /// <summary><!-- scaffold -->Scaffold documentation for field AccentRedPressed.</summary>
    public static readonly Color AccentRedPressed = Color.FromArgb(160, 40, 50);
    /// <summary><!-- scaffold -->Scaffold documentation for field AccentGreen.</summary>
    public static readonly Color AccentGreen = Color.FromArgb(56, 190, 108);
    /// <summary><!-- scaffold -->Scaffold documentation for field AccentBlue.</summary>
    public static readonly Color AccentBlue = Color.FromArgb(64, 148, 214);
    /// <summary><!-- scaffold -->Scaffold documentation for field AccentOrange.</summary>
    public static readonly Color AccentOrange = Color.FromArgb(212, 142, 48);
    /// <summary><!-- scaffold -->Scaffold documentation for field AccentViolet.</summary>
    public static readonly Color AccentViolet = Color.FromArgb(140, 108, 210);
    /// <summary><!-- scaffold -->Scaffold documentation for field AccentCyan.</summary>
    public static readonly Color AccentCyan = Color.FromArgb(80, 200, 220);

    // Text
    /// <summary><!-- scaffold -->Scaffold documentation for field TextPrimary.</summary>
    public static readonly Color TextPrimary = Color.FromArgb(226, 230, 240);
    /// <summary><!-- scaffold -->Scaffold documentation for field TextPrimaryOnAccent.</summary>
    public static readonly Color TextPrimaryOnAccent = Color.FromArgb(245, 235, 236);
    /// <summary><!-- scaffold -->Scaffold documentation for field TextSecondary.</summary>
    public static readonly Color TextSecondary = Color.FromArgb(162, 172, 190);
    /// <summary><!-- scaffold -->Scaffold documentation for field TextDim.</summary>
    public static readonly Color TextDim = Color.FromArgb(96, 106, 128);

    // Glow
    /// <summary><!-- scaffold -->Scaffold documentation for field GlowRed.</summary>
    public static readonly Color GlowRed = Color.FromArgb(90, 196, 52, 64);
    /// <summary><!-- scaffold -->Scaffold documentation for field GlowBlue.</summary>
    public static readonly Color GlowBlue = Color.FromArgb(90, 64, 148, 214);
    /// <summary><!-- scaffold -->Scaffold documentation for field GlowGreen.</summary>
    public static readonly Color GlowGreen = Color.FromArgb(90, 56, 190, 108);
    /// <summary><!-- scaffold -->Scaffold documentation for field GlowViolet.</summary>
    public static readonly Color GlowViolet = Color.FromArgb(70, 140, 108, 210);

    // Shared GDI fonts (reused across all controls to prevent native HFONT handle leaks)
    private static readonly Font FormFont = new("Segoe UI", 9.0f, FontStyle.Regular, GraphicsUnit.Point);
    private static readonly Font TextBoxFont = new("Consolas", 9.0f, FontStyle.Regular, GraphicsUnit.Point);
    private static readonly Font RichTextBoxFont = new("Consolas", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
    private static readonly Font ButtonFont = new("Segoe UI Semibold", 9.0f, FontStyle.Regular, GraphicsUnit.Point);
    private static readonly Font HeaderFont = new("Segoe UI", 16.0f, FontStyle.Bold, GraphicsUnit.Point);

    private static int _resourcesReleased;

    static DarkTheme()
    {
        AssemblyLoadContext? loadContext = AssemblyLoadContext.GetLoadContext(typeof(DarkTheme).Assembly);
        if (loadContext is not null && loadContext != AssemblyLoadContext.Default)
        {
            loadContext.Unloading += static _ => ReleaseSharedResources();
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for property Header.</summary>
    public static Font Header => Volatile.Read(ref _resourcesReleased) == 0 ? HeaderFont : Control.DefaultFont;

    /// <summary><!-- scaffold -->Scaffold documentation for method ApplyToForm.</summary>
    /// <param name="form"><!-- scaffold -->Scaffold documentation for Form parameter form.</param>
    public static void ApplyToForm(Form form)
    {
        ArgumentNullException.ThrowIfNull(form);

        form.BackColor = BackgroundPrimary;
        form.ForeColor = TextPrimary;
        if (Volatile.Read(ref _resourcesReleased) == 0)
            form.Font = FormFont;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ApplyToButton.</summary>
    /// <param name="btn"><!-- scaffold -->Scaffold documentation for Button parameter btn.</param>
    public static void ApplyToButton(Button btn)
    {
        ArgumentNullException.ThrowIfNull(btn);

        btn.BackColor = BackgroundElevated;
        btn.ForeColor = TextPrimary;
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderColor = BorderColorBright;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseDownBackColor = AccentRed;
        btn.FlatAppearance.MouseOverBackColor = ButtonHoverBackground;
        if (Volatile.Read(ref _resourcesReleased) == 0)
            btn.Font = ButtonFont;
        btn.Cursor = Cursors.Hand;
        btn.UseVisualStyleBackColor = false;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ApplyToPrimaryButton.</summary>
    /// <param name="btn"><!-- scaffold -->Scaffold documentation for Button parameter btn.</param>
    public static void ApplyToPrimaryButton(Button btn)
    {
        ArgumentNullException.ThrowIfNull(btn);

        ApplyToButton(btn);
        btn.BackColor = AccentRed;
        btn.ForeColor = TextPrimaryOnAccent;
        btn.FlatAppearance.BorderColor = AccentRedBright;
        btn.FlatAppearance.MouseOverBackColor = AccentRedBright;
        btn.FlatAppearance.MouseDownBackColor = AccentRedPressed;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ApplyToTextBox.</summary>
    /// <param name="tb"><!-- scaffold -->Scaffold documentation for TextBox parameter tb.</param>
    public static void ApplyToTextBox(TextBox tb)
    {
        ArgumentNullException.ThrowIfNull(tb);

        tb.BackColor = BackgroundSecondary;
        tb.ForeColor = TextPrimary;
        tb.BorderStyle = BorderStyle.FixedSingle;
        if (Volatile.Read(ref _resourcesReleased) == 0)
            tb.Font = TextBoxFont;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ApplyToLabel.</summary>
    /// <param name="lbl"><!-- scaffold -->Scaffold documentation for Label parameter lbl.</param>
    public static void ApplyToLabel(Label lbl)
    {
        ArgumentNullException.ThrowIfNull(lbl);

        lbl.ForeColor = TextSecondary;
        lbl.BackColor = Color.Transparent;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ApplyToProgressBar.</summary>
    /// <param name="pb"><!-- scaffold -->Scaffold documentation for ProgressBar parameter pb.</param>
    public static void ApplyToProgressBar(ProgressBar pb)
    {
        ArgumentNullException.ThrowIfNull(pb);

        pb.BackColor = BackgroundSecondary;
        pb.ForeColor = AccentGreen;
        pb.Style = ProgressBarStyle.Continuous;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ApplyToRichTextBox.</summary>
    /// <param name="rtb"><!-- scaffold -->Scaffold documentation for RichTextBox parameter rtb.</param>
    public static void ApplyToRichTextBox(RichTextBox rtb)
    {
        ArgumentNullException.ThrowIfNull(rtb);

        rtb.BackColor = RichTextBoxBackground;
        rtb.ForeColor = TextSecondary;
        if (Volatile.Read(ref _resourcesReleased) == 0)
            rtb.Font = RichTextBoxFont;
        rtb.BorderStyle = BorderStyle.None;
        rtb.ReadOnly = true;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ApplyToComboBox.</summary>
    /// <param name="cb"><!-- scaffold -->Scaffold documentation for ComboBox parameter cb.</param>
    public static void ApplyToComboBox(ComboBox cb)
    {
        ArgumentNullException.ThrowIfNull(cb);

        cb.BackColor = BackgroundSecondary;
        cb.ForeColor = TextPrimary;
        cb.FlatStyle = FlatStyle.Flat;
        if (Volatile.Read(ref _resourcesReleased) == 0)
            cb.Font = ButtonFont;
    }

    /// <summary>
    /// Deterministically disposes shared native GDI <see cref="Font"/> handles on shutdown or hot-reload unload.
    /// Safe to invoke multiple times across concurrent threads.
    /// </summary>
    public static void ReleaseSharedResources()
    {
        if (Interlocked.Exchange(ref _resourcesReleased, 1) != 0)
            return;

        FormFont.Dispose();
        TextBoxFont.Dispose();
        RichTextBoxFont.Dispose();
        ButtonFont.Dispose();
        HeaderFont.Dispose();
    }
}