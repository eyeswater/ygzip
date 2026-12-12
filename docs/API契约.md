# YGZip.Core 公共 API 契约（v2）

> **文档类型**：接口契约 ｜ **状态**：现行（v2，取代 v1） ｜ **最后校订**：2026-12-10 ｜ **适用**：net7.0 / x64
> **规则**：外壳项目只允许调用本文列出的成员，内核内部实现可自由演进。
> **v1 → v2 的最大变化**：`IArchiveEngine` 不再是 `SevenZipEngine` 独占，而是由一个 **`EngineRouter`** 统管五个后端。

---

## 1. 命名空间与装配

```csharp
using YGZip.Core;
```

```csharp
// 默认引擎：返回 EngineRouter（内置能力 + 探测到的 7z.exe）
IArchiveEngine engine = ArchiveService.CreateDefault();

// 强制只用外部 7-Zip（旧行为，v1 的等价物）
IArchiveEngine sevenOnly = ArchiveService.CreateSevenZip(string? sevenZipPath = null);

// 手动指定 7z 路径：路径不存在会立刻抛 FileNotFoundException，不会"假装可用"
var router = new EngineRouter(@"C:\Program Files\7-Zip\7z.exe");

// 7z 定位顺序：YGZIP_7Z 环境变量 → 程序目录 → Core 目录 → 系统安装 → PATH
string? exe = EngineLocator.FindSevenZip();
bool has = EngineLocator.HasSevenZip;
```

## 2. IArchiveEngine

```csharp
string Name { get; }
IReadOnlyCollection<string> CompressFormats { get; }   // 按后端实际可用性生成，不谎报
IReadOnlyCollection<string> ExtractFormats { get; }

Task<ArchiveInfo> ListAsync(string archivePath, string? password = null, CancellationToken ct = default);
Task<TestResult>  TestAsync(string archivePath, string? password = null, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default);
Task CompressAsync(IReadOnlyList<string> sources, string archivePath, CompressOptions options, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default);
Task ExtractAsync(string archivePath, ExtractOptions options, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default);
```

失败时抛 `ArchiveException (ExitCode, Output)`；找不到 7z 后端抛 `ArchiveException`（退出码 2）；
参数非法抛 `ArgumentException`；文件缺失抛 `FileNotFoundException`。

### 2.1 五个实现

| 实现 | `Name` | 负责 | 前置条件 |
|---|---|---|---|
| `ManagedEngine` | 内置 | zip / tar / tgz / gz / br / deflate（自研 USTAR，含 GNU LongLink、ustar prefix、CRC32 校验） | 无 |
| `CodecEngine` | 内置编解码 | `.rgc`（RGC 递归分组编码，v2 容器带 CRC32） | 无 |
| `MinBitEngine` | `MinBit 4.0.1` | `.mbit`（Bitwise Context Mixing，官方 `minbit.dll`） | 同目录存在 `minbit.dll`，否则自身不可用、路由自动跳过 |
| `ManagedSevenZipEngine` | 内置 7z | `.7z` 读（SharpCompress）/ 写（`SevenZipWriter`，solid LZMA） | 无；**不支持加密/分卷/加密头/LZMA2** |
| `SevenZipEngine` | 7-Zip | 7z/rar/bz2/xz/cab/iso/wim/msi 等，含加密、分卷、加密文件名 | 找到 7z.exe |

### 2.2 路由决策（`EngineRouter.Pick` / `PickByPath`）

| 场景 | 决策 |
|---|---|
| 扩展名或 `-t` 为 zip/tar/tgz/gz/gzip/br/deflate | `ManagedEngine` |
| `.rgc` / `.mbit` | 对应编解码引擎；`minbit.dll` 缺失时如实报不可用 |
| `.7z` | 有 7z.exe 优先外部（算法/加密/分卷最全），否则内置托管引擎 |
| zip 且**中央目录里任一条目 flag bit0 = 1**（加密） | 强制外部 7z |
| 无扩展名 | 读魔数兜底：`PK`→zip、`1F 8B`→gzip、`MBIT`→mbit、`7z²`→7z、`Ra`→rar |
| 其余 | 必须外部 7z，缺失则抛带中文指引的 `ArchiveException` |

### 2.3 加密的安全契约（v2 新增，务必遵守）

```csharp
// 带口令压 zip：没有 7z 后端 → 抛异常，绝不产出明文包
// 带口令压 tar/gz/br/rgc/mbit：这些格式本身不加密 → 直接拒绝
// 7z + 口令/分卷/加密头：没有 7z 后端 → 抛异常
```

