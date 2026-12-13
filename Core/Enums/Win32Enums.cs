using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System;

namespace BlackStarHydra360.Core.Enums;

/// <summary>
/// Identifies a cataloged Win32 constant group supported by <see cref="Win32ConstantCatalog"/>.
/// </summary>
public enum Win32EnumKind
{
    /// <summary>
    /// Win32 window message constants (<see cref="WindowMessage"/>).
    /// </summary>
    WindowMessage = 0,

    /// <summary>
    /// Win32 <c>ShowWindow</c> command constants (<see cref="ShowWindowCommand"/>).
    /// </summary>
    ShowWindowCommand = 1,

    /// <summary>
    /// Win32 <c>WM_SETREDRAW</c> state constants (<see cref="RedrawState"/>).
    /// </summary>
    RedrawState = 2,
}

/// <summary>
/// Win32 window messages (<c>WM_*</c>) consumed by native window procedures and P/Invoke analyzers.
/// </summary>
public enum WindowMessage
{
    /// <summary><c>WM_NULL</c> (0x0000).</summary>
    Null = 0x0000,

    /// <summary><c>WM_CREATE</c> (0x0001).</summary>
    Create = 0x0001,

    /// <summary><c>WM_DESTROY</c> (0x0002).</summary>
    Destroy = 0x0002,

    /// <summary><c>WM_MOVE</c> (0x0003).</summary>
    Move = 0x0003,

    /// <summary><c>WM_SIZE</c> (0x0005).</summary>
    Size = 0x0005,

    /// <summary><c>WM_ACTIVATE</c> (0x0006).</summary>
    Activate = 0x0006,

    /// <summary><c>WM_SETFOCUS</c> (0x0007).</summary>
    SetFocus = 0x0007,

    /// <summary><c>WM_KILLFOCUS</c> (0x0008).</summary>
    KillFocus = 0x0008,

    /// <summary><c>WM_ENABLE</c> (0x000A).</summary>
    Enable = 0x000A,

    /// <summary><c>WM_SETREDRAW</c> (0x000B).</summary>
    SetRedraw = 0x000B,

    /// <summary><c>WM_SETTEXT</c> (0x000C).</summary>
    SetText = 0x000C,

    /// <summary><c>WM_GETTEXT</c> (0x000D).</summary>
    GetText = 0x000D,

    /// <summary><c>WM_GETTEXTLENGTH</c> (0x000E).</summary>
    GetTextLength = 0x000E,

    /// <summary><c>WM_PAINT</c> (0x000F).</summary>
    Paint = 0x000F,

    /// <summary><c>WM_CLOSE</c> (0x0010).</summary>
    Close = 0x0010,

    /// <summary><c>WM_QUIT</c> (0x0012).</summary>
    Quit = 0x0012,

    /// <summary><c>WM_ERASEBKGND</c> (0x0014).</summary>
    EraseBackground = 0x0014,

    /// <summary><c>WM_SHOWWINDOW</c> (0x0018).</summary>
    ShowWindow = 0x0018,

    /// <summary><c>WM_ACTIVATEAPP</c> (0x001C).</summary>
    ActivateApp = 0x001C,

    /// <summary><c>WM_SETCURSOR</c> (0x0020).</summary>
    SetCursor = 0x0020,

    /// <summary><c>WM_MOUSEACTIVATE</c> (0x0021).</summary>
    MouseActivate = 0x0021,

    /// <summary><c>WM_GETMINMAXINFO</c> (0x0024).</summary>
    GetMinMaxInfo = 0x0024,

    /// <summary><c>WM_SETFONT</c> (0x0030).</summary>
    SetFont = 0x0030,

    /// <summary><c>WM_GETFONT</c> (0x0031).</summary>
    GetFont = 0x0031,

    /// <summary><c>WM_WINDOWPOSCHANGING</c> (0x0046).</summary>
    WindowPosChanging = 0x0046,

    /// <summary><c>WM_WINDOWPOSCHANGED</c> (0x0047).</summary>
    WindowPosChanged = 0x0047,

    /// <summary><c>WM_NOTIFY</c> (0x004E).</summary>
    Notify = 0x004E,

    /// <summary><c>WM_CONTEXTMENU</c> (0x007B).</summary>
    ContextMenu = 0x007B,

    /// <summary><c>WM_STYLECHANGING</c> (0x007C).</summary>
    StyleChanging = 0x007C,

    /// <summary><c>WM_STYLECHANGED</c> (0x007D).</summary>
    StyleChanged = 0x007D,

    /// <summary><c>WM_GETICON</c> (0x007F).</summary>
    GetIcon = 0x007F,

    /// <summary><c>WM_SETICON</c> (0x0080).</summary>
    SetIcon = 0x0080,

