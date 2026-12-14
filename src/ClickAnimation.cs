using System.Drawing.Drawing2D;

namespace SnipLite.ScreenRecorder;

internal enum ClickStyle { Ripple, Echo, Rays, Particles, Focus, Classic, CustomGif }

internal static class ClickAnimation
{
    public const int Lifetime = 480;
    public const int Extent = 44;

    public static void Draw(Graphics g, Point center, float phase, ClickStyle style, Color color)
    {
        var t = Math.Clamp(phase, 0, 1);
        var travel = 1 - (1 - t) * (1 - t);
        var fade = 1 - t * t;
        var x = center.X;
        var y = center.Y;
        using var edge = new Pen(Color.Transparent) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var ink = new Pen(color) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var fill = new SolidBrush(Color.Transparent);

        void Stroke(float width, float opacity)
        {
            ink.Width = width;
            ink.Color = Color.FromArgb((int)(244 * opacity), color);
            edge.Width = width + 2;
            edge.Color = Color.FromArgb((int)(108 * opacity), color.GetBrightness() < .44f ? Color.White : Color.FromArgb(9, 24, 46));
        }

        void Ring(float radius, float width, float opacity)
        {
            Stroke(width, opacity);
            var box = new RectangleF(x - radius, y - radius, 2 * radius, 2 * radius);
            g.DrawEllipse(edge, box);
            g.DrawEllipse(ink, box);
        }

        if (style == ClickStyle.Classic)
        {
            var r = 6 + 23 * MathF.Sin(MathF.PI * t);
            Stroke(3, 1);
            if (color.ToArgb() == Color.FromArgb(255, 218, 36).ToArgb())
                edge.Color = Color.FromArgb(220, 145, 94, 14);
            ink.Color = Color.FromArgb(255 - (int)(120 * t), color);
            g.DrawEllipse(edge, x - r, y - r, 2 * r, 2 * r);
            g.DrawEllipse(ink, x - r, y - r, 2 * r, 2 * r);
            return;
        }

        var pulse = 1 - Math.Min(1, 2.4f * t);
        if (pulse > 0)
        {
            var r = 5 + 10 * (1 - pulse);
            fill.Color = Color.FromArgb((int)(125 * pulse), color);
            g.FillEllipse(fill, x - r, y - r, r * 2, r * 2);
        }
        switch (style)
        {
            case ClickStyle.Ripple:
                Ring(5 + 30 * travel, 1.1f + 2.4f * (1 - t), fade);
                break;
            case ClickStyle.Echo:
                Ring(6 + 33 * travel, 1.8f, 1 - t);
                if (t > .17f)
                {
                    var u = (t - .17f) / .83f;
                    Ring(4 + 23 * u * (2 - u), 2.6f - u, 1 - u * u);
                }
                break;
            case ClickStyle.Rays:
            case ClickStyle.Particles:
                var rays = style == ClickStyle.Rays;
                var count = rays ? 8 : 12;
                Stroke(1.6f + 1.8f * (1 - t), fade);
                for (var i = 0; i < count; i++)
                {
                    var angle = MathF.Tau * i / count + (rays ? MathF.PI / 8 : .12f);
                    var dx = MathF.Cos(angle);
                    var dy = MathF.Sin(angle);
                    if (rays)
                    {
                        var a = 7 + 24 * travel;
                        var b = a + 10 * (1 - t);
                        g.DrawLine(edge, x + a * dx, y + a * dy, x + b * dx, y + b * dy);
                        g.DrawLine(ink, x + a * dx, y + a * dy, x + b * dx, y + b * dy);
                    }
                    else
                    {
                        var distance = 6 + (i % 2 == 0 ? 32 : 21) * travel;
                        var radius = (i % 2 == 0 ? 3.3f : 2.3f) * (1 - t) + .5f;
                        var box = new RectangleF(x + dx * distance - radius, y + dy * distance - radius, 2 * radius, 2 * radius);
                        fill.Color = ink.Color;
                        g.DrawEllipse(edge, box);
                        g.FillEllipse(fill, box);
                    }
                }
                break;
            case ClickStyle.Focus:
                var offset = 13 + 13 * MathF.Pow(1 - Math.Min(t * 2.8f, 1), 2) + 5 * t * t;
                Stroke(2.6f, fade);
                for (var i = 0; i < 4; i++)
                {
                    var sx = (i & 1) == 0 ? 1 : -1;
                    var sy = (i & 2) == 0 ? 1 : -1;
                    var corner = new PointF(x + sx * offset, y + sy * offset);
                    for (var pass = 0; pass < 2; pass++)
                    {
                        var pen = pass == 0 ? edge : ink;
                        g.DrawLine(pen, corner.X - sx * 8, corner.Y, corner.X, corner.Y);
                        g.DrawLine(pen, corner.X, corner.Y - sy * 8, corner.X, corner.Y);
                    }
                }
                break;
        }
    }
}
