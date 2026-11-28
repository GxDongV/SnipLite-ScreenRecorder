using System.Drawing.Drawing2D;

namespace SnipLite.ScreenRecorder;

internal sealed class RecorderHintWindow : RecordingOverlayWindow
{
    private const TextFormatFlags TextFlags = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
    private string _message = "";

    public RecorderHintWindow() : base(Rectangle.Empty, clickThrough: true) => DoubleBuffered = true;

    internal bool ShowAt(Control anchor, string message)
    {
        if (!RecordingWindowAffinity.TryExclude(Handle)) return false;

        _message = message;
        var parent = anchor.TopLevelControl!;
        BackColor = parent.BackColor;
        ForeColor = parent.ForeColor;
        Font = parent.Font;

        var anchorBounds = anchor.RectangleToScreen(anchor.ClientRectangle);
        var work = Screen.FromRectangle(anchorBounds).WorkingArea;
        var scale = anchor.DeviceDpi / 96f;
        var margin = Math.Max(2, (int)(7 * scale));
        var maxWidth = Math.Min((int)(440 * scale), work.Width) - 2 * margin;
        var text = TextRenderer.MeasureText(message, Font, new Size(maxWidth, 0), TextFlags);
        var width = Math.Min(work.Width, text.Width + 2 * margin);
        var height = text.Height + 2 * margin;
        var x = Math.Clamp(anchorBounds.Left, work.Left, work.Right - width);
        var y = anchorBounds.Bottom + margin / 2;
        if (y + height > work.Bottom) y = anchorBounds.Top - height - margin / 2;
        Bounds = new Rectangle(x, Math.Max(work.Top, y), width, height);
        using var corners = SnipLite.FluentDrawing.Rounded(ClientRectangle, 6 * scale);
        var previous = Region;
        Region = new Region(corners);
        previous?.Dispose();
        Show();
        Invalidate();
        return true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var scale = DeviceDpi / 96f;
        var margin = Math.Max(2, (int)(7 * scale));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var border = new Pen(RecorderPalette.From(this).Border);
        using var corners = SnipLite.FluentDrawing.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), 6 * scale);
        e.Graphics.DrawPath(border, corners);
        TextRenderer.DrawText(e.Graphics, _message, Font, Rectangle.Inflate(ClientRectangle, -margin, -margin),
            ForeColor, TextFlags | TextFormatFlags.VerticalCenter);
    }
}
