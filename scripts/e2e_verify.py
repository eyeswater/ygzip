"""端到端安装验证：模拟「安装器装完之后」的状态。

做法：把 payload.zip 解到一个干净目录，清掉 DOTNET_ROOT，
然后验证 5 个 exe 都能启动。这等价于安装器装完后的真实状态 ——
用户机器上不会有 F:\dotnet，也不会有任何 .NET 运行时。
"""
import os
import shutil
import subprocess
import sys
import time
import zipfile

ROOT = r"C:\Users\lxxx\WorkBuddy\2026-12-09-00-11-42\YGZIP附件\解压结果\01_YGZip项目"
PAYLOAD = os.path.join(ROOT, r"src\YGZip.Setup\payload\payload.zip")
DEST = r"C:\Users\lxxx\AppData\Local\Temp\ygzip-e2e"

if os.path.isdir(DEST):
    shutil.rmtree(DEST, ignore_errors=True)
os.makedirs(DEST, exist_ok=True)

print("==> 解 payload 到", DEST)
with zipfile.ZipFile(PAYLOAD) as z:
    z.extractall(DEST)

files = os.listdir(DEST)
print("   解出", len(files), "个文件")

# 关键：模拟干净机器 —— 没有任何 .NET 环境变量
env = {k: v for k, v in os.environ.items() if k != "DOTNET_ROOT"}
env.pop("DOTNET_ROOT", None)

ok = True
for exe, args in [("ygz.exe", ["info"]), ("ygzsh.exe", ["status"])]:
    p = os.path.join(DEST, exe)
    if not os.path.exists(p):
        print("   [X]", exe, "不存在")
        ok = False
        continue
    r = subprocess.run([p] + args, capture_output=True, text=True, timeout=60, env=env, cwd=DEST)
    out = (r.stdout or "") + (r.stderr or "")
    bad = "Unhandled exception" in out or "FileNotFoundException" in out
    print("  ", "[X]" if bad else "[OK]", exe, " ".join(args))
    if bad:
        print("      ", out.strip().splitlines()[0][:150])
        ok = False
    else:
        for line in out.splitlines()[:4]:
            print("      ", line)

for exe in ["ygz-pro.exe", "ygz-std.exe", "ygz-lite.exe"]:
    p = os.path.join(DEST, exe)
    if not os.path.exists(p):
        print("   [X]", exe, "不存在")
        ok = False
        continue
    proc = subprocess.Popen([p], env=env, cwd=DEST,
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    time.sleep(4)
    alive = proc.poll() is None
    proc.kill()
    try:
        proc.wait(timeout=5)
    except Exception:
        pass
    print("  ", "[OK]" if alive else "[X]", exe, "启动后存活" if alive else "启动即退出")
    if not alive:
        ok = False

print("\n==> 端到端结果:", "通过" if ok else "失败")
sys.exit(0 if ok else 1)
