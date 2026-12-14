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
    private int _trailLifetime = 320;
    private Color _trailColor = Color.FromArgb(73, 174, 255);
    private ClickStyle _style = ClickStyle.Rays;
    private TrailStyle _trailStyle;
    private Color _clickColor = Color.FromArgb(34, 157, 255);

    internal const int SampleInterval = 16;
    private Guid _revision;
    private int _clickSize = 88;
    private ClickGif? _gif;
    private string? _gifPath;
    private byte[]? _import;
    private int ClickLifetime => _gif?.Duration ?? ClickAnimation.Lifetime;
    internal (Size Size, int Count, int Duration)? GifInfo =>
        _gif is { } gif ? (gif.Size, gif.Count, gif.Duration) : null;

    internal bool Configure(RecorderOptions options)
    {
        var custom = options.MouseClickStyle == ClickStyle.CustomGif;
        var reuse = custom && _gif != null && _clickSize == options.ClickSize &&
            _revision == options.GifRevision && _gifPath == options.GifPath && _import == options.ImportedGif;
        ClickGif? next = null;
        if (custom && !reuse)
        {
            try
            {
                var data = options.ImportedGif ?? (options.GifPath != null ? ClickGif.Read(options.GifPath) : null);
                if (data != null) next = ClickGif.Load(data, options.ClickSize);
            }
            catch (Exception e) when (ClickGif.IsLoadError(e)) { }
        }
        lock (_gate)
        {
            if (!reuse)
            {
                _gif?.Dispose();
                _gif = next;
                _revision = options.GifRevision;
                _gifPath = options.GifPath;
                _import = options.ImportedGif;
            }
            if (_style != options.MouseClickStyle || _clickSize != options.ClickSize || (custom && !reuse))
                _clicks.Clear();
            _style = custom && _gif == null ? ClickStyle.Rays : options.MouseClickStyle;
            _clickColor = options.ClickColor(_style);
            _clickSize = options.ClickSize;
            _trailStyle = options.MouseTrailStyle;
            _trailLifetime = options.TrailMilliseconds;
            _trailColor = Color.FromArgb(options.TrailRgb | unchecked((int)0xFF000000));
            return !custom || _gif != null;
        }
    }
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
                if (now - last.Time >= _trailLifetime || dx * dx + dy * dy > 320 * 320) _trail.Clear();
            }
            AddLimited(_trail, (point, now), 64);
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
        while (_trail.Count != 0 && now - _trail[0].Time >= _trailLifetime) _trail.RemoveAt(0);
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
            foreach (var item in _clicks) Include(item.Point, _clickSize / 2 + 2);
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
            TrailAnimation.Draw(graphics, _trail, now, _trailLifetime, _trailStyle, _trailColor);

            foreach (var (point, time) in _clicks)
            {
                if (_gif != null)
                {
                    _gif.Paint(graphics, point, (int)(now - time));
                    continue;
                }
                var state = graphics.Save();
                graphics.TranslateTransform(point.X, point.Y);
                var scale = _clickSize / (ClickAnimation.Extent * 2f);
                graphics.ScaleTransform(scale, scale);
                ClickAnimation.Draw(graphics, Point.Empty, (now - time) / (float)ClickAnimation.Lifetime, _style, _clickColor);
                graphics.Restore(state);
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



    public void Dispose()
    {
        lock (_gate)
        {
            _gif?.Dispose();
            _font.Dispose();
        }
    }
}
