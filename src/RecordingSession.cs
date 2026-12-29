using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SnipLite.ScreenRecorder;

internal sealed class RecordingSession : IDisposable
{
    private readonly RecorderOptions _options;
    private readonly int _fps;
    private readonly Size _outputSize;
    private readonly object _frameLock = new();
    private readonly Rectangle _region;
    private readonly string _folder;
    private readonly string _format;
    private readonly InputEffects _effects;
    private sealed record AudioRequest(RecordingFeatures Features, string? Microphone, string? SystemSound);
    private AudioRequest _audioRequested;
    private int _audioActive;
    private uint _microphonePeak;
    private uint _systemPeak;
    private readonly CancellationToken _hostToken;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _paused;
    private readonly Stopwatch _gifClock = new();
    private byte[]? _latest;
    private int _writtenFrames;

    private long _recordedTicks;
    public TimeSpan Duration => _format == "GIF" ? GifTime : _format == "MP4"
        ? TimeSpan.FromTicks(Volatile.Read(ref _recordedTicks))
        : TimeSpan.FromSeconds(Volatile.Read(ref _writtenFrames) / (double)_fps);
    public RecordingFeatures ActiveAudio => (RecordingFeatures)Volatile.Read(ref _audioActive);

    public uint MicrophonePeak => Volatile.Read(ref _microphonePeak);
    public uint SystemPeak => Volatile.Read(ref _systemPeak);

    public void SetAudio(RecordingFeatures features, RecorderOptions options) =>
        Volatile.Write(ref _audioRequested, GetAudioRequest(features, options));

    private AudioRequest GetAudioRequest(RecordingFeatures features, RecorderOptions options) =>
        new(_format == "MP4" ? features & RecordingFeatures.Audio : RecordingFeatures.None,
            options.MicrophoneDevice, options.SystemAudioDevice);

    public Task FirstFrame => _firstFrame.Task;
    public Task<string?> Completion { get; }

