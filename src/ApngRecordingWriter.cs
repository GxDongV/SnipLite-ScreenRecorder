using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace SnipLite.ScreenRecorder;

internal sealed class ApngRecordingWriter(string path, int fps, bool loop) : IDisposable
{
    private static readonly uint[] Crc = BuildCrc();
    private readonly FileStream _output = new(path, FileMode.CreateNew, FileAccess.Write);
    private uint _sequence;
    private uint _frames;
    private long _animationOffset;

    public void Write(Bitmap frame)
    {
        if (_frames == 0)
        {
            _output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
            Span<byte> header = stackalloc byte[13];
            header.Clear();
            BinaryPrimitives.WriteInt32BigEndian(header, frame.Width);
            BinaryPrimitives.WriteInt32BigEndian(header[4..], frame.Height);
            header[8] = 8;
            header[9] = 2;
            WriteChunk("IHDR"u8, header);

            _animationOffset = _output.Position;
            WriteAnimationControl();
        }

        Span<byte> control = stackalloc byte[26];
        control.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(control, _sequence++);
        BinaryPrimitives.WriteInt32BigEndian(control[4..], frame.Width);
        BinaryPrimitives.WriteInt32BigEndian(control[8..], frame.Height);
        BinaryPrimitives.WriteUInt16BigEndian(control[20..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(control[22..], (ushort)fps);
        WriteChunk("fcTL"u8, control);

        using var compressed = new MemoryStream();
        if (_frames > 0)
        {
            Span<byte> sequence = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(sequence, _sequence++);
            compressed.Write(sequence);
        }
        EncodePixels(frame, compressed);
        WriteChunk(_frames == 0 ? "IDAT"u8 : "fdAT"u8, compressed.GetBuffer().AsSpan(0, checked((int)compressed.Length)));
        _frames++;
    }

    private static void EncodePixels(Bitmap frame, Stream output)
    {
        using var compressor = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true);
        var pixels = frame.LockBits(new Rectangle(Point.Empty, frame.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var bgra = new byte[frame.Width * 4];
            var scanline = new byte[frame.Width * 3 + 1];
            for (var y = 0; y < frame.Height; y++)
            {
                Marshal.Copy(pixels.Scan0 + y * pixels.Stride, bgra, 0, bgra.Length);
                for (int x = 0, r = 1; x < bgra.Length; x += 4)
                {
                    scanline[r++] = bgra[x + 2];
                    scanline[r++] = bgra[x + 1];
                    scanline[r++] = bgra[x];
                }
                compressor.Write(scanline);
            }
        }
        finally { frame.UnlockBits(pixels); }
    }

    public void Finish()
    {
        var next = _output.Position;
        _output.Position = _animationOffset;
        WriteAnimationControl();
        _output.Position = next;
        WriteChunk("IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    private void WriteAnimationControl()
    {
        Span<byte> control = stackalloc byte[8];
        control.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(control, _frames);
        BinaryPrimitives.WriteUInt32BigEndian(control[4..], loop ? 0u : 1u);
        WriteChunk("acTL"u8, control);
    }

    private void WriteChunk(ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        _output.Write(number);
        _output.Write(name);
        _output.Write(data);
        uint checksum = uint.MaxValue;
        foreach (var value in name) checksum = Crc[(byte)(checksum ^ value)] ^ (checksum >> 8);
        foreach (var value in data) checksum = Crc[(byte)(checksum ^ value)] ^ (checksum >> 8);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~checksum);
        _output.Write(number);
    }

    private static uint[] BuildCrc()
    {
        var entries = new uint[256];
        for (uint i = 0; i < entries.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) != 0 ? 0xedb88320u : 0u);
            entries[i] = value;
        }
        return entries;
    }

    public void Dispose() => _output.Dispose();
}
