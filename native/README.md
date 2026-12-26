# ViewEverything 原生桌面版本

这是当前主线工程。它使用 .NET 10 WPF、Windows Shell COM、PDFium、Magick.NET 和系统图形管线，不使用 WebView2。

```powershell
./Build.ps1
```

输出是 `../release/ViewEverything-native.zip`。加 `-Install` 可安装到当前用户的本地程序目录。

## 主题

- 雾岚使用低对比度青绿色背景、左侧文件栏和短距离移动动画。
- Windows 使用 Fluent Light 资源、标题栏标签、四角较小的控件和动态溢出前的紧凑命令栏。
- 液态玻璃使用 WPF VisualBrush 取样和 GPU 像素着色器。边缘通过折射、色散、菲涅耳高光和阴影形成玻璃层。设置里的透明度只调整材料清晰度。空白页背景使用 `Tide.png`，提供高对比的真实折射内容。

液态玻璃的实现参考了 Apple 的 [Meet Liquid Glass](https://developer.apple.com/videos/play/wwdc2025/219/) 和 [Materials](https://developer.apple.com/design/human-interface-guidelines/materials)，着色器中移植的开源算法及 MIT 许可见 `Glass/README.md` 和 `Glass/LICENSE.webgl-apple-liquid-glass`。

## 查看器

PDF 支持 PDFium 原生渲染、缩略图、搜索、文本选择、表单、批注、页面拖拽重排、插入、删除、裁剪、打印、演示、撤销/重做、书签、图片和文本导出以及 AES-256 副本。

图片支持 WIC、Magick.NET 和 SharpVectors，包含缩放、平移、帧播放、裁剪、旋转、翻转、尺寸、色彩、标注、签名、遮盖、去背景、即时 Alpha、选区导出、EXIF/GPS、ICC 软打样和打印。

Office 支持 DOCX、ODT、PPTX、ODP 的原生 XML/WPF 预览、文本编辑、撤销/重做和保留未修改包部件的同格式导出。XLS、XLSX、XLSB、CSV、TSV、ODS 支持多表、查找、单元格编辑、公式、撤销/重做、XLSX 和 CSV 导出。

媒体支持原生 WPF 播放、进度定位、倍速、音量、字幕、全屏、截图、旋转以及 FFmpeg 音视频区间导出。快速预览支持音频/视频裁剪、范围播放和双端黄色裁剪柄。

EPUB、FB2、CBZ、旧版无 DRM MOBI 支持章节、漫画图片和字号。RTF 可编辑，HTML/XHTML 使用安全的本地 FlowDocument 预览和源码编辑。OCR 使用 Windows 本地语言包，不把图片上传到网络。

模型查看器使用 AssimpNetter 支持常见三角网格、OBJ、STL、PLY、GLTF/GLB、DAE、FBX、3DS、3MF、USD/USDA/USDC/USDZ。支持旋转、缩放、部件选择、材质预览和 OBJ/PNG 导出。

快速预览遵循 Finder Quick Look 的交互，包括单窗口、空格切换、多个选中项、左右浏览、索引表、全屏、播放、编辑与标记、共享和“打开”。主窗口支持多窗口、标签拖出、标签合并、标签重排和未保存编辑保护。
