# YGZip CHANGELOG

## v1.3.0 · 2026-12-17（稳定性版）

### 压缩
- **原子写入**：先写同目录的 `.文件名.<8位十六进制>.ygztmp` 临时文件，成功才换成正式文件名；中途失败/取消不会留下半截压缩包，失败残渣自动清理。分卷压缩会在换名前清掉旧分卷。
- **压缩前校验**：空源、路径不存在、目标不是目录、目标就是源文件本身、格式不支持（`CompressFormats` 之外）都在动手前给出中文报错；源路径首尾空格/引号自动去掉。
- **文件被占用**：`IOException` 统一翻译成"文件被其他程序占用"的提示，不再抛英文堆栈。
- **7-Zip 引擎退出码**：之前只拦 `>1`，`exit 1` 被当成功（实际是 WARNING，包可能是坏的）。现在 `exit≠0` 一律报错，并摘出 7-Zip 输出里的 WARNING/ERROR 行（最多 3 行）。
- **zip/tar 重名条目**：同名文件第二次出现自动改名为 `name (2).txt`，不再整个压缩失败。
- **时间戳越界**：1980 年以前/2107 年以后的文件时间会被夹到 zip 能表示的范围内（旧实现遇 1975 年的 mtime 直接抛异常）。
- **空目录**：只选空文件夹也能压，解出来目录还在。
- **自己压自己**：压缩源目录里放着的目标包本身不会再被打进包里（zip/tar 与内置 7z 两条路径都排除）。
- **gzip 只压单文件**：多选/目录压 gz 会被明确拒绝，不再悄悄压出一个只能解出第一个文件的 gz。
- **压缩级别生效**：6 档映射到引擎真实参数（仅存储=Store、最快/快速=Fastest、标准=Optimal、较高/极限=SmallestSize），br 也按级别走。

### 解压
- **原子解压**：zip/tar/单文件容器与 br/rgc/mbit 都先写 `.ygzpart` 再改名；CRC 校验失败的文件不落地，不会留下坏文件冒充解压成功。
- **GBK 中文名 zip**：扫描 ZIP 中央目录，文件头没有 UTF-8 标志位（0x800）且名字不是合法 UTF-8 时按 GB18030 解码，老中文 zip 不再乱码（ZIP64 不猜）。
- **截断/损坏检测**：tar 缺结束块、头或数据提前 EOF、tar.gz 数据流不完整、CRC 不符都会报"tar 压缩包不完整/被截断"之类的中文错误，不再解出半截文件；tar 7z 也补上 `exit 1` 报错。
- **单文件容器（gz/br/deflate/rgc/mbit）**：解压目录直接是源文件所在目录，不再偏套一层 `x\y`；默认压缩名保留原文件名+原后缀（`report.pdf` → `report.pdf.gz`）。
- **zip 外壳的非压缩包**：docx/xlsx/pptx/epub/apk/jar/nupkg/vsix/xps/kmz/ipa/whl/crx 等不再被当成压缩包"打开"，拖进来会按普通文件走压缩；仅对无扩展名文件嗅探魔数。

### 界面（Pro / Std）
- **Pro 解压到…**：换成现代文件夹选择器；目标目录非空时询问「是=覆盖 / 否=重命名 / 取消」，不再静默覆盖旧文件。临时工作目录放在压缩包同目录，不落 C 盘。
- **Pro 拖放**：窗口与首页虚线框共用同一个拖放入口并设置 `Handled`，修掉拖到虚线框时冒泡触发两次（弹两个保存框/排两个任务）的问题。
- **Pro 哈希**：SHA-256 / MD5 改为后台分块流式计算，大文件不再卡死界面。
- **Pro 删除条目**：单条目/加密包拒绝删条目；重建时校验解压路径不越界。
- **Pro 保存**：后缀不可压缩（`.rar` 或手滑打成 `.zpi`）时自动改存 `.zip` 并补后缀，不再写出一个打不开的假包。
- **Pro 关窗**：有任务在跑时关闭窗口会先取消任务。
- **Std 添加文件**：改为「解到临时目录 → 加入新文件 → 原子重写原包」，不再把原压缩包自己压进自己；单文件容器/加密包明确拒绝追加。
- **Std 压缩对话框**：格式列表取自引擎实际能力（没有 7z.exe 就不出现 7z），文件夹选择换现代选择器。
- **各对话框统一归属主窗口**（不再跑到后面/丢焦点）。

