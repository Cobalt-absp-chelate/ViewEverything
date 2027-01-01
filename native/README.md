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

窗口和阅读器使用 WPF，共享主题资源和命令栏。资源管理器集成使用 Windows Shell COM。液态玻璃的取样、折射和许可见[材质说明](Glass/README.md)。

## 打印工程

3MF 阅读器根据 [Bambu Studio 的工程格式](https://github.com/bambulab/BambuStudio/blob/master/src/libslic3r/Format/bbs_3mf.cpp)读取模型组件、实例变换、打印盘配置和耗材颜色。可使用[官方校准工程](https://github.com/bambulab/BambuStudio/tree/master/resources/calib)检查对象位置与配色。
