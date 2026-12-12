"""把 5 个应用以自包含方式发布到同一个扁平目录，压成 payload.zip。

为什么必须扁平：
  自包含的 apphost 只在 exe 所在目录（及其子目录）找依赖 DLL，不会向上找。
  所以「把共享 runtime 抽到顶层、安装时再复制到各组件目录」这种省体积的
  做法是行不通的 —— 复制对了能跑，但多一层目录就可能找不到。

扁平目录的好处：
  5 个应用发到同一目录，运行时 DLL（.NET + WPF + WinForms，约 145MB）
  文件名相同、内容相同，后发布的直接覆盖先发布的，最终只剩一份。
  体积是 145MB + 各应用自身几 MB，而不是 5 × 145MB = 725MB。

用法：
    python build_payload.py
"""
import os
import shutil
import subprocess
import time
import zipfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
# 原机器把 SDK 解在 F:\dotnet。换机器后 F: 可能是 U 盘，所以自动回退到 PATH 里的 dotnet。
DOTNET = r"F:\dotnet\dotnet.exe"
if not os.path.exists(DOTNET):
    DOTNET = shutil.which("dotnet") or "dotnet"
STAGE = os.path.join(ROOT, "artifacts", "payload-stage")
# 临时发布目录必须放在 STAGE 之外：放在里面会被打包脚本当成组件内容扫进 zip。
# 而且必须每个应用一个独立目录 —— 复用同一个目录会让后发布的 exe
# 污染前一次的结果（第一版就是这么踩的，zip 里多出 5 个 exe）。
TMP_ROOT = os.path.join(ROOT, "artifacts", "payload-publish")
OUT_ZIP = os.path.join(ROOT, "src", "YGZip.Setup", "payload", "payload.zip")

# (csproj, 约定的 exe 名, 发布产物里的 exe 名)
# 第三个值必须和 csproj 的 AssemblyName 一致，脚本靠它精确定位主 exe。
TARGETS = [
    (r"src\YGZip.Pro\YGZip.Pro.csproj",     "ygz-pro.exe",  "YGZip.Pro.exe"),
    (r"src\YGZip.Std\YGZip.Std.csproj",     "ygz-std.exe",  "YGZip.Std.exe"),
    (r"src\YGZip.Lite\YGZip.Lite.csproj",   "ygz-lite.exe", "ygz-lite.exe"),
    (r"src\YGZip.Cli\YGZip.Cli.csproj",     "ygz.exe",      "ygz.exe"),
    (r"src\YGZip.Shell\YGZip.Shell.csproj", "ygzsh.exe",    "ygzsh.exe"),
]