    /// <summary><c>WM_NCCREATE</c> (0x0081).</summary>
    NcCreate = 0x0081,

    /// <summary><c>WM_NCDESTROY</c> (0x0082).</summary>
    NcDestroy = 0x0082,

    /// <summary><c>WM_NCCALCSIZE</c> (0x0083).</summary>
    NcCalcSize = 0x0083,

    /// <summary><c>WM_NCHITTEST</c> (0x0084).</summary>
    NcHitTest = 0x0084,

    /// <summary><c>WM_NCPAINT</c> (0x0085).</summary>
    NcPaint = 0x0085,

    /// <summary><c>WM_NCACTIVATE</c> (0x0086).</summary>
    NcActivate = 0x0086,

    /// <summary><c>WM_GETDLGCODE</c> (0x0087).</summary>
    GetDlgCode = 0x0087,

    /// <summary><c>WM_NCMOUSEMOVE</c> (0x00A0).</summary>
    NcMouseMove = 0x00A0,

    /// <summary><c>WM_NCLBUTTONDOWN</c> (0x00A1).</summary>
    NcLButtonDown = 0x00A1,

    /// <summary><c>WM_NCLBUTTONUP</c> (0x00A2).</summary>
    NcLButtonUp = 0x00A2,

    /// <summary><c>WM_KEYDOWN</c> (0x0100).</summary>
    KeyDown = 0x0100,

    /// <summary><c>WM_KEYUP</c> (0x0101).</summary>
    KeyUp = 0x0101,

    /// <summary><c>WM_CHAR</c> (0x0102).</summary>
    Character = 0x0102,

    /// <summary><c>WM_SYSKEYDOWN</c> (0x0104).</summary>
    SysKeyDown = 0x0104,

    /// <summary><c>WM_SYSKEYUP</c> (0x0105).</summary>
    SysKeyUp = 0x0105,

    /// <summary><c>WM_INITDIALOG</c> (0x0110).</summary>
    InitDialog = 0x0110,

    /// <summary><c>WM_COMMAND</c> (0x0111).</summary>
    Command = 0x0111,

    /// <summary><c>WM_SYSCOMMAND</c> (0x0112).</summary>
    SysCommand = 0x0112,

    /// <summary><c>WM_TIMER</c> (0x0113).</summary>
    Timer = 0x0113,

    /// <summary><c>WM_HSCROLL</c> (0x0114).</summary>
    HScroll = 0x0114,

    /// <summary><c>WM_VSCROLL</c> (0x0115).</summary>
    VScroll = 0x0115,

    /// <summary><c>WM_INITMENUPOPUP</c> (0x0117).</summary>
    InitMenuPopup = 0x0117,

    /// <summary><c>WM_CTLCOLOREDIT</c> (0x0133).</summary>
    CtlColorEdit = 0x0133,

    /// <summary><c>WM_CTLCOLORLISTBOX</c> (0x0134).</summary>
    CtlColorListBox = 0x0134,

    /// <summary><c>WM_CTLCOLORBTN</c> (0x0135).</summary>
    CtlColorBtn = 0x0135,

    /// <summary><c>WM_CTLCOLORSTATIC</c> (0x0138).</summary>
    CtlColorStatic = 0x0138,

    /// <summary><c>WM_MOUSEMOVE</c> (0x0200).</summary>
    MouseMove = 0x0200,

    /// <summary><c>WM_LBUTTONDOWN</c> (0x0201).</summary>
    LButtonDown = 0x0201,

    /// <summary><c>WM_LBUTTONUP</c> (0x0202).</summary>
    LButtonUp = 0x0202,

    /// <summary><c>WM_LBUTTONDBLCLK</c> (0x0203).</summary>
    LButtonDblClick = 0x0203,

    /// <summary><c>WM_RBUTTONDOWN</c> (0x0204).</summary>
    RButtonDown = 0x0204,

    /// <summary><c>WM_RBUTTONUP</c> (0x0205).</summary>
    RButtonUp = 0x0205,

    /// <summary><c>WM_MBUTTONDOWN</c> (0x0207).</summary>
    MButtonDown = 0x0207,

    /// <summary><c>WM_MBUTTONUP</c> (0x0208).</summary>
    MButtonUp = 0x0208,

    /// <summary><c>WM_MOUSEWHEEL</c> (0x020A).</summary>
    MouseWheel = 0x020A,

    /// <summary><c>WM_MOUSEHWHEEL</c> (0x020E).</summary>
    MouseHWheel = 0x020E,

    /// <summary><c>WM_CAPTURECHANGED</c> (0x0215).</summary>
    CaptureChanged = 0x0215,

