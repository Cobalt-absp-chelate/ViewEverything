# ViewEverything

Windows 桌面文件查看器。当前主线是 native 下的原生 WPF 工程，不使用 WebView2。

## 构建与运行

环境需要 Windows 10/11 x64、.NET 10 Desktop Runtime 和 PowerShell 7。

    ./native/Build.ps1

构建结果为 release/ViewEverything-native.zip。解压后运行 ViewEverything.exe。加 -Install 会安装到当前用户的 LOCALAPPDATA/Programs/ViewEverythingNative。

程序也可以通过文件关联直接打开文件。设置里的“在 Windows 中设置”会注册扩展名，再打开 Windows 默认应用设置供用户选择。

## 界面和窗口

- 雾岚主题使用低对比度青绿色界面、左侧标签和短距离移动动画。
- Windows 主题使用 WPF Fluent Light 资源、标题栏标签和 Windows 命令栏习惯。
- 液态玻璃主题使用原生 WPF VisualBrush 和 GPU 像素着色器，具有折射、色散、菲涅耳高光、圆角阴影和可调透明度。背景是原创蓝色玻璃水面图案，方便观察真实折射。
- 文件可以在标签页中打开，也可以设置为每个文件一个窗口。标签可以拖到其他窗口、拖出成为新窗口、重新排序或合并。未保存的标签关闭前会询问。
- 资源管理器或桌面选中文件按空格打开唯一的快速预览窗口。支持多选、左右切换、索引表、全屏、自动播放、编辑与标记、共享和打开。快捷键可以在设置中修改。

## 格式和功能

- 文本、代码、日志和 Markdown 支持分段读取、查找、源码编辑、Markdown 排版、表格和 JSON 格式化。旧版 DOC 可提取正文。
- PDF 使用 PDFium 原生渲染，支持缩略图、目录、搜索、文本选择、表单、复制、打印、缩放、旋转、页面拖拽重排、插入、删除、裁剪、批注、高亮、下划线、删除线、手绘、图形文字、签名放置、书签、撤销/重做、PNG/文本导出、幻灯片和 AES-256 加密副本。
- DOCX、ODT、PPTX、ODP 使用本机 XML/WPF 渲染，支持文字编辑、撤销/重做、打印和保留未修改包部件的同格式导出。复杂图表、动画和少见布局会降级显示。
- XLS、XLSX、XLSB、CSV、TSV、ODS 支持多表、查找、定位、单元格编辑、公式、撤销/重做、XLSX 和 CSV 导出。原有 XLSX 的未知包部件、图表、绘图和样式会保留。
- 图片支持 PNG、JPEG、JFIF、BMP、GIF、TIFF、ICO、WebP、AVIF、HEIC、SVG、PSD、TGA、JXL、JP2、DDS、PNM。支持帧播放、缩放、平移、旋转、翻转、裁剪、尺寸、色彩、标注、签名、遮盖、去背景、即时 Alpha、选区导出、EXIF/GPS、ICC 软打样、打印和接触表。
- 媒体支持 WAV、MP3、WMA、FLAC、AAC、M4A、OGG、Opus、MP4、MOV、WebM、WMV、AVI、MKV 等。支持进度、倍速、音量、字幕、全屏、截图、旋转、音视频区间裁剪和导出。
- EPUB、FB2、CBZ、旧版无 DRM MOBI 支持章节、漫画图片、字号和文本导出。RTF 可编辑，HTML/XHTML 使用安全的本地 FlowDocument 预览和源码编辑。
- OBJ、STL、PLY、GLTF/GLB、DAE、FBX、3DS、3MF、USD/USDA/USDC/USDZ 使用 AssimpNetter 和原生 WPF 3D。支持旋转、缩放、部件选择、材质预览、PNG 和 OBJ 导出。
- Windows 本地 OCR 支持已安装的中文和英文语言包。图片不会上传到网络。

## 授权和来源

液态玻璃着色器参考 native/Glass/README.md 中列出的 MIT 项目和 Apple 官方设计资料。第三方依赖的许可证随源码或发布包一同保留。PDFium、PDFsharp、Magick.NET、SharpVectors、AssimpNetter、SharpCompress、ExcelDataReader 和 OpenMcdf 的声明位于 native 及发布包的 licenses 目录。

Apple 的 Quick Look 功能清单和 Preview 功能清单用于交互对照。实现使用 Windows 原生窗口和 Shell COM，没有复制 Apple 的代码或资源。
