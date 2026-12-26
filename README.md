# ViewEverything

Windows 桌面文件查看器。拖入多个文件，或在资源管理器的“打开方式”中选择 ViewEverything。内容由本机程序解析，查看时无需启动 HTTP 服务。

## 使用

解压整个 ViewEverything.zip，运行 ViewEverything.exe。需要 Windows 10/11 x64、.NET 10 Desktop Runtime 和 Microsoft Edge WebView2 Runtime。请将 EXE、dist、runtimes 和旁边的 DLL 放在一起。

- Ctrl+O 打开，Ctrl+Tab / Ctrl+Shift+Tab 切换，Ctrl+W 关闭当前标签。文本编辑时可用 Ctrl+S 另存为。
- Ctrl+, 打开设置。选择“在 Windows 中设置”后，程序会为当前用户注册支持的扩展名，再由用户选择默认应用。移动程序目录后需重新注册。
- 默认启用快捷预览。关闭主窗口后保留托盘服务。在资源管理器文件列表或桌面选中文件，按空格预览，左右键按文件名切换，空格或 Esc 收起。可在设置里录制单键或组合键。文件列表无有效选中项时也会消耗匹配的快捷键。
- 登录时启动须手动开启。右键托盘图标可以完全退出。设置保存在 %LOCALAPPDATA%\ViewEverything。
- [主题与授权](THEMES.md) 说明液态玻璃和 Windows 组件的来源。雾岚将文件列表放在左侧，Windows 使用顶部标签，液态玻璃使用底部浮动标签并提供透明度滑杆。

## 格式与边界

| 格式 | 查看和编辑 |
| --- | --- |
| Markdown、TXT、代码、日志、JSON | 排版与源码切换、查找、编辑、换行、JSON 格式化。文本副本使用 UTF-8。Markdown 阻止远程资源和脚本，目前不解析相对图片路径。 |
| 超过 4 MiB 的普通文本 | 以 512 KiB 分段只读，支持跳转和段内查找。未知二进制数据有十六进制视图。 |
| PDF | 按范围加载，逐页渲染。旋转、移除、调序、撤销、导出单页和提取文本。加密或受限文档的编辑能力有限。 |
| DOCX、DOC | DOCX 为流式排版，可查找替换并导出保留原包结构的副本。Word 97–2003 二进制 DOC 提取正文，允许编辑和导出 TXT。 |
| XLS、XLSX、CSV、TSV | 后台解析，分页、跳转、修改单元格并导出 XLSX 或 CSV。不重算公式，工作簿副本可能简化格式、图表等特性。 |
| PPTX | 按页显示文本、图片和基础图形，修改文本并导出副本。复杂母版、图表、动画和字体可能与 Office 不同。 |
| EPUB | 按阅读顺序切章，调整字号、导出本章文本。仅支持未加密内容。 |
| PNG、JPEG、WebP、GIF、BMP、ICO、SVG、AVIF、TIFF | 平移、缩放、旋转、镜像、亮度和 PNG / JPEG / WebP 导出。多帧图像导出为静态图，TIFF 显示首帧。 |
| MP4、WebM、MOV、MP3、WAV、FLAC、OGG 等 | 时间轴、音量、倍速、截图、音频选段导出 WAV。实际支持取决于 WebView2 和系统解码器。 |
| ZIP、7z、RAR、TAR、GZip、BZip2、XZ 等 | 按路径搜索，逐项选择保存位置。列表最多展示一万项。部分加密包、分卷包无法读取。 |

标签数量没有固定上限。后台未修改的查看器会卸载，切回时可能重置位置。已修改的标签保留编辑状态，关闭前询问。导出通过分块传输写入目标目录的临时文件，完成后再替换。请保留复杂 Office 文件的原件。

## 构建

使用 PowerShell 7、Node.js 22.12+ 和 .NET 10 SDK。

~~~powershell
./build.ps1
~~~

产物为 release/ViewEverything.zip。加 -Install 可复制到当前用户的 %LOCALAPPDATA%\Programs\ViewEverything，无需管理员权限。-SkipInstall 复用已安装的 npm 依赖，-Offline 跳过 NuGet 还原。编译时锁定 npm 和 NuGet 依赖，第三方声明包含在 dist/third-party-licenses 中。

调试时可运行 npm run dev 单独检查界面。网页模式不包含资源管理器、默认应用和原生压缩包功能。完整测试见 [tests](tests/README.md)。

## 实现

- App.cs 负责单实例命名管道、托盘和系统设置。Peek.cs 仅在匹配快捷键时判断前台文件列表，使用 Windows Shell COM 在独立 STA 线程读取选中项和图标位置。
- Viewer.cs 以独立的 WebView2 虚拟源提供本地 UI 和随机文件标识，支持 HTTP Range。应用不开放本地监听端口。阅读器按需加载。WebView2 使用的虚拟主机使用保留的 .example 后缀。
- PDF.js / pdf-lib、Mammoth、SheetJS、JSZip、CFB、SharpCompress 分别承担格式解析和导出。旧版 DOC 的正文定位参考 [MS-DOC §2.4.1](https://officeprotocoldoc.z19.web.core.windows.net/files/MS-DOC/%5BMS-DOC%5D-190319.pdf#page=39)。未引入 QuickLook 源码。
- 项目使用系统 [WebView2 文件拖放 API](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/winrt/microsoft_web_webview2_core/corewebview2file)、[虚拟主机映射](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.setvirtualhostnametofoldermapping) 和 [Windows 默认应用设置](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-settings)。
