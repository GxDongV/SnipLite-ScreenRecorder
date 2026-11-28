using System.Drawing.Imaging;

namespace SnipLite.ScreenRecorder;

internal sealed class GifRecordingWriter(string path, int fps, bool loop) : IDisposable
{
    private readonly FileStream _output = new(path, FileMode.CreateNew, FileAccess.Write);
    private readonly MemoryStream _image = new();
    private bool _started;
    private int _frames;

    public void Write(Bitmap bitmap)
    {
        _image.Position = 0;
        _image.SetLength(0);
        bitmap.Save(_image, ImageFormat.Gif);
        var data = _image.GetBuffer().AsSpan(0, (int)_image.Length);
        var tableFlags = data[10];
        var tableLength = (tableFlags & 0x80) != 0 ? 3 * (2 << (tableFlags & 7)) : 0;
        var table = data.Slice(13, tableLength);
        var cursor = 13 + tableLength;

        if (!_started)
        {
            _output.Write("GIF89a"u8);
            _output.Write(data[6..13]);
            _output.Write(table);
            if (loop)
                _output.Write([0x21, 0xFF, 11, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0]);
            _started = true;
        }

        while (cursor < data.Length && data[cursor] == 0x21)
            cursor = SkipBlocks(data, cursor + 2);
        if (cursor >= data.Length - 10 || data[cursor] != 0x2c)
            throw new InvalidDataException("The GIF encoder returned no image descriptor.");

        var descriptor = data.Slice(cursor, 10);
        cursor += descriptor.Length;
        var delay = (ushort)((_frames + 1L) * 100 / fps - _frames * 100L / fps);
        _frames++;
        _output.Write([0x21, 0xF9, 4, 4, (byte)delay, (byte)(delay >> 8), 0, 0]);
        if ((descriptor[9] & 0x80) != 0)
        {
            var localLength = 3 * (2 << (descriptor[9] & 7));
            _output.Write(descriptor);
            _output.Write(data.Slice(cursor, localLength));
            cursor += localLength;
        }
        else
        {
            if (table.IsEmpty) throw new InvalidDataException("The GIF encoder did not provide a color table.");
            descriptor[9] = (byte)((descriptor[9] & 0x78) | 0x80 | (tableFlags & 7));
            _output.Write(descriptor);
            _output.Write(table);
        }

        var stop = SkipBlocks(data, cursor + 1);
        _output.Write(data[cursor..stop]);
    }

    public void Finish() => _output.WriteByte(0x3b);

    private static int SkipBlocks(ReadOnlySpan<byte> buffer, int cursor)
    {
        while (cursor < buffer.Length)
        {
            var length = buffer[cursor++];
            if (length == 0) return cursor;
            cursor += length;
        }
        throw new InvalidDataException("The GIF encoder returned an incomplete data block.");
    }

    public void Dispose()
    {
        _image.Dispose();
        _output.Dispose();
    }
}
