"""诊断：为什么装好的安装器窗口截不到图。

逐个测试截图 API，看哪个能拿到窗口内容：
  A. ImageGrab.grab()            —— PIL 默认走屏幕 DC BitBlt
  B. BitBlt 屏幕 DC              —— 和 A 同源，但确认底层是否一致
  C. PrintWindow(flag=0)         —— 向窗口要自己的画面
  D. PrintWindow(RENDERFULLCONTENT)
  E. WM_PRINT                    —— GDI 方式要求窗口自绘
"""
import ctypes
import subprocess
import time
from ctypes import wintypes

from PIL import Image, ImageGrab

u = ctypes.windll.user32
g = ctypes.windll.gdi32
u.SetProcessDPIAware()

EXE = r"src\YGZip.Setup\bin\Release\net7.0-windows\win-x64\YGZipSetup.exe"
OUT = r"C:\Users\lxxx\WorkBuddy\2026-12-09-00-11-42\产物"


class BIH(ctypes.Structure):
    _fields_ = [
        ("biSize", wintypes.DWORD), ("biWidth", wintypes.LONG),
        ("biHeight", wintypes.LONG), ("biPlanes", wintypes.WORD),
        ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
        ("biSizeImage", wintypes.DWORD), ("biXPelsPerMeter", wintypes.LONG),
        ("biYPelsPerMeter", wintypes.LONG), ("biClrUsed", wintypes.DWORD),
        ("biClrImportant", wintypes.DWORD),
    ]


def read_dib(mem, bmp, w, h):
    info = BIH()
    info.biSize = ctypes.sizeof(BIH)
    info.biWidth = w
    info.biHeight = -h
    info.biPlanes = 1
    info.biBitCount = 32
    info.biCompression = 0
    buf = ctypes.create_string_buffer(w * h * 4)
    n = g.GetDIBits(mem, bmp, 0, h, buf, ctypes.byref(info), 0)
    img = Image.frombuffer("RGBA", (w, h), buf, "raw", "BGRA", 0, 1).convert("RGB")
    return img, n


def nonblack(img):
    px = list(img.getdata())
    return sum(1 for q in px if sum(q) > 60) / len(px) * 100


def main():
    p = subprocess.Popen([EXE, "--page=2"])
    time.sleep(8)

    hwnd = None

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def cb(h, _):
        nonlocal hwnd
        if not u.IsWindowVisible(h):
            return True
        pid = wintypes.DWORD()
        u.GetWindowThreadProcessId(h, ctypes.byref(pid))
        if pid.value != p.pid:
            return True
        r = wintypes.RECT()
        u.GetWindowRect(h, ctypes.byref(r))
        if r.right - r.left >= 400:
            hwnd = h
        return True

    u.EnumWindows(cb, 0)
    if not hwnd:
        print("没找到窗口")
        p.terminate()
        return

    r = wintypes.RECT()
    u.GetWindowRect(hwnd, ctypes.byref(r))
    ww, hh = r.right - r.left, r.bottom - r.top
    print(f"窗口 hwnd={hwnd} rect=({r.left},{r.top},{r.right},{r.bottom}) size={ww}x{hh}")
    print(f"窗口是否可见={u.IsWindowVisible(hwnd)} 最小化={u.IsIconic(hwnd)}")

    # A. ImageGrab 全屏
    im = ImageGrab.grab()
    print(f"A ImageGrab 全屏      size={im.size} 非黑={nonblack(im):.1f}%")
    im.save(OUT + r"\_probeA_fullscreen.png")

    # A2. ImageGrab 只截窗口区域
    im2 = ImageGrab.grab(bbox=(r.left, r.top, r.right, r.bottom))
    print(f"A2 ImageGrab 窗口区   size={im2.size} 非黑={nonblack(im2):.1f}%")
    im2.save(OUT + r"\_probeA2_bbox.png")

    # C / D. PrintWindow
    hdcw = u.GetWindowDC(hwnd)
    for name, flag in [("C PrintWindow(0)", 0), ("D PrintWindow(RENDERFULL)", 0x2)]:
        mem = g.CreateCompatibleDC(hdcw)
        bmp = g.CreateCompatibleBitmap(hdcw, ww, hh)
        g.SelectObject(mem, bmp)
        ok = u.PrintWindow(hwnd, mem, flag)
        img, n = read_dib(mem, bmp, ww, hh)
        print(f"{name:24} ok={ok} 行数={n} 非黑={nonblack(img):.1f}%")
        img.save(OUT + rf"\_probe{name[0]}.png")
        g.DeleteObject(bmp)
        g.DeleteDC(mem)

    # E. WM_PRINT
    mem = g.CreateCompatibleDC(hdcw)
    bmp = g.CreateCompatibleBitmap(hdcw, ww, hh)
    g.SelectObject(mem, bmp)
    u.SendMessageW(hwnd, 0x0317, mem, 0)
    img, n = read_dib(mem, bmp, ww, hh)
    print(f"E WM_PRINT             行数={n} 非黑={nonblack(img):.1f}%")
    img.save(OUT + r"\_probeE.png")
    g.DeleteObject(bmp)
    g.DeleteDC(mem)
    u.ReleaseDC(hwnd, hdcw)

    p.terminate()


if __name__ == "__main__":
    main()