    public RecordingSession(Rectangle region, string folder, CancellationToken token, string format, InputEffects effects, RecordingFeatures features, RecorderOptions options, Task previewStopped)
    {
        _region = region;
        _folder = folder;
        _hostToken = token;
        _format = format;
        _options = options;
        var animation = format != "MP4";
        _fps = animation ? options.AnimationFps : options.VideoFps;
        _outputSize = options.OutputSize(region.Size, animation);
        _effects = effects;
        _audioRequested = GetAudioRequest(features, options);
        Completion = Task.Factory.StartNew(() =>
        {
            previewStopped.GetAwaiter().GetResult();
            return Record();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private TimeSpan GifTime { get { lock (_gifClock) return _gifClock.Elapsed; } }

    public void SetPaused(bool paused)
    {
        lock (_gifClock)
        {
            _paused = paused;
            if (_format != "GIF") return;
            if (paused) _gifClock.Stop();
            else if (_firstFrame.Task.IsCompleted && !_stop.IsCancellationRequested) _gifClock.Start();
        }
    }

    public void Stop()
    {
        lock (_gifClock)
        {
            _gifClock.Stop();
            _stop.Cancel();
        }
    }

    public Bitmap? CopyLatest()
    {
        byte[] pixels;
        lock (_frameLock)
        {
            if (_latest is null) return null;
            pixels = (byte[])_latest.Clone();
        }

        var bitmap = new Bitmap(_region.Width, _region.Height, PixelFormat.Format32bppRgb);
        try
        {
            var data = bitmap.LockBits(new Rectangle(Point.Empty, _region.Size), ImageLockMode.WriteOnly, bitmap.PixelFormat);
            try
            {
                var rowBytes = _region.Width * 4;
                for (var row = 0; row < _region.Height; row++)
                    Marshal.Copy(pixels, row * rowBytes, data.Scan0 + row * data.Stride, rowBytes);
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private string? Record()
    {
        _hostToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_folder);
        var name = $"SnipLite-{DateTime.Now:yyyy-MM-dd-HHmmss-fff}-{Guid.NewGuid():N}";
        if (_format == "GIF") return RecordGif(Path.Combine(_folder, name));
        var video = Path.Combine(_folder, name + ".partial.mp4");
        string? animation = null;
        var separate = _format == "MP4" && _options.SeparateAudio;
        var microphone = separate ? Path.Combine(_folder, name + ".mic.partial.wav") : null;
        var systemAudio = separate ? Path.Combine(_folder, name + ".system.partial.wav") : null;
        var committedAudio = new List<string>(2);
        try
        {
            WriteVideo(video, microphone, systemAudio);
            _hostToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _writtenFrames) == 0) return null;
            var extension = _format.ToLowerInvariant();
            if (_format != "MP4")
            {
                animation = Path.Combine(_folder, name + ".partial." + extension);
                ExportAnimation(video, animation);
            }
            _hostToken.ThrowIfCancellationRequested();
            var destination = Path.Combine(_folder, name + "." + extension);
            CommitTrack(microphone, ".mic.wav");
            CommitTrack(systemAudio, ".system.wav");
            File.Move(animation ?? video, destination);
            return destination;
        }
        catch
        {
            foreach (var track in committedAudio) File.Delete(track);
            throw;
        }
        finally
        {
            File.Delete(video);
            if (animation is not null) File.Delete(animation);
            if (microphone is not null) File.Delete(microphone);
            if (systemAudio is not null) File.Delete(systemAudio);
        }

        void CommitTrack(string? temporary, string suffix)
        {
            if (temporary is null) return;
            var path = Path.Combine(_folder, name + suffix);
            File.Move(temporary, path);
            committedAudio.Add(path);
        }
    }

    private string? RecordGif(string stem)
    {
        var temporary = stem + ".partial.gif";
        var destination = stem + ".gif";
        try
        {
            Check(RecorderNative.sr_open_capture(_region.X, _region.Y, _region.Width, _region.Height,
                _options.CaptureApi, out var capture), $"Open {_options.CaptureApi} screen capture");
            try
            {
                using var gif = new GifFramePump(temporary, _region.Size, _outputSize, _options, _hostToken);
                try { CaptureFrames(capture, 0, gif); }
                finally { lock (_gifClock) _gifClock.Stop(); }
                gif.Finish(GifTime);
            }
            finally { RecorderNative.sr_close_capture(capture); }
            _hostToken.ThrowIfCancellationRequested();
            if (!_firstFrame.Task.IsCompleted) return null;
            File.Move(temporary, destination);
            return destination;
        }
        finally
        {
            // Leave a non-empty partial recording for recovery on I/O or capture failure.
            if (_hostToken.IsCancellationRequested || !_firstFrame.Task.IsCompleted ||
                new FileInfo(temporary) is { Exists: true, Length: 0 }) File.Delete(temporary);
        }
    }

    private void ExportAnimation(string source, string destination)
    {
        switch (_format)
        {
            case "APNG":
                using (var apng = new ApngRecordingWriter(destination, _fps, _options.LoopAnimation))
                {
                    ReadVideo(source, pixels => WithFrame(pixels, _outputSize, apng.Write));
                    apng.Finish();
                }
                break;
            case "WebP":
                Check(RecorderNative.sr_open_webp(_outputSize.Width, _outputSize.Height, _options.LoopAnimation, _options.Quality, out var writer), "Open WebP encoder");
                try
                {
                    long frame = 0;
                    ReadVideo(source, pixels =>
                    {
                        var duration = (int)((frame + 1) * 1000 / _fps - frame * 1000 / _fps);
                        Check(RecorderNative.sr_write_webp(writer, pixels, duration), "Encode WebP frame");
                        frame++;
                    });
                    Check(RecorderNative.sr_finish_webp(writer, destination), "Finish WebP");
                }
                finally { RecorderNative.sr_close_webp(writer); }
                break;
        }
    }

    private void ReadVideo(string source, Action<byte[]> write)
    {
        Check(RecorderNative.sr_open_reader(source, out var reader), "Open recorded frames");
        try
        {
            var pixels = new byte[checked(_outputSize.Width * _outputSize.Height * 4)];
            while (true)
            {
                _hostToken.ThrowIfCancellationRequested();
                var result = RecorderNative.sr_read_frame(reader, (uint)_outputSize.Width, (uint)_outputSize.Height, pixels);
                Check(result, "Decode recorded frame");
                if (result != 0) break;
                write(pixels);
            }
        }
        finally { RecorderNative.sr_close_reader(reader); }
    }
    private void WriteVideo(string path, string? microphone, string? systemAudio)
    {
        Check(RecorderNative.sr_open_capture(_region.X, _region.Y, _region.Width, _region.Height, _options.CaptureApi, out var capture),
            $"Open {_options.CaptureApi} screen capture");
        try
        {
            var mp4 = _format == "MP4";
            var encoder = mp4 ? _options.Encoder : VideoEncoder.H264;
            Check(RecorderNative.sr_open_video(path, (uint)_region.Width, (uint)_region.Height,
                (uint)_outputSize.Width, (uint)_outputSize.Height, (uint)_fps, encoder, _options.Quality, _options.Preset,
                mp4, microphone, systemAudio, out var writer), $"Open {encoder} encoder");
            try
            {
                if (mp4) RecorderNative.sr_set_echo_cancellation(writer, _options.EchoCancellation);
                CaptureFrames(capture, writer);
                _hostToken.ThrowIfCancellationRequested();
                if (Volatile.Read(ref _writtenFrames) > 0)
                    Check(RecorderNative.sr_finish_video(writer), "Finish MP4");
            }
            finally { RecorderNative.sr_close_video(writer); }
        }
        finally { RecorderNative.sr_close_capture(capture); }
    }

    internal static void WithFrame(byte[] pixels, Size size, Action<Bitmap> action)
    {
        var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var frame = new Bitmap(size.Width, size.Height, size.Width * 4,
                PixelFormat.Format32bppRgb, pinned.AddrOfPinnedObject());
            action(frame);
        }
        finally { pinned.Free(); }
    }

    private void CaptureFrames(nint capture, nint writer, GifFramePump? gif = null)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(_hostToken, _stop.Token);
        var wait = wake.Token.WaitHandle;
        var raw = new byte[checked(_region.Width * _region.Height * 4)];
        var back = new byte[raw.Length];
        byte[]? overlay = null;
        var haveRaw = false;
        var effectsWereVisible = false;
        var timer = Stopwatch.StartNew();
        var nextTick = TimeSpan.Zero;
        var frameInterval = TimeSpan.FromSeconds(1d / _fps);
        string? microphone = null;
        string? systemSound = null;
        void UpdateAudio(bool paused)
        {
            var requested = Volatile.Read(ref _audioRequested);
            if (microphone != requested.Microphone || systemSound != requested.SystemSound)
            {
                microphone = requested.Microphone;
                systemSound = requested.SystemSound;
                Check(RecorderNative.sr_set_audio_devices(writer, microphone, systemSound), "Select audio devices");
            }
            var active = RecorderNative.sr_update_audio(writer, (uint)requested.Features, paused,
                out var microphonePeak, out var systemPeak);
            Volatile.Write(ref _microphonePeak, microphonePeak);
            Volatile.Write(ref _systemPeak, systemPeak);
            Volatile.Write(ref _audioActive, (int)active);
            if (_format == "MP4")
                Volatile.Write(ref _recordedTicks, RecorderNative.sr_elapsed_ticks(writer));
        }
        while (!wake.IsCancellationRequested)
        {
            var paused = _paused;
            if (gif is null) UpdateAudio(paused);
            else gif.CheckWorker();
            if (paused)
            {
                nextTick = timer.Elapsed;
                wait.WaitOne(20);
                continue;
            }

            var now = timer.Elapsed;
            if (now < nextTick)
            {
                var ticks = Math.Min(15 * TimeSpan.TicksPerMillisecond, (nextTick - now).Ticks);
                if (gif is null) RecorderNative.sr_wait_frame(writer, wait.SafeWaitHandle, ticks);
                else wait.WaitOne((int)((ticks + 9999) / 10000));
                continue;
            }

            var result = RecorderNative.sr_copy_frame(capture, back);
            Check(result, "Copy screen frame");
            if (_paused || wake.IsCancellationRequested) continue;

            if (result == 0)
            {
                (raw, back) = (back, raw);
                haveRaw = true;
            }
            var effectTime = _effects.Clock();
            var showEffects = _effects.HasVisuals(effectTime);
            var changed = haveRaw && (showEffects || result == 0 || effectsWereVisible);
            if (changed)
            {
                // Capture never writes into the published preview. The third surface
                // is only needed while painting effects over a clean source image.
                var display = raw;
                if (showEffects)
                {
                    overlay ??= new byte[raw.Length];
                    var target = ReferenceEquals(_latest, overlay) ? back : overlay;
                    Buffer.BlockCopy(raw, 0, target, 0, raw.Length);
                    WithFrame(target, _region.Size, frame =>
                    {
                        using var graphics = Graphics.FromImage(frame);
                        _effects.Paint(graphics, effectTime);
                    });
                    if (ReferenceEquals(target, back)) (overlay, back) = (back, overlay);
                    display = target;
                }
                effectsWereVisible = showEffects;
                lock (_frameLock) _latest = display;
            }
            if (_latest is not null)
            {
                if (gif is not null)
                {
                    if (changed)
                    {
                        TimeSpan timestamp;
                        lock (_gifClock)
                        {
                            if (_paused || wake.IsCancellationRequested) continue;
                            _gifClock.Start();
                            timestamp = _gifClock.Elapsed;
                        }
                        gif.Submit(_latest, timestamp);
                    }
                }
                else Check(RecorderNative.sr_write_frame(writer, _latest), "Encode screen frame");
                Interlocked.Increment(ref _writtenFrames);
                _firstFrame.TrySetResult();
            }
            else if (timer.Elapsed > TimeSpan.FromSeconds(4))
            {
                throw new TimeoutException("The capture API returned no frames.");
            }

            nextTick += frameInterval;
            if (nextTick < timer.Elapsed - frameInterval)
                nextTick = timer.Elapsed;
        }
    }

    private static void Check(int result, string operation)
    {
        if (result < 0)
            throw new InvalidOperationException($"{operation} failed (0x{result:X8}).", Marshal.GetExceptionForHR(result));
    }

    public void Dispose() => _stop.Dispose();
}