    /// <summary><c>WM_ENTERSIZEMOVE</c> (0x0231).</summary>
    EnterSizeMove = 0x0231,

    /// <summary><c>WM_EXITSIZEMOVE</c> (0x0232).</summary>
    ExitSizeMove = 0x0232,

    /// <summary><c>WM_MOUSEHOVER</c> (0x02A1).</summary>
    MouseHover = 0x02A1,

    /// <summary><c>WM_MOUSELEAVE</c> (0x02A3).</summary>
    MouseLeave = 0x02A3,

    /// <summary><c>WM_DPICHANGED</c> (0x02E0).</summary>
    DpiChanged = 0x02E0,

    /// <summary><c>WM_THEMECHANGED</c> (0x031A).</summary>
    ThemeChanged = 0x031A,

    /// <summary><c>WM_CLIPBOARDUPDATE</c> (0x031D).</summary>
    ClipboardUpdate = 0x031D,

    /// <summary><c>WM_USER</c> (0x0400) — base of private window-class messages (<c>0x0400..0x7FFF</c>).</summary>
    User = 0x0400,

    /// <summary><c>WM_APP</c> (0x8000) — base of private application messages (<c>0x8000..0xBFFF</c>).</summary>
    App = 0x8000,
}

/// <summary>
/// Win32 <c>ShowWindow</c> commands (<c>SW_*</c>).
/// </summary>
public enum ShowWindowCommand
{
    /// <summary><c>SW_HIDE</c> (0).</summary>
    Hide = 0,

    /// <summary><c>SW_SHOWNORMAL</c> (1).</summary>
    ShowNormal = 1,

    /// <summary><c>SW_SHOWMINIMIZED</c> (2).</summary>
    ShowMinimized = 2,

    /// <summary><c>SW_SHOWMAXIMIZED</c> (3).</summary>
    ShowMaximized = 3,

    /// <summary><c>SW_SHOWNOACTIVATE</c> (4).</summary>
    ShowNoActivate = 4,

    /// <summary><c>SW_SHOW</c> (5).</summary>
    Show = 5,

    /// <summary><c>SW_MINIMIZE</c> (6).</summary>
    Minimize = 6,

    /// <summary><c>SW_SHOWMINNOACTIVE</c> (7).</summary>
    ShowMinNoActive = 7,

    /// <summary><c>SW_SHOWNA</c> (8).</summary>
    ShowNa = 8,

    /// <summary><c>SW_RESTORE</c> (9).</summary>
    Restore = 9,

    /// <summary><c>SW_SHOWDEFAULT</c> (10).</summary>
    ShowDefault = 10,

    /// <summary><c>SW_FORCEMINIMIZE</c> (11).</summary>
    ForceMinimize = 11,
}

/// <summary>
/// Win32 <c>WM_SETREDRAW</c> <c>wParam</c> state flags.
/// </summary>
public enum RedrawState
{
    /// <summary>Disables redrawing (<c>FALSE</c> / 0).</summary>
    Disable = 0,

    /// <summary>Enables redrawing (<c>TRUE</c> / 1).</summary>
    Enable = 1,
}

/// <summary>
/// Immutable, O(1) lookup tables for translating raw Win32 integer constants into named enum members (<c>ENUM001</c>).
/// </summary>
/// <remarks>
/// Holds only corelib primitives (<see cref="int"/> and <see cref="string"/>) inside <see cref="FrozenDictionary{TKey, TValue}"/>
/// instances so type unloading in collectible <see cref="System.Runtime.Loader.AssemblyLoadContext"/> hosts is never impeded.
/// </remarks>
public static class Win32ConstantCatalog
{
    private const int UserMessageMin = 0x0400;
    private const int AppMessageMax = 0xBFFF;

    /// <summary>
    /// Immutable lookup map from raw <c>WM_*</c> integer values to <c>WindowMessage.<Member></c> strings.
    /// </summary>
    public static FrozenDictionary<int, string> KnownWindowMessages { get; } =
        BuildCatalog<WindowMessage>(nameof(WindowMessage));

    /// <summary>
    /// Immutable lookup map from raw <c>SW_*</c> integer values to <c>ShowWindowCommand.<Member></c> strings.
    /// </summary>
    public static FrozenDictionary<int, string> KnownShowWindowCommands { get; } =
        BuildCatalog<ShowWindowCommand>(nameof(ShowWindowCommand));

    /// <summary>
    /// Immutable lookup map from raw <c>WM_SETREDRAW</c> <c>wParam</c> flags to <c>RedrawState.<Member></c> strings.
    /// </summary>
    public static FrozenDictionary<int, string> KnownRedrawStates { get; } =
        BuildCatalog<RedrawState>(nameof(RedrawState));

