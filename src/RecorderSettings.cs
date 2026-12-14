using System.Text.Json;
using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

internal enum StatusPosition
{
    BottomLeft, Bottom, BottomRight,
    Left, Right,
    TopLeft, Top, TopRight
}

internal enum ToolbarPosition
{
    Top, Bottom, Left, Right
}

internal enum CaptureApi { Wgc, Dxgi, Gdi }
internal enum VideoEncoder { H264, Hevc, H264Hardware, HevcHardware }
internal enum EncodingPreset { Fastest, Fast, Balanced, Slow, Compression }
internal enum PictureQuality { Standard, High, Best }

internal sealed record RecorderOptions(string Folder, StatusPosition StatusPosition,
    ToolbarPosition ToolbarPosition = ToolbarPosition.Top)
{
    public string? MicrophoneDevice { get; init; }
    public string? SystemAudioDevice { get; init; }
    public int VideoResolution { get; init; }
    public int VideoFps { get; init; } = 20;
    public ClickStyle MouseClickStyle { get; init; } = ClickStyle.Rays;
    public Guid GifRevision { get; init; }
    public int ClickSize { get; init; } = 88;
    internal static readonly int[] ClickSizes = [24, 32, 48, 64, 72, 88, 96, 112, 128, 160, 192, 224, 256];
    public string? ClickGifName { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? GifPath { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public byte[]? ImportedGif { get; init; }
    public TrailStyle MouseTrailStyle { get; init; }
    public int? ClickRgb { get; init; }
    internal Color ClickColor(ClickStyle style) => Color.FromArgb(unchecked((int)0xFF000000) |
        (ClickRgb ?? (style == ClickStyle.Classic ? 0xFFDA24 : 0x229DFF)));
    public int TrailRgb { get; init; } = 0x49AEFF;
    public int TrailMilliseconds { get; init; } = 320;
    internal static readonly int[] TrailLengths = [120, 200, 320, 480, 640, 800];
    public bool EchoCancellation { get; init; } = true;
    public bool SeparateAudio { get; init; }
    public PictureQuality Quality { get; init; } = PictureQuality.High;
    public int AnimationResolution { get; init; }
    public int AnimationFps { get; init; } = 20;
    public bool LoopAnimation { get; init; } = true;
    public VideoEncoder Encoder { get; init; }
    public EncodingPreset Preset { get; init; } = EncodingPreset.Balanced;
    public CaptureApi CaptureApi { get; init; }
    public bool CaptureToolbar { get; init; }
    public bool AutoHideToolbar { get; init; }
    public bool ShowStatus { get; init; } = true;

    internal static readonly int[] Resolutions = [0, 2160, 1440, 1080, 720, 480];
    internal static readonly int[] VideoRates = [5, 10, 15, 20, 24, 30, 60, 120];
    internal static readonly int[] AnimationRates = [5, 10, 15, 20, 24, 30, 50];

    internal Size OutputSize(Size source, bool animation)
    {
        var resolution = animation ? AnimationResolution : VideoResolution;
        if (resolution == 0) return source;
        var longSide = resolution switch { 2160 => 3840, 1440 => 2560, 1080 => 1920, 720 => 1280, _ => 854 };
        var scale = Math.Min(1d, Math.Min(longSide / (double)Math.Max(source.Width, source.Height),
            resolution / (double)Math.Min(source.Width, source.Height)));
        return new Size(Math.Max(2, (int)Math.Round(source.Width * scale)), Math.Max(2, (int)Math.Round(source.Height * scale)));
    }
}

internal sealed class RecorderSettings
{
    private readonly string _directory;
    private readonly IPluginHost _host;
    private string SettingsPath => Path.Combine(_directory, "recorder-settings.json");

    internal RecorderSettings(string dataDirectory, IPluginHost host)
    {
        _directory = dataDirectory;
        _host = host;
        Current = ReadOptions();
    }

    public RecorderOptions Current { get; private set; }
    public event Action<RecorderOptions>? Changed;

    private RecorderOptions ReadOptions()
    {
        var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        var fallback = new RecorderOptions(string.IsNullOrEmpty(videos)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos")
            : videos, StatusPosition.BottomLeft);
        try
        {
            if (!File.Exists(SettingsPath)) return fallback;
            using var json = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            var saved = json.RootElement.ValueKind switch
            {
                JsonValueKind.String => new RecorderOptions(json.RootElement.GetString() ?? "", StatusPosition.BottomLeft),
                JsonValueKind.Object => json.RootElement.Deserialize<RecorderOptions>(),
                _ => null
            };
            if (saved is null) return fallback;
            return saved with
            {
                Folder = !string.IsNullOrWhiteSpace(saved.Folder) && Path.IsPathFullyQualified(saved.Folder) ? saved.Folder : fallback.Folder,
                StatusPosition = Enum.IsDefined(saved.StatusPosition) ? saved.StatusPosition : fallback.StatusPosition,
                ToolbarPosition = Enum.IsDefined(saved.ToolbarPosition) ? saved.ToolbarPosition : fallback.ToolbarPosition,
                VideoResolution = RecorderOptions.Resolutions.Contains(saved.VideoResolution) ? saved.VideoResolution : fallback.VideoResolution,
                AnimationResolution = RecorderOptions.Resolutions.Contains(saved.AnimationResolution) ? saved.AnimationResolution : fallback.AnimationResolution,
                VideoFps = RecorderOptions.VideoRates.Contains(saved.VideoFps) ? saved.VideoFps : fallback.VideoFps,
                AnimationFps = RecorderOptions.AnimationRates.Contains(saved.AnimationFps) ? saved.AnimationFps : fallback.AnimationFps,
                ClickSize = RecorderOptions.ClickSizes.Contains(saved.ClickSize) ? saved.ClickSize : fallback.ClickSize,
                GifPath = saved.ClickGifName == null ? null : Path.Combine(_directory, "click-effect.gif"),
                MouseClickStyle = Enum.IsDefined(saved.MouseClickStyle) ? saved.MouseClickStyle : fallback.MouseClickStyle,
                MouseTrailStyle = Enum.IsDefined(saved.MouseTrailStyle) ? saved.MouseTrailStyle : fallback.MouseTrailStyle,
                ClickRgb = saved.ClickRgb is >= 0 and <= 0xFFFFFF ? saved.ClickRgb : null,
                TrailRgb = saved.TrailRgb is >= 0 and <= 0xFFFFFF ? saved.TrailRgb : fallback.TrailRgb,
                TrailMilliseconds = RecorderOptions.TrailLengths.Contains(saved.TrailMilliseconds) ? saved.TrailMilliseconds : fallback.TrailMilliseconds,
                Quality = Enum.IsDefined(saved.Quality) ? saved.Quality : fallback.Quality,
                Encoder = Enum.IsDefined(saved.Encoder) ? saved.Encoder : fallback.Encoder,
                Preset = Enum.IsDefined(saved.Preset) ? saved.Preset : fallback.Preset,
                CaptureApi = Enum.IsDefined(saved.CaptureApi) ? saved.CaptureApi : fallback.CaptureApi
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _host.Log("Could not read the screen recorder settings.", exception);
            return fallback;
        }
    }

    public void Show(IWin32Window owner, bool readOnly = false)
    {
        var page = new RecorderSettingsForm(_host, Current, readOnly);
        using var dialog = page.Window;
        if (owner is RecorderForm toolbar)
        {
            dialog.Owner = toolbar;
            dialog.TopMost = true;
            RecordingWindowAffinity.Exclude(dialog);
        }
        if (dialog.ShowDialog(owner) == DialogResult.OK)
            Save(page.Options with
            {
                MicrophoneDevice = Current.MicrophoneDevice,
                SystemAudioDevice = Current.SystemAudioDevice
            });
    }

    internal void Save(RecorderOptions options)
    {
        Directory.CreateDirectory(_directory);
        if (options.ImportedGif is { } gif)
        {
            var target = Path.Combine(_directory, "click-effect.gif");
            File.WriteAllBytes(target + ".tmp", gif);
            File.Move(target + ".tmp", target, overwrite: true);
            options = options with { ImportedGif = null, GifPath = target, GifRevision = Guid.NewGuid() };
        }
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(options));
        File.Move(temporaryPath, SettingsPath, overwrite: true);
        Current = options;
        Changed?.Invoke(options);
    }
}
