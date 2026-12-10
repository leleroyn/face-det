"""Win32 GDI 全屏截图 -> PNG（无第三方依赖）"""
import ctypes, ctypes.wintypes as wt, struct, zlib, sys

user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wt.DWORD), ("biWidth", wt.LONG), ("biHeight", wt.LONG),
        ("biPlanes", wt.WORD), ("biBitCount", wt.WORD),
        ("biCompression", wt.DWORD), ("biSizeImage", wt.DWORD),
        ("biXPelsPerMeter", wt.LONG), ("biYPelsPerMeter", wt.LONG),
        ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD),
    ]


class BITMAPINFO(ctypes.Structure):
    _fields_ = [("bmiHeader", BITMAPINFOHEADER), ("bmiColors", wt.DWORD * 3)]


def screenshot(path):
    w = user32.GetSystemMetrics(0)
    h = user32.GetSystemMetrics(1)
    hdesk = user32.GetDesktopWindow()
    hdc = user32.GetDC(hdesk)
    mem = gdi32.CreateCompatibleDC(hdc)
    bmp = gdi32.CreateCompatibleBitmap(hdc, w, h)
    gdi32.SelectObject(mem, bmp)
    gdi32.BitBlt(mem, 0, 0, w, h, hdc, 0, 0, 0x00CC0020)

    info = BITMAPINFO()
    info.bmiHeader.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    info.bmiHeader.biWidth = w
    info.bmiHeader.biHeight = -h  # 自顶向下
    info.bmiHeader.biPlanes = 1
    info.bmiHeader.biBitCount = 24
    info.bmiHeader.biCompression = 0

    row = ((w * 3 + 3) // 4) * 4
    buf = ctypes.create_string_buffer(row * h)
    gdi32.GetDIBits(mem, bmp, 0, h, buf, ctypes.byref(info), 0)
    data = bytes(buf.raw)

    # BGR -> RGBA 向量化：按行拼接 BGR 再逐通道展开
    bgr = b"".join(data[y * row: y * row + w * 3] for y in range(h))
    b_ch, g_ch, r_ch = bgr[0::3], bgr[1::3], bgr[2::3]
    a_ch = b"\xff" * (w * h)
    rgba = bytearray()
    for c in (r_ch, g_ch, b_ch, a_ch):
        rgba += c
    # 交织：bytes 切片给出连续的同通道字节，需要 r,g,b,a 逐像素交织
    raw = bytearray(w * h * 4)
    for i in range(w * h):
        raw[i * 4] = r_ch[i]
        raw[i * 4 + 1] = g_ch[i]
        raw[i * 4 + 2] = b_ch[i]
        raw[i * 4 + 3] = 255

    def crc(data):
        return struct.pack(">I", zlib.crc32(data) & 0xFFFFFFFF)

    stride = w * 4
    raw_rows = b"".join(b"\x00" + bytes(raw[y * stride:(y + 1) * stride]) for y in range(h))
    comp = zlib.compress(raw_rows, 6)
    png = b"\x89PNG\r\n\x1a\n"
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    png += struct.pack(">I", len(ihdr)) + b"IHDR" + ihdr + crc(b"IHDR" + ihdr)
    for i in range(0, len(comp), 65535):
        part = comp[i:i + 65535]
        png += struct.pack(">I", len(part)) + b"IDAT" + part + crc(b"IDAT" + part)
    png += struct.pack(">I", 0) + b"IEND" + crc(b"IEND")
    with open(path, "wb") as f:
        f.write(png)

    user32.ReleaseDC(hdesk, hdc)
    gdi32.DeleteDC(mem)
    gdi32.DeleteObject(bmp)
    print("saved:", path, w, "x", h)


if __name__ == "__main__":
    screenshot(sys.argv[1] if len(sys.argv) > 1 else "screenshot.png")
