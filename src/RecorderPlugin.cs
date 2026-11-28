using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

public sealed class RecorderPlugin : IPlugin, IPluginSettings
{
    private IDisposable? _registration;
    private RecorderSettings? _settings;

    public void Initialize(IPluginContext context)
    {
        var settings = new RecorderSettings(context.DataDirectory, context.Host);
        _settings = settings;
        var title = new PluginText("Record screen…", "录制…", "錄製…");
        _registration = context.RegisterCommand(new PluginCommand("record", title,
            token => OpenAsync(context.Host, settings, token))
        {
            AllowScreenshotsWhileRunning = true
        });
    }

    public void ShowSettings(IWin32Window owner) => _settings?.Show(owner);

    public void Dispose() => _registration?.Dispose();

    private static async Task OpenAsync(IPluginHost host, RecorderSettings settings, CancellationToken token)
    {
        if (await host.SelectRegionAsync(token) is not Rectangle selection) return;
        token.ThrowIfCancellationRequested();

        using var form = new RecorderForm(host, selection, settings, token);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        form.FormClosed += (_, _) => closed.TrySetResult();
        form.Show();
        using var closeOnCancellation = token.Register(() =>
        {
            try
            {
                form.BeginInvoke(() =>
                {
                    if (!form.IsDisposed) form.Close();
                });
            }
            catch (InvalidOperationException) { }
        });
        await closed.Task;
    }
}