这条是 v1 的重大缺陷修复：v1 会把口令丢掉、照样写一个明文包，用户以为加密了其实没有。

### 2.4 线程语义（v1.1 新增，重要）

- 四个方法返回的 `Task` **一律在线程池执行**：`EngineRouter` 内部统一用 `Task.Run` 包装，
  因为内置后端的实现体是同步的。调用线程（GUI 里就是 UI 线程）在调用瞬间即返回。
- 调用方**必须 `await`**，禁止 `.Result` / `.Wait()`——那等于把异步又变回阻塞，
  而且会与 `SynchronizationContext` 互锁。v1.0.0 的"压缩时窗口未响应"就是这么来的。
- 直接 `new ManagedEngine()` / `new ManagedSevenZipEngine()` 而不经路由时，
  **同步与全内存语义不变**；UI 场景不要这样用，除非自己套 `Task.Run`。
- `CancellationToken` 会同时传给 `Task.Run` 和底层引擎；7z 后端收到取消会 kill 子进程。

## 3. 数据契约

```csharp
CompressOptions {
    string Format = "7z";     // 7z|zip|tar|gz|bz2|xz|tgz|wim|br|deflate|rgc|mbit
    int Level = 5;            // 0..9
    string? Method;           // 7z→LZMA2/LZMA；zip→Deflate/Deflate64/BZip2/Copy
    bool Solid = true;        // 仅 7z
    long VolumeSizeBytes;     // 0=不分卷
    string? Password;         // zip AES-256（仅 ASCII）/ 7z AES-256
    bool EncryptHeaders;      // 7z -mhe=on
    int Threads;              // 0=自动
    bool StoreFullPaths = true;
    List<string> ExtraArgs;   // 只读集合，直通 7z 开关
}

ExtractOptions {
    string DestinationDirectory;   // 空则解到压缩包同级
    string? Password;
    OverwriteMode Overwrite = Ask; // 引擎层把 Ask 当 Skip；UI 必须先解析
    bool KeepDirectoryStructure = true;
    bool RestoreAttributes = true;
    List<string>? IncludePatterns;
    List<string>? ExcludePatterns;
    int? LegacyCodePage;           // 旧 zip 中文名可传 936
    int Threads;
    List<string> ExtraArgs;
}

ArchiveInfo { string ArchivePath, Format; long PhysicalSize, HeadersSize; bool Solid, HeaderEncrypted, HasPassword;
              string? Method, Comment; IReadOnlyList<string> Volumes; IReadOnlyList<ArchiveEntry> Entries; }

ArchiveEntry { string Path; bool IsDirectory; long Size, PackedSize; DateTime? Modified;
               string? Crc, Attributes, Method; bool Encrypted; long? BlockIndex; }

ProgressInfo { ProgressPhase Phase; double Percent; string? CurrentFile; long ProcessedBytes, TotalBytes; string? Message; }
TestResult   { bool Ok; string Output; IReadOnlyList<string> Errors; long ElapsedMilliseconds; }

enum OverwriteMode { Ask, Overwrite, Skip, Rename }
enum ProgressPhase { Scanning, Compressing, Extracting, Testing, Finalizing }
```

## 4. 工具

```csharp
string ArchiveService.GuessFormat(string path);              // .tar.gz → "tgz"
bool   ArchiveService.IsArchive(string path);                // 含魔数探测
bool   ArchiveService.CanCompressTo(string format);          // 查探测单例的真实能力
string ArchiveService.SuggestExtractDirectory(string archivePath, string? baseDir = null);
string ArchiveService.SuggestArchivePath(IReadOnlyList<string> sources, string format = "zip");
CompressOptions ArchiveService.DefaultsFor(string format);
ExtractOptions  ArchiveService.DefaultsForExtract(string archivePath, string? destination = null);

string PathUtil.WithLongPathPrefix(string path);   // 本地 \\?\ ；UNC 自动用 \\?\UNC\
bool   PathUtil.IsInside(string root, string child); // 防 Zip Slip
string PathUtil.UniquePath(string desiredPath);      // (1)(2) 自动改名
string PathUtil.EnsureDirectory(string path);
string PathUtil.NormalizeSource(string path);
```

## 5. 路径与便携模式（`AppPaths`）

