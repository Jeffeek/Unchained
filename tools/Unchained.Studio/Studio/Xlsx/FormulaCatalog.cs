namespace Unchained.Studio.Studio.Xlsx;

/// <summary>
///     A single entry in the formula helper: a function name, its argument signature, a category,
///     and a one-line description. Used to drive the formula-bar autocomplete in the XLSX tab.
/// </summary>
/// <param name="Name">The function name as typed in a formula (e.g. <c>SUM</c>).</param>
/// <param name="Signature">The argument hint shown after the name (e.g. <c>(number1, [number2], …)</c>).</param>
/// <param name="Category">The grouping shown in the helper (Math, Statistical, Text, …).</param>
/// <param name="Description">A short one-line description of what the function does.</param>
public sealed record FormulaFunctionInfo(
    string Name,
    string Signature,
    string Category,
    string Description
);

/// <summary>
///     The catalogue of formula functions the Unchained.Xlsx in-engine evaluator supports, used by the
///     formula helper. Hand-authored to mirror <c>Unchained.Xlsx.Formulas.FormulaFunctions</c>; keep in
///     sync when functions are added to the evaluator.
/// </summary>
public static class FormulaCatalog
{
    private const string MathCategory = "Math";
    private const string TrigCategory = "Trig";
    private const string StatisticalCategory = "Statistical";
    private const string LogicalCategory = "Logical";
    private const string LookupCategory = "Lookup";
    private const string TextCategory = "Text";
    private const string DateCategory = "Date";
    private const string InformationCategory = "Information";
    private const string FinancialCategory = "Financial";

