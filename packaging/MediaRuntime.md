# FFmpeg 媒体组件

ViewEverything 通过独立进程调用 FFmpeg 和 ffprobe。FFmpeg 版权归 FFmpeg 开发者所有。本包采用 [FFmpeg-Builds 的 Windows x64 LGPL 共享构建](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-12-31-12-43)，版本为 n8.1.4-54-gc9f829d653-20261231。随附程序和动态库保持上游原样，可以用接口兼容的版本替换。

程序按 GNU LGPL 第 3 版或后续版本发布。许可全文见同目录的 COPYING.LGPLv3 和 COPYING.GPLv3，编译选项见 FFmpeg-build.txt。使用者可以按许可修改、重建和调试这些媒体组件。

- [FFmpeg 源码](https://github.com/FFmpeg/FFmpeg/tree/c9f829d6537c35a5754b54464cc884e3ad4b69ac)
- [构建脚本与补丁](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/f9657781b2b015692f7de1cbb54cb5a8301eb323)
- [第三方库来源、版本与构建配方](https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/f9657781b2b015692f7de1cbb54cb5a8301eb323/scripts.d)
- [FFmpeg 许可与再分发说明](https://ffmpeg.org/legal.html)

## 打包

在仓库根目录使用 PowerShell 7 运行下列命令。发布时将 FFmpeg-8.1.4-Source.zip 放在安装包和便携包旁边。它包括上游 FFmpeg 源码、构建配方、补丁、编译配置和许可证。依赖项通过构建配方中指定的来源获取，单独再分发时请核对所用第三方库的许可和对应源码要求。

```powershell
./packaging/MediaRuntime.ps1 -Destination "$PWD/native/obj/native-package/media" -SourceArchive "$PWD/native/release/FFmpeg-8.1.4-Source.zip"
```

下载缓存位于 `%LOCALAPPDATA%\ViewEverything-Tools\FFmpeg-8.1.4`。脚本逐项校验 SHA-256，支持使用 `-Offline` 复用缓存。构建归档的脚本位于 FFmpeg-Builds 源码根目录，在上游文档指定的 Bash 和 Docker 环境中使用 `./makeimage.sh win64 lgpl-shared 8.1` 和 `./build.sh win64 lgpl-shared 8.1`。构建时将 FFmpeg 源码固定为上列提交。