### 启动速度
- 去掉 Pro 启动时重复解析一遍 `Light.xaml`（App.xaml 里的初始合并与 `ApplyTheme` 二选一）。
- 三个 GUI/CLI 打开 `PublishReadyToRun`，发布产物启动时少做一次 JIT。

### 版本
- 1.2.0 → 1.3.0（七个项目与安装器）。

### 验证（2026-12-17 本机）
- CLI 回归 9 项全过：源目录含目标包、7z 替换、1975 时间戳、GBK zip 中文名、截断 tar、重名条目、被占用文件、mbit 往返、zip 替换。
- Pro GUI（UIA 自动化）：新建压缩包（加文件→下一步→保存→完成）、带参打开压缩包、解压到（文件夹选择器）全通。
- Pro 拖放（WPF Drop 事件注入，等效验证）：拖入单个 zip 直接打开并列出条目；拖入两个 txt 弹出保存框→压缩完成，产物 228 B、2 个文件。
- Std 冒烟：带参打开 zip 正常显示条目与状态栏。
- 未重测：真鼠标 OLE 拖放（会话锁屏无法驱动鼠标）、Lite 逐项回归、Win10 实机。

## v1.2.0 · 2026-12-12（压缩选项面板版）

### 新增
- **Pro 的压缩参数面板**：新建压缩包窗口里直接选格式与级别，不再先跑设置页。格式列表来自引擎实际能力（没有 `7z.exe` 时不出现 7z）；级别六档：仅存储 / 最快 / 快速 / 标准 / 较高 / 极限。
- 7z **固实压缩**开关进了面板；切成非 7z 格式时自动置灰并给出原因，避免"勾了却没生效"。
- 面板里选 7z、保存时却改后缀成 `.zip`：以真实后缀为准，级别保留、固实自动关闭。
- 拖放压缩走同一套参数（没有面板时退回设置页默认格式）。

### 兼容性说明
- 目标仍是 `net7.0-windows` + 自包含 win-x64，对应 Windows 10 1607 及以上。
- Win10 没有 Mica 与圆角：DWM 调用失败被吞掉，窗口退回纯色背景；图标全部是矢量 Path，不依赖 Win11 的 Segoe Fluent Icons，Win10 不会出现豆腐块。
- 当前**没有 Win10 实机**，以上结论来自目标框架支持矩阵与代码审查，未实测。

### 版本
- 1.1.0 → 1.2.0（七个项目与安装器）。
## v1.1.0 · 2026-12-10（实机反馈修复版）

### 崩溃与卡死（P0，用户实机反馈）
- **修掉"压缩时崩溃"的第一因：全内存 7z 写入**。`ManagedSevenZipEngine` 把所有文件 `ReadAllBytes` 进内存再压，GB 级文件必然 OOM、进程被系统杀掉。现在压缩前先统计总量，超过 **512 MB** 直接抛中文 `ArchiveException`（退出码 3），提示改用 zip 或安装 7-Zip。实测 2 GB 视频 0.2 秒拒绝、无产物、无崩溃。
- **修掉"压缩时窗口冻结"：路由层统一挪到线程池**。`ManagedEngine` / `CodecEngine` / `MinBitEngine` / `ManagedSevenZipEngine` 的实现体都是同步的（`return Task.CompletedTask`），GUI 在 UI 线程 `await` 会把窗口整段冻住，Windows 标"未响应"，用户只能强杀。`EngineRouter` 的 `ListAsync / TestAsync / CompressAsync / ExtractAsync` 全部改为 `Task.Run` 执行；`ManagedEngine.CompressAsync` 另加一层自兜底。五个外壳（CLI/Lite/Std/Pro/Setup）自动受益。
- 发布包恢复**随包附带 7z.exe**（`build-all.ps1` 本来就会带，但旧安装目录 `D:\YGZ` 里缺失），减少落到内置引擎的概率。

### 文件夹压缩（P0，用户实机反馈）
- 三个 GUI 原先都只有 `OpenFileDialog`，结构上根本选不到目录。现在：
  - **Std**：压缩对话框拆成「添加文件…／添加文件夹…」两个入口，可多轮追加、去重。
  - **Pro**：新增 `SourceWindow`（添加文件／添加文件夹／移除选中），"新建压缩包"改走它；不合格格式的回退从 `7z` 改为 `zip`（没有 7z.exe 时 7z 必炸）。
  - **Lite**：新增 `SourceSheet`（同样三个按钮），替换原来的裸 `OpenFileDialog`。
- 三个入口都支持**多轮追加 + 去重 + 移除**，不再"只能选一个文件"。

