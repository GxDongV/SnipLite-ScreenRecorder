using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnipLite.ScreenRecorder;

// Decode once outside the capture loop. Every click has its own playback
// position but all simultaneous clicks read the same premultiplied frames.
internal sealed class ClickGif : IDisposable
{
    private readonly List<Bitmap> _frames = [];
    private readonly List<int> _ends = [];
    internal int Duration => _ends[^1];
    internal Size Size => _frames[0].Size;
    internal int Count => _frames.Count;
    private const int MaxBytes = 8 * 1024 * 1024;

    internal static byte[] Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is < 13 or > MaxBytes) throw new InvalidDataException();
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    internal static bool IsLoadError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or ArgumentException or ExternalException or OutOfMemoryException
        or NotSupportedException or OverflowException;

    internal static ClickGif Load(byte[] data, int size)
    {
        if (data.Length is < 13 or > MaxBytes ||
            !(data.AsSpan(0, 6).SequenceEqual("GIF89a"u8) || data.AsSpan(0, 6).SequenceEqual("GIF87a"u8)))
            throw new InvalidDataException();
        var w = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(6));
        var h = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
        if (w == 0 || h == 0 || (long)w * h > 4096 * 2160) throw new InvalidDataException();

        using var stream = new MemoryStream(data, writable: false);
        using var image = Image.FromStream(stream, false, false);
        var dimension = FrameDimension.Time;
        var count = image.FrameDimensionsList.Contains(dimension.Guid) ? image.GetFrameCount(dimension) : 1;
        var scale = (double)size / Math.Max(image.Width, image.Height);
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));
        if (count is < 1 or > 300 || (long)count * width * height * 4 > 32 * 1024 * 1024 ||
            (long)count * image.Width * image.Height > 128_000_000) throw new InvalidDataException();
        var delays = image.PropertyIdList.Contains(0x5100) ? image.GetPropertyItem(0x5100)?.Value : null;
        var gif = new ClickGif();
        try
        {
            var end = 0;
            using var attributes = new ImageAttributes();
            attributes.SetWrapMode(WrapMode.TileFlipXY);
            for (var i = 0; i < count; i++)
            {
                if (count > 1) image.SelectActiveFrame(dimension, i);
                var delay = delays != null && delays.Length >= 4 * (i + 1)
                    ? BinaryPrimitives.ReadInt32LittleEndian(delays.AsSpan(4 * i)) : 0;
                end = checked(end + (count == 1 ? ClickAnimation.Lifetime : delay > 0 ? checked(delay * 10) : 100));
                var frame = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                gif._frames.Add(frame);
                gif._ends.Add(end);
                using var canvas = Graphics.FromImage(frame);
                canvas.CompositingMode = CompositingMode.SourceCopy;
                canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
                canvas.PixelOffsetMode = PixelOffsetMode.Half;
                canvas.DrawImage(image, new Rectangle(0, 0, width, height), 0, 0,
                    image.Width, image.Height, GraphicsUnit.Pixel, attributes);
            }
            return gif;
        }
        catch
        {
            gif.Dispose();
            throw;
        }
    }

    internal void Paint(Graphics graphics, Point point, int elapsed)
    {
        if (elapsed < 0 || elapsed >= Duration) return;
        var index = _ends.BinarySearch(elapsed + 1);
        var frame = _frames[index < 0 ? ~index : index];
        graphics.DrawImageUnscaled(frame, point.X - frame.Width / 2, point.Y - frame.Height / 2);
    }

    public void Dispose()
    {
        foreach (var frame in _frames) frame.Dispose();
        _frames.Clear();
    }
}
