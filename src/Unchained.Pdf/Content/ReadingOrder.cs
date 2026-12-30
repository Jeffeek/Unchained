using Unchained.Pdf.Models;

namespace Unchained.Pdf.Content;

/// <summary>Puts the text of a page into the order in which people read it. PDF does not store it (ISO 32000-1 §14.8.2.3).</summary>
internal static class ReadingOrder
{
    // The numbers are in font sizes. A gap this wide is no space between words.
    private const double Gutter = 1.2;

    // Columns of a table are narrower than columns of running text, or have fewer lines.
    private const double MinColumnWidth = 10;
    private const int MinColumnLines = 4;

    // Lines that cross the gap between two columns, such as headings, at most one in five.
    private const int MaxCrossingShare = 5;

    // The search tries every line start, so it stops at pages with far more lines than one can read.
    private const int MaxSegments = 1500;

    /// <summary>Top to bottom and left to right; vertical columns stay together and go from right to left.</summary>
    internal static List<TextSpan> SortByLines(IEnumerable<TextSpan> spans)
    {
        var all = spans.OrderByDescending(static s => s.Y).ThenBy(static s => s.X).ToList();
        var columns = all.Where(static s => s.IsVertical).ToList();
        if (columns.Count == 0)
            return all;

        _ = all.RemoveAll(static s => s.IsVertical);
        for (var i = 0; i < columns.Count;)
        {
            // A page can have several rows of columns.
            var (end, bottom) = (i + 1, columns[i].Y - columns[i].Width);
            while (end < columns.Count && columns[end].Y > bottom)
            {
                bottom = Math.Min(bottom, columns[end].Y - columns[end].Width);
                end++;
            }

            var at = all.FindIndex(s => !s.IsVertical && s.Y < columns[i].Y);
            all.InsertRange(at < 0 ? all.Count : at, columns[i..end].OrderByDescending(static s => s.X).ThenByDescending(static s => s.Y));
            i = end;
        }

        return all;
    }

    /// <summary>Splits sorted spans into blocks that are read one after the other. A page without columns is one block.</summary>
    internal static List<IReadOnlyList<TextSpan>> Blocks(IReadOnlyList<TextSpan> spans)
    {
        var segments = Segments(spans);
        if (segments.Count is < 2 * MinColumnLines or > MaxSegments || spans.Any(static s => s.IsVertical))
            return [spans];

        var result = new List<List<Segment>>();
        Split(segments, result);
        return result.Count == 1 ? [spans] : [.. result.Select(static b => SortByLines(b.SelectMany(static s => s.Spans)))];
    }

    // Spans that belong to one line of one column.
    private static List<Segment> Segments(IReadOnlyList<TextSpan> spans)
    {
        var result = new List<Segment>();
        var open = new List<Segment>();
        foreach (var span in spans)
        {
            // Spans of one line can differ a little in height, so they do not come from left to right.
            _ = open.RemoveAll(s => s.Y - span.Y > 2);
            var near = open.Find(s => span.X <= s.Right + (Gutter * span.FontSize) && span.X + span.Width >= s.Left - (Gutter * span.FontSize));
            if (near is null)
            {
                near = new Segment(span.Y);
                open.Add(near);
                result.Add(near);
            }

            near.Add(span);
            // A span can close the gap between two pieces.
            foreach (var other in open.Where(s => s != near && s.Left <= near.Right + (Gutter * span.FontSize) && s.Right >= near.Left - (Gutter * span.FontSize)).ToList())
            {
                other.Spans.ForEach(near.Add);
                _ = open.Remove(other);
                _ = result.Remove(other);
            }
        }

        return result;
    }

    private static void Split(List<Segment> segments, List<List<Segment>> result)
    {
        if (FindGutter(segments) is not { } x)
        {
            if (segments.Count > 0)
                result.Add(segments);
            return;
        }

        // Every line across the columns ends the part above it.
        var part = new List<Segment>();
        foreach (var segment in segments.OrderByDescending(static s => s.Y))
        {
            if (segment.Left >= x || segment.Right <= x)
            {
                part.Add(segment);
                continue;
            }

            Finish();
            if (result.Count > 0 && result[^1] is [.., { } last] && last.Left < x && last.Right > x)
                result[^1].Add(segment);
            else
                result.Add([segment]);
        }

        Finish();
        return;

        void Finish()
        {
            Split([.. part.Where(s => s.Right <= x)], result);
            Split([.. part.Where(s => s.Left >= x)], result);
            part.Clear();
        }
    }

    // The left edge of a column with running text on both sides.
    private static double? FindGutter(List<Segment> segments)
    {
        if (segments.Count < 2 * MinColumnLines)
            return null;

        (int Crossing, double X)? best = null;
        foreach (var x in segments.Select(static s => Math.Floor(s.Left)).Distinct())
        {
            var left = segments.Where(s => s.Right <= x).ToList();
            var right = segments.Where(s => s.Left >= x).ToList();
            var crossing = segments.Count - left.Count - right.Count;
            if (crossing * MaxCrossingShare > segments.Count || (best is { } b && b.Crossing <= crossing) || !IsColumn(left) || !IsColumn(right))
                continue;

            // Both columns have to be next to each other, not one below the other.
            if (left.Min(static s => s.Y) < right.Max(static s => s.Y) && right.Min(static s => s.Y) < left.Max(static s => s.Y))
                best = (crossing, x);
        }

        return best?.X;
    }

    private static bool IsColumn(List<Segment> lines)
    {
        if (lines.Count < MinColumnLines)
            return false;

        var widths = lines.Select(static s => (s.Right - s.Left) / Math.Max(1, s.Size)).Order().ToList();
        return widths[widths.Count / 2] >= MinColumnWidth;
    }

    private sealed class Segment(double y)
    {
        internal List<TextSpan> Spans { get; } = [];
        internal double Y { get; } = y;
        internal double Left { get; private set; } = double.PositiveInfinity;
        internal double Right { get; private set; } = double.NegativeInfinity;
        internal double Size { get; private set; }

        internal void Add(TextSpan span)
        {
            Spans.Add(span);
            Left = Math.Min(Left, span.X);
            Right = Math.Max(Right, span.X + span.Width);
            Size = Math.Max(Size, span.FontSize);
        }
    }
}
