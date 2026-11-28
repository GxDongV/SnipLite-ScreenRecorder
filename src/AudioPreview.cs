using System.Runtime.InteropServices;

namespace SnipLite.ScreenRecorder;

internal sealed class AudioPreview(RecordingFeatures feature) : IDisposable
{
    private Request? _current;
    private Task _idle = Task.CompletedTask;

    private sealed class Request(string? id)
    {
        internal string? Id { get; } = id;
        internal CancellationTokenSource Stop { get; } = new();
        internal Task Completion { get; set; } = Task.CompletedTask;
        internal volatile int PeakAndState = Checking;
    }

    private const int Checking = -1;
    private const int Unavailable = -2;

    internal AudioIndicator Indicator => _current?.PeakAndState switch
    {
        Checking => new(AudioState.Checking),
        Unavailable => new(AudioState.Unavailable),
        int peak => new(AudioState.Preview, (uint)peak),
        _ => new(AudioState.Off)
    };

    internal void Set(bool enabled, string? endpoint, bool retry = false)
    {
        if (enabled && _current is { } current && current.Id == endpoint && !retry) return;
        Stop();
        if (!enabled) return;

        var request = new Request(endpoint);
        _current = request;
        request.Completion = OpenAfterAsync(_idle, request);
    }

    private async Task OpenAfterAsync(Task previous, Request request)
    {
        await previous.ConfigureAwait(false);
        if (request.Stop.IsCancellationRequested) return;
        await Task.Factory.StartNew(() => Meter(request), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
    }

    private void Meter(Request request)
    {
        try
        {
            Marshal.ThrowExceptionForHR(RecorderNative.sr_open_audio_preview((uint)feature, request.Id, out var preview));
            try
            {
                while (!request.Stop.IsCancellationRequested)
                {
                    Marshal.ThrowExceptionForHR(RecorderNative.sr_sample_audio_preview(preview, out var peak));
                    request.PeakAndState = (int)peak;
                    request.Stop.Token.WaitHandle.WaitOne(50);
                }
            }
            finally { RecorderNative.sr_close_audio_preview(preview); }
        }
        catch (Exception)
        {
            request.PeakAndState = Unavailable;
        }
    }

    internal Task Stop()
    {
        if (_current is not { } request) return _idle;
        _current = null;
        request.Stop.Cancel();
        _idle = FinishAsync(request);
        return _idle;

        static async Task FinishAsync(Request stopped)
        {
            try { await stopped.Completion.ConfigureAwait(false); }
            finally { stopped.Stop.Dispose(); }
        }
    }

    public void Dispose() => Stop();
}
