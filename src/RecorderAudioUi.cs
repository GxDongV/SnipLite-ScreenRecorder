using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

internal enum AudioState { Off, Checking, Ready, Preview, Live, Paused, SilentExport, Unavailable }

internal readonly record struct AudioIndicator(AudioState State, uint Peak = 0)
{
    internal void Draw(Graphics graphics, string glyph, RectangleF bounds, Color ink)
    {
        var isMicrophone = glyph == "microphone";
        if (State is AudioState.Live or AudioState.Preview)
        {
            var green = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(94, 181, 31);
            var unit = bounds.Width / 24;
            PointF Point(float x, float y) => new(bounds.X + x * unit, bounds.Y + y * unit);
            using var fill = new SolidBrush(green);
            using var body = new GraphicsPath();
            if (isMicrophone)
                body.AddEllipse(new RectangleF(Point(9.5f, 3.5f), new SizeF(5 * unit, 10 * unit)));
            else
                body.AddRectangle(new RectangleF(Point(8.5f, 9), new SizeF(4 * unit, 7 * unit)));
            if (Peak > 0)
            {
                var level = MathF.Sqrt(Math.Min(Peak, 32768) / 32768f);
                var area = body.GetBounds();
                var fillHeight = Math.Min(area.Height, Math.Max(1.25f * unit, area.Height * level));
                var saved = graphics.Save();
                graphics.SetClip(body, CombineMode.Intersect);
                graphics.FillRectangle(fill, area.X, area.Bottom - fillHeight, area.Width, fillHeight);
                graphics.Restore(saved);
            }
            var dot = Point(18, 2);
            graphics.FillEllipse(fill, dot.X, dot.Y, 4 * unit, 4 * unit);
        }
        SnipLite.FluentIcons.Draw(graphics, glyph, bounds, ink);
        if (State == AudioState.Unavailable)
        {
            using var warning = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Highlight
                : Color.FromArgb(220, 129, 24));
            var size = bounds.Width / 5;
            graphics.FillEllipse(warning, bounds.Right - size, bounds.Top + 1, size, size);
        }
    }
}

internal sealed record RecorderAudioDevice(string Id, string Name)
{
    internal static IReadOnlyList<RecorderAudioDevice> List(RecordingFeatures feature)
    {
        var devices = new List<RecorderAudioDevice>();
        var result = RecorderNative.sr_list_audio_devices((uint)feature, (id, name) =>
        {
            var endpoint = Marshal.PtrToStringUni(id)!;
            devices.Add(new RecorderAudioDevice(endpoint, Marshal.PtrToStringUni(name) ?? endpoint));
        });
        Marshal.ThrowExceptionForHR(result);
        return devices;
    }
}

internal sealed class RecorderAudioMenuRenderer(Control anchor, IPluginIconUi? icons) : ToolStripProfessionalRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) =>
        e.Graphics.Clear(anchor.BackColor);

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected && e.Item is not ToolStripMenuItem { Checked: true }) return;
        var palette = RecorderPalette.From(anchor);
        var scale = anchor.DeviceDpi / 96f;
        var bounds = new RectangleF(2 * scale, scale, e.Item.Width - 4 * scale, e.Item.Height - 2 * scale);
        using var shape = SnipLite.FluentDrawing.Rounded(bounds, 5 * scale);
        using var brush = new SolidBrush(e.Item.Selected ? palette.Hover : palette.Selected);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(brush, shape);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var color = RecorderPalette.From(anchor).Accent;
        if (icons?.TryDrawIcon(e.Graphics, "check", e.ImageRectangle, color) != true)
            SnipLite.FluentIcons.Draw(e.Graphics, "check", e.ImageRectangle, color);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var border = new Pen(RecorderPalette.From(anchor).Border);
        using var shape = SnipLite.FluentDrawing.Rounded(
            new RectangleF(.5f, .5f, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1), 7 * anchor.DeviceDpi / 96f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(border, shape);
    }
}
