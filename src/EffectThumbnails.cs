using System.Drawing.Drawing2D;

namespace SnipLite.ScreenRecorder;

internal static class EffectThumbnails
{
    internal static void Click(int index, Graphics g, Rectangle box, int elapsed, Color color, bool dark)
    {
        if ((ClickStyle)index == ClickStyle.CustomGif)
        {
            TextRenderer.DrawText(g, "GIF", SystemFonts.MessageBoxFont, box, SystemColors.GrayText,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            return;
        }
        var t = elapsed < 0 ? .37f : Math.Min(.99f, elapsed / (float)ClickAnimation.Lifetime);
        var scale = Math.Min(box.Width, box.Height) / 90f;
        using var surface = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Window :
            dark ? Color.FromArgb(33, 36, 42) : Color.White);
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.None;
        g.FillRectangle(surface, box);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(box.Left + box.Width * .5f, box.Top + box.Height * .5f);
        g.ScaleTransform(scale, scale);
        ClickAnimation.Draw(g, Point.Empty, t, (ClickStyle)index, color);
        PointF[] cursor = [new(0,0), new(2,18), new(6,14), new(10,21), new(13,19), new(9,12), new(16,12)];
        using var edge = new Pen(Color.White, 2) { LineJoin = LineJoin.Round };
        g.DrawPolygon(edge, cursor);
        g.FillPolygon(Brushes.Black, cursor);
        g.Restore(state);
    }

    // All six thumbnails replay identical sample positions through the same renderer.
    internal static void Trail(int index, Graphics g, Rectangle box, int elapsed, Color color)
    {
        using var background = new SolidBrush(color.GetBrightness() > .43f
            ? Color.FromArgb(27, 38, 58) : Color.FromArgb(243, 247, 252));
        g.FillRectangle(background, box);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var scale = Math.Min(box.Width / 184f, box.Height / 78f);
        g.TranslateTransform(box.Left + box.Width / 2f, box.Top + box.Height / 2f);
        g.ScaleTransform(scale, scale);
        var points = new (Point Point, long Time)[25];
        for (int i = 0; i < points.Length; ++i)
        {
            var phase = (i / 24f + (elapsed < 0 ? 0 : elapsed / 640f)) * MathF.Tau;
            points[i] = (new Point(-72 + 6 * i, (int)Math.Round(18 * Math.Sin(phase))), i * InputEffects.SampleInterval);
        }
        TrailAnimation.Draw(g, points, points[^1].Time, 400, (TrailStyle)index, color);
    }
}
