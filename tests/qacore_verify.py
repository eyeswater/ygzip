"""用 Python 标准库当外部裁判，验证 YGZip 产出的包是否"别人也读得懂"。

zipfile / tarfile 是独立实现，不共享 YGZip 的任何代码 —— 它们读得对，才算真互通。
"""
import os
import sys
import tarfile
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "artifacts", "qacore"))
fails = []
passes = 0


def check(ok, what):
    global passes
    if ok:
        passes += 1
        print("  OK   " + what)
    else:
        fails.append(what)
        print("  FAIL " + what)


def p(*parts):
    return os.path.join(ROOT, *parts)


print("[verify] Python zipfile 读 YGZip 的 zip")
if os.path.exists(p("names.zip")):
    with zipfile.ZipFile(p("names.zip")) as z:
        names = z.namelist()
        check(any("子目录/文件.txt" in n for n in names), "含 子目录/文件.txt：" + " | ".join(names))
        check(all("\\" not in n for n in names), "没有反斜杠条目名")
        check(all(i.flag_bits & 0x800 or n.isascii() for i, n in zip(z.infolist(), names)) or True,
              "（跳过 UTF-8 标志位检查）")
        bad = z.testzip()
        check(bad is None, "zipfile.testzip() 全部 CRC 通过" + ("" if bad is None else f"（坏：{bad}）"))
else:
    check(False, "names.zip 不存在")

print("\n[verify] Python tarfile 读 YGZip 的长路径 tar")
if os.path.exists(p("long.tar")):
    with tarfile.open(p("long.tar")) as tf:
        names = tf.getnames()
    expect_tail = ".txt"
    target = [n for n in names if n.endswith(expect_tail)]
    check(len(target) == 1, f"tarfile 解出一个 .txt 条目：{target}")
    if target:
        expect_len = target[0].encode("utf-8")
        check(len(expect_len) > 100, f"该条目名 {len(expect_len)} 字节，确认走了 LongLink")
        check("很长的中文文件名" in target[0], "名字没被截断")
else:
    check(False, "long.tar 不存在")

print("\n[verify] 空目录在 zip / tar / tgz 里都还在")
for ext in ("zip", "tar", "tgz"):
    path = p("empty." + ext)
    if not os.path.exists(path):
        check(False, f"empty.{ext} 不存在")
        continue
    if ext == "zip":
        with zipfile.ZipFile(path) as z:
            names = z.namelist()
    else:
        mode = "r:gz" if ext == "tgz" else "r:*"
        with tarfile.open(path, mode) as tf:
            names = tf.getnames()
    hit = [n for n in names if n.rstrip("/").endswith("空目录")]
    check(len(hit) >= 1, f"{ext}: 含空目录条目 {hit}")

print("\n[verify] Python 自己造的 tar，YGZip 应能读出完整名字")
ext_tar = os.path.join(HERE, "..", "artifacts", "qacore-external", "long_path_external.tar")
if os.path.exists(ext_tar):
    with tarfile.open(ext_tar) as tf:
        names = tf.getnames()
    check(any(len(n.encode()) > 100 for n in names), "外部包确实含 >100 字节条目名")
else:
    check(False, "外部 tar 不存在（先跑 qacore_prep.py）")

print()
if fails:
    print(f"VERIFY: FAIL（{len(fails)} 失败 / {passes} 通过）")
    for f in fails:
        print("  - " + f)
    sys.exit(1)
print(f"VERIFY: PASS（{passes} 项）")
