# SnipLite 屏幕录制插件

屏幕录制是 SnipLite 的 Windows x64 插件。[0.6.8](https://github.com/GxDongV/SnipLite-ScreenRecorder/releases/tag/v0.6.8) 需要 [SnipLite 0.4.0](https://github.com/GxDongV/SnipLite/releases/tag/v0.4.0) 或更高版本。可录制单个显示器内的选区，每边支持 32 至 4096 物理像素。

## 安装与录制

1. 在 SnipLite 打开「首选项 → 插件 → 发现插件」，安装并启用「屏幕录制」。也可以下载 `.snipplugin` 后通过「导入插件」安装。更新后按主程序提示重启。[下载插件](https://github.com/GxDongV/SnipLite-ScreenRecorder/releases)
2. 按 F1 框选，在截图工具栏的插件组点击「录制」。录制控制条默认位于选区上方居中。全屏录制时放在屏幕顶部内侧。
3. 选择格式后点击开始。录制中可以暂停、继续、结束、复制并保存当前帧，也可以再次按 F1 截图和标注。
4. 点击齿轮或在「首选项 → 插件」打开录制设置。可设置保存目录、清晰度、帧率、编码器、采集接口、动图循环和工具栏位置。录制期间可只读查看设置。

- 输出 MP4、GIF、APNG 或动态 WebP。开始后锁定本次输出格式。
- 从 0.6.8 起，GIF 边录边编码，自动合并静止画面并按变化区域选择调色板。高负载下可能跳过部分中间帧，播放时间按实际录制时长计算。
- MP4 支持麦克风、WASAPI 系统声音和独立 WAV 音轨。右键点击音频图标可选择设备。
- 同时录制系统声音和麦克风时，默认消减麦克风重复拾取的扬声器声音。请将系统声音选为实际外放设备。回声消除也应用于独立麦克风 WAV，系统声音 WAV 保持原样。需要原始麦克风录音时，可在「视频」中关闭「消除麦克风回声（双路录音）」。
- 在「鼠标拖尾」中点选平滑流线、渐小圆点、空心圆环、短划线、柔光或星芒，选择颜色和持续时间，移动鼠标即可试用。「点击动画」支持六种内置效果，可通过「点击颜色」统一换色，与拖尾颜色独立保存。导入的自定义 GIF 保留原色，动效尺寸可选 24～256 px，与系统指针大小无关。预览按录制原图像素显示，降低输出分辨率时动效随画面一起缩小。
- 自定义 GIF 按长边等比缩放，每次点击播放一遍，保存时复制到插件数据目录。建议使用透明背景、短时长的 GIF，文件不超过 8 MiB、300 帧，缩放后的帧缓存不超过 32 MiB。
- 鼠标拖尾、点击提示和按键提示分别开关，启用的特效会写入录制。状态栏显示输出格式、音源状态和时长。默认排除工具栏，状态栏和选区边框始终排除。
- 默认使用 Windows Graphics Capture，设置中也可选择 DXGI 或 GDI。Windows 录制边框行为取决于系统版本和系统权限。

## 构建

需要 .NET 10 SDK，以及带 Windows SDK、x64 C++ 工具和 CMake 的 Visual Studio。构建脚本固定 libwebp 和 SpeexDSP 的版本并校验下载文件。回声消除使用静态编译的 SpeexDSP 1.2.1，随插件附带 SpeexDSP-COPYING。

```powershell
.\Build-Plugin.ps1 -SnipLiteRoot 'C:\path\to\SnipLite'
```

产物位于 `artifacts/`。也可传入 `-PluginSdkPath` 指向从 SnipLite 0.4.0 或更高版本构建的 `SnipLite.Plugin.Abstractions.dll`。[主程序源码](https://github.com/GxDongV/SnipLite) · [开发说明](DEVELOPMENT.zh-CN.md)

## English

Install **Screen Recorder** from **Preferences → Plugins → Discover plugins** in SnipLite 0.4.0 or later on Windows x64. Press F1, select a region, and choose Record. The plugin exports MP4, GIF, APNG, or animated WebP and supports audio device selection, keyboard hints, click rings, and mouse trails.

## 许可证 / License

录屏插件源码采用 [MIT](LICENSE) 许可证。libwebp、SpeexDSP、KGySoft.Drawing.Core 和 KGySoft.CoreLibraries 保留各自的许可条款，相关声明随插件包提供。

The recorder source is available under the [MIT License](LICENSE). The plugin package includes separate notices for libwebp, SpeexDSP, KGySoft.Drawing.Core and KGySoft.CoreLibraries.
