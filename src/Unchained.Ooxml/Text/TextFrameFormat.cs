using Unchained.Ooxml.Drawing;

namespace Unchained.Ooxml.Text;

/// <summary>
///     Controls how text is laid out within a <see cref="TextFrame" />.
/// </summary>
public sealed class TextFrameFormat
{
    // Tells a value that was set, even to its default, from an untouched, inherited one.
    internal TextFrameParts Specified { get; set; }

    /// <summary>
    ///     Vertical anchor position of the text within the frame.
    /// </summary>
    public TextAnchor VerticalAnchor
    {
        get;
        set
        {
            field = value;
            Specified |= TextFrameParts.Anchor;
        }
    } = TextAnchor.Top;

    /// <summary>
    ///     Writing direction of the text.
    /// </summary>
    public TextDirection Direction
    {
        get;
        set
        {
            field = value;
            Specified |= TextFrameParts.Direction;
        }
    } = TextDirection.Horizontal;

    /// <summary>
    ///     How the frame or text resizes when the content does not fit.
    /// </summary>
    public TextAutofit Autofit
    {
        get;
        set
        {
            field = value;
            Specified |= TextFrameParts.Autofit;
        }
    } = TextAutofit.None;

    /// <summary>Left internal margin in EMU.</summary>
    public Emu MarginLeft
    {
        get;
        set
        {
            field = value;
            Specified |= TextFrameParts.MarginLeft;
        }
    } = Emu.FromPoints(TextConstants.DefaultMarginHorizontalPt);

    /// <summary>Right internal margin in EMU.</summary>
    public Emu MarginRight
    {
        get;
        set
        {
            field = value;
            Specified |= TextFrameParts.MarginRight;
        }
    } = Emu.FromPoints(TextConstants.DefaultMarginHorizontalPt);

    /// <summary>Top internal margin in EMU.</summary>
    public Emu MarginTop
    {
        get;
        set
        {
            field = value;
            Specified |= TextFrameParts.MarginTop;
        }
    } = Emu.FromPoints(TextConstants.DefaultMarginVerticalPt);

    /// <summary>Bottom internal margin in EMU.</summary>
    public Emu MarginBottom
    {
        get;
        set
        {
            field = value;
            Specified |= TextFrameParts.MarginBottom;
        }
    } = Emu.FromPoints(TextConstants.DefaultMarginVerticalPt);

    /// <summary>
    ///     <see langword="true" /> when text wraps at the frame boundary (the default);
    ///     <see langword="false" /> when text overflows horizontally without wrapping.
    /// </summary>
    public bool WrapText
    {
        get;
        set
        {
            field = value;
            Specified |= TextFrameParts.Wrap;
        }
    } = true;

    /// <summary>
    ///     Number of text columns inside the frame. Defaults to 1.
    /// </summary>
    public int ColumnCount { get; set; } = 1;

    /// <summary>
    ///     Spacing between columns in EMU. Only meaningful when <see cref="ColumnCount" /> &gt; 1.
    /// </summary>
    public Emu ColumnSpacing { get; set; } = Emu.FromPoints(36);

    /// <summary>
    ///     WordArt text-warp geometry (<c>&lt;a:prstTxWarp&gt;</c>) that bends the text along a preset
    ///     path. <see langword="null" /> means no warp (straight text).
    /// </summary>
    public TextWarpFormat? Warp { get; set; }
}

/// <summary>The properties of a <see cref="TextFrameFormat" /> that a layout can define.</summary>
[Flags]
internal enum TextFrameParts
{
    None = 0,
    Anchor = 1,
    Direction = 2,
    Autofit = 4,
    MarginLeft = 8,
    MarginRight = 16,
    MarginTop = 32,
    MarginBottom = 64,
    Wrap = 128
}
