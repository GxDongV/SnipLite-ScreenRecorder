namespace SnipLite.ScreenRecorder;

internal static class RecorderOverlayDrag
{
    internal static void Attach(Button handle, Form window, Action<Point> move, Action click)
    {
        Point? mouseDown = null;
        Point windowStart = default;
        var dragged = false;
        handle.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            mouseDown = handle.PointToScreen(e.Location);
            windowStart = window.Location;
            dragged = false;
        };
        handle.MouseMove += (_, e) =>
        {
            if (mouseDown is not Point start || e.Button != MouseButtons.Left) return;
            var screenPoint = handle.PointToScreen(e.Location);
            var delta = new Size(screenPoint.X - start.X, screenPoint.Y - start.Y);
            var threshold = SystemInformation.DragSize;
            if (!dragged && Math.Abs(delta.Width) < threshold.Width && Math.Abs(delta.Height) < threshold.Height) return;
            dragged = true;
            move(windowStart + delta);
        };
        handle.MouseUp += (_, _) =>
        {
            mouseDown = null;
            if (dragged && handle.IsHandleCreated)
                handle.BeginInvoke(() => dragged = false);
        };
        handle.Click += (_, _) => { if (!dragged) click(); };
    }
}
