using KGySoft.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnipLite.ScreenRecorder;

// Owned exclusively by the encoder thread. Keep just one indexed rectangle
// pending until the next visual change tells us its exact display duration.
internal sealed class GifRecordingWriter : IDisposable
{
    private readonly Size _size;
    private readonly FileStream _stream;
    private readonly GifEncoder _encoder;
    private readonly GifColors _colors;
    private readonly int[] _previous;
    private readonly byte[] _indices;
    private Rectangle _pending;
    private Palette? _palette;
    private long _start;
    private long _checkpoint;
    private bool _finished;

    internal GifRecordingWriter(string path, Size size, RecorderOptions options)
    {
        _size = size;
        _colors = new GifColors(options.Quality);
        _previous = new int[checked(size.Width * size.Height)];
        _indices = new byte[_previous.Length];
        _stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        try
        {
            _encoder = new GifEncoder(_stream, size) { RepeatCount = options.LoopAnimation ? 0 : null };
        }
        catch { _stream.Dispose(); throw; }
    }

    internal void Write(byte[] pixels, TimeSpan timestamp)
    {
        var rgb = MemoryMarshal.Cast<byte, int>(pixels.AsSpan());
        var first = _palette is null;
        var area = first ? new Rectangle(Point.Empty, _size) : Difference(rgb);
        if (area.IsEmpty) return;

        // Round absolute times, not frame intervals (e.g. 30 fps). Browsers
        // commonly interpret delays below 2 centiseconds as a much longer hold.
        var time = Centiseconds(timestamp);
        if (!first)
        {
            time = Math.Max(_start + 2, time);
            FlushPending(time);
            _start = time;
        }

        _palette = _colors.Select(rgb, _previous, _size.Width, area, first);
        if (first) _encoder.GlobalPalette = _palette;
        var offset = 0;
        for (var y = area.Top; y < area.Bottom; ++y)
        {
            var at = y * _size.Width + area.Left;
            for (var x = 0; x < area.Width; ++x, ++at)
            {
                var color = rgb[at] & 0xFFFFFF;
                // Index zero is reserved for the previous canvas, even when
                // this frame has a different local color table.
                _indices[offset++] = !first && color == (_previous[at] & 0xFFFFFF)
                    ? (byte)0 : _colors.Index(color);
                _previous[at] = rgb[at];
            }
        }
        _pending = area;
    }

    private Rectangle Difference(ReadOnlySpan<int> rgb)
    {
        var left = _size.Width;
        var top = _size.Height;
        var right = 0;
        var bottom = 0;
        for (int y = 0, at = 0; y < _size.Height; y++, at += _size.Width)
        {
            var row = rgb.Slice(at, _size.Width);
            var old = _previous.AsSpan(at, _size.Width);
            if (row.SequenceEqual(old)) continue;
            var x = 0;
            while (x < row.Length && ((row[x] ^ old[x]) & 0xFFFFFF) == 0) ++x;
            if (x == row.Length) continue;
            left = Math.Min(left, x);
            var last = row.Length - 1;
            while (last > x && ((row[last] ^ old[last]) & 0xFFFFFF) == 0) --last;
            right = Math.Max(right, last + 1);
            top = Math.Min(top, y);
            bottom = y + 1;
        }
        return bottom == 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right, bottom);
    }

    private static long Centiseconds(TimeSpan time) => (time.Ticks + 50_000) / 100_000;

    private void FlushPending(long end)
    {
        using var image = BitmapDataFactory.CreateBitmapData(_indices, _pending.Size,
            _pending.Width, KnownPixelFormat.Format8bppIndexed, _palette!);
        var delay = Math.Max(2, end - _start);
        do
        {
            // Do not wrap a long static hold at GIF's 16-bit delay limit.
            int part = (int)Math.Min(ushort.MaxValue, delay);
            if (delay - part == 1) part--;
            _encoder.AddImage(image, _pending.Location, part, GifGraphicDisposalMethod.DoNotDispose);
            _checkpoint = _stream.Position;
            delay -= part;
        } while (delay > 0);
    }

    internal void Finish(TimeSpan end)
    {
        if (_palette is null) return;
        FlushPending(Centiseconds(end));
        _encoder.FinalizeEncoding();
        _stream.Flush();
        _finished = true;
    }

    public void Dispose()
    {
        try
        {
            ((IDisposable)_encoder).Dispose();
            if (!_finished && _checkpoint > 0)
            {
                // On an interrupted write keep only complete images and a GIF trailer.
                _stream.SetLength(_checkpoint);
                _stream.Position = _checkpoint;
                _stream.WriteByte(0x3B);
            }
        }
        finally { _stream.Dispose(); }
    }
}
