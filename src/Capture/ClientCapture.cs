using System.Runtime.InteropServices;
using OpenCvSharp;

namespace VTrack.Capture;

// For Windows builds without borderless WGC. Read the visible client of this HWND
// only. Never substitute the desktop DC or request layered windows (CAPTUREBLT).
internal sealed class ClientCapture(IntPtr hwnd) : IGameCapture
{
    public const string Help = "게임 화면에 연결할 수 없습니다. 게임 창을 가리지 말고, 계속 검게 나오면 설정에서 ‘Windows 캡처’를 선택해 주세요.";
    public bool Closed { get; private set; }
    public int Revision { get; private set; }
    IntPtr memory, bitmap, previous, pixels;
    int width, height, stride;

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XResolution, YResolution;
        public uint Used, Important;
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, in BitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr source, int left, int top, uint op);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    void Resize(IntPtr source, int w, int h)
    {
        Clear();
        stride = checked((w * 3 + 3) & ~3);
        var header = new BitmapHeader {
            Size = (uint)Marshal.SizeOf<BitmapHeader>(), Width = w, Height = -h, Planes = 1, Bits = 24
        };
        memory = CreateCompatibleDC(source);
        bitmap = CreateDIBSection(source,header,0,out pixels,0,0);
        if (bitmap == 0 || memory == 0 || pixels == 0) throw new InvalidOperationException(Help);
        previous = SelectObject(memory,bitmap);
        if (previous == 0) throw new InvalidOperationException(Help);
        width = w; height = h;
        Revision++;
    }

    public Mat? Next()
    {
        if (Closed || hwnd == 0) return null;
        var area = Desktop.Client(hwnd);
        if (area.Width < 160 || area.Height < 120 || !Desktop.Uncovered(hwnd,area)) return null;
        var source = GetDC(hwnd);
        if (source == 0) return null;
        try
        {
            if (width != area.Width || height != area.Height) Resize(source,area.Width,area.Height);
            if (!BitBlt(memory,0,0,width,height,source,0,0,0x00CC0020) || !GdiFlush()) return null;
        }
        finally { ReleaseDC(hwnd,source); }
        if (Desktop.Client(hwnd) != area || !Desktop.Uncovered(hwnd,area)) return null;
        using var view = Mat.FromPixelData(height,width,MatType.CV_8UC3,pixels,stride);
        // A hardware-only swap chain can return solid black even on a successful copy.
        using var sample = view.Resize(new Size(64,36));
        if (Cv2.Mean(sample) is { Val0: < 1, Val1: < 1, Val2: < 1 }) return null;
        return view.Clone(); // The analysis queue outlives the reusable DIB.
    }

    void Clear()
    {
        if (previous != 0) SelectObject(memory,previous);
        if (bitmap != 0) DeleteObject(bitmap);
        if (memory != 0) DeleteDC(memory);
        previous = bitmap = memory = pixels = 0;
        width = height = 0;
    }
    public void Dispose() { Closed = true; Clear(); }
}
