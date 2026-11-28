using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace SnipLite.ScreenRecorder;

[Flags]
internal enum RecordingFeatures
{
    None = 0,
    Microphone = 1,
    SystemAudio = 2,
    Keyboard = 4,
    Trail = 8,
    Clicks = 16,
    Audio = Microphone | SystemAudio,
    Visual = Keyboard | Trail | Clicks
}

internal sealed class InputEffects(Size size) : IDisposable
{
    private const int KeyLifetime = 300;
    private const int TrailLifetime = 320;
    private const int ClickLifetime = 460;
    private readonly object _gate = new();
    private readonly List<(string Text, long Time, Keys HeldModifier)> _keys = new(3);
    private readonly List<(Point Point, long Time)> _trail = new(20);
    private readonly List<(Point Point, long Time)> _clicks = new(12);
    private readonly Font _font = new(Control.DefaultFont.FontFamily, 14, FontStyle.Bold, GraphicsUnit.Pixel);

    private static readonly long Start = Stopwatch.GetTimestamp();

    internal long Clock() => (long)Stopwatch.GetElapsedTime(Start).TotalMilliseconds;

    internal void RecordKey(string text, long now)
    {
        lock (_gate)
        {
            _keys.RemoveAll(item => item.HeldModifier != Keys.None);
            AddLimited(_keys, (text, now, Keys.None), 3);
        }
    }

    internal void RecordModifier(Keys key, string text, long now)
    {
        lock (_gate) AddLimited(_keys, (text, now, key), 3);
    }

    internal void ReleaseModifier(Keys key)
    {
        lock (_gate)
        {
            var index = _keys.FindIndex(item => item.HeldModifier == key);
            if (index < 0) return;
            var entry = _keys[index];
            _keys[index] = (entry.Text, entry.Time, Keys.None);
        }
    }

    internal void RecordPoint(Point point, long now)
    {
        lock (_gate)
        {
            if (!new Rectangle(Point.Empty, size).Contains(point))
            {
                _trail.Clear();
                return;
            }
            if (_trail.Count != 0)
            {
                var last = _trail[^1];
                if (last.Point == point) return;
                var dx = point.X - last.Point.X;
                var dy = point.Y - last.Point.Y;
                if (now - last.Time >= TrailLifetime || dx * dx + dy * dy > 320 * 320) _trail.Clear();
            }
            AddLimited(_trail, (point, now), 20);
        }
    }

    internal void RecordClick(Point point, long now)
    {
        if (!new Rectangle(Point.Empty, size).Contains(point)) return;
        lock (_gate) AddLimited(_clicks, (point, now), 12);
    }

    private static void AddLimited<T>(List<T> items, T item, int count)
    {
        if (items.Count == count) items.RemoveAt(0);
        items.Add(item);
    }

    internal void Clear(RecordingFeatures features)
    {
        lock (_gate)
        {
            if (features.HasFlag(RecordingFeatures.Keyboard)) _keys.Clear();
            if (features.HasFlag(RecordingFeatures.Trail)) _trail.Clear();
            if (features.HasFlag(RecordingFeatures.Clicks)) _clicks.Clear();
        }
    }

    internal string[] ActiveKeys(long now)
    {
        lock (_gate)
        {
            PruneKeys(now);
            return _keys.Select(item => item.Text).ToArray();
        }
    }

    internal bool HasVisuals(long now)
    {
        lock (_gate)
        {
            Prune(now);
            return _keys.Count > 0 || _trail.Count > 1 || _clicks.Count > 0;
        }
    }

    private void Prune(long now)
    {
        PruneKeys(now);
        while (_trail.Count != 0 && now - _trail[0].Time >= TrailLifetime) _trail.RemoveAt(0);
        while (_clicks.Count != 0 && now - _clicks[0].Time >= ClickLifetime) _clicks.RemoveAt(0);
    }

