using System.ComponentModel;
using System.Drawing.Drawing2D;
using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

internal readonly record struct RecorderPalette(Color Border, Color Hover, Color Selected, Color Accent, Color Disabled)
{
    public static RecorderPalette From(Control control)
    {
        if (SystemInformation.HighContrast)
            return new(SystemColors.WindowText, SystemColors.HotTrack, SystemColors.Highlight, SystemColors.HighlightText, SystemColors.GrayText);

        return control.BackColor.GetBrightness() < .5f
            ? new(Color.FromArgb(65, 65, 70), Color.FromArgb(58, 58, 63), Color.FromArgb(43, 60, 78), Color.FromArgb(117, 185, 255), Color.FromArgb(126, 126, 134))
            : new(Color.FromArgb(225, 225, 231), Color.FromArgb(232, 233, 237), Color.FromArgb(229, 240, 251), Color.FromArgb(0, 103, 192), Color.FromArgb(156, 156, 164));
    }
}

internal sealed class RecorderToolbarButton : Button
{
    private bool _hover;
    private bool _pressed;
    private AudioIndicator _audio;
    private readonly IPluginIconUi? _icons;

    internal void SetAudio(AudioIndicator value)
    {
        if (_audio == value) return;
        _audio = value;
        Invalidate();
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal string Glyph { get; set; } = string.Empty;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Selected { get; set; }

    internal RecorderToolbarButton(IPluginIconUi? icons)
    {
        _icons = icons;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat;
        UseVisualStyleBackColor = false;
        FlatAppearance.BorderSize = 0;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? BackColor);
        var palette = RecorderPalette.From(this);
        var scale = DeviceDpi / 96f;
        var ink = Enabled ? ForeColor : palette.Disabled;
        if (Selected && Enabled) ink = palette.Accent;
        var bounds = new RectangleF(1.5f, 1.5f, Width - 3, Height - 3);
        using var path = SnipLite.FluentDrawing.Rounded(bounds, 5 * scale);
        if (Enabled && (Selected || _pressed || _hover))
        {
            using var fill = new SolidBrush(Selected || _pressed ? palette.Selected : palette.Hover);
            g.FillPath(fill, path);
        }

        if (Glyph.Length > 0)
        {
            var iconSize = 20 * scale;
            var icon = new RectangleF((Width - iconSize) / 2, (Height - iconSize) / 2, iconSize, iconSize);
            DrawGlyph(g, icon, ink, scale);
        }

        if (Selected && Enabled)
        {
            using var line = new Pen(palette.Accent, 2 * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(line, Width / 2f - 6 * scale, Height - 3 * scale, Width / 2f + 6 * scale, Height - 3 * scale);
        }
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3), ForeColor, BackColor);
    }

    private void DrawGlyph(Graphics graphics, RectangleF icon, Color color, float scale)
    {
        if (Glyph is "microphone" or "sound")
        {
            _audio.Draw(graphics, Glyph, icon, color);
            return;
        }

        if (Glyph is not ("record" or "finish") && _icons?.TryDrawIcon(graphics, Glyph, icon, color) == true)
            return;

        if (Glyph is not ("record" or "pause" or "resume" or "finish"))
        {
            SnipLite.FluentIcons.Draw(graphics, Glyph, icon, color);
            return;
        }

        var cx = icon.Left + icon.Width / 2;
        var cy = icon.Top + icon.Height / 2;
        using var pen = new Pen(color, 1.6f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        switch (Glyph)
        {
            case "record":
                using (var record = new SolidBrush(Enabled && !SystemInformation.HighContrast ? Color.FromArgb(210, 40, 58) : color))
                    graphics.FillEllipse(record, cx - 5 * scale, cy - 5 * scale, 10 * scale, 10 * scale);
                break;
            case "pause":
                graphics.DrawLine(pen, cx - 3 * scale, cy - 5 * scale, cx - 3 * scale, cy + 5 * scale);
                graphics.DrawLine(pen, cx + 3 * scale, cy - 5 * scale, cx + 3 * scale, cy + 5 * scale);
                break;
            case "resume":
                graphics.FillPolygon(brush, [new PointF(cx - 4 * scale, cy - 6 * scale), new(cx + 6 * scale, cy), new(cx - 4 * scale, cy + 6 * scale)]);
                break;
            case "finish":
                graphics.FillRectangle(brush, cx - 4 * scale, cy - 4 * scale, 8 * scale, 8 * scale);
                break;
        }
    }
}