SKIP_SUFFIX = (".pdb", ".xml")
# 多语言 satellite 资源：安装包只留英文，省几十 MB
SKIP_DIRS = {"cs", "de", "es", "fr", "it", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-Hans", "zh-Hant"}
# 这些 exe 是 .NET 自带的辅助工具，装到用户机器上没意义
SKIP_EXES = {"createdump.exe", "apphost.exe"}


def run(args, **kw):
    r = subprocess.run(args, capture_output=True, text=True, **kw)
    if r.returncode != 0:
        print(r.stdout[-4000:])
        print(r.stderr[-4000:])
        raise SystemExit(f"命令失败，退出码 {r.returncode}")
    return r


def copy_shared(tmp, stage, produced_exe, src_base, dst_base):
    """把共享 DLL 复制到暂存根。

    「同名就覆盖」是错的 —— 不同项目可能带同名但内容不同的文件。
    实测踩到：Lite 是 WinForms 项目，它的 WindowsBase.dll 只有 17KB（WinForms 用的精简版），
    而 Std/Pro 是 WPF 项目，需要 2.2MB 的完整版。后发布的 Lite 覆盖了前面，
    结果 ygz-std.exe 启动时报「Could not load file or assembly 'WindowsBase'」。

    所以规则改成：同名时比大小，保留大的。
    这在「共享运行时」的场景下是对的 —— 完整版是超集，精简版能跑的完整版也能跑。
    """
    copied = 0
    conflicts = []
    for dirpath, dirnames, filenames in os.walk(tmp):
        rel_dir = os.path.relpath(dirpath, tmp)
        if rel_dir == ".":
            rel_dir = ""
        dirnames[:] = [d for d in dirnames if d not in SKIP_DIRS]
        for fn in filenames:
            low = fn.lower()
            if low.endswith(SKIP_SUFFIX) or low in SKIP_EXES:
                continue
            if fn == produced_exe:
                continue
            if fn.startswith(src_base) and low.endswith((".runtimeconfig.json", ".deps.json")):
                continue

            src = os.path.join(dirpath, fn)
            dest_dir = os.path.join(stage, rel_dir) if rel_dir else stage
            os.makedirs(dest_dir, exist_ok=True)
            dest = os.path.join(dest_dir, fn)

            if os.path.exists(dest):
                src_size = os.path.getsize(src)
                dst_size = os.path.getsize(dest)
                if src_size == dst_size:
                    continue  # 同一份运行时，跳过
                # 同名不同内容：保留大的（完整版是精简版的超集）
                conflicts.append((fn, dst_size, src_size))
                if src_size > dst_size:
                    shutil.copy2(src, dest)
                continue

            shutil.copy2(src, dest)
            copied += 1

    if conflicts:
        print(f"     同名不同内容的文件 {len(conflicts)} 个（保留较大者）：")
        for fn, old, new in conflicts[:8]:
            print(f"       {fn}: {old/1024:.0f}KB -> {max(old,new)/1024:.0f}KB")
    return copied


def publish_one(csproj, exe, produced_exe):
    tmp = os.path.join(TMP_ROOT, os.path.splitext(exe)[0])
    os.makedirs(tmp, exist_ok=True)

    run([
        DOTNET, "publish", os.path.join(ROOT, csproj),
        "-c", "Release", "-r", "win-x64",
        "--self-contained", "true",
        "-p:PublishSingleFile=false",
        "-p:DebugType=none",
        "-p:SatelliteResourceLanguages=en",
        "-o", tmp,
    ], env=dict(os.environ, DOTNET_ROOT=(os.path.dirname(DOTNET) if os.path.isabs(DOTNET) else r"C:\Program Files\dotnet")))

    src_exe = os.path.join(tmp, produced_exe)
    if not os.path.exists(src_exe):
        have = sorted(f for f in os.listdir(tmp) if f.lower().endswith(".exe"))
        raise SystemExit(f"{exe}: 找不到 {produced_exe}（发布产物：{have}）")

    src_base = os.path.splitext(produced_exe)[0]
    dst_base = os.path.splitext(exe)[0]

    # exe 改名
    shutil.copy2(src_exe, os.path.join(STAGE, exe))
    # runtimeconfig / deps 必须跟着 exe 改名，否则 apphost 启动时找不到配置
    for ext in (".runtimeconfig.json", ".deps.json"):
        s = os.path.join(tmp, src_base + ext)
        if os.path.exists(s):
            shutil.copy2(s, os.path.join(STAGE, dst_base + ext))

    copied = copy_shared(tmp, STAGE, produced_exe, src_base, dst_base)
    print(f"  OK {exe:16s} +{copied} 个依赖文件")


def smoke_test():
    """打包前在暂存目录里把 5 个 exe 都跑一遍。

    这是唯一能挡住「同名 DLL 被覆盖成错版本」这类问题的检查。
    光看文件齐不齐是不够的 —— WindowsBase.dll 事件里文件一个不缺，
    只是内容被换成了 WinForms 的精简版，跑起来才炸。
    """
    print("\n==> 冒烟测试（每个 exe 必须能启动）")
    ok = True
    for exe, args, expect in [
        ("ygz.exe",      ["info"],  "YGZip"),
        ("ygzsh.exe",    ["status"], "YGZip"),
        ("ygz-pro.exe",  None,      None),   # GUI：能起进程不崩就算过
        ("ygz-std.exe",  None,      None),
        ("ygz-lite.exe", None,      None),
    ]:
        path = os.path.join(STAGE, exe)
        if not os.path.exists(path):
            print(f"  [X] {exe} 不存在")
            ok = False
            continue
        try:
            if args:
                r = subprocess.run([path] + args, capture_output=True, text=True,
                                   timeout=60, cwd=STAGE)
                out = (r.stdout or "") + (r.stderr or "")
                # 退出码非 0 不一定是坏事（status 可能返回 1），
                # 关键是输出里不能有未处理异常
                bad = "Unhandled exception" in out or "FileNotFoundException" in out
                if bad:
                    print(f"  [X] {exe}: {out.strip().splitlines()[0][:120]}")
                    ok = False
                else:
                    print(f"  [OK] {exe} {' '.join(args)}")
            else:
                # GUI：启动后 3 秒还在跑 = 没崩，然后杀掉
                p = subprocess.Popen([path], cwd=STAGE,
                                     stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                time.sleep(4)
                alive = p.poll() is None
                p.kill()
                try:
                    p.wait(timeout=5)
                except Exception:
                    pass
                if alive:
                    print(f"  [OK] {exe} 启动后存活")
                else:
                    print(f"  [X] {exe} 启动即退出（退出码 {p.returncode}）")
                    ok = False
        except subprocess.TimeoutExpired:
            print(f"  [X] {exe} 超时")
            ok = False
        except Exception as e:
            print(f"  [X] {exe}: {e}")
            ok = False

    if not ok:
        raise SystemExit("\n冒烟测试失败，不打包。")
    print("  全部通过")


def make_zip():
    os.makedirs(os.path.dirname(OUT_ZIP), exist_ok=True)
    if os.path.exists(OUT_ZIP):
        os.remove(OUT_ZIP)

    files = []
    for dirpath, dirnames, filenames in os.walk(STAGE):
        for fn in filenames:
            full = os.path.join(dirpath, fn)
            rel = os.path.relpath(full, STAGE).replace("\\", "/")
            files.append((rel, full))

    total = sum(os.path.getsize(f) for _, f in files)
    with zipfile.ZipFile(OUT_ZIP, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for rel, full in sorted(files):
            z.write(full, rel)

    size = os.path.getsize(OUT_ZIP)
    print(f"\n  文件数 {len(files)}")
    print(f"  解压后 {total/1024/1024:.1f} MB")
    print(f"  payload.zip {size/1024/1024:.1f} MB")

    exes = sorted(r for r, _ in files if r.lower().endswith(".exe"))
    print(f"  exe: {', '.join(exes)}")

    # 自检：5 个应用 exe + 随包分发的 7z.exe（2026-12-10：7z.exe 是后端依赖，不是应用）
    expect = {"ygz-pro.exe", "ygz-std.exe", "ygz-lite.exe", "ygz.exe", "ygzsh.exe", "7z.exe"}
    got = set(exes)
    if got != expect:
        print(f"\n  [X] exe 清单不对！期望 {sorted(expect)}，实际 {sorted(got)}")
        raise SystemExit(1)
    # 顶层不能有子目录（扁平结构）
    subdirs = {r.split("/")[0] for r, _ in files if "/" in r}
    if subdirs:
        print(f"\n  [X] 载荷里出现了子目录 {sorted(subdirs)}，必须是扁平结构")
        raise SystemExit(1)
    print("  [OK] 扁平结构、exe 清单正确")


def main():
    # 每次从空目录开始。否则 copy_shared 的「同名同大小就跳过」会把上一版
    # 同尺寸的程序集（YGZip.Core.dll 这类）保留下来，打出来的包里 exe 是新的、
    # dll 是旧的，装完版本号还显示旧值 —— 2026-12-10 实测踩到。
    for d in (STAGE, TMP_ROOT):
        if os.path.isdir(d):
            shutil.rmtree(d, ignore_errors=True)
    os.makedirs(STAGE, exist_ok=True)
    os.makedirs(TMP_ROOT, exist_ok=True)

    print("==> 发布 5 个应用（自包含，扁平目录，共享运行时）")
    for csproj, exe, produced in TARGETS:
        publish_one(csproj, exe, produced)

    # 7z.exe 必须进包 —— 许可声明"随包分发"，却只放了许可文本没放 exe，
    # 装到没有 7-Zip 的机器上 7z 后端就是空的（2026-12-10 实测发现）。
    for cand in (
        os.path.join(ROOT, "assets", "7z.exe"),
        r"C:\Program Files\7-Zip\7z.exe",
        r"C:\Program Files (x86)\7-Zip\7z.exe",
    ):
        if os.path.exists(cand):
            shutil.copy2(cand, os.path.join(STAGE, "7z.exe"))
            print(f"  附带 7z.exe（{os.path.getsize(cand)/1024:.0f} KB）")
            break
    else:
        print("  [!] 没找到 7z.exe，安装包将缺少 7z 后端")

    for lic in ("7-Zip-License.txt",):
        p = os.path.join(ROOT, "assets", lic)
        if os.path.exists(p):
            shutil.copy2(p, os.path.join(STAGE, lic))

    print("\n==> 打包 payload.zip")
    smoke_test()
    make_zip()
    print(f"\n完成：{OUT_ZIP}")


if __name__ == "__main__":
    main()
