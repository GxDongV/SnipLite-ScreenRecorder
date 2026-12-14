using System.Drawing.Drawing2D;

namespace SnipLite.ScreenRecorder;

internal enum TrailStyle { Ribbon, Dots, Rings, Dashes, Glow, Sparkles }

internal static class TrailAnimation
{
    internal static void Draw(Graphics g, IReadOnlyList<(Point Point, long Time)> path,
        long now, int lifetime, TrailStyle style, Color color)
    {
        if (path.Count < 2) return;
        using var pen = new Pen(Color.White) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (style is TrailStyle.Ribbon or TrailStyle.Glow)
        {
            for (int pass = style == TrailStyle.Glow ? 2 : 0; pass >= 0; pass--)
            {
                for (int i = 1; i < path.Count; i++)
                {
                    var previous = path[i - 1].Point;
                    var current = path[i];
                    var life = Math.Clamp(1 - (now - current.Time) / (float)lifetime, 0, 1);
                    var start = i == 1 ? previous : Middle(path[i - 2].Point, previous);
                    var end = Middle(previous, current.Point);
                    pen.Width = style == TrailStyle.Ribbon ? 1.2f + 6 * life : 1 + (2 + pass * 4) * life;
                    pen.Color = Color.FromArgb((int)((pass == 2 ? 32 : pass == 1 ? 76 : 220) * life), color);
                    g.DrawBezier(pen, start, Toward(start, previous), Toward(end, previous), end);
                    if (i == path.Count - 1) g.DrawLine(pen, end, current.Point);
                }
            }
            return;
        }

        // Walk backwards in pixels, interpolating the timestamps on the actual
        // recorded segments. Slow movement cannot pile up dozens of dots.
        using var brush = new SolidBrush(color);
        float distance = 0;
        float gap = style == TrailStyle.Dots ? 13 : 19;
        for (int i = path.Count - 1; i > 0; --i)
        {
            var a = path[i];
            var b = path[i - 1];
            float dx = b.Point.X - a.Point.X, dy = b.Point.Y - a.Point.Y;
            var length = MathF.Sqrt(dx * dx + dy * dy);
            if (length < 1) continue;
            while (distance < length)
            {
                var u = distance / length;
                var age = now - a.Time + (a.Time - b.Time) * u;
                var life = Math.Clamp(1 - age / lifetime, 0, 1);
                var x = a.Point.X + dx * u;
                var y = a.Point.Y + dy * u;
                var radius = 1 + 5 * life;
                pen.Color = brush.Color = Color.FromArgb((int)(244 * life), color);
                switch (style)
                {
                    case TrailStyle.Dots:
                        g.FillEllipse(brush, x - radius, y - radius, 2 * radius, 2 * radius);
                        break;
                    case TrailStyle.Rings:
                        pen.Width = 1 + life;
                        g.DrawEllipse(pen, x - radius, y - radius, 2 * radius, 2 * radius);
                        break;
                    case TrailStyle.Dashes:
                        pen.Width = 1 + 3.5f * life;
                        var step = (3 + 7 * life) / length;
                        g.DrawLine(pen, x, y, x + dx * step, y + dy * step);
                        break;
                    case TrailStyle.Sparkles:
                        var inner = radius * .3f;
                        g.FillPolygon(brush, new PointF[]
                        {
                            new(x, y - radius * 1.3f), new(x + inner, y - inner),
                            new(x + radius, y), new(x + inner, y + inner),
                            new(x, y + radius * 1.3f), new(x - inner, y + inner),
                            new(x - radius, y), new(x - inner, y - inner)
                        });
                        break;
                }
                distance += gap;
            }
            distance -= length;
        }
    }

    private static PointF Middle(Point first, Point second) =>
        new((first.X + second.X) * .5f, (first.Y + second.Y) * .5f);

    private static PointF Toward(PointF endpoint, Point corner) =>
        new(endpoint.X + (corner.X - endpoint.X) * (2f / 3), endpoint.Y + (corner.Y - endpoint.Y) * (2f / 3));
}
