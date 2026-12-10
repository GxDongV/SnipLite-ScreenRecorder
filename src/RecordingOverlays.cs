using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

internal static class RecordingWindowAffinity
{
    public static void Exclude(Form form)
    {
        if (!TryExclude(form.Handle))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void SetExcluded(Form form, bool exclude)
    {
        if (exclude) Exclude(form);
        else if (!SetWindowDisplayAffinity(form.Handle, 0))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static bool TryExclude(nint window)
    {
        const uint excludeFromCapture = 0x11;
        return SetWindowDisplayAffinity(window, excludeFromCapture);
    }

    public static void RemoveShadow(nint window)
    {
        const int nonClientRenderingPolicy = 2;
        var disabled = 1;
        DwmSetWindowAttribute(window, nonClientRenderingPolicy, in disabled, sizeof(int));
    }

    public static void PlaceBehind(nint window, nint toolbar)
    {
        const uint noMoveSizeOrActivate = 0x0013; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
        SetWindowPos(window, toolbar, 0, 0, 0, 0, noMoveSizeOrActivate);
    }

    public static void Raise(nint window) => PlaceBehind(window, new nint(-1)); // HWND_TOPMOST

    public static void KeepAboveForeground(nint window)
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0 || foreground == window) return;
        const uint previousWindow = 3;
        for (var above = GetWindow(window, previousWindow); above != 0; above = GetWindow(above, previousWindow))
        {
            if (above != foreground) continue;
            Raise(window);
            break;
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in int value, int size);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
}

internal abstract class RecordingOverlayWindow : Form
{
    private readonly bool _clickThrough;

    protected RecordingOverlayWindow(Rectangle bounds, bool clickThrough = false)
    {
        _clickThrough = clickThrough;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Bounds = bounds;
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RecordingWindowAffinity.RemoveShadow(Handle);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            // Set the native topmost style without making WinForms focus this overlay on Show().
        parameters.ExStyle |= 0x08000088; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST
            if (_clickThrough) parameters.ExStyle |= 0x20; // WS_EX_TRANSPARENT
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        const int hitTest = 0x0084;
        if (_clickThrough && message.Msg == hitTest)
        {
            message.Result = -1; // HTTRANSPARENT
            return;
        }
        base.WndProc(ref message);
    }
}

internal sealed class SelectionOutline : RecordingOverlayWindow
{
    internal const int Rim = 3;

    public SelectionOutline(IPluginHost host, Rectangle selection)
        : base(Rectangle.Inflate(selection, Rim, Rim), clickThrough: true)
    {
        var ring = new Region(ClientRectangle);
        ring.Exclude(new Rectangle(Rim, Rim, selection.Width, selection.Height));
        Region = ring;
        host.StyleWindow(this);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(0, 145, 234));
    }
}

internal sealed class RecorderStatusWindow : RecordingOverlayWindow
{
    private readonly Rectangle _selection;
    private readonly RecorderToolbarButton _handle;
    private readonly RecorderToolbarButton _collapse;
    private StatusPosition _position;
    private Point? _customLocation;
    private bool _collapsed;
    private string _format = "MP4";
    private string _elapsed = "00:00:00";

