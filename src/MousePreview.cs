using System.Drawing.Drawing2D;

namespace SnipLite.ScreenRecorder;

internal sealed class MousePreview : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = InputEffects.SampleInterval };
    private readonly InputEffects _effects = new(new Size(32768, 32768));
    private readonly bool _clicks;
    private bool _valid;
    private bool _inside;
    private bool _manual;
    private long _replayAt;

    internal MousePreview(bool clicks)
    {
        _clicks = clicks;
        DoubleBuffered = true;
        ResizeRedraw = true;
        Height = 296;
        Dock = DockStyle.Top;
        Cursor = Cursors.Default;
        _timer.Tick += (_, _) => Tick();
        VisibleChanged += (_, _) => Restart();
        HandleCreated += (_, _) => Restart();
        HandleDestroyed += (_, _) => _timer.Stop();
        SizeChanged += (_, _) => Restart();
    }

    internal (Size Size, int Count, int Duration)? GifInfo => _effects.GifInfo;

    internal bool Configure(RecorderOptions options)
    {
        _valid = _effects.Configure(_clicks ? options : options with
        {
            MouseClickStyle = ClickStyle.Rays, ImportedGif = null, GifPath = null
        });
        Restart();
        return _valid;
    }

    private void Restart()
    {
        if (Disposing || IsDisposed) return;
        _effects.Clear(RecordingFeatures.Visual);
        _manual = false;
        _replayAt = 0;
        _timer.Enabled = IsHandleCreated && Visible && _valid && (_clicks || _inside);
        if (_timer.Enabled) Tick();
        Invalidate();
    }

    private void Tick()
    {
        var now = _effects.Clock();
        if (!_clicks && _inside)
        {
            var local = PointToClient(Cursor.Position);
            if (ClientRectangle.Contains(local)) _effects.RecordPoint(local, now);
        }
        if (_clicks && !_manual && now >= _replayAt)
        {
            _effects.RecordClick(new Point(Width / 2, Height / 2), now);
            _replayAt = now + (long)(GifInfo?.Duration ?? ClickAnimation.Lifetime) + 500;
        }
        Invalidate();
        if (!_effects.HasVisuals(now) && (_clicks ? _manual : !_inside)) _timer.Stop();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _inside = true;
        if (!_clicks) _timer.Start();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!_clicks || !_valid) return;
        if (!_manual) _effects.Clear(RecordingFeatures.Clicks);
        _manual = true;
        _effects.RecordClick(e.Location, _effects.Clock());
        _timer.Start();
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _inside = false;
        if (_clicks && _valid && _manual)
        {
            _manual = false;
            _replayAt = _effects.Clock() + (long)(GifInfo?.Duration ?? ClickAnimation.Lifetime) + 450;
            _timer.Start();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width < 20 || Height < 20) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var dark = BackColor.GetBrightness() < .5f;
        var scale = DeviceDpi / 96f;
        var area = new RectangleF(.5f, .5f, Width - 1f, Height - 1f);
        using var path = SnipLite.FluentDrawing.Rounded(area, 8 * scale);
        using var paper = new SolidBrush(dark ? Color.FromArgb(33, 36, 42) : Color.FromArgb(252, 253, 255));
        using var stroke = new Pen(Color.FromArgb(46, dark ? Color.White : Color.Black));
        g.FillPath(paper, path);
        g.DrawPath(stroke, path);
        g.SetClip(path, CombineMode.Intersect);
        using var dots = new SolidBrush(Color.FromArgb(42, dark ? Color.White : Color.FromArgb(65, 83, 110)));
        var step = Math.Max(12, (int)(20 * scale));
        for (int y = (Height / 2) % step; y < Height; y += step)
            for (int x = (Width / 2) % step; x < Width; x += step)
                g.FillEllipse(dots, x, y, 1.55f * scale, 1.55f * scale);

        // Only the background follows UI scaling. Input and rendering use
        // exactly the same physical pixels as the recording surface.
        if (_valid) _effects.Paint(g, _effects.Clock());
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _effects.Dispose();
        }
        base.Dispose(disposing);
    }
}
