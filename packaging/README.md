# Windows 安装器

使用 [Inno Setup 6.7](https://jrsoftware.org/inno-setup/downloads) 或更新版本。在仓库根目录用 PowerShell 7 运行以下命令。

```powershell
./native/Build.ps1
./packaging/Build-Installer.ps1 -Source "$PWD/native/obj/native-package" -Output "$PWD/native/release" -Version 1.0.1
```

脚本从标准安装目录或 PATH 查找 ISCC.exe，也可以通过 `-Compiler` 指定路径。通过 `-ChineseMessages` 指定[简体中文语言文件](https://jrsoftware.org/inno-setup/translations)可加入中文向导。

生成的 `ViewEverything-Setup-x64.exe` 按当前用户安装，可选安装目录、开始菜单、桌面快捷方式和登录时启动。首次安装默认关闭自启。卸载时清理程序文件、快捷方式以及指向该安装位置的自启项和文件关联，保留个人设置、历史记录和文档。
