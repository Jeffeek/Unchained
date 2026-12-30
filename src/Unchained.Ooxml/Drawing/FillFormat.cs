namespace Unchained.Ooxml.Drawing;

/// <summary>
///     Describes the fill applied to a shape or text outline, supporting solid colour,
///     gradient, pattern, picture, and transparent (no fill) modes.
/// </summary>
public sealed class FillFormat
{
    /// <summary>The active fill type. Change this and set the corresponding sub-object.</summary>
    public FillType Type
    {
        get;
        set
        {
            field = value;
            IsSpecified = true;
        }
    } = FillType.None;

    // Tells an explicit "no fill" from an untouched, inherited one.
    internal bool IsSpecified { get; set; }

    /// <summary>
    ///     The solid fill settings. Only meaningful when <see cref="Type" /> is
    ///     <see cref="FillType.Solid" />.
    /// </summary>
    public SolidFill? Solid { get; set; }

    /// <summary>
    ///     The gradient fill settings. Only meaningful when <see cref="Type" /> is
    ///     <see cref="FillType.Gradient" />.
    /// </summary>
    public GradientFill? Gradient { get; set; }

    /// <summary>
    ///     The pattern fill settings. Only meaningful when <see cref="Type" /> is
    ///     <see cref="FillType.Pattern" />.
    /// </summary>
    public PatternFill? Pattern { get; set; }

    /// <summary>
    ///     The picture fill settings. Only meaningful when <see cref="Type" /> is
    ///     <see cref="FillType.Picture" />.
    /// </summary>
    public PictureFill? Picture { get; set; }

    // ── Fluent mutators ──────────────────────────────────────────────────────

    /// <summary>Sets the fill to a single solid colour and returns the new settings.</summary>
    public SolidFill SetSolid(ColorSpec color)
    {
        Type = FillType.Solid;
        Solid = new SolidFill { Color = color };
        Gradient = null;
        Pattern = null;
        Picture = null;
        return Solid;
    }

    /// <summary>Sets the fill to a gradient and returns a new empty <see cref="GradientFill" /> to configure.</summary>
    public GradientFill SetGradient()
    {
        Type = FillType.Gradient;
        Gradient = new GradientFill();
        Solid = null;
        Pattern = null;
        Picture = null;
        return Gradient;
    }

    /// <summary>Removes all fill (makes the shape transparent).</summary>
    public void SetNone()
    {
        Type = FillType.None;
        Solid = null;
        Gradient = null;
        Pattern = null;
        Picture = null;
    }
}
