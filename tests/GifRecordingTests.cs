using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SnipLite.ScreenRecorder;

internal static class GifRecordingTests
{
    private static readonly RecorderOptions Options = new("", StatusPosition.BottomLeft);
    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }

    internal static void Run(string[] args)
    {
        var dir = Directory.CreateTempSubdirectory("RecorderGif-");
        try
        {
            string FilePath(string name) => Path.Combine(dir.FullName, name + ".gif");
            VerifyFrames(FilePath("delta"));
            VerifySparse(FilePath("sparse"));
            VerifyOverlay(FilePath("overlay"));
            VerifyTiming(FilePath("time"));
            VerifyLastChange(FilePath("late"));
            VerifyInterrupted(FilePath("interrupted"));
            VerifyPump(FilePath("pump"));
            VerifyCancel(FilePath("cancel"));
            using (var empty = new GifFramePump(FilePath("empty"), new Size(64, 64), new Size(64, 64), Options, default))
                empty.Finish(TimeSpan.Zero);
            if (args.Contains("--benchmark"))
            {
                Benchmark(FilePath("move"), new Size(1499, 619), false);
                Benchmark(FilePath("scroll"), new Size(1499, 619), true);
                Benchmark(FilePath("4k"), new Size(3840, 2160), false);
            }
            if (args.Contains("--long"))
                Benchmark(FilePath("long"), new Size(1499, 619), false, 1200);
        }
        finally
        {
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    }

    private static int Duration(Image image)
    {
        var data = image.GetPropertyItem(0x5100)!.Value!;
        return MemoryMarshal.Cast<byte, int>(data).ToArray().Sum();
    }

    private static void VerifyFrames(string path)
    {
        var size = new Size(1499, 619);
        var pixels = new byte[size.Width * size.Height * 4];
        var colors = MemoryMarshal.Cast<byte, int>(pixels.AsSpan());
        colors.Fill(0xEDF4FD);
        using (var writer = new GifRecordingWriter(path, size, Options))
        {
            writer.Write(pixels, TimeSpan.Zero);
            colors[0] |= unchecked((int)0xFF000000);
            writer.Write(pixels, TimeSpan.FromMilliseconds(50));
            colors[0] = 0xB11EC5;
            colors[^1] = 0x00FF00;
            writer.Write(pixels, TimeSpan.FromMilliseconds(130));
            colors[0] = colors[^1] = 0xEDF4FD;
            writer.Write(pixels, TimeSpan.FromMilliseconds(180));
            colors[310 * size.Width + 750] = 0x000000;
            writer.Write(pixels, TimeSpan.FromMilliseconds(245));
            Check(new FileInfo(path).Length > 0, "earlier frames are on disk before stop");
            writer.Finish(TimeSpan.FromMilliseconds(400));
        }
        var bytes = File.ReadAllBytes(path);
        Check(bytes.AsSpan().IndexOf("NETSCAPE2.0"u8) >= 0 && bytes[^1] == 59, "loop and final trailer");
        using var img = (Bitmap)Image.FromFile(path);
        Check(img.Size == size && img.GetFrameCount(FrameDimension.Time) == 4, "odd dimensions, repeated BGRX merge");
        Check(Duration(img) == 40, "variable delays and final hold");
        int Pixel(int x, int y) => img.GetPixel(x, y).ToArgb() & 0xFFFFFF;
        Check(Pixel(0, 0) == 0xEDF4FD && Pixel(1498, 618) == 0xEDF4FD, "flat background matches original color");
        img.SelectActiveFrame(FrameDimension.Time, 1);
        Check(Pixel(0, 0) == 0xB11EC5 && Pixel(1498, 618) == 0x00FF00 && Pixel(750, 310) == 0xEDF4FD,
            "new colors at opposite corners, transparent middle");
        img.SelectActiveFrame(FrameDimension.Time, 2);
        Check(Pixel(0, 0) == 0xEDF4FD && Pixel(1498, 618) == 0xEDF4FD, "background restored after overlay");
        img.SelectActiveFrame(FrameDimension.Time, 3);
        Check(Pixel(750, 310) == 0 && Pixel(751, 310) == 0xEDF4FD, "single pixel update without drift");
    }

    private static void VerifySparse(string path)
    {
        var data = new byte[1024 * 512 * 4];
        var colors = MemoryMarshal.Cast<byte, int>(data.AsSpan());
        colors.Fill(0xFAFAFA);
        colors[17] = 0xFFFFFF;
        colors[35] = 0xFF0000;
        using (var writer = new GifRecordingWriter(path, new Size(1024, 512), Options))
        {
            writer.Write(data, TimeSpan.Zero);
            writer.Finish(TimeSpan.FromSeconds(1));
        }
        using var image = (Bitmap)Image.FromFile(path);
        Check(image.GetPixel(0, 0).B == 250 && image.GetPixel(17, 0).B == 255 && image.GetPixel(35, 0).B == 0,
            "single static frame preserves rare colors and nearly identical gray shades");
    }

    private static void VerifyOverlay(string path)
    {
        var data = new byte[256 * 128 * 4];
        var colors = MemoryMarshal.Cast<byte, int>(data.AsSpan());
        for (int i = 0; i < colors.Length; i++) colors[i] = i;
        using (var writer = new GifRecordingWriter(path, new Size(256, 128), Options))
        {
            writer.Write(data, TimeSpan.Zero);
            colors.Slice(0, 128).Fill(0xFF0000);
            writer.Write(data, TimeSpan.FromMilliseconds(50));
            for (int i = 0; i < 128; i++) colors[i] = i;
            colors.Slice(256, 128).Fill(0xFF0000);
            writer.Write(data, TimeSpan.FromMilliseconds(100));
            writer.Finish(TimeSpan.FromMilliseconds(150));
        }
        using var image = (Bitmap)Image.FromFile(path);
        var original = Enumerable.Range(0, 128).Select(x => image.GetPixel(x, 0)).ToArray();
        image.SelectActiveFrame(FrameDimension.Time, 2);
        Check(image.GetPixel(3, 1).R == 255 && original.SequenceEqual(Enumerable.Range(0, 128).Select(x => image.GetPixel(x, 0))),
            "moving overlay restores the quantized gradient exactly");
    }

    private static void VerifyTiming(string path)
    {
        var data = new byte[64 * 64 * 4];
        using (var writer = new GifRecordingWriter(path, new Size(64, 64), Options with { LoopAnimation = false }))
        {
            for (int i = 0; i < 30; i++)
            {
                data[0] = (byte)(i % 2 * 255);
                writer.Write(data, TimeSpan.FromSeconds(i / 30d));
            }
            writer.Finish(TimeSpan.FromSeconds(1400));
        }
        Check(File.ReadAllBytes(path).AsSpan().IndexOf("NETSCAPE2.0"u8) < 0, "play once");
        using var img = Image.FromFile(path);
        Check(img.GetFrameCount(FrameDimension.Time) == 32 && Duration(img) == 140000, "30 fps clock and holds over 655 seconds");
    }

    private static void VerifyLastChange(string path)
    {
        var data = new byte[64 * 64 * 4];
        using (var writer = new GifRecordingWriter(path, new Size(64, 64), Options))
        {
            writer.Write(data, TimeSpan.Zero);
            data[0] = 255;
            writer.Write(data, TimeSpan.FromMilliseconds(8));
            writer.Finish(TimeSpan.FromMilliseconds(200));
        }
        using var image = (Bitmap)Image.FromFile(path);
        image.SelectActiveFrame(FrameDimension.Time, 1);
        Check(image.GetPixel(0, 0).B == 255 && Duration(image) == 20, "short last change retained");
    }

    private static void VerifyInterrupted(string path)
    {
        var data = new byte[64 * 64 * 4];
        using (var writer = new GifRecordingWriter(path, new Size(64, 64), Options))
        {
            writer.Write(data, TimeSpan.Zero);
            data[1] = 255;
            writer.Write(data, TimeSpan.FromMilliseconds(100));
            data[2] = 255;
            writer.Write(data, TimeSpan.FromMilliseconds(200));
        }
        using var image = Image.FromFile(path);
        Check(image.GetFrameCount(FrameDimension.Time) == 2 && Duration(image) == 20, "interrupted stream retains complete frames");
        try
        {
            using var pump = new GifFramePump(path, new Size(64, 64), new Size(64, 64), Options, default);
            pump.Finish(TimeSpan.Zero);
            throw new InvalidOperationException("overwrote existing recording");
        }
        catch (IOException) { Console.WriteLine("PASS: encoder errors reach producer"); }
    }

    private static void VerifyPump(string path)
    {
        var source = new Size(640, 360);
        var target = new Size(319, 179);
        var data = new byte[source.Width * source.Height * 4];
        using (var pump = new GifFramePump(path, source, target, Options, default))
        {
            for (int i = 0; i <= 60; i++)
            {
                Array.Fill(data, (byte)(i * 4));
                pump.Submit(data, TimeSpan.FromMilliseconds(i * 50));
            }
            pump.Finish(TimeSpan.FromMilliseconds(3050));
        }
        using var img = (Bitmap)Image.FromFile(path);
        var frames = img.GetFrameCount(FrameDimension.Time);
        Check(img.Size == target && Duration(img) == 305 && img.GetPixel(100, 90).R == 0, "scaled output, first frame, overload timeline");
        img.SelectActiveFrame(FrameDimension.Time, frames - 1);
        Check(img.GetPixel(100, 90).R == 240, $"latest frame survives overload ({img.GetPixel(100, 90).R})");
    }

    private static void VerifyCancel(string path)
    {
        using var cts = new CancellationTokenSource();
        try
        {
            using var pump = new GifFramePump(path, new Size(64, 64), new Size(64, 64), Options, cts.Token);
            pump.Submit(new byte[64 * 64 * 4], TimeSpan.Zero);
            cts.Cancel();
            pump.Finish(TimeSpan.FromMilliseconds(50));
            throw new InvalidOperationException("cancellation ignored");
        }
        catch (OperationCanceledException) { Console.WriteLine("PASS: cancellation joins encoder"); }
    }

    private static void Benchmark(string path, Size size, bool scroll, int count = 100)
    {
        var data = new byte[size.Width * size.Height * 4];
        var colors = MemoryMarshal.Cast<byte, int>(data.AsSpan());
        using var pump = new GifFramePump(path, size, size, Options, default);
        using var process = Process.GetCurrentProcess();
        var sw = Stopwatch.StartNew();
        long peak = 0;
        for (int i = 0; i < count; i++)
        {
            var wait = i * 50 - (int)sw.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep(wait);
            if (i == 0 || scroll)
            {
                for (int y = 0; y < size.Height; y++)
                    for (int x = 0; x < size.Width; x++)
                        colors[y * size.Width + x] = ((x / 9) << 16) | ((((y + 6 * i) / 3) % 256) << 8) | ((x + y + 6 * i) % 256);
            }
            colors.Slice((i % size.Height) * size.Width + 100, 40).Fill((i / size.Height) % 2 == 0 ? 0xFF0000 : 0x00FF00);
            pump.Submit(data, sw.Elapsed);
            process.Refresh();
            peak = Math.Max(peak, process.PrivateMemorySize64);
            if ((i + 1) % 300 == 0)
                Console.WriteLine($"frame {i + 1} private {process.PrivateMemorySize64 / 1048576.0:F1} MiB, managed {GC.GetTotalMemory(false) / 1048576.0:F1} MiB");
        }
        var remaining = count * 50 - (int)sw.ElapsedMilliseconds;
        if (remaining > 0) Thread.Sleep(remaining);
        var stop = sw.Elapsed;
        pump.Finish(stop);
        var elapsed = (sw.Elapsed - stop).TotalMilliseconds;
        using var result = Image.FromFile(path);
        Console.WriteLine($"{size.Width}x{size.Height}, scroll={scroll}, stop={elapsed:F1}ms, frames={result.GetFrameCount(FrameDimension.Time)}, duration={Duration(result)}cs, sampled private peak={peak / 1048576.0:F1} MiB, {new FileInfo(path).Length} bytes");
        Check(Math.Abs(Duration(result) * 10 - stop.TotalMilliseconds) <= 25, "elapsed timeline retained");
    }
}