    /// <summary>All catalogued functions, ordered by category then name.</summary>
    public static readonly IReadOnlyList<FormulaFunctionInfo> All =
    [
        // ── Math ──────────────────────────────────────────────────────────────
        new("SUM", "(number1, [number2], …)", MathCategory, "Adds all the numbers in the arguments or ranges."),
        new("SUMIF", "(range, criteria, [sum_range])", MathCategory, "Adds the cells that meet a single condition."),
        new("SUMIFS", "(sum_range, range1, criteria1, …)", MathCategory, "Adds cells that meet multiple conditions."),
        new("SUMPRODUCT", "(array1, [array2], …)", MathCategory, "Multiplies corresponding values and sums the results."),
        new("SUMSQ", "(number1, [number2], …)", MathCategory, "Returns the sum of the squares of the arguments."),
        new("PRODUCT", "(number1, [number2], …)", MathCategory, "Multiplies all the numbers in the arguments."),
        new("QUOTIENT", "(numerator, denominator)", MathCategory, "Returns the integer portion of a division."),
        new("MOD", "(number, divisor)", MathCategory, "Returns the remainder after division."),
        new("ABS", "(number)", MathCategory, "Returns the absolute value of a number."),
        new("SIGN", "(number)", MathCategory, "Returns the sign of a number (-1, 0, or 1)."),
        new("ROUND", "(number, num_digits)", MathCategory, "Rounds a number to a specified number of digits."),
        new("ROUNDUP", "(number, num_digits)", MathCategory, "Rounds a number up, away from zero."),
        new("ROUNDDOWN", "(number, num_digits)", MathCategory, "Rounds a number down, toward zero."),
        new("MROUND", "(number, multiple)", MathCategory, "Rounds a number to the nearest multiple."),
        new("CEILING", "(number, significance)", MathCategory, "Rounds up to the nearest multiple of significance."),
        new("FLOOR", "(number, significance)", MathCategory, "Rounds down to the nearest multiple of significance."),
        new("INT", "(number)", MathCategory, "Rounds a number down to the nearest integer."),
        new("TRUNC", "(number, [num_digits])", MathCategory, "Truncates a number to an integer or given digits."),
        new("POWER", "(number, power)", MathCategory, "Returns a number raised to a power."),
        new("SQRT", "(number)", MathCategory, "Returns the positive square root."),
        new("SQRTPI", "(number)", MathCategory, "Returns the square root of (number × π)."),
        new("EXP", "(number)", MathCategory, "Returns e raised to the power of a number."),
        new("LN", "(number)", MathCategory, "Returns the natural logarithm."),
        new("LOG", "(number, [base])", MathCategory, "Returns the logarithm to a specified base."),
        new("LOG10", "(number)", MathCategory, "Returns the base-10 logarithm."),
        new("GCD", "(number1, [number2], …)", MathCategory, "Returns the greatest common divisor."),
        new("LCM", "(number1, [number2], …)", MathCategory, "Returns the least common multiple."),
        new("FACT", "(number)", MathCategory, "Returns the factorial of a number."),
        new("FACTDOUBLE", "(number)", MathCategory, "Returns the double factorial of a number."),
        new("COMBIN", "(number, number_chosen)", MathCategory, "Returns the number of combinations."),
        new("PERMUT", "(number, number_chosen)", MathCategory, "Returns the number of permutations."),
        new("EVEN", "(number)", MathCategory, "Rounds up to the nearest even integer."),
        new("ODD", "(number)", MathCategory, "Rounds up to the nearest odd integer."),
        new("PI", "()", MathCategory, "Returns the value of π."),
        new("RAND", "()", MathCategory, "Returns a random number between 0 and 1."),
        new("RANDBETWEEN", "(bottom, top)", MathCategory, "Returns a random integer in a range."),
        new("ROMAN", "(number)", MathCategory, "Converts an Arabic numeral to Roman text."),
        new("ARABIC", "(text)", MathCategory, "Converts a Roman numeral to an Arabic number."),
        new("BASE", "(number, radix, [min_length])", MathCategory, "Converts a number to text in a given base."),
        new("DECIMAL", "(text, radix)", MathCategory, "Converts a text representation in a base to a number."),

        // ── Trigonometry ────────────────────────────────────────────────────────
        new("SIN", "(number)", TrigCategory, "Returns the sine of an angle (radians)."),
        new("COS", "(number)", TrigCategory, "Returns the cosine of an angle (radians)."),
        new("TAN", "(number)", TrigCategory, "Returns the tangent of an angle (radians)."),
        new("ASIN", "(number)", TrigCategory, "Returns the arcsine of a number."),
        new("ACOS", "(number)", TrigCategory, "Returns the arccosine of a number."),
        new("ATAN", "(number)", TrigCategory, "Returns the arctangent of a number."),
        new("ATAN2", "(x_num, y_num)", TrigCategory, "Returns the arctangent from x- and y-coordinates."),
        new("SINH", "(number)", TrigCategory, "Returns the hyperbolic sine."),
        new("COSH", "(number)", TrigCategory, "Returns the hyperbolic cosine."),
        new("TANH", "(number)", TrigCategory, "Returns the hyperbolic tangent."),
        new("ASINH", "(number)", TrigCategory, "Returns the inverse hyperbolic sine."),
        new("ACOSH", "(number)", TrigCategory, "Returns the inverse hyperbolic cosine."),
        new("ATANH", "(number)", TrigCategory, "Returns the inverse hyperbolic tangent."),
        new("SEC", "(number)", TrigCategory, "Returns the secant of an angle."),
        new("CSC", "(number)", TrigCategory, "Returns the cosecant of an angle."),
        new("COT", "(number)", TrigCategory, "Returns the cotangent of an angle."),
        new("DEGREES", "(angle)", TrigCategory, "Converts radians to degrees."),
        new("RADIANS", "(angle)", TrigCategory, "Converts degrees to radians."),

        // ── Statistical ──────────────────────────────────────────────────────────
        new("AVERAGE", "(number1, [number2], …)", StatisticalCategory, "Returns the arithmetic mean."),
        new("AVERAGEA", "(value1, [value2], …)", StatisticalCategory, "Averages values including text and logicals."),
        new("AVERAGEIF", "(range, criteria, [average_range])", StatisticalCategory, "Averages cells meeting one condition."),
        new("AVERAGEIFS", "(average_range, range1, criteria1, …)", StatisticalCategory, "Averages cells meeting multiple conditions."),
        new("COUNT", "(value1, [value2], …)", StatisticalCategory, "Counts the cells that contain numbers."),
        new("COUNTA", "(value1, [value2], …)", StatisticalCategory, "Counts the cells that are not empty."),
        new("COUNTBLANK", "(range)", StatisticalCategory, "Counts empty cells in a range."),
        new("COUNTIF", "(range, criteria)", StatisticalCategory, "Counts cells meeting one condition."),
        new("COUNTIFS", "(range1, criteria1, …)", StatisticalCategory, "Counts cells meeting multiple conditions."),
        new("MAX", "(number1, [number2], …)", StatisticalCategory, "Returns the largest value."),
        new("MAXA", "(value1, [value2], …)", StatisticalCategory, "Returns the largest value including logicals."),
        new("MAXIFS", "(max_range, range1, criteria1, …)", StatisticalCategory, "Maximum of cells meeting conditions."),
        new("MIN", "(number1, [number2], …)", StatisticalCategory, "Returns the smallest value."),
        new("MINA", "(value1, [value2], …)", StatisticalCategory, "Returns the smallest value including logicals."),
        new("MINIFS", "(min_range, range1, criteria1, …)", StatisticalCategory, "Minimum of cells meeting conditions."),
        new("MEDIAN", "(number1, [number2], …)", StatisticalCategory, "Returns the median value."),
        new("MODE", "(number1, [number2], …)", StatisticalCategory, "Returns the most frequent value."),
        new("LARGE", "(array, k)", StatisticalCategory, "Returns the k-th largest value."),
        new("SMALL", "(array, k)", StatisticalCategory, "Returns the k-th smallest value."),
        new("RANK", "(number, ref, [order])", StatisticalCategory, "Returns the rank of a number in a list."),
        new("STDEV", "(number1, [number2], …)", StatisticalCategory, "Estimates standard deviation of a sample."),
        new("STDEVP", "(number1, [number2], …)", StatisticalCategory, "Standard deviation of an entire population."),
        new("VAR", "(number1, [number2], …)", StatisticalCategory, "Estimates variance of a sample."),
        new("VARP", "(number1, [number2], …)", StatisticalCategory, "Variance of an entire population."),
        new("GEOMEAN", "(number1, [number2], …)", StatisticalCategory, "Returns the geometric mean."),
        new("HARMEAN", "(number1, [number2], …)", StatisticalCategory, "Returns the harmonic mean."),
        new("PERCENTILE", "(array, k)", StatisticalCategory, "Returns the k-th percentile of values."),
        new("QUARTILE", "(array, quart)", StatisticalCategory, "Returns the quartile of a data set."),
        new("PERCENTRANK", "(array, x, [sig])", StatisticalCategory, "Rank of a value as a percentage of a set."),
        new("SKEW", "(number1, [number2], …)", StatisticalCategory, "Returns the skewness of a distribution."),
        new("AVEDEV", "(number1, [number2], …)", StatisticalCategory, "Average of absolute deviations from the mean."),
        new("DEVSQ", "(number1, [number2], …)", StatisticalCategory, "Sum of squares of deviations from the mean."),
        new("TRIMMEAN", "(array, percent)", StatisticalCategory, "Mean of the interior of a data set."),

        // ── Logical ────────────────────────────────────────────────────────────
        new("IF", "(logical_test, value_if_true, value_if_false)", LogicalCategory, "Returns one value if true, another if false."),
        new("IFS", "(test1, value1, [test2, value2], …)", LogicalCategory, "Returns the value for the first true condition."),
        new("IFERROR", "(value, value_if_error)", LogicalCategory, "Returns a fallback if the value is an error."),
        new("IFNA", "(value, value_if_na)", LogicalCategory, "Returns a fallback if the value is #N/A."),
        new("SWITCH", "(expr, value1, result1, …, [default])", LogicalCategory, "Matches an expression against values."),
        new("AND", "(logical1, [logical2], …)", LogicalCategory, "TRUE if all arguments are TRUE."),
        new("OR", "(logical1, [logical2], …)", LogicalCategory, "TRUE if any argument is TRUE."),
        new("XOR", "(logical1, [logical2], …)", LogicalCategory, "Returns the exclusive OR of arguments."),
        new("NOT", "(logical)", LogicalCategory, "Reverses the logic of its argument."),
        new("TRUE", "()", LogicalCategory, "Returns the logical value TRUE."),
        new("FALSE", "()", LogicalCategory, "Returns the logical value FALSE."),

        // ── Lookup ────────────────────────────────────────────────────────────────
        new("VLOOKUP", "(lookup_value, table, col_index, [range_lookup])", LookupCategory, "Looks up a value in the first column of a table."),
        new("HLOOKUP", "(lookup_value, table, row_index, [range_lookup])", LookupCategory, "Looks up a value in the first row of a table."),
        new("INDEX", "(array, row_num, [column_num])", LookupCategory, "Returns a value at a position in a range."),
        new("MATCH", "(lookup_value, lookup_array, [match_type])", LookupCategory, "Returns the position of a value in a range."),
        new("CHOOSE", "(index_num, value1, [value2], …)", LookupCategory, "Returns a value from a list by index."),

        // ── Text ──────────────────────────────────────────────────────────────────
        new("CONCAT", "(text1, [text2], …)", TextCategory, "Joins text from ranges and strings."),
        new("CONCATENATE", "(text1, [text2], …)", TextCategory, "Joins several text items into one."),
        new("TEXTJOIN", "(delimiter, ignore_empty, text1, …)", TextCategory, "Joins text with a delimiter."),
        new("LEN", "(text)", TextCategory, "Returns the number of characters in text."),
        new("LEFT", "(text, [num_chars])", TextCategory, "Returns characters from the start of text."),
        new("RIGHT", "(text, [num_chars])", TextCategory, "Returns characters from the end of text."),
        new("MID", "(text, start_num, num_chars)", TextCategory, "Returns characters from the middle of text."),
        new("UPPER", "(text)", TextCategory, "Converts text to uppercase."),
        new("LOWER", "(text)", TextCategory, "Converts text to lowercase."),
        new("PROPER", "(text)", TextCategory, "Capitalises the first letter of each word."),
        new("TRIM", "(text)", TextCategory, "Removes extra spaces from text."),
        new("CLEAN", "(text)", TextCategory, "Removes non-printable characters."),
        new("REPT", "(text, number_times)", TextCategory, "Repeats text a given number of times."),
        new("FIND", "(find_text, within_text, [start])", TextCategory, "Finds text within text (case-sensitive)."),
        new("SEARCH", "(find_text, within_text, [start])", TextCategory, "Finds text within text (case-insensitive)."),
        new("SUBSTITUTE", "(text, old_text, new_text, [n])", TextCategory, "Replaces occurrences of text."),
        new("REPLACE", "(old_text, start, num_chars, new_text)", TextCategory, "Replaces part of text by position."),
        new("EXACT", "(text1, text2)", TextCategory, "TRUE if two text values are identical."),
        new("CHAR", "(number)", TextCategory, "Returns the character for a code number."),
        new("CODE", "(text)", TextCategory, "Returns the code of the first character."),
        new("UNICHAR", "(number)", TextCategory, "Returns the Unicode character for a number."),
        new("UNICODE", "(text)", TextCategory, "Returns the Unicode code point of a character."),
        new("VALUE", "(text)", TextCategory, "Converts text to a number."),
        new("NUMBERVALUE", "(text, [decimal], [group])", TextCategory, "Converts locale-formatted text to a number."),
        new("TEXT", "(value, format_text)", TextCategory, "Formats a number as text with a format code."),
        new("FIXED", "(number, [decimals], [no_commas])", TextCategory, "Formats a number with fixed decimals."),
        new("DOLLAR", "(number, [decimals])", TextCategory, "Formats a number as currency text."),
        new("TEXTBEFORE", "(text, delimiter, [instance])", TextCategory, "Returns text before a delimiter."),
        new("TEXTAFTER", "(text, delimiter, [instance])", TextCategory, "Returns text after a delimiter."),
        new("T", "(value)", TextCategory, "Returns the text referred to by a value."),

        // ── Date & Time ──────────────────────────────────────────────────────────
        new("DATE", "(year, month, day)", DateCategory, "Builds a date from year, month, and day."),
        new("TODAY", "()", DateCategory, "Returns today's date."),
        new("NOW", "()", DateCategory, "Returns the current date and time."),
        new("YEAR", "(serial_number)", DateCategory, "Returns the year of a date."),
        new("MONTH", "(serial_number)", DateCategory, "Returns the month of a date."),
        new("DAY", "(serial_number)", DateCategory, "Returns the day of the month of a date."),
        new("HOUR", "(serial_number)", DateCategory, "Returns the hour of a time."),
        new("MINUTE", "(serial_number)", DateCategory, "Returns the minute of a time."),
        new("SECOND", "(serial_number)", DateCategory, "Returns the second of a time."),
        new("TIME", "(hour, minute, second)", DateCategory, "Builds a time value."),
        new("WEEKDAY", "(serial_number, [return_type])", DateCategory, "Returns the day of the week as a number."),
        new("WEEKNUM", "(serial_number, [return_type])", DateCategory, "Returns the week number of a date."),
        new("ISOWEEKNUM", "(date)", DateCategory, "Returns the ISO week number of a date."),
        new("DATEVALUE", "(date_text)", DateCategory, "Converts a date in text to a serial number."),
        new("TIMEVALUE", "(time_text)", DateCategory, "Converts a time in text to a serial number."),
        new("DAYS", "(end_date, start_date)", DateCategory, "Returns the number of days between two dates."),
        new("DAYS360", "(start_date, end_date, [method])", DateCategory, "Days between dates on a 360-day year."),
        new("EDATE", "(start_date, months)", DateCategory, "Returns a date a number of months away."),
        new("EOMONTH", "(start_date, months)", DateCategory, "Returns the last day of a month offset."),
        new("YEARFRAC", "(start_date, end_date, [basis])", DateCategory, "Year fraction between two dates."),
        new("DATEDIF", "(start_date, end_date, unit)", DateCategory, "Difference between dates in a unit."),

        // ── Information ──────────────────────────────────────────────────────────
        new("ISBLANK", "(value)", InformationCategory, "TRUE if the value is empty."),
        new("ISNUMBER", "(value)", InformationCategory, "TRUE if the value is a number."),
        new("ISTEXT", "(value)", InformationCategory, "TRUE if the value is text."),
        new("ISNONTEXT", "(value)", InformationCategory, "TRUE if the value is not text."),
        new("ISLOGICAL", "(value)", InformationCategory, "TRUE if the value is a logical value."),
        new("ISERROR", "(value)", InformationCategory, "TRUE if the value is any error."),
        new("ISERR", "(value)", InformationCategory, "TRUE if the value is an error other than #N/A."),
        new("ISNA", "(value)", InformationCategory, "TRUE if the value is #N/A."),
        new("ISEVEN", "(number)", InformationCategory, "TRUE if the number is even."),
        new("ISODD", "(number)", InformationCategory, "TRUE if the number is odd."),
        new("ISFORMULA", "(reference)", InformationCategory, "TRUE if the cell contains a formula."),
        new("ISREF", "(value)", InformationCategory, "TRUE if the value is a reference."),
        new("NA", "()", InformationCategory, "Returns the #N/A error value."),
        new("N", "(value)", InformationCategory, "Converts a value to a number."),
        new("TYPE", "(value)", InformationCategory, "Returns a number indicating the data type."),
        new("ERROR.TYPE", "(error_val)", InformationCategory, "Returns a number matching an error type."),

        // ── Financial ────────────────────────────────────────────────────────────
        new("PMT", "(rate, nper, pv, [fv], [type])", FinancialCategory, "Returns the periodic payment for a loan."),
        new("FV", "(rate, nper, pmt, [pv], [type])", FinancialCategory, "Returns the future value of an investment."),
        new("PV", "(rate, nper, pmt, [fv], [type])", FinancialCategory, "Returns the present value of an investment."),
        new("NPER", "(rate, pmt, pv, [fv], [type])", FinancialCategory, "Returns the number of periods for a loan."),
        new("NPV", "(rate, value1, [value2], …)", FinancialCategory, "Net present value from a discount rate."),
        new("SLN", "(cost, salvage, life)", FinancialCategory, "Straight-line depreciation for one period."),
        new("EFFECT", "(nominal_rate, npery)", FinancialCategory, "Returns the effective annual interest rate.")
    ];

    /// <summary>Returns catalogue entries whose name starts with <paramref name="prefix" /> (case-insensitive).</summary>
    public static IEnumerable<FormulaFunctionInfo> Search(string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            return All;

        var term = prefix.Trim().TrimStart('=').ToUpperInvariant();
        return All
            .Where(f => f.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static f => f.Name, StringComparer.OrdinalIgnoreCase);
    }
}