    internal void SetElapsed(string elapsed)
    {
        if (_elapsed == elapsed) return;
        _elapsed = elapsed;
        UpdateAccessibleStatus();
        if (!_collapsed) Invalidate();
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal string Format
    {
        get => _format;
        set
        {
            if (_format == value) return;
            _format = value;
            UpdateAccessibleStatus();
            Invalidate();
        }
    }

    private readonly IPluginHost _host;
    private AudioIndicator _microphone;
    private AudioIndicator _systemSound;

    internal void SetAudio(AudioIndicator microphone, AudioIndicator system)
    {
        if (_microphone == microphone && _systemSound == system) return;
        var changedState = _microphone.State != microphone.State || _systemSound.State != system.State;
        _microphone = microphone;
        _systemSound = system;
        if (changedState) UpdateAccessibleStatus();
        if (!_collapsed) Invalidate();
    }

    private void UpdateAccessibleStatus()
    {
        var language = _host.Language;
        var microphone = new PluginText("Microphone", "麦克风", "麥克風").Get(language);
        var sound = new PluginText("System sound", "系统声音", "系統聲音").Get(language);
        AccessibleDescription = $"{Format} · {_elapsed} · {microphone} {Describe(_microphone.State)} · {sound} {Describe(_systemSound.State)}";

        string Describe(AudioState state) => (state switch
        {
            AudioState.Checking => new PluginText("checking", "正在检测", "正在偵測"),
            AudioState.Preview => new PluginText("preview available", "试听可用", "試聽可用"),
            AudioState.Ready => new PluginText("on", "开", "開"),
            AudioState.Live => new PluginText("recording", "收音中", "收音中"),
            AudioState.Paused => new PluginText("paused", "已暂停", "已暫停"),
            AudioState.SilentExport => new PluginText("silent export", "动图无声", "動圖無聲"),
            AudioState.Unavailable => new PluginText("unavailable", "不可用", "無法使用"),
            _ => new PluginText("off", "关", "關")
        }).Get(language);
    }

    public RecorderStatusWindow(IPluginHost host, Rectangle selection, StatusPosition position) : base(Rectangle.Empty)
    {
        _selection = selection;
        _position = position;
        _host = host;
        AccessibleName = new PluginText("Recording status", "录制状态", "錄製狀態").Get(host.Language);
        var icons = host as IPluginIconUi;
        _handle = new RecorderToolbarButton(icons) { Glyph = "grip", Cursor = Cursors.SizeAll, TabStop = false };
        _collapse = new RecorderToolbarButton(icons) { Glyph = "collapse", Cursor = Cursors.Hand, TabStop = false };
        _handle.AccessibleName = new PluginText("Drag status bar", "拖动状态栏", "拖曳狀態列").Get(host.Language);
        _collapse.AccessibleName = new PluginText("Collapse status bar", "收起状态栏", "收合狀態列").Get(host.Language);
        Controls.AddRange([_handle, _collapse]);
        _collapse.Click += (_, _) => SetCollapsed(true);
        RecorderOverlayDrag.Attach(_handle, this, point =>
        {
            Location = ClampLocation(point, Size);
            _customLocation = Location;
        }, () =>
        {
            if (_collapsed) SetCollapsed(false);
        });
        UpdateAccessibleStatus();
        DoubleBuffered = true;
        host.StyleWindow(this);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Arrange();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(Arrange);
    }

    private int Px(int value) => (int)Math.Round(value * DeviceDpi / 96f);

    internal void SetPosition(StatusPosition position)
    {
        if (_position == position) return;
        _position = position;
        _customLocation = null;
        if (Visible) Arrange();
    }

    private void SetCollapsed(bool collapsed)
    {
        _collapsed = collapsed;
        _customLocation = Location;
        _handle.AccessibleName = (collapsed
            ? new PluginText("Expand or drag status bar", "展开或拖动状态栏", "展開或拖曳狀態列")
            : new PluginText("Drag status bar", "拖动状态栏", "拖曳狀態列")).Get(_host.Language);
        Arrange();
        Invalidate();
    }

    private Point ClampLocation(Point point, Size size)
    {
        var work = Screen.FromRectangle(_selection).WorkingArea;
        return new Point(
            Math.Clamp(point.X, work.Left, Math.Max(work.Left, work.Right - size.Width)),
            Math.Clamp(point.Y, work.Top, Math.Max(work.Top, work.Bottom - size.Height)));
    }

    private void Arrange()
    {
        var width = Px(_collapsed ? 28 : 212);
        var height = Px(29);
        var margin = Px(8);
        var x = _position switch
        {
            StatusPosition.Left or StatusPosition.TopLeft or StatusPosition.BottomLeft => _selection.Left + margin,
            StatusPosition.Right or StatusPosition.TopRight or StatusPosition.BottomRight => _selection.Right - width - margin,
            _ => _selection.Left + (_selection.Width - width) / 2
        };
        var y = _position switch
        {
            StatusPosition.Top or StatusPosition.TopLeft or StatusPosition.TopRight => _selection.Top + margin,
            StatusPosition.Bottom or StatusPosition.BottomLeft or StatusPosition.BottomRight => _selection.Bottom - height - margin,
            _ => _selection.Top + (_selection.Height - height) / 2
        };
        var size = new Size(width, height);
        Bounds = new Rectangle(ClampLocation(_customLocation ?? new Point(x, y), size), size);
        _handle.SetBounds(Px(2), Px(2), Px(24), Height - Px(4));
        _collapse.SetBounds(Width - Px(26), Px(2), Px(24), Height - Px(4));
        _collapse.Visible = !_collapsed;
        using var shape = SnipLite.FluentDrawing.Rounded(ClientRectangle, Px(6));
        var old = Region;
        Region = new Region(shape);
        old?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var palette = RecorderPalette.From(this);
        using var border = new Pen(palette.Border);
        using var outline = SnipLite.FluentDrawing.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), Px(6));
        graphics.DrawPath(border, outline);

        if (_collapsed) return;

        var size = Px(16);
        RectangleF Icon(int x) => new(Px(x), (Height - size) / 2f, size, size);
        var formatBounds = new Rectangle(Px(29), 0, Px(39), Height);
        TextRenderer.DrawText(graphics, Format, Font, formatBounds, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        DrawAudio("microphone", Icon(73), _microphone);
        DrawAudio("sound", Icon(99), _systemSound);
        TextRenderer.DrawText(graphics, _elapsed, Font, new Rectangle(Px(122), 0, Px(62), Height), ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);

        void DrawAudio(string glyph, RectangleF bounds, AudioIndicator indicator)
        {
            if (indicator.State is AudioState.Ready or AudioState.Live or AudioState.Preview or AudioState.Checking)
            {
                using var fill = new SolidBrush(palette.Selected);
                using var badge = SnipLite.FluentDrawing.Rounded(RectangleF.Inflate(bounds, Px(3), Px(3)), Px(4));
                graphics.FillPath(fill, badge);
                indicator.Draw(graphics, glyph, bounds, palette.Accent);
                return;
            }

            indicator.Draw(graphics, glyph, bounds, palette.Disabled);
            if (indicator.State == AudioState.Unavailable) return;
            var from = bounds.Location;
            var to = new PointF(bounds.Right, bounds.Bottom);
            using var cutout = new Pen(BackColor, Px(4)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var slash = new Pen(ForeColor, Math.Max(1f, Px(1))) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            graphics.DrawLine(cutout, from, to);
            graphics.DrawLine(slash, from, to);
        }
    }
}
