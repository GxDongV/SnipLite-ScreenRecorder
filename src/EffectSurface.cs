using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnipLite.ScreenRecorder;

/// <summary>A reusable premultiplied-alpha bitmap selected into a memory DC.</summary>
internal sealed class EffectSurface : IDisposable
{
    private nint _dc;
    private nint _dib;
    private nint _previous;
    private Bitmap? _bitmap;

    public EffectSurface(Size capacity)
    {
        Capacity = capacity;
        try
        {
            _dc = CreateCompatibleDC(0);
            if (_dc == 0) throw new Win32Exception(Marshal.GetLastWin32Error());

            var header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = capacity.Width,
                Height = -capacity.Height, // Top-down DIB with the same scan order as GDI+.
                Planes = 1,
                BitCount = 32
            };
            _dib = CreateDIBSection(_dc, in header, 0, out var pixels, 0, 0);
            if (_dib == 0) throw new Win32Exception(Marshal.GetLastWin32Error());

            var previous = SelectObject(_dc, _dib);
            if (previous == 0 || previous == -1) throw new Win32Exception(Marshal.GetLastWin32Error());
            _previous = previous;
            _bitmap = new Bitmap(capacity.Width, capacity.Height, capacity.Width * 4, PixelFormat.Format32bppPArgb, pixels);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public Size Capacity { get; }

    public void Present(nint window, Point origin, Rectangle area, InputEffects effects, long now)
    {
        var size = area.Size;
        using (var graphics = Graphics.FromImage(_bitmap!))
        {
            graphics.SetClip(new Rectangle(Point.Empty, size));
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.FillRectangle(Brushes.Transparent, 0, 0, size.Width, size.Height);
            graphics.CompositingMode = CompositingMode.SourceOver;
            graphics.TranslateTransform(-area.X, -area.Y);
            effects.Paint(graphics, now, preview: true);
        }

        var position = new Point(origin.X + area.X, origin.Y + area.Y);
        var source = Point.Empty;
        var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 }; // AC_SRC_ALPHA
        const uint alpha = 2; // ULW_ALPHA
        // Publish the bounds and fully painted pixels in one compositor update.
        if (!UpdateLayeredWindow(window, 0, in position, in size, _dc, in source, 0, in blend, alpha))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Dispose()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        if (_previous != 0) SelectObject(_dc, _previous);
        if (_dib != 0) DeleteObject(_dib);
        if (_dc != 0) DeleteDC(_dc);
        _previous = _dib = _dc = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BlendFunction
    {
        public byte Operation, Flags, SourceConstantAlpha, AlphaFormat;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, in BitmapInfoHeader info, uint usage, out nint pixels, nint section, uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint dc, nint value);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint value);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(nint window, nint screen, in Point position, in Size size,
        nint sourceDc, in Point source, uint colorKey, in BlendFunction blend, uint flags);
}