    /// <summary>
    /// Attempts to resolve a signed 32-bit integer into a qualified <see cref="WindowMessage"/> member name.
    /// </summary>
    public static bool TryGetWindowMessageName(int value, [NotNullWhen(true)] out string? enumMember) =>
        KnownWindowMessages.TryGetValue(value, out enumMember);

    /// <summary>
    /// Attempts to resolve an unsigned 32-bit Win32 <c>UINT</c> message into a qualified <see cref="WindowMessage"/> member name.
    /// </summary>
    public static bool TryGetWindowMessageName(uint value, [NotNullWhen(true)] out string? enumMember)
    {
        if (value > int.MaxValue)
        {
            enumMember = null;
            return false;
        }

        return KnownWindowMessages.TryGetValue((int)value, out enumMember);
    }

    /// <summary>
    /// Attempts to resolve a signed 32-bit integer into a qualified <see cref="ShowWindowCommand"/> member name.
    /// </summary>
    public static bool TryGetShowWindowCommandName(int value, [NotNullWhen(true)] out string? enumMember) =>
        KnownShowWindowCommands.TryGetValue(value, out enumMember);

    /// <summary>
    /// Attempts to resolve an unsigned 32-bit integer into a qualified <see cref="ShowWindowCommand"/> member name.
    /// </summary>
    public static bool TryGetShowWindowCommandName(uint value, [NotNullWhen(true)] out string? enumMember)
    {
        if (value > int.MaxValue)
        {
            enumMember = null;
            return false;
        }

        return KnownShowWindowCommands.TryGetValue((int)value, out enumMember);
    }

    /// <summary>
    /// Attempts to resolve a signed 32-bit integer into a qualified <see cref="RedrawState"/> member name.
    /// </summary>
    public static bool TryGetRedrawStateName(int value, [NotNullWhen(true)] out string? enumMember) =>
        KnownRedrawStates.TryGetValue(value, out enumMember);

    /// <summary>
    /// Attempts to resolve an unsigned 32-bit integer into a qualified <see cref="RedrawState"/> member name.
    /// </summary>
    public static bool TryGetRedrawStateName(uint value, [NotNullWhen(true)] out string? enumMember)
    {
        if (value > int.MaxValue)
        {
            enumMember = null;
            return false;
        }

        return KnownRedrawStates.TryGetValue((int)value, out enumMember);
    }

    /// <summary>
    /// Dispatches a lookup across the requested <see cref="Win32EnumKind"/> catalog.
    /// </summary>
    public static bool TryGetConstantName(
        Win32EnumKind kind,
        int value,
        [NotNullWhen(true)] out string? enumMember) =>
        kind switch
        {
            Win32EnumKind.WindowMessage => KnownWindowMessages.TryGetValue(value, out enumMember),
            Win32EnumKind.ShowWindowCommand => KnownShowWindowCommands.TryGetValue(value, out enumMember),
            Win32EnumKind.RedrawState => KnownRedrawStates.TryGetValue(value, out enumMember),
            _ => SetNotFound(out enumMember),
        };

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="value"/> lies within the private
    /// <c>WM_USER</c> (<c>0x0400..0x7FFF</c>) or <c>WM_APP</c> (<c>0x8000..0xBFFF</c>) message ranges.
    /// </summary>
    public static bool IsApplicationDefinedWindowMessage(int value) =>
        value is >= UserMessageMin and <= AppMessageMax;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="value"/> lies within the private
    /// <c>WM_USER</c> (<c>0x0400..0x7FFF</c>) or <c>WM_APP</c> (<c>0x8000..0xBFFF</c>) message ranges.
    /// </summary>
    public static bool IsApplicationDefinedWindowMessage(uint value) =>
        value is >= UserMessageMin and <= AppMessageMax;

    private static bool SetNotFound(out string? enumMember)
    {
        enumMember = null;
        return false;
    }

    private static FrozenDictionary<int, string> BuildCatalog<TEnum>(string enumTypeName)
        where TEnum : struct, Enum
    {
        TEnum[] values = Enum.GetValues<TEnum>();
        Dictionary<int, string> map = new(values.Length);

        foreach (TEnum value in values)
        {
            string? memberName = Enum.GetName(value);
            if (string.IsNullOrEmpty(memberName))
                continue;

            int rawValue = unchecked((int)Convert.ToInt64(value, CultureInfo.InvariantCulture));
            if (!map.TryAdd(rawValue, $"{enumTypeName}.{memberName}"))
            {
                throw new InvalidOperationException(
                    $"Duplicate Win32 constant value 0x{rawValue:X4} detected in {enumTypeName}.{memberName}.");
            }
        }

        return map.ToFrozenDictionary();
    }
}