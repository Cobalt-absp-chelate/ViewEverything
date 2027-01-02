# ViewEverything

在 Windows 上查看和编辑文档、图片、表格、音视频与三维模型。把文件拖进窗口，或在资源管理器和桌面选中文件，按空格预览。按左右方向键切换，再按空格收起。

## 下载

适用于 Windows 10 2004 及以上版本和 Windows 11 x64。两个版本都包含 .NET 桌面运行时。

- [安装版](https://github.com/Cobalt-absp-chelate/ViewEverything/releases/latest/download/ViewEverything-Setup-x64.exe) 可选择安装位置、开始菜单、桌面快捷方式和开机自启。安装后可在 Windows「打开方式」中选择 ViewEverything。
- [便携版](https://github.com/Cobalt-absp-chelate/ViewEverything/releases/latest/download/ViewEverything-Portable-x64.zip) 解压到任意文件夹，运行 ViewEverything.exe。

在「设置 → 快速预览」里可更改快捷键和开机自启。开启自启后，登录 Windows 时程序会在托盘运行。要通过双击打开文件，在「设置 → 文件与窗口」里选择「打开 Windows 设置」，指定默认文件类型。

## 界面和窗口

首页与托盘按需加载组件。关闭所有窗口后，开启快速预览的程序会在空闲 15 秒后切回轻量托盘。适合窗口显示的大图优先加载缩放画面，放大、编辑、识别和导出使用原始分辨率。

- 雾岚使用青绿色背景、左侧文件栏和短距离移动动画。
- Windows 使用 Fluent Light、标题栏标签和紧凑命令栏。
- 液态玻璃使用悬浮工具栏和可调折射效果。在「外观与个性化」中拖动玻璃滑块，实时调整透明度。点击绿色按钮进入全屏，把鼠标移到屏幕顶边可显示窗口按钮。按 Esc 或 F11 退出全屏。
- 多个文件可用标签或独立窗口打开。拖动标签可排序、拆分窗口或合并文件。
- 快速预览支持多选、连续切换、索引表、全屏、自动播放、编辑、标记和共享。连续按方向键可跨过多份文件，按空格可取消正在加载的预览。

## 内容识别

拖放、双击和空格预览共用一个识别器。程序先读取文件头，再根据容器目录、编码和文本结构选择查看器。扩展名用于 Windows 文件关联。在主窗口和快速预览中，点「更多 → 查看方式」可切换自动渲染、纯文本和十六进制。后两项读取磁盘上的原文件，切回自动渲染时保留编辑内容。

## 压缩包

支持 ZIP、7z、RAR4、RAR5、TAR、GZ、BZ2、XZ、Zstandard、LZ4、CAB、CPIO、DEB、RPM、ISO 等。通过路径栏逐级浏览，输入关键字可跨文件夹搜索。

- 空格预览展示目录和搜索结果，最多列出 10,000 项。点击「打开」可在主窗口继续浏览当前目录。
- 「一键解压」在原文件旁创建同名文件夹。「解压到…」可自选位置，也可以选中多个文件或目录后提取。
- 加密目录和加密文件按需询问密码。批量解压保留目录结构，遇到重名文件会停止并提示。

## 格式和功能

- 拓竹 Bambu Studio 和 OrcaSlicer 的 3MF 工程可按打印盘切换模型、切片路径和内嵌预览图。模型可按对象显示耗材颜色。
- 3D 打印支持 STL、AMF、3MF 组合模型和切片包。打印模型以 Z 轴为高度，支持正视、俯视和右视。左键旋转，右键或中键平移，滚轮以指针为中心缩放，双击复位。点击左下角的 X、Y、Z 可平滑切换至对应轴的正向视角。右下角显示每格尺寸，随缩放自动调整。STL、OBJ 等无单位模型可点击读数指定单位。右下角可分别开关网格和坐标轴，导出的图片和模型保留原始内容。G-code 按层显示打印路径，可查看圆弧、层高和尺寸，支持缩放、平移和切层。
- draw.io 支持 XML 和压缩页面、形状、文字、连线、多页切换和 PNG 导出。
- Markdown 默认排版显示标题、引用、代码块、表格、任务列表、脚注与本地图片。长文档按区段加载，4 MiB 以内支持源码编辑。

- 文本、代码和日志支持 UTF-8、UTF-16、UTF-32、GB18030、查找、源码编辑和 JSON 格式化。大文件按需读取。旧版 DOC 可提取正文。
- PDF 使用 PDFium 原生渲染，支持缩略图、目录、搜索、文本选择、表单、复制、打印、缩放、旋转、页面拖拽重排、插入、删除、裁剪、批注、高亮、下划线、删除线、手绘、图形文字、签名放置、书签、撤销/重做、PNG/文本导出、幻灯片和 AES-256 加密副本。
- DOCX、ODT、PPTX、ODP 使用本机 XML/WPF 渲染，支持文字编辑、撤销/重做、打印和保留未修改包部件的同格式导出。
- XLS、XLSX、XLSB、XLSM、Excel 模板、CSV、TSV、竖线及分号分隔表、JSONL、NDJSON、DBF、ODS、OTS、FODS 支持多表、查找、定位、单元格编辑、公式、撤销/重做、XLSX 和 CSV 导出。原有 XLSX 的未知包部件、图表、绘图和样式会保留。
- 图片支持 PNG、JPEG、JFIF、BMP、GIF、TIFF、ICO、WebP、AVIF、HEIF、HEIC、HIF、SVG、PSD、TGA、JXL、JP2、DDS、PNM。支持帧播放、缩放、平移、旋转、翻转、裁剪、尺寸、色彩、标注、签名、遮盖、去背景、即时 Alpha、选区导出、EXIF/GPS、ICC 软打样、打印和接触表。
- 相机照片使用内置 LibRaw 解码，支持 DNG、CR2、CR3、NEF、ARW、RAF、RW2、ORF 等格式。可在主窗口和快速预览中查看照片。
- 照片支持嵌入式 ICC、Display P3、Adobe RGB、ProPhoto RGB 和 BT.2020。HEIF 和 AVIF 可读取 NCLX。图片信息显示源色彩空间与转换方式。
- 视频内置 FFmpeg，支持 H.264、H.265、AV1、VP9 和长 GOP 定位。视频预览上限为 1920 × 1080、60 帧/秒，截图与导出使用源视频尺寸。HDR PQ 和 HLG 通过色调映射显示在 SDR 画布上。
- 媒体支持 WAV、MP3、WMA、FLAC、AAC、M4A、OGG、Opus、MP4、MOV、WebM、WMV、AVI、MKV 等。支持进度、倍速、音量、字幕、全屏、截图、旋转、通过 FFmpeg 裁剪和导出音视频片段。
- EPUB、FB2、CBZ、旧版无 DRM MOBI 支持章节、漫画图片、字号和文本导出。RTF 可编辑，HTML/XHTML 使用安全的本地 FlowDocument 预览和源码编辑。
- OBJ、STL、PLY、GLTF/GLB、DAE、FBX、3DS、3MF、USD/USDA/USDC/USDZ、X3D、AC3D、DXF 三维面、IFC、ASE、LWO、MS3D 等模型使用 AssimpNetter 和原生 WPF 3D。支持旋转、缩放、部件选择、材质预览、PNG 和 OBJ 导出。
- Windows 本地 OCR 支持已安装的中文和英文语言包。

## 开发与授权

查看[构建与测试](native/README.md)、[安装器打包](packaging/README.md)和[玻璃着色器来源](native/Glass/README.md)。FFmpeg、ffprobe 版本、源码和编译选项见[媒体组件说明](packaging/MediaRuntime.md)。7-Zip、NAudio 等组件的许可随发布包放在 licenses 和 media/licenses 目录。
