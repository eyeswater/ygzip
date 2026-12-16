# YGZip

Windows 上的压缩工具套件。一套内核，五种用法：三套图形界面、一个命令行、一个资源管理器右键后端。

![界面预览](assets/preview-light.png)

## 有什么

- **五个可执行**：`ygz-pro`（专业版）、`ygz-std`（标准版）、`ygz-lite`（轻量版）、`ygz`（命令行）、`ygzsh`（右键菜单后端）。
- **格式**：zip、7z、tar、tgz、gz、br，外加两个自研容器 `.rgc` 与 `.mbit`。日常用 zip / 7z；单个文本或日志用 `gz`（到处都能解）；文本语料想压得更小、或需要不解压直接取单个文件，用 `mbit`；`rgc` 是偏斜分布数据的实验编码 —— 后两者只有 YGZip 能解。
- **两条引擎路线**：zip / tar / gz / br 走纯 .NET 内置引擎，不需要外部程序；7z、加密包、分卷、RAR 解压复用 7-Zip 命令行（随包分发，未修改）。
- **本机优先**：不联网、不收集遥测、不写 HKLM、不设开机自启；配置与日志只落在 `%LOCALAPPDATA%\YGZip\`。
- **安装器**：单文件自包含（约 125 MB），默认装在第一块非系统固定盘（`D:\YGZip`），没有独立数据盘时退回用户目录；卸载会把目录连壳一起收干净。

## 目录

```
src/
  YGZip.Core/    引擎与格式路由（无界面依赖）
  YGZip.Cli/     命令行 ygz
  YGZip.Pro/     专业版界面（WPF）
  YGZip.Std/     标准版界面（WPF）
  YGZip.Lite/    轻量版界面（WinForms）
  YGZip.Shell/   右键菜单后端 ygzsh
  YGZip.Setup/   安装器（载荷以 embedded resource 打包）
docs/            设计文档：需求、API 契约、品牌与视觉规范、右键集成、缺陷记录
assets/          Logo、图标与图标生成脚本
scripts/         构建脚本
tests/
```

## 构建

需要 .NET 7 SDK（见 `global.json`），首次还原需要联网。

```powershell
# 五档产物 → dist\*
pwsh scripts\build-all.ps1

# 打安装载荷（自包含 publish + 打包 payload.zip）
python scripts\build_payload.py

# 打安装包 → dist\setup\YGZipSetup.exe
dotnet publish src\YGZip.Setup\YGZip.Setup.csproj -c Release -r win-x64 --self-contained true -o dist\setup
```

`build-all.ps1` 与 `build_payload.py` 不能并发（共享 `bin/obj`）。

## 文档

从 [`docs/00_文档索引.md`](docs/00_文档索引.md) 进；接口与后端分派规则见 [`docs/API契约.md`](docs/API契约.md)，改动记录见 [`docs/CHANGELOG.md`](docs/CHANGELOG.md)。

## 许可与致谢

第三方组件与分发要求见 [`docs/许可与致谢.md`](docs/许可与致谢.md)：SharpCompress（MIT）、7-Zip（LGPL，随包附许可全文）、自有 `minbit.dll`。

本项目自身代码采用 **MIT License**，全文见根目录 [`LICENSE`](LICENSE)。
