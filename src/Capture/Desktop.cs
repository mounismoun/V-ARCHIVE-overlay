using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenCvSharp;
namespace VTrack.Capture;

internal static class Desktop
{
    const int ShortcutId = 0x5654;
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd,int id,int mods,int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    public static bool RegisterSelection(IntPtr hwnd,int mods,int key) =>
        RegisterHotKey(hwnd,ShortcutId,mods | 0x4000,key); // MOD_NOREPEAT
    public static void ReleaseSelection(IntPtr hwnd) => UnregisterHotKey(hwnd,ShortcutId);
    public static bool IsSelectionKey(int message,IntPtr id) => message == 0x312 && id == ShortcutId;
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    struct XY { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out Bounds rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref XY point);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Bounds rect);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, in int value, int size);
    public static void DarkTitle(IntPtr hwnd, bool dark = true)
    {
        int yes = dark ? 1 : 0;
        if (DwmSetWindowAttribute(hwnd, 20, in yes, 4) != 0) DwmSetWindowAttribute(hwnd, 19, in yes, 4);
    }
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out Bounds rect, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    public static void Transparent(IntPtr hwnd)
    {
        const long transparent = 0x20, tool = 0x80, noActivate = 0x08000000, layered = 0x80000;
        SetWindowLongPtr(hwnd, -20, (IntPtr)(GetWindowLongPtr(hwnd, -20).ToInt64() | transparent | tool | noActivate | layered));
    }
    public static IntPtr FindGame()
    {
        IntPtr found = 0;
        foreach (var process in Process.GetProcessesByName("DJMAX RESPECT V"))
        {
            using (process)
                try
                {
                    var hwnd = process.MainWindowHandle;
                    if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd)) found = hwnd;
                }
                catch (InvalidOperationException) { }
        }
        return found;
    }
    public static Rect Client(IntPtr hwnd)
    {
        XY pt = default;
        if (hwnd == 0 || IsIconic(hwnd) || !GetClientRect(hwnd, out var r) || !ClientToScreen(hwnd, ref pt)) return default;
        return new Rect(pt.X, pt.Y, r.R - r.L, r.B - r.T);
    }
    internal static bool Uncovered(IntPtr hwnd, Rect client)
    {
        // Skip a frame if a visible higher window could contribute unrelated pixels.
        // Bound the traversal in case the z-order changes while walking it.
        var above = hwnd;
        for (int i = 0; i < 256; i++)
        {
            above = GetWindow(above,3); // GW_HWNDPREV
            if (above == 0) return true;
            if (!IsWindowVisible(above) || IsIconic(above) || !GetWindowRect(above,out var r) ||
                r.L >= client.Right || r.R <= client.Left || r.T >= client.Bottom || r.B <= client.Top ||
                r.L >= r.R || r.T >= r.B) continue;
            if (DwmGetWindowAttribute(above,14,out int cloaked,sizeof(int)) == 0 && cloaked != 0) continue;
            GetWindowThreadProcessId(above,out uint pid);
            if (pid == Environment.ProcessId && (GetWindowLongPtr(above,-20).ToInt64() & 0x80020) == 0x80020) continue;
            return false;
        }
        return false;
    }
    public static Rect Crop(IntPtr hwnd, int width, int height)
    {
        var client = Client(hwnd);
        if (client.Width < 120 || client.Height < 120) return default;
        if (width == client.Width && height == client.Height) return new Rect(0, 0, width, height);
        if (DwmGetWindowAttribute(hwnd, 9, out Bounds f, Marshal.SizeOf<Bounds>()) == 0)
        {
            int x = client.Left - f.L, y = client.Top - f.T;
            if (x >= 0 && y >= 0 && x + client.Width <= width + 2 && y + client.Height <= height + 2)
                return new Rect(x, y, Math.Min(client.Width, width - x), Math.Min(client.Height, height - y));
        }
        if (Math.Abs(width - client.Width) < 3 && Math.Abs(height - client.Height) < 3) return new Rect(0, 0, width, height);
        return default;
    }
}
