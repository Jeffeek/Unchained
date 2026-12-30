namespace Unchained.Xlsx;

/// <summary>Cell value texts shared by the formula engine, the cell model and CSV.</summary>
internal static class CellLiterals
{
    public const string True = "TRUE";
    public const string False = "FALSE";
    public const string ReferenceError = "#REF!";

    /// <summary>The numeric format string that keeps all significant digits of a cell number.</summary>
    public const string RoundTripNumberFormat = "G15";
}
