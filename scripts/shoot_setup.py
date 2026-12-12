"""实机启动安装器，逐页截图。

安装器支持 --page=N 直接跳到第 N 页（见 SetupWindow.Window_Loaded），
所以这里不需要真的点向导：起进程 → 等窗口就绪 → 截窗口 → 关进程。

为什么用 PrintWindow 而不是 ImageGrab.grab(bbox)：
grab 抓的是屏幕当前位置上的像素，窗口被遮挡、没置前、或有别的窗口叠在上面时，
抓到的就是桌面壁纸而不是安装器。PrintWindow 直接向窗口要它自己的画面，
不依赖焦点、不依赖窗口是否在最前。
"""

import ctypes
from ctypes import wintypes
import subprocess
import sys
import time
from pathlib import Path

from PIL import Image, ImageGrab

ROOT = Path(__file__).resolve().parent.parent
EXE = ROOT / "src" / "YGZip.Setup" / "bin" / "Release" / "net7.0-windows" / "win-x64" / "YGZipSetup.exe"
OUT = Path(r"C:\Users\lxxx\WorkBuddy\2026-12-09-00-11-42\产物")

# 页面编号 → 输出文件名。6 页全截，包括之前没截过的进度页和完成页。
PAGES = {
    1: "60_安装器_欢迎_v2.png",
    2: "61_安装器_用户协议_v2.png",
    3: "62_安装器_开源许可_v2.png",
    4: "63_安装器_安装位置_v2.png",
    5: "64_安装器_安装进度_v2.png",
    6: "65_安装器_安装成功_v2.png",
}

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32
try:
    user32.SetProcessDPIAware()
except Exception:
    pass

# PrintWindow 的 PW_RENDERFULLCONTENT：抓 DWM 合成的完整窗口内容。
# WPF 窗口是硬件加速渲染的，不带这个标志会抓到空白。
PW_RENDERFULLCONTENT = 0x00000002
DIB_RGB_COLORS = 0


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wintypes.DWORD),
        ("biWidth", wintypes.LONG),
        ("biHeight", wintypes.LONG),
        ("biPlanes", wintypes.WORD),
        ("biBitCount", wintypes.WORD),
        ("biCompression", wintypes.DWORD),
        ("biSizeImage", wintypes.DWORD),
        ("biXPelsPerMeter", wintypes.LONG),
        ("biYPelsPerMeter", wintypes.LONG),
        ("biClrUsed", wintypes.DWORD),
        ("biClrImportant", wintypes.DWORD),
    ]


def find_window(pid: int):
    """按 PID 找安装器主窗口，返回 (hwnd, width, height)。"""
    found = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def cb(hwnd, _):
        if not user32.IsWindowVisible(hwnd):
            return True
        pid_out = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid_out))
        if pid_out.value != pid:
            return True
        r = wintypes.RECT()
        user32.GetWindowRect(hwnd, ctypes.byref(r))
        w, h = r.right - r.left, r.bottom - r.top
        # 安装器是 880x620；只认尺寸够大的窗口，排除工具窗口和零尺寸占位。
        if w >= 400 and h >= 300:
            found.append((hwnd, w, h))
        return True

    user32.EnumWindows(cb, 0)
    return found[0] if found else (None, 0, 0)


def grab_window(hwnd: int, w: int, h: int) -> Image.Image | None:
    """把窗口置前并抓屏，返回窗口区域的 PIL 图像。

    试过 PrintWindow(PW_RENDERFULLCONTENT)：对 WPF 硬件加速窗口返回全黑，
    WPF 的渲染不走 GDI 位图拷贝这条路。所以只能走「置前 + 抓屏」。
    置前是必须的，否则抓到的是叠在上面的桌面壁纸。
    """
    SW_RESTORE = 9
    HWND_TOPMOST = -1
    SWP_NOMOVE = 0x0002
    SWP_NOSIZE = 0x0001
    SWP_SHOWWINDOW = 0x0040

    user32.ShowWindow(hwnd, SW_RESTORE)
    user32.SetForegroundWindow(hwnd)
    # 置顶是双保险：SetForegroundWindow 在某些情况下会被系统拒绝。
    user32.SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW)
    time.sleep(0.6)

    r = wintypes.RECT()
    user32.GetWindowRect(hwnd, ctypes.byref(r))
    img = ImageGrab.grab(bbox=(r.left, r.top, r.right, r.bottom))

    # 抓完立刻取消置顶，别把窗口留在别的窗口上面。
    HWND_NOTOPMOST = -2
    user32.SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW)
    return img


def shoot(page: int, name: str) -> bool:
    proc = subprocess.Popen([str(EXE), f"--page={page}"])
    try:
        hwnd = None
        # 等窗口真正画出来：冷启动 + WPF 首次渲染要几秒。
        for _ in range(80):
            time.sleep(0.25)
            hwnd, w, h = find_window(proc.pid)
            if hwnd:
                break
        if not hwnd:
            print(f"[page {page}] 没找到窗口")
            return False

        # 窗口出来了不代表渲染完了，再等一拍让 RichTextBox 排版稳定。
        time.sleep(1.5)
        hwnd, w, h = find_window(proc.pid)
        if not hwnd:
            print(f"[page {page}] 窗口中途消失")
            return False

        img = grab_window(hwnd, w, h)
        if img is None:
            print(f"[page {page}] PrintWindow 失败")
            return False

        img.save(OUT / name)
        print(f"[page {page}] {name}  {img.size[0]}x{img.size[1]}")
        return True
    finally:
        proc.terminate()
        try:
            proc.wait(timeout=5)
        except subprocess.TimeoutExpired:
            proc.kill()
        time.sleep(0.5)


def main() -> int:
    if not EXE.exists():
        print(f"找不到 {EXE}")
        return 1
    OUT.mkdir(parents=True, exist_ok=True)
    ok = 0
    for page, name in PAGES.items():
        if shoot(page, name):
            ok += 1
    print(f"\n完成 {ok}/{len(PAGES)}")
    return 0 if ok == len(PAGES) else 1


if __name__ == "__main__":
    sys.exit(main())
