# SnipLite 屏幕录制开发说明

录屏作为独立插件发布。宿主通过插件 API v1 提供 F1 入口、选区交接、默认主题、设置控件、截图自动保存和协同窗口层级。插件管理录制状态、编解码、音源及特效。主程序的截图工具栏、标注和撤销重做由宿主维护。

| 模块 | 职责 |
| --- | --- |
| `RecorderPlugin` | 注册普通非模态插件命令，允许录屏期间再次截图。 |
| `RecorderForm` 和 `RecorderSettingsForm` | 浮动控制条和主题化的设置界面。两个设置入口共用同一份配置。 |
| `RecordingSession` 和 `native/RecorderNative.cpp` | 采集、暂停时间线、音源混音、独立音轨和编码。 |
| `InputEffectsMonitor`、`InputEffects` 和 `EffectSurface` | 输入提示和屏幕预览。复用预乘 Alpha 缓冲，将窗口位置与像素一次提交。采集排除预览窗后，将同一特效合成到视频。 |

## 构建与联调

通过 [项目说明](README.md) 中的脚本构建插件。插件包包含入口程序集、原生组件、资源和第三方许可证。SDK 由宿主提供。

在 SnipLite 源码目录的 Windows 交互桌面执行如下回归。

```powershell
dotnet run --project validation/SnipLite.PluginChecks/SnipLite.PluginChecks.csproj -c Release -- --recorder-package 'C:\path\to\sniplite.screen-recorder-0.5.12-win-x64.snipplugin'
```

回归覆盖录制期间截图、鼠标快速移动和标注、暂停继续、设置、复制帧以及四种格式。边框隐藏、系统声音和编码器可用性受 Windows 版本和设备影响。

## GIF 录制与回归

GIF 从预览与动效合成后的 BGRX 帧直接编码。采集线程按输出尺寸提交到 `GifFramePump`，独立编码线程使用 KGySoft.Drawing.Core 写入同目录的 `.partial.gif`。首帧保留，积压时替换较旧的待处理帧。缓冲池固定为 2～3 个输出帧，另有采集和预览缓冲、上一帧、索引图及调色板等开销。停止时写完队列并重命名。取消会删除临时文件，异常时尽量保留已写入的完整帧。

`GifRecordingWriter` 用原始 RGB 找出变化矩形，矩形内未变化的像素透明。仅保留一个待写的索引矩形，在下一次变化或录制结束时确定其持续时间。时间戳来自首帧开始的单调时钟，扣除暂停时间。相同画面合并，超过 655.35 秒的延时分段写入。GIF 时间单位为 10 毫秒，兼容浏览器的最小帧间隔为 20 毫秒。

`GifColors` 复用场景与局部调色板。颜色数符合画质预算时保留原色，超出后对变化像素分层抽样，用 Wu 算法生成调色板，关闭抖动。每个调色板保留一个透明索引。

构建插件后运行以下测试。附加 `--benchmark` 测试局部更新、整屏滚动和 4K 局部更新，附加 `--long` 测试 60 秒连续录制。内存数据为整个测试进程的采样值。

```powershell
dotnet run --project tests/MouseEffectsTests.csproj -c Release -- --gif
```

## APNG 和动态 WebP 解码回归

APNG 和动态 WebP 共用临时 H.264 视频的解码路径。Windows Media Foundation 可能在首帧或后续帧通过 `MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED` 更新解码尺寸与行跨度。复制该帧前须重新读取当前类型，保留用户选择的输出尺寸，不能用选区宽度推算解码行跨度。

构建插件后，在 x64 Native Tools 命令行运行 `tests\Run.cmd`。动图用例编码并回读 1499×619、1500×620 和 640×368 的棋盘格，逐行对比首帧及后续帧，检查对齐填充是否导致画面斜移。

## 发布

同步更新 `src/plugin.json` 和插件项目版本。发布 GitHub Release 后，从公开地址下载包并核对 SHA-256。目录条目的插件 ID、版本、API 版本、最低宿主版本和架构应与包内清单一致。[官方插件目录](https://github.com/GxDongV/SnipLite-Plugin-Catalog)
