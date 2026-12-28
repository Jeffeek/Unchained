using Unchained.Drawing.Primitives;

namespace Unchained.Pdf.Rendering.Proprietary.Rendering;

/// <summary>A path in user space. Curves become lines as they are added.</summary>
/// <param name="scale">Device pixels per user space unit, which decides how fine curves have to be.</param>
internal sealed class VectorPath(double scale)
{
    private const double Tolerance = 0.1;

    private (double X, double Y) _start;
    private List<(double X, double Y)>? _points;

    internal List<Subpath> Subpaths { get; } = [];

    internal void MoveTo(double x, double y)
    {
        _start = (x, y);
        _points = [_start];
        Subpaths.Add(new Subpath(_points));
    }

    // A line without a current point is an error (§8.5.2.1). It counts as the start of the path.
    internal void LineTo(double x, double y)
    {
        if (Continue() is { } points)
            points.Add((x, y));
        else
            MoveTo(x, y);
    }

    // ReSharper disable once BadListLineBreaks
    internal void CurveTo(double? x1, double? y1, double x2, double y2, double x3, double y3)
    {
        if (Continue() is not { } points)
            return;

        var (x0, y0) = points[^1];
        var (c1X, c1Y) = (x1 ?? x0, y1 ?? y0);
        var bend = scale * Math.Max(Vector2D.Magnitude(x0 - (2 * c1X) + x2, y0 - (2 * c1Y) + y2), Vector2D.Magnitude(c1X - (2 * x2) + x3, c1Y - (2 * y2) + y3));
        var steps = double.IsFinite(bend) ? (int)Math.Clamp(Math.Ceiling(Math.Sqrt(0.75 * bend / Tolerance)), 1, 200) : 1;
        for (var i = 1; i < steps; i++)
        {
            var t = (double)i / steps;
            var s = 1 - t;
            var (a, b, c, d) = (s * s * s, 3 * s * s * t, 3 * s * t * t, t * t * t);
            points.Add(((a * x0) + (b * c1X) + (c * x2) + (d * x3), (a * y0) + (b * c1Y) + (c * y2) + (d * y3)));
        }

        points.Add((x3, y3));
    }

    internal void Rectangle(double x, double y, double width, double height)
    {
        MoveTo(x, y);
        LineTo(x + width, y);
        LineTo(x + width, y + height);
        LineTo(x, y + height);
        Close();
    }

    internal void Close()
    {
        if (Subpaths.Count > 0)
            Subpaths[^1].IsClosed = true;
        _points = null;
    }

    internal List<(double X, double Y)[]> ToDevice(double[] matrix)
    {
        var result = new List<(double X, double Y)[]>(Subpaths.Count);
        foreach (var subpath in Subpaths)
        {
            if (subpath.Points.Count > 1)
                result.Add([.. subpath.Points.Select(p => Matrix2D.Transform(matrix, p.X, p.Y))]);
        }

        return result;
    }

    /// <summary>Whether the path is one rectangle with its sides along the axes of the device.</summary>
    internal bool IsDeviceRectangle(double[] matrix, out (double Left, double Top, double Right, double Bottom) rectangle)
    {
        rectangle = default;
        if (Subpaths.Where(static s => s.Points.Count > 1).ToList() is not [{ Points: { Count: 4 or 5 } points }] || (points.Count == 5 && points[4] != points[0]))
            return false;

        var p = points.Take(4).Select(q => Matrix2D.Transform(matrix, q.X, q.Y)).ToArray();
        if (!(Same(p[0].X, p[1].X) && Same(p[1].Y, p[2].Y) && Same(p[2].X, p[3].X) && Same(p[3].Y, p[0].Y)) &&
            !(Same(p[0].Y, p[1].Y) && Same(p[1].X, p[2].X) && Same(p[2].Y, p[3].Y) && Same(p[3].X, p[0].X)))
            return false;

        rectangle = (p.Min(static q => q.X), p.Min(static q => q.Y), p.Max(static q => q.X), p.Max(static q => q.Y));
        return Math.Abs(rectangle.Left) < 1e8 && Math.Abs(rectangle.Top) < 1e8 && Math.Abs(rectangle.Right) < 1e8 && Math.Abs(rectangle.Bottom) < 1e8;

        static bool Same(double a, double b) => Math.Abs(a - b) < 1e-3;
    }

    // After closing, the next segment starts a new subpath at the same point (§8.5.2.1).
    private List<(double X, double Y)>? Continue()
    {
        if (_points is null && Subpaths.Count > 0)
            MoveTo(_start.X, _start.Y);
        return _points;
    }

    internal sealed class Subpath(List<(double X, double Y)> points)
    {
        internal List<(double X, double Y)> Points { get; } = points;
        internal bool IsClosed { get; set; }
    }
}
