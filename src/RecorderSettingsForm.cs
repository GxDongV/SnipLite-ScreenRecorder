using SnipLite.Plugin.Abstractions;

namespace SnipLite.ScreenRecorder;

internal sealed class RecorderSettingsForm
{
    internal Form Window { get; }
    private RecorderOptions _options;

    internal RecorderSettingsForm(IPluginHost host, RecorderOptions options, bool readOnly)
    {
        var ui = (IPluginSettingsUi)host;
        _options = options;
        var visual = (IPluginVisualSettingsUi)host;
        Window = visual.CreateSettingsWindow(T("Screen recorder settings", "屏幕录制设置", "螢幕錄製設定"));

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
            if (picker.ShowDialog(Window) == DialogResult.OK)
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
        Toggle(video, T("Mic echo cancellation (dual audio)", "消除麦克风回声（双路录音）", "消除麥克風回音（雙路錄音）"),
            options.EchoCancellation, value => _options = _options with { EchoCancellation = value });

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
        var clicks = Page();
        var trail = Page();
        var clickPreview = new MousePreview(true);
        var trailPreview = new MousePreview(false);
        var import = ui.CreateSettingsButton(T("Import GIF…", "导入 GIF…", "匯入 GIF…"));
        var status = new Label { UseMnemonic = false, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 3, 0, 8) };
        var selected = options.MouseClickStyle;
        var choices = Enum.GetValues<ClickStyle>();
        var labels = new[] { T("Ripple", "单圈扩散", "單圈擴散"), T("Double ripple", "双层涟漪", "雙層漣漪"),
            T("Rays", "放射短线", "放射短線"), T("Particles", "星点散开", "星點散開"),
            T("Focus", "四角聚焦", "四角聚焦"), T("Classic ring", "经典圆环", "經典圓環"),
            T("Custom GIF", "自定义 GIF", "自訂 GIF") };
        Action<bool>? syncClickColor = null;
        var clickGrid = visual.CreatePreviewGrid(labels, Array.IndexOf(choices, selected),
            (i, g, box, elapsed) => EffectThumbnails.Click(i, g, box, elapsed,
                _options.ClickColor(choices[i]), Window.BackColor.GetBrightness() < .5f),
            index => UpdateClick(_options with { MouseClickStyle = choices[index] }));
        clickGrid.AccessibleName = T("Click animation", "点击动画", "點擊動畫");
        AddBlock(clicks, clickGrid);
        syncClickColor = ColorField(clicks, T("Click color", "点击颜色", "點擊顏色"),
            () => _options.ClickColor(_options.MouseClickStyle), rgb =>
            {
                UpdateClick(_options with { ClickRgb = rgb });
                clickGrid.Invalidate(true);
            });
        Choice(clicks, T("Effect size", "动效尺寸", "動效尺寸"),
            RecorderOptions.ClickSizes.Select(px => $"{px} px").ToArray(),
            RecorderOptions.ClickSizes, options.ClickSize, value => UpdateClick(_options with { ClickSize = value }));
        Row(clicks, T("Animation file", "动画文件", "動畫檔案"), import);

