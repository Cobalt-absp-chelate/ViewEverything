# ViewEverything

在 Windows 上查看和编辑文档、图片、表格、音视频与三维模型。把文件拖进窗口，或在资源管理器和桌面选中文件，按空格预览。按左右方向键切换，再按空格收起。

## 下载

适用于 Windows 10 2004 及以上版本和 Windows 11 x64。两个版本都包含 .NET 桌面运行时。

- [安装版](https://github.com/Cobalt-absp-chelate/ViewEverything/releases/latest/download/ViewEverything-Setup-x64.exe) 可选择安装位置、开始菜单、桌面快捷方式和开机自启。安装后可在 Windows「打开方式」中选择 ViewEverything。
- [便携版](https://github.com/Cobalt-absp-chelate/ViewEverything/releases/latest/download/ViewEverything-Portable-x64.zip) 解压到任意文件夹，运行 ViewEverything.exe。

在「设置 → 快速预览」里可更改快捷键和开机自启。开启自启后，登录 Windows 时程序会在托盘运行。要通过双击打开文件，在「设置 → 文件与窗口」里选择「打开 Windows 设置」，指定默认文件类型。

## 界面和窗口

- 雾岚使用青绿色背景、左侧文件栏和短距离移动动画。
- Windows 使用 Fluent Light、标题栏标签和紧凑命令栏。
- 液态玻璃使用悬浮工具栏和可调折射效果。在「外观与个性化」中拖动玻璃滑块，实时调整透明度。
- 多个文件可用标签或独立窗口打开。拖动标签可排序、拆分窗口或合并文件。
- 快速预览支持多选、连续切换、索引表、全屏、自动播放、编辑、标记和共享。连续按方向键可跨过多份文件，按空格可取消正在加载的预览。

## 格式和功能

- 文本、代码、日志和 Markdown 支持分段读取、查找、源码编辑、Markdown 排版、表格和 JSON 格式化。旧版 DOC 可提取正文。
- PDF 使用 PDFium 原生渲染，支持缩略图、目录、搜索、文本选择、表单、复制、打印、缩放、旋转、页面拖拽重排、插入、删除、裁剪、批注、高亮、下划线、删除线、手绘、图形文字、签名放置、书签、撤销/重做、PNG/文本导出、幻灯片和 AES-256 加密副本。
- DOCX、ODT、PPTX、ODP 使用本机 XML/WPF 渲染，支持文字编辑、撤销/重做、打印和保留未修改包部件的同格式导出。
- XLS、XLSX、XLSB、CSV、TSV、ODS 支持多表、查找、定位、单元格编辑、公式、撤销/重做、XLSX 和 CSV 导出。原有 XLSX 的未知包部件、图表、绘图和样式会保留。
- 图片支持 PNG、JPEG、JFIF、BMP、GIF、TIFF、ICO、WebP、AVIF、HEIF、HEIC、HIF、SVG、PSD、TGA、JXL、JP2、DDS、PNM。支持帧播放、缩放、平移、旋转、翻转、裁剪、尺寸、色彩、标注、签名、遮盖、去背景、即时 Alpha、选区导出、EXIF/GPS、ICC 软打样、打印和接触表。
- 相机照片使用内置 LibRaw 解码，支持 DNG、CR2、CR3、NEF、ARW、RAF、RW2、ORF 等格式。扩展名为 .raw 的文件按相机文件头识别。可在主窗口和快速预览中查看照片。
- 媒体支持 WAV、MP3、WMA、FLAC、AAC、M4A、OGG、Opus、MP4、MOV、WebM、WMV、AVI、MKV 等。支持进度、倍速、音量、字幕、全屏、截图、旋转、通过 FFmpeg 裁剪和导出音视频片段。
- EPUB、FB2、CBZ、旧版无 DRM MOBI 支持章节、漫画图片、字号和文本导出。RTF 可编辑，HTML/XHTML 使用安全的本地 FlowDocument 预览和源码编辑。
- OBJ、STL、PLY、GLTF/GLB、DAE、FBX、3DS、3MF、USD/USDA/USDC/USDZ 使用 AssimpNetter 和原生 WPF 3D。支持旋转、缩放、部件选择、材质预览、PNG 和 OBJ 导出。
- Windows 本地 OCR 支持已安装的中文和英文语言包。

## 开发与授权

查看[构建与测试](native/README.md)、[安装器打包](packaging/README.md)和[玻璃着色器来源](native/Glass/README.md)。第三方许可证随发布包放在 licenses 目录。
