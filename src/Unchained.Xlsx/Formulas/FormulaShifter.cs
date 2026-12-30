using System.Text;
using System.Text.RegularExpressions;
using Unchained.Xlsx.Models.Cell;

namespace Unchained.Xlsx.Formulas;

/// <summary>
///     Shifts A1-style cell references inside formula strings when rows or columns are inserted or
///     deleted. Absolute references (those carrying a <c>$</c> on the affected axis) are not shifted.
///     Sheet-qualified references, named ranges, quoted text, and string-argument functions such as
///     <c>INDIRECT</c> are intentionally left untouched — see <c>research-notes.md</c> Difficulty 3.
/// </summary>
internal static partial class FormulaShifter
{
    public enum Axis { Row, Column }

    // Matches an optional sheet qualifier we must skip over, then a cell reference with optional
    // $ markers. We deliberately avoid matching references preceded by '!' handling here and instead
    // shift every bare A1 token; cross-sheet shifting is out of scope for v0.1.0.
    [GeneratedRegex(@"(\$?)([A-Za-z]{1,3})(\$?)(\d{1,7})", RegexOptions.CultureInvariant)]
    private static partial Regex CellRefPattern();

    private static bool TryParseCellRef(Match match, out ParsedCellRef parsed)
    {
        if (!CellReference.TryFromA1(match.Value, out var reference))
        {
            parsed = null!;
            return false;
        }

        parsed = new ParsedCellRef(match.Groups[1].Length > 0, reference.Column, match.Groups[3].Length > 0, reference.Row);
        return true;
    }

    private static string BuildCellRef(ParsedCellRef parsed, int row, int column)
    {
        if (row is < 1 or > CellReference.MaxRow || column is < 1 or > CellReference.MaxColumn)
            return CellLiterals.ReferenceError;

        var builder = new StringBuilder();
        if (parsed.ColAbsolute)
            _ = builder.Append('$');
        _ = builder.Append(CellReference.ColumnNumberToLetters(column));
        if (parsed.RowAbsolute)
            _ = builder.Append('$');
        _ = builder.Append(row);
        return builder.ToString();
    }

    /// <summary>
    ///     Returns <paramref name="formula" /> with references adjusted for an insert/delete of
    ///     <paramref name="count" /> units (positive = insert, negative = delete) at or after
    ///     <paramref name="at" /> on the given <paramref name="axis" />.
    /// </summary>
    public static string Shift(string formula, Axis axis, int at, int count) =>
        string.IsNullOrEmpty(formula)
            ? formula
            : ProcessOutsideQuotes(
                formula,
                segment =>
                    CellRefPattern().Replace(segment, match => ShiftMatch(match, axis, at, count))
            );

    /// <summary>
    ///     Shifts every relative reference in <paramref name="formula" /> by a fixed row and column
    ///     delta, used to expand a shared-formula continuation from its master. Absolute references
    ///     (those with a <c>$</c> on the affected axis) are left unchanged.
    /// </summary>
    public static string ShiftRelative(string formula, int rowDelta, int columnDelta) =>
        string.IsNullOrEmpty(formula) || (rowDelta == 0 && columnDelta == 0)
            ? formula
            : ProcessOutsideQuotes(
                formula,
                segment =>
                    CellRefPattern().Replace(segment, match => ShiftMatchRelative(match, rowDelta, columnDelta))
            );

    private static string ShiftMatchRelative(Match match, int rowDelta, int columnDelta)
    {
        if (!TryParseCellRef(match, out var parsed))
            return match.Value;

        var row = parsed.Row;
        var column = parsed.Column;

        if (!parsed.RowAbsolute)
            row += rowDelta;
        if (!parsed.ColAbsolute)
            column += columnDelta;

        return BuildCellRef(parsed, row, column);
    }

    private static string ShiftMatch(Match match, Axis axis, int at, int count)
    {
        if (!TryParseCellRef(match, out var parsed))
            return match.Value;

        var row = parsed.Row;
        var column = parsed.Column;

        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (axis)
        {
            case Axis.Row when !parsed.RowAbsolute:
            {
                if (count < 0 && row >= at && row < at - count)
                    return CellLiterals.ReferenceError;

                if (row >= at)
                    row += count;
                break;
            }
            case Axis.Column when !parsed.ColAbsolute:
            {
                if (count < 0 && column >= at && column < at - count)
                    return CellLiterals.ReferenceError;

                if (column >= at)
                    column += count;
                break;
            }
        }

        return BuildCellRef(parsed, row, column);
    }

    /// <summary>
    ///     Applies <paramref name="transform" /> only to the parts of <paramref name="formula" /> outside double-quoted
    ///     strings.
    /// </summary>
    private static string ProcessOutsideQuotes(string formula, Func<string, string> transform)
    {
        var result = new StringBuilder(formula.Length);
        var segment = new StringBuilder();
        var inQuotes = false;

        foreach (var c in formula)
        {
            if (c == '"')
            {
                if (!inQuotes)
                {
                    _ = result.Append(transform(segment.ToString()));
                    _ = segment.Clear();
                }

                inQuotes = !inQuotes;
                _ = result.Append(c);
                continue;
            }

            _ = inQuotes ? result.Append(c) : segment.Append(c);
        }

        if (segment.Length > 0)
            _ = result.Append(transform(segment.ToString()));

        return result.ToString();
    }

    private sealed record ParsedCellRef(bool ColAbsolute, int Column, bool RowAbsolute, int Row);
}
