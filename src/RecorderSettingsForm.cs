using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

internal sealed class RecorderSettingsForm : Form
{
    private RecorderOptions _options;

    internal RecorderSettingsForm(IPluginHost host, RecorderOptions options, bool readOnly)
    {
        var ui = (IPluginSettingsUi)host;
        _options = options;
        Text = T("Screen recorder settings", "屏幕录制设置", "螢幕錄製設定");
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        ShowInTaskbar = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(740, 575);

        var video = Page();
        var animation = Page();
        var controls = Page();

        var folderLabel = T("Save location", "保存位置", "儲存位置");
        var folder = new TextBox { Text = options.Folder, ReadOnly = true, AccessibleName = folderLabel };
        var browse = ui.CreateSettingsButton(T("Browse…", "浏览…", "瀏覽…"));
        browse.Dock = DockStyle.Right;
        browse.Width = browse.GetPreferredSize(Size.Empty).Width;
        browse.FontChanged += (_, _) => browse.Width = browse.GetPreferredSize(Size.Empty).Width;
        browse.DpiChangedAfterParent += (_, _) => browse.Width = browse.GetPreferredSize(Size.Empty).Width;
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { SelectedPath = _options.Folder, UseDescriptionForTitle = true, Description = folderLabel };
            if (picker.ShowDialog(this) == DialogResult.OK)
                folder.Text = (_options = _options with { Folder = picker.SelectedPath }).Folder;
        };
        var folderRow = new Panel { Dock = DockStyle.Fill };
        var input = ui.CreateSettingInput(folder);
        input.Dock = DockStyle.Fill;
        folderRow.Controls.Add(input);
        folderRow.Controls.Add(browse);
        Row(video, folderLabel, folderRow);

        var resolutions = new[] { T("Original", "原始尺寸", "原始尺寸"), "4K", "2K", "1080p", "720p", "480p" };
        Choice(video, T("Video resolution", "屏幕清晰度", "螢幕清晰度"), resolutions, RecorderOptions.Resolutions,
            options.VideoResolution, value => _options = _options with { VideoResolution = value });
        Choice(video, T("Frame rate", "帧率", "畫格率"), Labels(RecorderOptions.VideoRates), RecorderOptions.VideoRates,
            options.VideoFps, value => _options = _options with { VideoFps = value });
        Choice(video, T("Picture quality", "画面质量", "畫面品質"),
            [T("Standard", "标准", "標準"), T("High", "高", "高"), T("Best", "最高", "最高")],
            Enum.GetValues<PictureQuality>(), options.Quality, value => _options = _options with { Quality = value });
        Choice(video, T("Encoder", "编码器", "編碼器"),
            ["H.264", "H.265", T("H.264 (hardware preferred)", "H.264（优先硬件）", "H.264（優先硬體）"),
             T("H.265 (hardware preferred)", "H.265（优先硬件）", "H.265（優先硬體）")],
            Enum.GetValues<VideoEncoder>(), options.Encoder, value => _options = _options with { Encoder = value });
        Choice(video, T("Encoding preset", "编码预设", "編碼預設"),
            [T("Fastest", "极速", "極速"), T("Fast", "非常快", "非常快"), T("Balanced", "中等", "中等"),
             T("Slow", "非常慢", "非常慢"), T("Compression", "极致压缩", "極致壓縮")],
            Enum.GetValues<EncodingPreset>(), options.Preset, value => _options = _options with { Preset = value });
        Toggle(video, T("Separate MP4 audio tracks", "录制独立音轨（MP4）", "錄製獨立音軌（MP4）"), options.SeparateAudio,
            value => _options = _options with { SeparateAudio = value });

        Choice(animation, T("Animation resolution", "动图清晰度", "動圖清晰度"), resolutions, RecorderOptions.Resolutions,
            options.AnimationResolution, value => _options = _options with { AnimationResolution = value });
        Choice(animation, T("Animation frame rate", "动图帧率", "動圖畫格率"), Labels(RecorderOptions.AnimationRates),
            RecorderOptions.AnimationRates, options.AnimationFps, value => _options = _options with { AnimationFps = value });
        Toggle(animation, T("Loop animation", "循环播放动图", "循環播放動圖"), options.LoopAnimation,
            value => _options = _options with { LoopAnimation = value });

