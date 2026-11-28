# SnipLite 屏幕录制插件

屏幕录制是 SnipLite 的 Windows x64 插件。0.5.12 需要 SnipLite 0.3.31 或更高版本。可录制单个显示器内的选区，每边支持 32 至 4096 物理像素。

## 安装与录制

1. 在 SnipLite 打开「首选项 → 插件 → 发现插件」，安装并启用「屏幕录制」。也可以下载 `.snipplugin` 后通过「导入插件」安装。更新后按主程序提示重启。[下载插件](https://github.com/GxDongV/SnipLite-ScreenRecorder/releases)
2. 按 F1 框选，在截图工具栏的插件组点击「录制」。录制控制条默认位于选区上方居中。全屏录制时放在屏幕顶部内侧。
3. 选择格式后点击开始。录制中可以暂停、继续、结束、复制并保存当前帧，也可以再次按 F1 截图和标注。
4. 点击齿轮或在「首选项 → 插件」打开录制设置。可设置保存目录、清晰度、帧率、编码器、采集接口、动图循环和工具栏位置。录制期间可只读查看设置。

- 输出 MP4、GIF、APNG 或动态 WebP。开始后锁定本次输出格式。
- MP4 支持麦克风、WASAPI 系统声音和独立 WAV 音轨。右键点击音频图标可选择设备。
- 鼠标拖尾、点击提示和按键提示分别开关，启用的特效会写入录制。状态栏显示输出格式、音源状态和时长。默认排除工具栏，状态栏和选区边框始终排除。
- 默认使用 Windows Graphics Capture，设置中也可选择 DXGI 或 GDI。Windows 录制边框行为取决于系统版本和系统权限。

## 构建

需要 .NET 10 SDK，以及带 Windows SDK、x64 C++ 工具和 CMake 的 Visual Studio。构建脚本固定 libwebp 版本并校验下载文件。

```powershell
.\Build-Plugin.ps1 -SnipLiteRoot 'C:\path\to\SnipLite'
```

产物位于 `artifacts/`。也可传入 `-PluginSdkPath` 指向从 SnipLite 0.3.31 或更高版本构建的 `SnipLite.Plugin.Abstractions.dll`。[主程序源码](https://github.com/GxDongV/SnipLite) · [开发说明](DEVELOPMENT.zh-CN.md)

## English

Install **Screen Recorder** from **Preferences → Plugins → Discover plugins** in SnipLite 0.3.31 or later on Windows x64. Press F1, select a region, and choose Record. The plugin exports MP4, GIF, APNG, or animated WebP and supports audio device selection, keyboard hints, click rings, and mouse trails.