### 资源 / 环境
- `scripts/build_payload.py` 的 SDK 路径不再写死 `F:\dotnet\dotnet.exe`，缺失时自动回退到 PATH 里的 `dotnet`。
- 版本号 1.0.0 → **1.1.0**。
- `D:\YGZ` 安装目录已用新构建覆盖（含 7z.exe），无需重装即可验证。

### 验证（2026-12-10 实机）
- `dotnet build YGZip.sln -c Release`：**0 error / 6 warning**（全部是 `System.Text.Encoding.CodePages 10.0.0` 不支持 net7.0 的传递依赖警告）。
- 2 GB 视频 → zip：2030 MB / 182 秒，进度正常，`t` 通过（36.6 秒）。
- 412 MB 文件夹 → zip：412.3 MB / 37 秒。
- 无 7-Zip 环境（清空 ProgramFiles 与 PATH）：`info` 显示"7z 后端：未找到"，压 2 GB 到 7z 被明确拒绝。
- 内置 7z 小文件：生成 1.3 MB，官方 7-Zip 26.02 读作 `LZMA2:21` 且 `t` 通过。
- GUI 实机（Pro）：点"新建压缩包" → 添加文件 → 下一步 → 保存 → 压缩完成，进程存活、产物 1.3 MB、`t` 通过。

### 已知遗留（未变）
- Win11 一级右键菜单（MSIX 稀疏包）仍未产出，需要签名/开发者模式。
- ~~Pro 的压缩仍使用默认选项，没有完整选项面板（格式/级别走设置页）~~ → **v1.2.0 已修**。
- `.NET 7` 已 EOL；`System.Text.Encoding.CodePages` 的 6 条警告只能靠锁版本或升 net8 消除。

## v1.0.0 · 2026-12-08（接续完成版）

### 内核 / CLI
- Core 冻结 API 通过全部 QA（7z/zip/tar/tgz/gz/bz2/xz 往返、中文名、AES、分卷、长路径、损坏检测）。
- CLI 补齐 `Program.cs` 主入口（原先只有 `Hello, World!` 占位）：命令分发、Ctrl+C、退出码、异常分层、7z 风格与人类友好风格全部接通。
- 新增 6 个 shell 动词：`shell-compress` / `shell-extract-here` / `shell-extract-to-folder` / `shell-extract-multi` / `shell-add-to` / `gui-add`；失败写 `%LOCALAPPDATA%\YGZip\logs\shell.log`。

### GUI
- Std（WPF）：从空壳补齐完整界面——菜单栏、工具栏、目录树、7 列文件列表、状态栏、进度对话框；打开/新建/添加/解压/测试/删除/查看/拖拽/命令行参数/设置持久化全部接 Core。
- Pro（WPF）：从空壳补齐自绘无边框窗口（WindowChrome + DWM Mica/圆角尝试）、五页侧边栏导航（压缩包/最近打开/工具/设置/关于）、浅色/深色/跟随系统主题、批量解压、SHA-256/MD5 计算、引擎诊断。
- Lite（WinForms）：界面由前序会话完成；本轮修掉其遗留的三个编译警告（`Clear()` 隐藏成员、空引用解引用、manifest DPI 与分析器冲突），并补 `ApplicationHighDpiMode=PerMonitorV2`。

### 右键 / 脚本
- 补齐 `scripts/install.ps1` / `scripts/uninstall.ps1`（HKCU only，支持 `-WhatIf`、备份回滚、可选重启 explorer）。
- 新增 `docs/右键集成.md`：完整注册表键树、双轨方案、故障排查。
- 修复 `scripts/build-all.ps1`：显式 `Set-Location $root`，避免 `global.json` 未生效误用 SDK 10（缺运行时 10.0.8）导致发布失败。

### 验证
- 六个项目 `dotnet build -c Release`：0 error / 0 warning。
- `build-all.ps1` 发布成功，dist 五档齐全。
- CLI `a/l/t/x` 全流程中文名往返通过；shell 五个动词实测通过；`ygzsh status` / `install --dry-run` 正常。
- 未执行真实右键注册表安装（避免改动用户系统），`self-test` 因此按设计报告「注册表 0/19」。

### 已知遗留
- Win11 一级菜单（MSIX 稀疏包 + IExplorerCommand）未产出，需签名/开发者模式。
- ~~Std 的新建压缩包对话框只能选文件，选文件夹需手工粘贴路径~~ → **v1.1.0 已修**，三个 GUI 都能选文件夹；Pro 的压缩仍使用默认选项，无完整选项面板。
- GUI 未做屏幕截图级视觉验证（避免弹窗打扰用户）。