        import.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "GIF (*.gif)|*.gif", CheckFileExists = true };
            if (dialog.ShowDialog(Window) != DialogResult.OK) return;
            try
            {
                var next = _options with { ImportedGif = ClickGif.Read(dialog.FileName),
                    ClickGifName = Path.GetFileName(dialog.FileName), GifPath = null };
                if (UpdateClick(next)) return;
            }
            catch (Exception error) when (ClickGif.IsLoadError(error)) { }
            UpdateClick(_options);
            MessageBox.Show(Window, T("Unable to load GIF. Try a smaller file or effect size.",
                "无法载入 GIF，请检查文件格式或减小文件和动效尺寸。", "無法載入 GIF，請檢查檔案格式或縮小檔案與動效尺寸。"),
                Window.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        AddBlock(clicks, status);
        AddPreview(clicks, clickPreview, T("Click anywhere to replay at the original capture scale.",
            "点击框内任意位置，查看原尺寸动效。", "點擊框內任意位置，查看原尺寸動效。"));

        bool UpdateClick(RecorderOptions next)
        {
            var custom = next.MouseClickStyle == ClickStyle.CustomGif;
            SetRowVisible(clicks, import, custom);
            var valid = clickPreview.Configure(next);
            if (!valid && next.ImportedGif != _options.ImportedGif) return false;
            _options = next;
            syncClickColor?.Invoke(!custom);
            save.Enabled = valid;
            import.Text = next.ClickGifName == null ? T("Import GIF…", "导入 GIF…", "匯入 GIF…")
                : T("Replace GIF…", "更换 GIF…", "更換 GIF…");
            status.Text = clickPreview.GifInfo is { } info
                ? $"{next.ClickGifName}    ·    {info.Size.Width} × {info.Size.Height} px    ·    {info.Count} " +
                    T("frames", "帧", "幀") + $"    ·    {info.Duration} ms"
                : custom ? T("Choose a GIF up to 8 MiB and 300 frames, or reduce the size.",
                    "请选择 8 MiB、300 帧以内的 GIF，过大时请调小动效尺寸。", "請選擇 8 MiB、300 幀以內的 GIF，過大時請縮小動效尺寸。")
                : T("Enable click effects on the recording toolbar.", "录制时请开启工具栏的「点击提示」。", "錄製時請開啟工具列的「點擊提示」。");
            return valid;
        }

        var trailLabels = new[] { T("Ribbon", "平滑流线", "平滑流線"), T("Tapered dots", "渐小圆点", "漸小圓點"),
            T("Rings", "空心圆环", "空心圓環"), T("Dashes", "短划线", "短劃線"),
            T("Glow", "柔光", "柔光"), T("Sparkles", "星芒", "星芒") };
        var trailGrid = visual.CreatePreviewGrid(trailLabels, (int)options.MouseTrailStyle,
            (i, g, box, elapsed) => EffectThumbnails.Trail(i, g, box, elapsed, TrailColor()),
            index => UpdateTrail(_options with { MouseTrailStyle = (TrailStyle)index }));
        trailGrid.AccessibleName = T("Mouse trail", "鼠标拖尾", "滑鼠拖尾");
        AddBlock(trail, trailGrid);

        void UpdateTrail(RecorderOptions next)
        {
            _options = next;
            trailPreview.Configure(next);
        }
        Color TrailColor() => Color.FromArgb(_options.TrailRgb | unchecked((int)0xFF000000));
        ColorField(trail, T("Trail color", "拖尾颜色", "拖尾顏色"), TrailColor, rgb =>
        {
            UpdateTrail(_options with { TrailRgb = rgb });
            trailGrid.Invalidate(true);
        });

        Action<bool> ColorField(TableLayoutPanel page, string label, Func<Color> get, Action<int> change)
        {
            var button = ui.CreateSettingsButton("");
            var field = new Panel { BackColor = Color.Transparent, Cursor = Cursors.Hand };
            field.Controls.Add(button);
            button.AutoSize = false;
            button.AccessibleName = label;
            field.Resize += (_, _) =>
            {
                var left = field.Height + 6;
                button.Bounds = new Rectangle(left, 0, Math.Max(1, field.Width - left), field.Height);
                field.Invalidate();
            };
            field.Paint += (_, e) =>
            {
                var d = Math.Max(8, field.Height - 10);
                using var path = SnipLite.FluentDrawing.Rounded(new RectangleF(2, 5, d, d), 5);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using var brush = new SolidBrush(get());
                e.Graphics.FillPath(brush, path);
                using var edge = new Pen(Color.FromArgb(75, Color.Gray));
                e.Graphics.DrawPath(edge, path);
            };
            field.Click += (_, _) => button.PerformClick();
            button.Click += (_, _) =>
            {
                using var dialog = new ColorDialog { FullOpen = true, Color = get(), AnyColor = true };
                if (dialog.ShowDialog(Window) != DialogResult.OK) return;
                change(dialog.Color.ToArgb() & 0xFFFFFF);
                RefreshColor(true);
            };
            Row(page, label, field);
            RefreshColor(true);
            return RefreshColor;

            void RefreshColor(bool visible)
            {
                SetRowVisible(page, field, visible);
                button.Text = $"#{get().ToArgb() & 0xFFFFFF:X6}";
                field.Invalidate();
            }
        }

        static void SetRowVisible(TableLayoutPanel page, Control field, bool visible)
        {
            var row = field.Parent!;
            var style = page.RowStyles[page.GetRow(row)];
            row.Visible = visible;
            style.SizeType = visible ? SizeType.AutoSize : SizeType.Absolute;
            if (!visible) style.Height = 0;
        }
        Choice(trail, T("Trail length", "拖尾长度", "拖尾長度"),
            RecorderOptions.TrailLengths.Select(ms => $"{ms} ms").ToArray(),
            RecorderOptions.TrailLengths, options.TrailMilliseconds,
            value => UpdateTrail(_options with { TrailMilliseconds = value }));
        AddPreview(trail, trailPreview, T("Move here to try the trail. Enable Mouse trail on the toolbar to record it.",
            "在预览框内移动鼠标试用拖尾。录制时请开启工具栏的「鼠标拖尾」。",
            "在預覽框內移動滑鼠試用拖尾。錄製時請開啟工具列的「滑鼠拖尾」。"));
        UpdateClick(options);
        UpdateTrail(options);

        static void AddBlock(TableLayoutPanel page, Control control)
        {
            page.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            page.Controls.Add(control, 0, page.RowCount++);
        }

        static void AddPreview(TableLayoutPanel page, MousePreview preview, string hint)
        {
            preview.AccessibleName = hint;
            preview.Margin = new Padding(0, 6, 0, 10);
            AddBlock(page, preview);
            AddBlock(page, new Label { AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty, Text = hint });
        }
        var cancel = ui.CreateSettingsButton(T("Cancel", "取消", "取消"));
        cancel.DialogResult = DialogResult.Cancel;
        if (readOnly)
        {
            Window.Text += " · " + T("Recording (mouse settings only)", "录制中（可调整鼠标效果）", "錄製中（可調整滑鼠效果）");
            video.Enabled = animation.Enabled = controls.Enabled = false;
        }
        Window.AcceptButton = save;
        Window.CancelButton = cancel;
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 8),
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        actions.Controls.Add(cancel);
        actions.Controls.Add(save);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var pages = new List<(string Title, string Icon, Control Page)>
        {
            (T("Video", "视频", "影片"), "window", WrapPage(video)),
            (T("Animation", "动图", "動圖"), "image", WrapPage(animation)),
            (T("Capture interface", "录制界面", "錄製介面"), "capture", WrapPage(controls))
        };
        var first = readOnly ? 0 : 2;
        pages.Insert(first, (T("Click animation", "点击动画", "點擊動畫"), "mouse-left", WrapPage(clicks)));
        pages.Insert(first + 1, (T("Mouse trail", "鼠标拖尾", "滑鼠拖尾"), "cursor", WrapPage(trail)));
        root.Controls.Add(ui.CreateSettingsNavigation(pages.ToArray()), 0, 0);
        root.Controls.Add(actions, 0, 1);
        Window.Controls.Add(root);
        ui.StyleSettingsWindow(Window);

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
