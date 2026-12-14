using System.Reflection;
using System.Runtime.InteropServices;

namespace SnipLite.ScreenRecorder;

internal static class RecorderNative
{
    private const string Library = "ScreenRecorder.Native.dll";

    static RecorderNative()
    {
        NativeLibrary.SetDllImportResolver(typeof(RecorderNative).Assembly, ResolveLibrary);
    }

    private static nint ResolveLibrary(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Library) return 0;
        var directory = Path.GetDirectoryName(assembly.Location)!;
        return NativeLibrary.Load(Path.Combine(directory, Library), assembly, DllImportSearchPath.UseDllDirectoryForDependencies);
    }

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_open_capture(int x, int y, int width, int height, CaptureApi api, out nint capture);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_copy_frame(nint capture, [Out] byte[] pixels);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern void sr_close_capture(nint capture);

    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int sr_open_video(string path, uint width, uint height, uint outputWidth, uint outputHeight, uint fps,
        VideoEncoder encoder, PictureQuality quality, EncodingPreset preset, [MarshalAs(UnmanagedType.Bool)] bool audio,
        string? microphone, string? systemAudio, out nint writer);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_write_frame(nint writer, byte[] pixels);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_finish_video(nint writer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void AudioDeviceCallback(nint id, nint name);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_list_audio_devices(uint source, AudioDeviceCallback callback);

    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int sr_open_audio_preview(uint source, string? id, out nint preview);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_sample_audio_preview(nint preview, out uint peak);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern void sr_close_audio_preview(nint preview);

    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int sr_set_audio_devices(nint writer, string? microphone, string? systemSound);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern void sr_wait_frame(nint writer, Microsoft.Win32.SafeHandles.SafeWaitHandle cancel, long ticks);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern void sr_set_echo_cancellation(nint writer, [MarshalAs(UnmanagedType.Bool)] bool enabled);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern long sr_elapsed_ticks(nint writer);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern uint sr_update_audio(nint writer, uint sources, [MarshalAs(UnmanagedType.Bool)] bool paused,
        out uint microphonePeak, out uint systemPeak);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern void sr_close_video(nint writer);
    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int sr_open_reader(string path, out nint reader);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_read_frame(nint reader, uint width, uint height, [Out] byte[] pixels);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern void sr_close_reader(nint reader);    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_open_webp(int width, int height, [MarshalAs(UnmanagedType.Bool)] bool loop, PictureQuality quality, out nint writer);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern int sr_write_webp(nint writer, byte[] pixels, int duration);

    [DllImport(Library, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int sr_finish_webp(nint writer, string path);

    [DllImport(Library, ExactSpelling = true)]
    internal static extern void sr_close_webp(nint writer);
}
