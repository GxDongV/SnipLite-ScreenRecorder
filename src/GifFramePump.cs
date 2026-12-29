using System.Drawing.Drawing2D;

namespace SnipLite.ScreenRecorder;

// Single producer / single consumer. The producer never waits for compression.
// Slots are reused only after the worker has finished reading them.
internal sealed class GifFramePump : IDisposable
{
    private readonly record struct Frame(byte[] Pixels, TimeSpan Time);
    private readonly Queue<Frame> _pending = new();
    private readonly Stack<byte[]> _free = new();
    private readonly Size _source;
    private readonly Size _output;
    private readonly int _maxQueued;
    private readonly CancellationToken _token;
    private readonly Task _worker;
    private Frame? _initial;
    private bool _submitted;
    private bool _done;
    private TimeSpan _end;
    private bool _joined;

    internal GifFramePump(string path, Size source, Size output, RecorderOptions options, CancellationToken token)
    {
        _source = source;
        _output = output;
        _token = token;
        // Up to two waiting frames (~100 ms at 20 fps) plus one in the worker.
        // Large surfaces use one waiting slot. At 4096² two slots need 128 MiB.
        var bytes = checked(output.Width * output.Height * 4);
        _maxQueued = Math.Min(options.AnimationFps <= 10 ? 1 : 2, Math.Max(1, 64 * 1024 * 1024 / bytes - 1));
        for (var i = 0; i <= _maxQueued; i++) _free.Push(new byte[bytes]);
        _worker = Task.Factory.StartNew(() => Encode(path, options), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal void CheckWorker()
    {
        if (_worker.IsCompleted) _worker.GetAwaiter().GetResult();
    }

    internal void Submit(byte[] pixels, TimeSpan time)
    {
        CheckWorker();
        byte[] slot;
        lock (_pending)
        {
            // Always preserve the initial observation. Under load drop stale
            // pending frames, never the one being processed or its time span.
            while (_pending.Count > 0 && (_pending.Count >= _maxQueued ||
                time - _pending.Peek().Time > TimeSpan.FromMilliseconds(100)))
                _free.Push(_pending.Dequeue().Pixels);
            slot = _free.Pop();
        }
        if (_output == _source) Buffer.BlockCopy(pixels, 0, slot, 0, slot.Length);
        else
        {
            RecordingSession.WithFrame(pixels, _source, source =>
                RecordingSession.WithFrame(slot, _output, target =>
                {
                    using var g = Graphics.FromImage(target);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    using var edges = new System.Drawing.Imaging.ImageAttributes();
                    edges.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(source, new Rectangle(Point.Empty, _output), 0, 0,
                        _source.Width, _source.Height, GraphicsUnit.Pixel, edges);
                }));
        }

        lock (_pending)
        {
            if (!_submitted) _initial = new Frame(slot, TimeSpan.Zero);
            else _pending.Enqueue(new Frame(slot, time));
            _submitted = true;
            _end = time;
            Monitor.Pulse(_pending);
        }
    }

    private void Encode(string path, RecorderOptions options)
    {
        using var writer = new GifRecordingWriter(path, _output, options);
        while (true)
        {
            Frame next;
            lock (_pending)
            {
                while (!_done && _initial is null && _pending.Count == 0) Monitor.Wait(_pending);
                if (_initial is { } first)
                {
                    next = first;
                    _initial = null;
                }
                else if (!_pending.TryDequeue(out next)) break;
            }
            _token.ThrowIfCancellationRequested();
            writer.Write(next.Pixels, next.Time);
            lock (_pending) _free.Push(next.Pixels);
        }
        _token.ThrowIfCancellationRequested();
        writer.Finish(_end);
    }

    internal void Finish(TimeSpan end)
    {
        lock (_pending)
        {
            _end = end;
            _done = true;
            Monitor.Pulse(_pending);
        }
        _joined = true;
        _worker.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        if (!_joined) Finish(_end);
    }
}