    private void PruneKeys(long now)
    {
        while (_keys.Count != 0 && now - _keys[0].Time >= KeyLifetime) _keys.RemoveAt(0);
    }

    internal Rectangle Bounds(long now)
    {
        lock (_gate)
        {
            Prune(now);
            Rectangle bounds = _keys.Count == 0 ? Rectangle.Empty
                : new Rectangle(Math.Max(0, size.Width - 200), Math.Max(0, size.Height - 110),
                    Math.Min(200, size.Width), Math.Min(110, size.Height));
            if (_trail.Count > 1)
                foreach (var item in _trail) Include(item.Point, 14);
            foreach (var item in _clicks) Include(item.Point, 33);
            return Rectangle.Intersect(new Rectangle(Point.Empty, size), bounds);

            void Include(Point center, int radius)
            {
                var area = new Rectangle(center.X - radius, center.Y - radius, 2 * radius + 1, 2 * radius + 1);
                bounds = bounds.IsEmpty ? area : Rectangle.Union(bounds, area);
            }
        }
    }

    internal void Paint(Graphics graphics, long now, bool preview = false)
    {
        lock (_gate)
        {
            Prune(now);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var trail = new Pen(Color.White) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            for (var index = 1; index < _trail.Count; index++)
            {
                var previous = _trail[index - 1];
                var current = _trail[index];
                var life = 1 - (now - current.Time) / (float)TrailLifetime;
                trail.Width = 1.2f + 7 * life;
                trail.Color = preview ? Color.FromArgb(90, (int)(145 + 85 * life), 255)
                    : Color.FromArgb((int)(36 + 180 * life), 73, 174, 255);
                var start = index == 1 ? previous.Point : Middle(_trail[index - 2].Point, previous.Point);
                var end = Middle(previous.Point, current.Point);
                graphics.DrawBezier(trail, start, Toward(start, previous.Point), Toward(end, previous.Point), end);
                if (index == _trail.Count - 1) graphics.DrawLine(trail, end, current.Point);
            }

            using var outline = new Pen(Color.FromArgb(220, 145, 94, 14), 5);
            using var ring = new Pen(Color.Gold, 3);
            foreach (var (point, time) in _clicks)
            {
                var phase = Math.Clamp((now - time) / (float)ClickLifetime, 0, 1);
                var radius = 6 + 23 * MathF.Sin(MathF.PI * phase);
                ring.Color = Color.FromArgb(preview ? 255 : 255 - (int)(120 * phase), 255, 218, 36);
                graphics.DrawEllipse(outline, point.X - radius, point.Y - radius, radius * 2, radius * 2);
                graphics.DrawEllipse(ring, point.X - radius, point.Y - radius, radius * 2, radius * 2);
            }

            if (_keys.Count == 0) return;
            using var fill = new SolidBrush(Color.FromArgb(preview ? 255 : 226, 25, 30, 40));
            using var textBrush = new SolidBrush(Color.White);
            using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            var bottom = size.Height - 9;
            for (var index = _keys.Count - 1; index >= 0; index--)
            {
                var value = _keys[index].Text;
                var width = Math.Clamp(graphics.MeasureString(value, _font).Width + 20, 32, 190);
                var box = new RectangleF(size.Width - width - 9, bottom - 28, width, 28);
                using var shape = SnipLite.FluentDrawing.Rounded(box, 6);
                graphics.FillPath(fill, shape);
                graphics.DrawString(value, _font, textBrush, box, format);
                bottom -= 33;
            }
        }
    }

    private static PointF Middle(Point first, Point second) =>
        new((first.X + second.X) * .5f, (first.Y + second.Y) * .5f);

    private static PointF Toward(PointF endpoint, Point corner) =>
        new(endpoint.X + (corner.X - endpoint.X) * (2f / 3), endpoint.Y + (corner.Y - endpoint.Y) * (2f / 3));

    public void Dispose() => _font.Dispose();
}
