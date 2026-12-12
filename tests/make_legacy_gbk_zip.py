"""生成一个"老式" zip：文件名字节用 GBK 编码，且不设 UTF-8 标志位（模拟 XP/旧 WinRAR 产物）。"""
import struct, sys, os

name_gbk = "中文文件.txt".encode("gbk")
data = "旧版压缩包里的中文内容".encode("utf-8")
out = sys.argv[1]

def dos_time():
    return 0, 0  # 简单起见时间字段置 0

lt = b"PK\x03\x04"
ver = struct.pack("<HHHHH", 20, 0, 0, 0, 0)  # version, flags(0=非UTF8), method(0=store), time, date
lfh = lt + ver + struct.pack("<III", 0, len(data), len(data)) + struct.pack("<HH", len(name_gbk), 0) + name_gbk
local = lfh + data

cd = b"PK\x01\x02"
cdh = cd + struct.pack("<HHHH", 20, 20, 0, 0) + struct.pack("<HHHH", 0, 0, 0, 0) \
    + struct.pack("<III", 0, len(data), len(data)) \
    + struct.pack("<HH", len(name_gbk), 0) + name_gbk \
    + struct.pack("<HH", 0, 0) + struct.pack("<I", 0) + struct.pack("<I", len(local))
eocd = b"PK\x05\x06" + struct.pack("<HHHH", 0, 0, 1, 1) + struct.pack("<III", len(cd), len(local), 0) + struct.pack("<H", 0)
with open(out, "wb") as f:
    f.write(local + cdh + eocd)
print("written", out, os.path.getsize(out), "bytes")
