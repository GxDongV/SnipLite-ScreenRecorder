using System.ComponentModel;
using System.Runtime.InteropServices;
using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

internal sealed class RecorderForm : Form
{
    private readonly IPluginHost _host;
    private readonly Rectangle _region;
    private readonly RecorderSettings _settings;
    private readonly CancellationToken _hostToken;
    private readonly RecorderToolbarButton _toolbarHandle;
    private readonly RecorderToolbarButton _collapseToolbar;
    private Point? _toolbarLocation;
    private ToolbarPosition _toolbarPosition;
    private bool _toolbarCollapsed;
    private readonly RecorderToolbarButton _start;
    private readonly RecorderToolbarButton _pause;
    private readonly RecorderToolbarButton _stop;
    private readonly RecorderToolbarButton _copy;
    private readonly RecorderToolbarButton _folder;
    private readonly RecorderToolbarButton _close;
    private readonly RecorderToolbarButton _openSettings;
    private bool _autoCollapsed;
    private readonly Dictionary<RecordingFeatures, RecorderToolbarButton> _featureButtons = [];
    private readonly InputEffects _effects;
    private readonly InputEffectsMonitor _input;
    private RecordingFeatures _features;
    private readonly AudioPreview _micPreview = new(RecordingFeatures.Microphone);
    private readonly AudioPreview _systemPreview = new(RecordingFeatures.SystemAudio);
    private long _micTestUntil;
    private long _systemTestUntil;
    private static readonly string[] Formats = ["MP4", "GIF", "APNG", "WebP"];
    private readonly Button _format;
    private string _selectedFormat = Formats[0];
    private readonly ElapsedLabel _time = new();
    private readonly ToolTip _tips = new() { Active = false };
    private readonly ToolTip _feedback = new();
    private RecorderHintWindow? _controlTip;
    private readonly ToolTip _focusTip = new();
    private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 350 };
    private Control? _hoveredControl;
    private ContextMenuStrip? _audioMenu;
    private AudioState? _micTipState;
    private AudioState? _systemTipState;
    private int _actionsDivider;
    private int _optionsDivider;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 100 };
    private RecorderStatusWindow? _status;
    private SelectionOutline? _outline;
    private bool _overlayFailed;
    private bool _inputPreviewSuspended;
    private RecordingSession? _session;
    private string _saveFolder;
    private bool _paused;
    private bool _ready;
    private bool _stopping;
    private bool _closeRequested;
    private bool _disposing;

    public RecorderForm(IPluginHost host, Rectangle region, RecorderSettings settings, CancellationToken hostToken)
    {
        _host = host;
        _region = region;
        _settings = settings;
        _hostToken = hostToken;
        _saveFolder = settings.Current.Folder;
        _toolbarPosition = settings.Current.ToolbarPosition;
        settings.Changed += ApplySettings;
        _effects = new InputEffects(region.Size);
        _effects.Configure(settings.Current);
        _input = new InputEffectsMonitor(this, region, _effects, host);

        Text = Local("Screen recording", "屏幕录制", "螢幕錄製");
        ShowInTaskbar = false;
        TopMost = true;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        KeyPreview = true;

        _toolbarHandle = MakeButton("grip", Local("Drag recording toolbar", "拖动录制工具栏", "拖曳錄製工具列"));
        _toolbarHandle.Cursor = Cursors.SizeAll;
        _collapseToolbar = MakeButton("collapse", Local("Collapse recording toolbar", "收起录制工具栏", "收合錄製工具列"));
        _collapseToolbar.Click += (_, _) => SetToolbarCollapsed(true);
        RecorderOverlayDrag.Attach(_toolbarHandle, this, point =>
        {
            Location = ClampToolbar(point);
            _toolbarLocation = Location;
        }, () =>
        {
            if (_toolbarCollapsed) SetToolbarCollapsed(false);
        });

        _start = MakeButton("record", Local("Start", "开始", "開始"));
        _pause = MakeButton("pause", Local("Pause", "暂停", "暫停"));
        _stop = MakeButton("finish", Local("Finish", "结束", "結束"));
        _copy = MakeButton("copy", Local("Copy and save frame", "复制并保存当前帧", "複製並儲存目前畫面"));
        _folder = MakeButton("folder", Local("Open recordings folder", "打开录制目录", "開啟錄製資料夾"));
        _openSettings = MakeButton("settings", Local("Recording settings", "录制设置", "錄製設定"));
        _openSettings.Click += (_, _) =>
        {
            ClearHoverTip();
            _inputPreviewSuspended = true;
            UpdateInputEffects();
            try { _settings.Show(this, readOnly: _session is not null); }
            finally
            {
                _inputPreviewSuspended = false;
                RestoreInputPreview();
            }
        };
        _close = MakeButton("close", Local("Close", "关闭", "關閉"));
        _close.Click += (_, _) => Close();

        AddFeature(RecordingFeatures.Microphone, "microphone", Local("Mic", "麦克风", "麥克風"));
        AddFeature(RecordingFeatures.SystemAudio, "sound", Local("System audio", "系统声音", "系統聲音"));
        AddFeature(RecordingFeatures.Keyboard, "keyboard", Local("Keystrokes", "按键提示", "按鍵提示"));
        AddFeature(RecordingFeatures.Trail, "cursor", Local("Mouse trail", "鼠标拖尾", "滑鼠拖尾"));
        AddFeature(RecordingFeatures.Clicks, "mouse-left", Local("Click effects", "点击提示", "點擊提示"));

        _format = host.CreateChoiceButton(Formats, 0, index =>
        {
            _selectedFormat = Formats[index];
            UpdateFormat();
        });
        _format.AccessibleName = Local("Output format", "录制格式", "錄製格式");
        var formatMenu = _format.ContextMenuStrip!;
        formatMenu.Opening += (_, e) =>
        {
            if (!e.Cancel && !RecordingWindowAffinity.TryExclude(formatMenu.Handle))
                _host.Log("Could not exclude the recording format menu.");
        };
        _tips.SetToolTip(_format, _format.AccessibleName);
        EnableFocusTip(_format);
        Controls.Add(_format);

        _time.FontChanged += (_, _) =>
        {
            if (!IsHandleCreated || !Visible || _disposing) return;
            PlaceControls();
            PlacePanel();
        };
        _time.AccessibleName = Local("Elapsed time", "录制时长", "錄製時間");
        Controls.Add(_time);

        _start.Click += async (_, _) => await StartAsync();
        _pause.Click += (_, _) => TogglePause();
        _stop.Click += (_, _) => StopRecording();
        _copy.Click += async (_, _) => await CopyFrameAsync();
        _folder.Click += (_, _) => OpenRecordingsFolder();
        _timer.Tick += (_, _) => UpdateClock();
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_hoveredControl is { Visible: true } control && control.ClientRectangle.Contains(control.PointToClient(Cursor.Position)))
                ShowControlTip(control);
        };
        EnableFocusTip(_time);
        UpdateFolderTip();
        SetMessage(Local("Ready to record MP4", "可开始录制 MP4", "可開始錄製 MP4"));
        RefreshButtons();

        UpdateClock();
        host.StyleWindow(this);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RecordingWindowAffinity.RemoveShadow(Handle);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        PlaceControls();
        PlacePanel();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (IsDisposed || _hostToken.IsCancellationRequested) return;
        try
        {
            RecordingWindowAffinity.Exclude(this);
            _outline = new SelectionOutline(_host, _region);
            RecordingWindowAffinity.Exclude(_outline);
            _status = new RecorderStatusWindow(_host, _region, _settings.Current.StatusPosition);
            RecordingWindowAffinity.Exclude(_status);
            _host.KeepVisibleDuringScreenshot(_outline);
            _host.KeepVisibleDuringScreenshot(_status);
            _host.KeepVisibleDuringScreenshot(this);
            _outline.Show();
            if (_settings.Current.ShowStatus) _status.Show();
            PlacePanel();
            UpdateFormat();
            UpdateAudioStatus();
        }
        catch (Exception error)
        {
            _overlayFailed = true;
            _host.Log("Could not show the recording overlays.", error);
            SetMessage(Local("Recording overlay unavailable", "无法显示录制选区", "無法顯示錄製選區"), error.Message, notify: true);
            RefreshButtons();
        }
    }

    protected override void WndProc(ref Message message)
    {
        const int notify = 0x004E;
        const int tooltipShowing = -521; // TTN_SHOW
        if (message.Msg == notify && message.LParam != 0 &&
            Marshal.ReadInt32(message.LParam, IntPtr.Size * 2) == tooltipShowing)
        {
            RecordingWindowAffinity.TryExclude(Marshal.ReadIntPtr(message.LParam));
        }
        base.WndProc(ref message);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(() =>
        {
            PlaceControls();
            PlacePanel();
        });
    }

    private int Px(int value) => (int)Math.Round(value * DeviceDpi / 96f);

    private void PlaceControls() => ArrangeControls(Screen.FromRectangle(_region).WorkingArea.Width);

    private void ArrangeControls(int workWidth)
    {
        const int gap = 2;
        const int regularButtonSize = 34;
        var timeWidth = _time.MeasureWidth(Px(8));
        var clockWidth = (int)Math.Ceiling(timeWidth * 96d / DeviceDpi);
        const int padding = 5;
        const int groupGap = 9;
        const int formatWidth = 84;
        var actions = new[] { _start, _pause, _stop, _copy, _folder };
        var commands = new[] { _openSettings, _collapseToolbar, _close };
        var buttonSize = regularButtonSize;
        if (!_toolbarCollapsed)
        {
            var available = (int)Math.Floor(workWidth * 96d / DeviceDpi);
            var buttonCount = 1 + actions.Length + _featureButtons.Count + commands.Length;
            var fixedWidth = 2 * padding + 2 * (groupGap - gap) + formatWidth + clockWidth + 4 - gap;
            buttonSize = Math.Clamp((available - fixedWidth) / buttonCount - gap, 24, regularButtonSize);
        }
        var x = padding;
        var tab = 0;
        PlaceButton(_toolbarHandle);
        if (_toolbarCollapsed)
        {
            ClientSize = new Size(Px(buttonSize + padding * 2), Px(buttonSize + padding * 2));
            UpdateShape();
            return;
        }

        foreach (var button in actions)
            PlaceButton(button);
        _actionsDivider = x + (groupGap - gap) / 2;
        x += groupGap - gap;
        foreach (var button in _featureButtons.Values)
            PlaceButton(button);
        _optionsDivider = x + (groupGap - gap) / 2;
        x += groupGap - gap;

        _format.SetBounds(Px(x + 3), Px(8), Px(77), Px(28));
        _format.TabIndex = tab++;
        x += formatWidth;
        _time.SetBounds(Px(x), Px(padding), timeWidth, Px(regularButtonSize));
        x += clockWidth + 4;
        foreach (var button in commands)
            PlaceButton(button);
        ClientSize = new Size(Px(x - gap + padding), Px(regularButtonSize + padding * 2));

        void PlaceButton(RecorderToolbarButton button)
        {
            button.SetBounds(Px(x), Px(padding), Px(buttonSize), Px(regularButtonSize));
            button.TabIndex = tab++;
            x += buttonSize + gap;
        }

        UpdateShape();
    }

    private sealed class ElapsedLabel : Label
    {
        private const TextFormatFlags TextFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        internal int MeasureWidth(int padding)
        {
            using var graphics = CreateGraphics();
            // Some interface fonts use proportional figures.
            var digitWidth = "0123456789".Max(digit =>
                TextRenderer.MeasureText(graphics, digit.ToString(), Font, Size.Empty, TextFlags).Width);
            var colonWidth = TextRenderer.MeasureText(graphics, ":", Font, Size.Empty, TextFlags).Width;
            return digitWidth * 6 + colonWidth * 2 + padding;
        }

        protected override void OnPaint(PaintEventArgs e) =>
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFlags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private void UpdateShape()
    {
        using var shape = SnipLite.FluentDrawing.Rounded(ClientRectangle, Px(8));
        var old = Region;
        Region = new Region(shape);
        old?.Dispose();
        Invalidate();
    }

    private void SetToolbarCollapsed(bool collapsed)
    {
        if (_toolbarCollapsed == collapsed) return;
        _toolbarCollapsed = collapsed;
        _toolbarLocation = Location;
        _audioMenu?.Close();
        _format.ContextMenuStrip?.Close();
        ClearHoverTip();
        foreach (Control control in Controls)
            if (control != _toolbarHandle) control.Visible = !collapsed;
        var label = collapsed
            ? Local("Expand or drag recording toolbar", "展开或拖动录制工具栏", "展開或拖曳錄製工具列")
            : Local("Drag recording toolbar", "拖动录制工具栏", "拖曳錄製工具列");
        _toolbarHandle.AccessibleName = label;
        _tips.SetToolTip(_toolbarHandle, label);
        PlaceControls();
        PlacePanel();
        if (_session is null) RestoreInputPreview();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var pen = new Pen(RecorderPalette.From(this).Border);
        using var outline = SnipLite.FluentDrawing.Rounded(new RectangleF(.5f, .5f, Width - 1, Height - 1), Px(8));
        graphics.DrawPath(pen, outline);
        if (_toolbarCollapsed) return;
        foreach (var divider in new[] { _actionsDivider, _optionsDivider })
            graphics.DrawLine(pen, Px(divider) + .5f, Px(11), Px(divider) + .5f, Px(33));
    }


    private void PlacePanel()
    {
        var workArea = Screen.FromRectangle(_region).WorkingArea;
        var gap = Px(8);
        var x = _region.Left + (_region.Width - Width) / 2;
        var y = _region.Top + (_region.Height - Height) / 2;

        switch (_toolbarPosition)
        {
            case ToolbarPosition.Top:
                y = _region.Top - Height - gap >= workArea.Top ? _region.Top - Height - gap : _region.Top + gap;
                break;
            case ToolbarPosition.Bottom:
                y = _region.Bottom + Height + gap <= workArea.Bottom ? _region.Bottom + gap : _region.Bottom - Height - gap;
                break;
            case ToolbarPosition.Left:
                x = _region.Left - Width - gap >= workArea.Left ? _region.Left - Width - gap : _region.Left + gap;
                break;
            case ToolbarPosition.Right:
                x = _region.Right + Width + gap <= workArea.Right ? _region.Right + gap : _region.Right - Width - gap;
                break;
        }

        Location = ClampToolbar(_toolbarLocation ?? new Point(x, y));

        // The outline and status are independent top-level windows. Keep them behind the controls
        // even if the selected anchor places them in the same screen area.
        if (_outline is { Visible: true }) RecordingWindowAffinity.PlaceBehind(_outline.Handle, Handle);
        if (_status is { Visible: true }) RecordingWindowAffinity.PlaceBehind(_status.Handle, Handle);
    }

    private Point ClampToolbar(Point point)
    {
        var workArea = Screen.FromRectangle(_region).WorkingArea;
        return new Point(
            Math.Clamp(point.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width)),
            Math.Clamp(point.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height)));
    }

    private void UpdateFormat()
    {
        if (_status is not null) _status.Format = _selectedFormat;
        UpdateAudioStatus();
        if (_session is null)
            SetMessage(Local("Ready to record ", "可开始录制 ", "可開始錄製 ") + _selectedFormat);
        else if (!_stopping && _ready && !_paused)
            SetMessage(Local("Recording ", "正在录制 ", "正在錄製 ") + _selectedFormat);
    }

    private async Task StartAsync()
    {
        if (_session is not null || _hostToken.IsCancellationRequested) return;
        if (_region.Width is < 32 or > 4096 || _region.Height is < 32 or > 4096 ||
            !Screen.AllScreens.Any(screen => screen.Bounds.Contains(_region)))
        {
            SetMessage(Local("Select a region between 32 and 4096 pixels on a single display.",
                "请选择单个显示器内宽高均为 32 至 4096 像素的区域。",
                "請選擇單一顯示器內寬高均為 32 至 4096 像素的區域。"), notify: true);
            return;
        }

        UpdateClock();
        var format = _selectedFormat;
        try
        {
            SetMessage(Local("Starting…", "正在启动…", "正在啟動…"));
            _micTestUntil = _systemTestUntil = 0;
            var previewStopped = Task.WhenAll(_micPreview.Stop(), _systemPreview.Stop());
            var options = _settings.Current;
            ClearHoverTip();
            if (options.CaptureToolbar)
                RecordingWindowAffinity.SetExcluded(this, false);
            if (options.AutoHideToolbar && !_toolbarCollapsed)
            {
                _autoCollapsed = true;
                SetToolbarCollapsed(true);
            }

            // The encoder starts in the session constructor. Discard pre-recording effects first.
            _input.SetEnabled(RecordingFeatures.None);
            using var session = new RecordingSession(_region, _saveFolder, _hostToken, format, _effects, _features,
                options, previewStopped);
            _session = session;
            RefreshButtons();
            _timer.Start();

            if (await Task.WhenAny(session.FirstFrame, session.Completion) == session.FirstFrame && !_stopping)
            {
                _ready = true;
                ApplyFeatures();
                SetMessage(Local("Recording ", "正在录制 ", "正在錄製 ") + _selectedFormat);
                RefreshButtons();
            }

            var path = await session.Completion;
            UpdateClock();
            if (path is null)
                SetMessage(Local("No frame recorded", "本次未录到画面", "本次未錄到畫面"), notify: true);
            else
                SetMessage(Local("Saved ", "已保存 ", "已儲存 ") + Path.GetFileName(path), path, notify: true);
        }
        catch (OperationCanceledException) when (_hostToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _host.Log("Screen recording failed.", exception);
            var description = Local("Recording failed", "录制失败", "錄製失敗");
            SetMessage(description, exception.Message, notify: true);
        }
        finally
        {
            _input.SetEnabled(RecordingFeatures.None);
            _timer.Stop();
            _session = null;
            _ready = _paused = _stopping = false;
            if (!RecordingWindowAffinity.TryExclude(Handle))
                _host.Log("Could not restore toolbar capture exclusion.");
            if (_autoCollapsed)
            {
                _autoCollapsed = false;
                SetToolbarCollapsed(false);
            }
            UpdateClock();
            RefreshButtons();
            if (_closeRequested) Close();
            else RestoreInputPreview();
        }
    }

    private void TogglePause()
    {
        if (!_ready || _stopping || _session is null) return;
        _paused = !_paused;
        _session.SetPaused(_paused);
        ApplyFeatures();
        SetMessage(_paused ? Local("Paused", "录制已暂停", "錄製已暫停") :
            Local("Recording ", "正在录制 ", "正在錄製 ") + _selectedFormat);
        RefreshButtons();
    }

    private void StopRecording()
    {
        if (_stopping || _session is null) return;
        _stopping = true;
        ApplyFeatures();
        SetMessage(Local("Saving ", "正在保存 ", "正在儲存 ") + _selectedFormat + "…");
        RefreshButtons();
        _session.Stop();
    }

    private async Task CopyFrameAsync()
    {
        using var frame = _session?.CopyLatest();
        if (frame is null) return;

        var copied = false;
        try
        {
            var data = new DataObject();
            data.SetData(DataFormats.Bitmap, true, frame);
            Clipboard.SetDataObject(data, true, 5, 40);
            copied = true;
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException)
        {
            _host.Log("Could not copy the recording frame.", error);
        }

        try
        {
            var path = await _host.SaveCaptureFrameAsync(frame);
            if (IsDisposed) return;
            var message = copied
                ? Local("Frame copied and saved", "已复制并保存当前帧", "已複製並儲存目前畫面")
                : Local("Frame saved · clipboard unavailable", "已保存当前帧 · 无法访问剪贴板", "已儲存目前畫面 · 無法存取剪貼簿");
            SetMessage(message, path, notify: true);
        }
        catch (Exception error)
        {
            _host.Log("Could not auto-save the recording frame.", error);
            if (IsDisposed) return;
            var message = copied
                ? Local("Frame copied · save failed", "已复制当前帧 · 保存失败", "已複製目前畫面 · 儲存失敗")
                : Local("Could not copy or save the frame", "无法复制或保存当前帧", "無法複製或儲存目前畫面");
            SetMessage(message, error.Message, notify: true);
        }
    }

    private void OpenRecordingsFolder()
    {
        try
        {
            Directory.CreateDirectory(_saveFolder);
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_saveFolder)
            {
                UseShellExecute = true
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            _host.Log("Could not open the recording folder.", error);
            SetMessage(Local("Could not open the recordings folder", "无法打开录制目录", "無法開啟錄製資料夾"), error.Message, notify: true);
        }
    }

    private void UpdateClock()
    {
        UpdateAudioStatus();
        var elapsed = _session?.Duration.ToString(@"hh\:mm\:ss") ?? "00:00:00";
        if (_time.Text != elapsed) _time.Text = elapsed;
        _status?.SetElapsed(elapsed);
    }

    private void RefreshButtons()
    {
        foreach (var button in _featureButtons.Values) button.Enabled = !_stopping;
        _start.Enabled = _session is null && !_overlayFailed;
        _folder.Enabled = !_stopping;
        _format.Enabled = _session is null;
        _openSettings.Enabled = !_stopping;
        if (!_format.Enabled) _format.ContextMenuStrip?.Close();
        _stop.Enabled = _session is not null && !_stopping;
        _pause.Enabled = _copy.Enabled = _ready && !_stopping;
        _pause.Text = _pause.AccessibleName = _paused ? Local("Resume", "继续", "繼續") : Local("Pause", "暂停", "暫停");
        _pause.Glyph = _paused ? "resume" : "pause";
        _pause.Selected = _paused;
        _tips.SetToolTip(_pause, _pause.AccessibleName);
        _pause.Invalidate();


    }

    private void SetMessage(string text, string? details = null, bool notify = false)
    {
        AccessibleDescription = text;
        _tips.SetToolTip(_time, text + Environment.NewLine + $"{_region.Width} × {_region.Height}");
        if (notify && Visible && !_closeRequested && !_hostToken.IsCancellationRequested)
        {
            var message = details is null ? text : text + Environment.NewLine + details;
            _feedback.Show(message, this, Px(5), Height, 3000);
        }
    }

    private void ApplySettings(RecorderOptions options)
    {
        _effects.Configure(options);
        _saveFolder = options.Folder;
        UpdateFolderTip();
        if (_status is not null)
        {
            _status.SetPosition(options.StatusPosition);
            if (options.ShowStatus) _status.Show();
            else _status.Hide();
        }
        if (_toolbarPosition != options.ToolbarPosition)
        {
            _toolbarPosition = options.ToolbarPosition;
            _toolbarLocation = null;
        }
        _session?.SetAudio(_features, options);
        if (Visible) PlacePanel();
    }

    private void UpdateFolderTip() =>
        _tips.SetToolTip(_folder, _folder.AccessibleName + Environment.NewLine + _saveFolder);

    private void AddFeature(RecordingFeatures feature, string icon, string caption)
    {
        var button = MakeButton(icon, caption);
        button.AccessibleRole = AccessibleRole.CheckButton;
        UpdateFeatureTip(button);
        button.Click += (_, _) =>
        {
            _features ^= feature;
            if (feature == RecordingFeatures.Microphone) _micTestUntil = 0;
            if (feature == RecordingFeatures.SystemAudio) _systemTestUntil = 0;
            try
            {
                ApplyFeatures();
            }
            catch (Win32Exception error)
            {
                _features ^= feature;
                ApplyFeatures();
                _host.Log("Could not enable a recording effect.", error);
                SetMessage(Local("Input effect unavailable", "无法启用键鼠提示", "無法啟用鍵鼠提示"), error.Message, notify: true);
            }
        };
        _featureButtons.Add(feature, button);
        if ((feature & RecordingFeatures.Audio) == 0) return;
        button.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && button.ClientRectangle.Contains(e.Location))
                ShowAudioDevices(feature, button);
        };
        button.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Apps && !(e.Shift && e.KeyCode == Keys.F10)) return;
            ShowAudioDevices(feature, button);
            e.Handled = e.SuppressKeyPress = true;
        };
    }

    private void ApplyFeatures()
    {
        foreach (var (feature, button) in _featureButtons)
        {
            button.Selected = _features.HasFlag(feature);
            if ((feature & RecordingFeatures.Audio) == 0) UpdateFeatureTip(button);
            button.Invalidate();
        }
        _session?.SetAudio(_features, _settings.Current);
        UpdateInputEffects();
        UpdateAudioStatus();
    }

    private void UpdateInputEffects()
    {
        var preview = _session is null && Visible && !_toolbarCollapsed && !_inputPreviewSuspended
            && !_overlayFailed && !_closeRequested && !_hostToken.IsCancellationRequested;
        var recording = _ready && !_paused && !_stopping && !_inputPreviewSuspended;
        _input.SetEnabled(preview || recording ? _features : RecordingFeatures.None, preview);
    }

    private void RestoreInputPreview()
    {
        if (_disposing) return;
        try { UpdateInputEffects(); }
        catch (Win32Exception error)
        {
            _host.Log("Could not restore the recording effects preview.", error);
            SetMessage(Local("Input preview unavailable", "无法预览键鼠提示", "無法預覽鍵鼠提示"), error.Message, notify: true);
        }
    }

    private void UpdateFeatureTip(RecorderToolbarButton button)
    {
        var state = button.Selected ? Local("On", "已开启", "已開啟") : Local("Off", "已关闭", "已關閉");
        button.AccessibleDescription = state;
        _tips.SetToolTip(button, $"{button.AccessibleName} · {state}");
    }

    private void UpdateAudioStatus()
    {
        var now = Environment.TickCount64;
        var testMic = now < _micTestUntil;
        var testSystem = now < _systemTestUntil;
        var previewMic = _session is null && (testMic || _selectedFormat == "MP4" && _features.HasFlag(RecordingFeatures.Microphone));
        var previewSystem = _session is null && (testSystem || _selectedFormat == "MP4" && _features.HasFlag(RecordingFeatures.SystemAudio));
        _micPreview.Set(previewMic, _settings.Current.MicrophoneDevice);
        _systemPreview.Set(previewSystem, _settings.Current.SystemAudioDevice);
        _timer.Enabled = _session is not null || previewMic || previewSystem;
        var mic = Indicator(RecordingFeatures.Microphone, _micPreview, _session?.MicrophonePeak ?? 0);
        var system = Indicator(RecordingFeatures.SystemAudio, _systemPreview, _session?.SystemPeak ?? 0);
        UpdateButton(RecordingFeatures.Microphone, mic, ref _micTipState);
        UpdateButton(RecordingFeatures.SystemAudio, system, ref _systemTipState);
        _status?.SetAudio(mic, system);

        AudioIndicator Indicator(RecordingFeatures feature, AudioPreview preview, uint peak)
        {
            if (preview.Indicator is { State: not AudioState.Off } previewIndicator) return previewIndicator;
            if (!_features.HasFlag(feature)) return new(AudioState.Off);
            if (_selectedFormat != "MP4") return new(AudioState.SilentExport);
            if (_paused || _stopping) return new(AudioState.Paused);
            if (!_ready || _session is null) return new(AudioState.Ready);
            return _session.ActiveAudio.HasFlag(feature) ? new(AudioState.Live, peak) : new(AudioState.Unavailable);
        }

        void UpdateButton(RecordingFeatures feature, AudioIndicator indicator, ref AudioState? previous)
        {
            if (!_featureButtons.TryGetValue(feature, out var button)) return;
            button.SetAudio(indicator);
            if (previous == indicator.State) return;
            previous = indicator.State;
            var state = indicator.State switch
            {
                AudioState.Checking => Local("Checking device", "正在检测设备", "正在偵測裝置"),
                AudioState.Preview => Local("Device available · audio preview", "设备可用 · 实时电平", "裝置可用 · 即時電平"),
                AudioState.Live => Local("Recording audio", "收音中", "收音中"),
                AudioState.Ready => Local("On", "已开启", "已開啟"),
                AudioState.Paused => Local("Paused", "已暂停", "已暫停"),
                AudioState.Unavailable => Local("Device unavailable", "设备不可用", "裝置無法使用"),
                AudioState.SilentExport => Local("Silent export", "动图无声", "動圖無聲"),
                _ => Local("Off", "已关闭", "已關閉")
            };
            var hint = Local("Right-click to choose a device", "右键选择设备", "按右鍵選擇裝置");
            button.AccessibleDescription = state;
            _tips.SetToolTip(button, $"{button.AccessibleName} · {state}{Environment.NewLine}{hint}");
        }
    }

    private void ShowAudioDevices(RecordingFeatures feature, Button button)
    {
        _audioMenu?.Close();
        ClearHoverTip();
        var mic = feature == RecordingFeatures.Microphone;
        string? selected = mic ? _settings.Current.MicrophoneDevice : _settings.Current.SystemAudioDevice;
        IReadOnlyList<RecorderAudioDevice> devices;
        try { devices = RecorderAudioDevice.List(feature); }
        catch (ExternalException error)
        {
            _host.Log("Could not list audio devices.", error);
            SetMessage(Local("Could not list audio devices", "无法读取音频设备", "無法讀取音訊裝置"), error.Message, notify: true);
            return;
        }

        var menu = new ContextMenuStrip
        {
            Font = Font,
            BackColor = BackColor,
            ForeColor = ForeColor,
            ShowImageMargin = false,
            ShowCheckMargin = true,
            DropShadowEnabled = false,
            ShowItemToolTips = false,
            Renderer = new RecorderAudioMenuRenderer(this, _host as IPluginIconUi),
            Padding = new Padding(Px(4)),
            AccessibleName = mic ? Local("Microphone devices", "麦克风设备", "麥克風裝置")
                : Local("System audio devices", "系统声音设备", "系統聲音裝置")
        };
        _audioMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_audioMenu, menu)) _audioMenu = null;
            BeginInvoke(menu.Dispose);
        };
        menu.Opening += (_, e) =>
        {
            if (RecordingWindowAffinity.TryExclude(menu.Handle)) return;
            e.Cancel = true;
            _audioMenu = null;
            BeginInvoke(menu.Dispose);
            _host.Log("Could not exclude the audio device menu from capture.");
        };
        menu.SizeChanged += (_, _) =>
        {
            if (menu.ClientSize.Width == 0 || menu.ClientSize.Height == 0) return;
            using var shape = SnipLite.FluentDrawing.Rounded(menu.ClientRectangle, Px(7));
            var previousRegion = menu.Region;
            menu.Region = new Region(shape);
            previousRegion?.Dispose();
        };

        AddDevice(null, Local("System default", "系统默认", "系統預設"));
        foreach (var device in devices) AddDevice(device.Id, device.Name);
        if (selected is not null && !devices.Any(device => device.Id == selected))
        {
            var unavailable = AddDevice(selected, Local("Selected device unavailable", "已选设备不可用", "選取的裝置無法使用"));
            unavailable.Enabled = false;
        }

        menu.Show(button, new Point(0, button.Height + Px(2)));

        ToolStripMenuItem AddDevice(string? id, string name)
        {
            var item = new ToolStripMenuItem(name.Replace("&", "&&")) { Checked = id == selected, Tag = id };
            item.Click += (_, _) =>
            {
                var options = _settings.Current;
                try
                {
                    _settings.Save(mic ? options with { MicrophoneDevice = id } : options with { SystemAudioDevice = id });
                    if (_session is null)
                    {
                        var expires = Environment.TickCount64 + 8_000;
                        if (mic)
                        {
                            _micTestUntil = expires;
                            _micPreview.Set(true, id, retry: true);
                        }
                        else
                        {
                            _systemTestUntil = expires;
                            _systemPreview.Set(true, id, retry: true);
                        }
                        UpdateAudioStatus();
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    _host.Log("Could not save the selected audio device.", error);
                    SetMessage(Local("Could not save audio device", "无法保存音频设备", "無法儲存音訊裝置"),
                        error.Message, notify: true);
                }
            };
            menu.Items.Add(item);
            return item;
        }
    }

    private void EnableFocusTip(Control control)
    {
        control.GotFocus += (_, _) =>
        {
            if (_disposing || MouseButtons != MouseButtons.None || _audioMenu is not null) return;
            var text = _tips.GetToolTip(control);
            if (!string.IsNullOrEmpty(text))
                _focusTip.Show(text, this, control.Left + Px(2), control.Bottom + Px(2), 2200);
        };
        control.LostFocus += (_, _) =>
        {
            if (!_disposing) _focusTip.Hide(this);
        };
        control.MouseEnter += (_, _) =>
        {
            if (_disposing) return;
            ClearHoverTip();
            _hoveredControl = control;
            _hoverTimer.Start();
        };
        control.MouseLeave += (_, _) =>
        {
            if (ReferenceEquals(_hoveredControl, control)) ClearHoverTip();
        };
        control.MouseDown += (_, _) => ClearHoverTip();
    }

    private void ShowControlTip(Control control)
    {
        if (_disposing || _audioMenu is not null || _format?.ContextMenuStrip?.Visible == true) return;
        var text = _tips.GetToolTip(control);
        if (string.IsNullOrEmpty(text)) return;
        _controlTip ??= new RecorderHintWindow();
        if (!_controlTip.ShowAt(control, text))
            _host.Log("Could not exclude the toolbar hint from capture.");
    }

    private void ClearHoverTip()
    {
        if (_disposing) return;
        _hoverTimer.Stop();
        _hoveredControl = null;
        _controlTip?.Hide();
        _focusTip.Hide(this);
    }

    private RecorderToolbarButton MakeButton(string glyph, string caption)
    {
        var button = new RecorderToolbarButton(_host as IPluginIconUi)
        {
            Text = caption,
            AccessibleName = caption,
            Glyph = glyph
        };
        _tips.SetToolTip(button, caption);
        EnableFocusTip(button);
        Controls.Add(button);
        return button;
    }

    private string Local(string english, string chinese, string traditional) =>
        new PluginText(english, chinese, traditional).Get(_host.Language);

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_session is not null)
        {
            e.Cancel = true;
            _closeRequested = true;
            StopRecording();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposing = true;
            _settings.Changed -= ApplySettings;
            _input.Dispose();
            _effects.Dispose();
            _micPreview.Dispose();
            _systemPreview.Dispose();
            _timer.Dispose();
            _hoverTimer.Dispose();
            _audioMenu?.Dispose();
            _controlTip?.Dispose();
            _focusTip.Dispose();
            _tips.Dispose();
            _feedback.Dispose();
            _status?.Dispose();
            _outline?.Dispose();
        }
        base.Dispose(disposing);
    }

}
