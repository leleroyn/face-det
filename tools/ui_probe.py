"""置前 FaceDet → 点击导航 → 立即截图（同进程，避免其他窗口抢焦点）"""
import ctypes, ctypes.wintypes as wt, time, sys
sys.path.insert(0, "F:/软件项目/face-det/tools")
from screenshot import screenshot

user32 = ctypes.windll.user32
EnumWindowsProc = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_long)


def find_facedet():
    found = []

    def cb(hwnd, l):
        n = user32.GetWindowTextLengthW(hwnd)
        if n:
            buf = ctypes.create_unicode_buffer(n + 1)
            user32.GetWindowTextW(hwnd, buf, n + 1)
            if buf.value.startswith("FaceDet"):
                found.append(hwnd)
        return True

    user32.EnumWindows(EnumWindowsProc(cb), 0)
    return found[0] if found else None


def force_foreground(hwnd):
    # 模拟按下 Alt 绕过 SetForegroundWindow 前台锁
    KEYEVENTF_KEYUP = 2
    user32.keybd_event(0x12, 0, 0, 0)
    user32.SetForegroundWindow(hwnd)
    user32.keybd_event(0x12, 0, KEYEVENTF_KEYUP, 0)
    user32.BringWindowToTop(hwnd)


def click(x, y):
    user32.SetCursorPos(x, y)
    time.sleep(0.2)
    user32.mouse_event(2, 0, 0, 0, 0)
    user32.mouse_event(4, 0, 0, 0, 0)


def probe(label, x, y, out):
    hwnd = find_facedet()
    if not hwnd:
        print("no window", label)
        return
    user32.ShowWindow(hwnd, 3)
    force_foreground(hwnd)
    time.sleep(0.8)
    click(x, y)
    time.sleep(1.5)
    force_foreground(hwnd)
    time.sleep(0.4)
    screenshot(out)
    print("done", label, "->", out)


if __name__ == "__main__":
    probe(sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), sys.argv[4])
