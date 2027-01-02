# 构建与测试

在 Windows x64 上安装 .NET 10 SDK 和 PowerShell 7，从仓库根目录运行以下命令。

```powershell
./native/Build.ps1
```

脚本按 packages.lock.json 还原依赖，将自包含程序发布到 `native/obj/native-package`，生成 `native/release/ViewEverything-Portable-x64.zip` 和 `FFmpeg-8.1.4-Source.zip`。首次构建会下载并校验[媒体组件](../packaging/MediaRuntime.md)。使用 `-Offline` 可从本地缓存构建。使用 `-Install` 可将程序复制到当前用户的 `%LOCALAPPDATA%\Programs\ViewEverything`。安装向导见[打包说明](../packaging/README.md)。

## 桌面交互测试

```powershell
dotnet build ./native/ViewEverything.csproj -c Debug
$env:VE_NATIVE_TEST = Join-Path $env:TEMP "ViewEverything-Smoke"
try {
    dotnet run --project ./native/ViewEverything.csproj -c Debug --no-build
    Get-Content "$env:VE_NATIVE_TEST/run.txt"
} finally {
    Remove-Item Env:VE_NATIVE_TEST
}
```

测试在指定目录生成样本文档、窗口截图和日志。日志以 `OK` 结束表示通过。覆盖三套主题、玻璃滑块、工具栏宽度变化、文档连续滚动、标签拆分与合并、快速预览连续开关、方向键连按和图片文字识别。把 HEIF 或相机 RAW 样本放进测试目录的 `fixtures` 子目录可验证主窗口和预览窗口的照片解码。

## 格式识别

`FileProbe` 读取约 32 KiB 的文件头，压缩包和复合文档再检查内部结构。`Readers` 把检测结果传给查看器，统一管理 Windows 可注册的格式。测试包含错误后缀、无后缀、相似文件头、Unicode 文本、长 Markdown、3D 打印、表格和多页图表。

## 界面

启动首页使用按需绘制的 Windows Forms 窗口。打开文件、进入设置或触发快速预览时载入 WPF 阅读器与共享命令栏。最后一个窗口关闭后，启用快速预览的应用在空闲 15 秒后将托盘交给轻量进程。资源管理器集成使用 Windows Shell COM。液态玻璃的取样、折射和许可见[材质说明](Glass/README.md)。

## 打印工程

3MF 阅读器根据 [Bambu Studio 的工程格式](https://github.com/bambulab/BambuStudio/blob/master/src/libslic3r/Format/bbs_3mf.cpp)读取模型组件、实例变换、打印盘配置和耗材颜色。可使用[官方校准工程](https://github.com/bambulab/BambuStudio/tree/master/resources/calib)检查对象位置与配色。

## 内存回归测试

使用 Debug 构建。在 `VE_NATIVE_TEST` 中指定日志目录，把 `VE_MEMORY_TEST` 设为包含 `photo.jpg` 和 `model.3mf` 的样本目录。可额外提供 `pages.tiff`，用于检查多页 TIFF 的延迟解码。该样本应为无旋转、无色彩配置的 RGB 图片。

程序连续预览 12 次文本、4 次照片和 3 次模型。每组结束后关闭预览并等待 2 秒，最后再等待 2 秒记录 `idle`。`memory.txt` 按 MiB 记录工作集、私有提交、峰值工作集、托管堆和仍存活的窗口及阅读器数量。使用 `idle` 行比较空闲占用。最后的诊断回收仅用于检查对象是否仍被引用。

在同一台 Windows x64 电脑上，以液态玻璃主题、6000 × 4000 JPEG 和 248,194 个三角面的 3MF 进行一次对照测试。

| 指标 | v1.3.0 | v1.3.1 |
| --- | ---: | ---: |
| 19 次预览后空闲工作集 | 810 MiB | 257 MiB |
| 进程峰值工作集 | 992 MiB | 412 MiB |
| 空闲私有提交 | 784 MiB | 236 MiB |
| 诊断回收后存活的预览窗口 | 19 | 0 |

具体占用随显卡、分辨率、输入文件和系统状态变化。

### v1.4.0 测试场景

正式包启动首页与托盘分别在启动约 2.4 秒后读取 Windows 工作集。调试版的文档压力测试直接进入 WPF，日志中的 home 指完整阅读窗口。两种测试区分记录。

- 设置 `VE_MEMORY_THEME` 为 `liquid`、`windows` 或 `minimal` 选择主题。
- 设置 `VE_SWITCH_BENCH=1`，在单个预览窗口中循环切换文本、照片和 3MF 共 18 次。
- 同时设置 `VE_DIFFERENT=1`，使用 `photo0.jpg` 至 `photo5.jpg` 和 `model0.3mf` 至 `model5.3mf`，交替打开 18 份文件。加上 `VE_TABS_BENCH=1` 在主窗口保留这些标签。
- 压力测试检查 JPEG 原始尺寸和像素、首帧窗口尺寸及关闭后的阅读器引用。峰值使用进程启动以来的 PeakWorkingSet64，独立运行的媒体解码器需另计。
