"""为 QaCore 准备"外部工具生成的包"。

Python 的 tarfile 用 GNU_FORMAT 写，名字超过 100 字节时会产生 ././@LongLink 伪条目 ——
正好用来验 YGZip 的 tar 读取端认不认这个扩展（老实现只读 name[0..100]，读到会被截断）。
"""
import os
import tarfile
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "artifacts", "qacore-external")
os.makedirs(OUT, exist_ok=True)

DIR_NAME = "外部目录-" + "很长的中文路径分段" * 4          # 已经是多字节
FILE_NAME = "外部文件-" + "同样很长的中文文件名" * 4 + ".txt"
ARC_NAME = DIR_NAME + "/" + FILE_NAME

tar_path = os.path.join(OUT, "long_path_external.tar")
with tempfile.TemporaryDirectory() as tmp:
    deep = os.path.join(tmp, DIR_NAME)
    os.makedirs(deep)
    with open(os.path.join(deep, FILE_NAME), "w", encoding="utf-8") as f:
        f.write("外部生成的内容 YGZip")

    with tarfile.open(tar_path, "w", format=tarfile.GNU_FORMAT) as tf:
        tf.add(os.path.join(tmp, DIR_NAME), arcname=DIR_NAME)

name_bytes = len(ARC_NAME.encode("utf-8"))
with open(tar_path + ".expect", "w", encoding="utf-8") as f:
    f.write(ARC_NAME)

print(f"prep: {tar_path}")
print(f"      条目名 {name_bytes} 字节（>100 才会触发 LongLink）")
assert name_bytes > 100, name_bytes