        Choice(controls, T("Capture API", "录制捕获 API", "錄製擷取 API"), ["WGC", "DXGI", "GDI"],
            Enum.GetValues<CaptureApi>(), options.CaptureApi, value => _options = _options with { CaptureApi = value });
        Toggle(controls, T("Include toolbar in recording", "录制时捕获工具栏", "錄製時擷取工具列"),
            options.CaptureToolbar, value => _options = _options with { CaptureToolbar = value });
        Toggle(controls, T("Auto-hide recording toolbar", "自动隐藏工具栏", "自動隱藏工具列"),
            options.AutoHideToolbar, value => _options = _options with { AutoHideToolbar = value });
        Toggle(controls, T("Show recording status", "显示录制状态栏", "顯示錄製狀態列"),
            options.ShowStatus, value => _options = _options with { ShowStatus = value });
        Choice(controls, T("Status bar position", "状态栏位置", "狀態列位置"),
            [T("Bottom left", "左下", "左下"), T("Bottom center", "下方居中", "下方置中"), T("Bottom right", "右下", "右下"),
             T("Left center", "左侧居中", "左側置中"), T("Right center", "右侧居中", "右側置中"), T("Top left", "左上", "左上"),
             T("Top center", "上方居中", "上方置中"), T("Top right", "右上", "右上")],
            Enum.GetValues<StatusPosition>(), options.StatusPosition, value => _options = _options with { StatusPosition = value });
        Choice(controls, T("Toolbar position", "工具栏位置", "工具列位置"),
            [T("Top center", "上方居中", "上方置中"), T("Bottom center", "下方居中", "下方置中"),
             T("Left center", "左侧居中", "左側置中"), T("Right center", "右侧居中", "右側置中")],
            Enum.GetValues<ToolbarPosition>(), options.ToolbarPosition, value => _options = _options with { ToolbarPosition = value });

        var save = ui.CreateSettingsButton(T("Save", "保存", "儲存"));
        save.DialogResult = DialogResult.OK;
        var cancel = ui.CreateSettingsButton(T("Cancel", "取消", "取消"));
        cancel.DialogResult = DialogResult.Cancel;
        if (readOnly)
        {
            Text += " · " + T("Recording (read-only)", "录制中（只读）", "錄製中（唯讀）");
            video.Enabled = animation.Enabled = controls.Enabled = false;
            cancel.Text = T("Close", "关闭", "關閉");
        }
        else
        {
            AcceptButton = save;
        }
        CancelButton = cancel;
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 8),
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        actions.Controls.Add(cancel);
        if (!readOnly) actions.Controls.Add(save);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(ui.CreateSettingsNavigation([
            (T("Video", "视频", "影片"), "window", WrapPage(video)),
            (T("Animation", "动图", "動圖"), "image", WrapPage(animation)),
            (T("Capture interface", "录制界面", "錄製介面"), "capture", WrapPage(controls))
        ]), 0, 0);
        root.Controls.Add(actions, 0, 1);
        Controls.Add(root);
        ui.StyleSettingsWindow(this);

        static TableLayoutPanel Page()
        {
            var table = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, Padding = new Padding(18, 18, 18, 6) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return table;
        }

        static Control WrapPage(TableLayoutPanel table)
        {
            var page = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            page.Controls.Add(table);
            return page;
        }

        void Row(TableLayoutPanel table, string name, Control field)
        {
            var row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(ui.CreateSettingRow(name, field), 0, row);
        }

        void Choice<T>(TableLayoutPanel table, string name, string[] labels, T[] values, T selected, Action<T> changed)
        {
            var button = host.CreateChoiceButton(labels, Array.IndexOf(values, selected), index => changed(values[index]));
            Row(table, name, button);
        }

        void Toggle(TableLayoutPanel table, string name, bool value, Action<bool> changed)
        {
            var check = ui.CreateSettingsToggle(value);
            check.CheckedChanged += (_, _) => changed(check.Checked);
            Row(table, name, check);
        }

        static string[] Labels(int[] values) => values.Select(value => value.ToString()).ToArray();
        string T(string english, string chinese, string traditional) => new PluginText(english, chinese, traditional).Get(host.Language);
    }

    internal RecorderOptions Options => _options;
}