```csharp
static class AppPaths {
    bool   IsPortable { get; }        // exe 旁有 ygzip.portable，或 YGZIP_PORTABLE=1
    string BaseDirectory { get; }     // exe 所在目录（单文件下也正确）
    string ConfigDirectory { get; }   // 安装版 %LOCALAPPDATA%\YGZip；便携版 <exe>\config
    string LogDirectory { get; }      // ConfigDirectory\logs
    string ConfigFile(string name);
    string LogFile(string name);
}
```

## 6. 自研容器格式

### 6.1 `.rgc`（RGC 递归分组编码）

- 上游：`github.com/mykola-ponomarenko-ua/rgc` v0.1.2，MIT，逐行移植为 C#。
- 头部 16 字节（魔数、容器版本、原始长度；**v2 起含原数据 CRC32**），v1 老包仍可读。
- 限制：原长上限 900 MB；全内存处理，超过 200 MB 会明确拒绝。
- 注意：RGC 本身是纯熵编码，没有校验位，所以 v2 才在容器层补 CRC。

### 6.2 `.mbit`（MinBit）

- 上游：`github.com/NeiH4207/minbit` v4.0.1，MIT，通过 `minbit.dll` 的 C11 ABI 调用
  （`minbit_compress_alloc` / `minbit_decompress_alloc` / `minbit_inspect_header` / `minbit_free`）。
- 头部 16 字节：`format_version` / `level` / `max_block_size` / `original_size_hint`，只读 4 KB 就能列表。
- 限制：单文件、全内存，上限 1.5 GB；中文路径靠 `GCHandle` 固定缓冲区绕开原生 API 的 `char*` 编码问题。
- 与官方 CLI **双向互通**：各自解对方生成的文件，字节一致。

## 7. 已验证行为（2026-12-10 实测 + 原 QA 记录）

- 7z / zip / tar / tgz / gz / bz2 / xz 往返通过；中文名与中文目录名还原正确。
- 加密 7z（含 `-mhe`）：对口令可列目录，错误口令抛 `ArchiveException`；7z 格式支持中文口令。
- **zip AES-256：口令必须 ASCII**（`-mem=AES256 -mm=Deflate`）。非 ASCII 主动抛 `ArgumentException`。
  无口令可 `ListAsync`，无口令解压抛 `ArchiveException`。
- zip 条目名一律正斜杠，Python `zipfile` 可正常读取（外部裁判验证）。
- CRC：zip 逐条校验；tar 逐块验头 checksum；tgz 靠 `GZipStream` 尾部 CRC；破坏后 `TestAsync` 必须失败。
- tar：253 字节长名往返一致；能读 Python `tarfile` 造的 GNU LongLink 外部包。
- 进度：`ProgressInfo` 由 `-bsp1` 行解析（100 MB 实测 14 次回调）。
- 分卷：`VolumeSizeBytes=1MB` → `*.7z.001..004`，从 `.001` 解压全部还原。
- 覆盖策略 Skip / Overwrite / Rename 已实测（Rename 走 `PathUtil.UniquePath`）。
- 长路径：289 字符源目录 → 还原 303 字符路径成功；UNC 走 `\\?\UNC\`。
- 内置 7z 写入：产物可被 7-Zip 26.02 识别为 LZMA2 并测试通过。
- 2026-12-10 复测：`dotnet build` 0 error / 6 warning；`QaCore` 37 通过 / 1 陈旧断言失败 / 1 跳过。

## 8. 明确不做（本版）

- 不写 HKLM、不要管理员权限；右键菜单全部走 HKCU。
- 不内置 RAR 压缩（上游许可限制，只读解压）。
- 不引入 Node/Electron/WebView 运行时。
- 不实现 zip 加密写入（内置引擎）；需要加密强制走 7z。
- 不实现 7z 的加密/分卷/加密头写入（内置写入器只做普通 solid LZMA）。

---

## 相关文档

- [开发者指南](开发者指南.md) · [需求梳理表](需求梳理表.md) · [缺陷修复_2026-12-09](缺陷修复_2026-12-09.md)
- [依赖与安装器_2026-12-09](依赖与安装器_2026-12-09.md) · [右键集成](右键集成.md) · [CHANGELOG](CHANGELOG.md)

## 修订记录

| 日期 | 版本 | 改动 |
|---|---|---|
| 2026-12-08 | v1 | 初稿并冻结：只有 `SevenZipEngine` 一个实现 |
| 2026-12-10 | v2 | 第三方复读校订：补 `EngineRouter` 与五个后端、路由决策表、加密安全契约、`.rgc` v2 与 `.mbit` 容器说明、`CreateSevenZip`、能力列表真实性；更新已验证行为与实际构建/测试数字 |
