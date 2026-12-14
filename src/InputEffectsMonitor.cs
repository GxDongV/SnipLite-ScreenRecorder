using System.ComponentModel;
using System.Runtime.InteropServices;
using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

internal sealed class InputEffectsMonitor : IDisposable
{
    private readonly Form _owner;
    private readonly IPluginHost _host;
    private bool _previewErrorReported;
    private readonly Rectangle _selection;
    private readonly InputEffects _effects;
    private readonly EffectWindow _window;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = InputEffects.SampleInterval };
    private readonly HookProcedure _keyboardCallback;
    private readonly HookProcedure _mouseCallback;
    private readonly HashSet<Keys> _held = [];
    private static readonly Keys[] ModifierKeys =
    [
        Keys.LControlKey, Keys.RControlKey, Keys.LShiftKey, Keys.RShiftKey,
        Keys.LMenu, Keys.RMenu, Keys.LWin, Keys.RWin
    ];
    private nint _keyboardHook;
    private nint _mouseHook;
    private RecordingFeatures _enabled;
    private bool _preview;

    public InputEffectsMonitor(Form owner, Rectangle selection, InputEffects effects, IPluginHost host)
    {
        _owner = owner;
        _host = host;
        _selection = selection;
        _effects = effects;
        _window = new EffectWindow(selection, effects);
        _keyboardCallback = KeyboardEvent;
        _mouseCallback = MouseEvent;
        _timer.Tick += (_, _) => RefreshPreview();
    }

    internal void SetEnabled(RecordingFeatures requested, bool preview = false)
    {
        var enabled = requested & RecordingFeatures.Visual;
        if (_enabled == enabled && _preview == preview) return;

        SetHook(ref _keyboardHook, enabled.HasFlag(RecordingFeatures.Keyboard), 13, _keyboardCallback);
        try { SetHook(ref _mouseHook, enabled.HasFlag(RecordingFeatures.Clicks), 14, _mouseCallback); }
        catch
        {
            SetHook(ref _keyboardHook, _enabled.HasFlag(RecordingFeatures.Keyboard), 13, _keyboardCallback);
            throw;
        }

        if (!enabled.HasFlag(RecordingFeatures.Keyboard))
            _held.Clear();
        else if (!_enabled.HasFlag(RecordingFeatures.Keyboard))
        {
            foreach (var key in ModifierKeys)
            {
                if ((GetAsyncKeyState((int)key) & 0x8000) != 0) _held.Add(key);
            }
        }
        _effects.Clear(_enabled & ~enabled);
        _enabled = enabled;
        _preview = preview;
        if (enabled == RecordingFeatures.None)
        {
            _timer.Stop();
            _window.Hide();
        }
        else if (enabled.HasFlag(RecordingFeatures.Trail))
            _timer.Start();
    }

    private void RefreshPreview()
    {
        var now = _effects.Clock();
        if (_enabled.HasFlag(RecordingFeatures.Trail))
        {
            var cursor = Cursor.Position;
            var point = IsEffectPoint(cursor) ? ToLocal(cursor) : new Point(-1, -1);
            _effects.RecordPoint(point, now);
        }

        var area = _effects.Bounds(now);
        if (area.IsEmpty)
        {
            _window.Hide();
            if (!_enabled.HasFlag(RecordingFeatures.Trail)) _timer.Stop();
            return;
        }
        try
        {
            _window.Present(area, now, _owner);
            _previewErrorReported = false;
        }
        catch (ExternalException error)
        {
            _window.Hide();
            if (!_previewErrorReported)
                _host.Log("Could not render the recording effects preview.", error);
            _previewErrorReported = true;
        }
    }

    private bool IsEffectPoint(Point point) => _selection.Contains(point) && !_owner.Bounds.Contains(point);

    private Point ToLocal(Point point) => point - new Size(_selection.Location);

    private nint KeyboardEvent(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var key = (Keys)Marshal.ReadInt32(data);
            var modifier = IsModifier(key);
            if (message is 0x101 or 0x105)
            {
                _held.Remove(key);
                if (modifier) _effects.ReleaseModifier(key);
            }
            else if ((message is 0x100 or 0x104) && _held.Add(key) && (!_preview || IsEffectPoint(Cursor.Position)))
            {
                var time = _effects.Clock();
                if (modifier) _effects.RecordModifier(key, KeyLabel(key), time);
                else _effects.RecordKey(ModifierPrefix() + KeyLabel(key), time);
                _timer.Start();
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    private static bool IsModifier(Keys key) => key is
        Keys.LControlKey or Keys.RControlKey or Keys.ControlKey or Keys.LShiftKey or Keys.RShiftKey
        or Keys.ShiftKey or Keys.LMenu or Keys.RMenu or Keys.Menu or Keys.LWin or Keys.RWin;

    private string ModifierPrefix()
    {
        // The hook receives the input events before Windows updates the asynchronous key state.
        var control = _held.Contains(Keys.LControlKey) || _held.Contains(Keys.RControlKey) || _held.Contains(Keys.ControlKey);
        var shift = _held.Contains(Keys.LShiftKey) || _held.Contains(Keys.RShiftKey) || _held.Contains(Keys.ShiftKey);
        var alt = _held.Contains(Keys.LMenu) || _held.Contains(Keys.RMenu) || _held.Contains(Keys.Menu);
        var win = _held.Contains(Keys.LWin) || _held.Contains(Keys.RWin);
        return (control ? "Ctrl+" : "") + (shift ? "Shift+" : "") + (alt ? "Alt+" : "") + (win ? "Win+" : "");
    }

    private static string KeyLabel(Keys key) => key switch
    {
        >= Keys.D0 and <= Keys.D9 => ((char)key).ToString(),
        Keys.LControlKey or Keys.RControlKey or Keys.ControlKey => "Ctrl",
        Keys.LShiftKey or Keys.RShiftKey or Keys.ShiftKey => "Shift",
        Keys.LMenu or Keys.RMenu or Keys.Menu => "Alt",
        Keys.LWin or Keys.RWin => "Win",
        Keys.Capital => "Caps Lock",
        Keys.Return => "Enter",
        Keys.Escape => "Esc",
        Keys.Back => "Backspace",
        Keys.Up => "↑",
        Keys.Down => "↓",
        Keys.Left => "←",
        Keys.Right => "→",
        Keys.OemMinus => "-",
        Keys.Oemplus => "=",
        Keys.Oemcomma => ",",
        Keys.OemPeriod => ".",
        _ => key.ToString()
    };

    private nint MouseEvent(int code, nint message, nint data)
    {
        if (code >= 0 && message is 0x201 or 0x204 or 0x207 or 0x20b)
        {
            var point = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4));
            if (IsEffectPoint(point))
            {
                _effects.RecordClick(ToLocal(point), _effects.Clock());
                _timer.Start();
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    private static void SetHook(ref nint handle, bool enabled, int type, HookProcedure callback)
    {
        if (enabled && handle == 0)
        {
            handle = SetWindowsHookExW(type, callback, GetModuleHandleW(null), 0);
            if (handle == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        else if (!enabled && handle != 0)
        {
            UnhookWindowsHookEx(handle);
            handle = 0;
        }
    }

    public void Dispose()
    {
        SetEnabled(RecordingFeatures.None);
        _timer.Dispose();
        _window.Dispose();
    }

    private delegate nint HookProcedure(int code, nint message, nint data);

    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookExW(int id, HookProcedure callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? module);

    private sealed class EffectWindow : RecordingOverlayWindow
    {
        private readonly Rectangle _selection;
        private readonly InputEffects _effects;
        private EffectSurface? _surface;

        public EffectWindow(Rectangle selection, InputEffects effects) : base(Rectangle.Empty, clickThrough: true)
        {
            _selection = selection;
            _effects = effects;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x00080000; // WS_EX_LAYERED
                return parameters;
            }
        }

        public void Present(Rectangle area, long now, Form owner)
        {
            var capacity = _surface?.Capacity ?? Size.Empty;
            if (capacity.Width < area.Width || capacity.Height < area.Height)
            {
                var width = Math.Min(_selection.Width, Math.Max(area.Width, capacity.Width * 2));
                var height = Math.Min(_selection.Height, Math.Max(area.Height, capacity.Height * 2));
                var replacement = new EffectSurface(new Size(width, height));
                _surface?.Dispose();
                _surface = replacement;
            }

            if (!Visible) RecordingWindowAffinity.Exclude(this);
            _surface!.Present(Handle, _selection.Location, area, _effects, now);
            if (!Visible)
            {
                Show(owner);
                RecordingWindowAffinity.Raise(Handle);
            }
            else
                RecordingWindowAffinity.KeepAboveForeground(Handle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _surface?.Dispose();
            base.Dispose(disposing);
        }
    }
}
