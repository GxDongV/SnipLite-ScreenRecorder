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

## 发布

同步更新 `src/plugin.json` 和插件项目版本。发布 GitHub Release 后，从公开地址下载包并核对 SHA-256。目录条目的插件 ID、版本、API 版本、最低宿主版本和架构应与包内清单一致。[官方插件目录](https://github.com/GxDongV/SnipLite-Plugin-Catalog)
