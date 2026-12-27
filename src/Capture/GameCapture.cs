using System.Runtime.InteropServices;
using OpenCvSharp;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Security.Authorization.AppCapabilityAccess;
using WinRT;
using PixelFormat = Windows.Graphics.DirectX.DirectXPixelFormat;
using MapFlags = Vortice.Direct3D11.MapFlags;
namespace VTrack.Capture;

internal interface IGameCapture : IDisposable
{
    bool Closed { get; }
    int Revision { get; }
    Mat? Next();
}

// All GPU reads and lifetime changes are owned by one consumer. No FrameArrived work on the UI thread.
internal sealed class GameCapture : IGameCapture
{
    [DllImport("combase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int WindowsCreateString(string value, int length, out IntPtr handle);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr handle);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr device, out IntPtr result);

    static unsafe GraphicsCaptureItem CreateItem(IntPtr hwnd)
    {
        const string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
        var interop = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
        var itemId = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out var str));
        IntPtr factory = 0, ptr = 0;
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(str, ref interop, out factory));
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)factory)[3];
            Marshal.ThrowExceptionForHR(create(factory, hwnd, &itemId, &ptr));
            return GraphicsCaptureItem.FromAbi(ptr);
        }
        finally
        {
            if (ptr != 0) Marshal.Release(ptr);
            if (factory != 0) Marshal.Release(factory);
            WindowsDeleteString(str);
        }
    }
    static unsafe ID3D11Texture2D GetTexture(IDirect3DSurface surface)
    {
        Guid accessId = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), textureId = typeof(ID3D11Texture2D).GUID;
        var p = ((IWinRTObject)surface).NativeObject.ThisPtr;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(p, in accessId, out var access));
        try
        {
            IntPtr texture = 0;
            var get = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)access)[3];
            Marshal.ThrowExceptionForHR(get(access, &textureId, &texture));
            return new ID3D11Texture2D(texture);
        }
        finally { Marshal.Release(access); GC.KeepAlive(surface); }
    }
    readonly IntPtr hwnd;
    ID3D11Device? device;
    ID3D11DeviceContext? context;
    IDirect3DDevice? winrtDevice;
    GraphicsCaptureItem? item;
    Direct3D11CaptureFramePool? pool;
    GraphicsCaptureSession? session;
    ID3D11Texture2D? staging;
    SizeInt32 size;
    volatile bool closed;
    public bool Closed => closed;
    public int Revision { get; private set; }
    const PixelFormat Pixel = PixelFormat.B8G8R8A8UIntNormalized;
    public static async Task<bool> RequestBorderless()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,20348)) return false;
        try
        {
            var access = await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
            return access == AppCapabilityAccessStatus.Allowed;
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    internal bool Borderless { get; private set; }
    public GameCapture(IntPtr window, bool borderless)
    {
        if (!GraphicsCaptureSession.IsSupported()) throw new PlatformNotSupportedException("Windows 캡처 기능을 사용할 수 없습니다.");
        hwnd = window;
        try
        {
            item = CreateItem(hwnd);
            size = item.Size;
            item.Closed += ItemClosed;
            D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 }, out device, out context).CheckError();
            using var dxgi = device.QueryInterface<IDXGIDevice>();
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var ptr));
            try { winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(ptr); }
            finally { Marshal.Release(ptr); }
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice, Pixel, 2, size);
            session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            if (borderless && OperatingSystem.IsWindowsVersionAtLeast(10,0,20348))
            {
                try
                {
                    session.IsBorderRequired = false;
                    Borderless = !session.IsBorderRequired;
                }
                catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or NotSupportedException)
                {
                    // The OS may revoke permission between the request and a focus change.
                }
            }
            session.StartCapture();
        }
        catch { Dispose(); throw; }
    }
    void ItemClosed(GraphicsCaptureItem sender, object args) => closed = true;

    public Mat? Next()
    {
        if (closed || pool == null) return null;
        var f = pool.TryGetNextFrame();
        if (f == null) return null;
        // Drop a queued stale buffer before paying for CPU readback.
        var next = pool.TryGetNextFrame();
        if (next != null) { f.Dispose(); f = next; }
        var current = f.ContentSize;
        if (current.Width != size.Width || current.Height != size.Height)
        {
            f.Dispose();
            if (current.Width < 1 || current.Height < 1) return null;
            staging?.Dispose(); staging = null;
            pool.Recreate(winrtDevice, Pixel, 2, current);
            size = current;
            Revision++;
            return null;
        }
        using (f)
        {
            var crop = Desktop.Crop(hwnd, current.Width, current.Height);
            if (crop.Width < 1 || crop.Height < 1) return null;
            using var surface = f.Surface;
            using var texture = GetTexture(surface);
            if (staging == null || staging.Description.Width != crop.Width || staging.Description.Height != crop.Height)
            {
                staging?.Dispose();
                staging = device!.CreateTexture2D(new Texture2DDescription(Vortice.DXGI.Format.B8G8R8A8_UNorm,
                  (uint)crop.Width, (uint)crop.Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
                Revision++;
            }
            context!.CopySubresourceRegion(staging, 0, 0, 0, 0, texture, 0, new Vortice.Mathematics.Box(crop.X, crop.Y, 0, crop.Right, crop.Bottom, 1));
            context.Map(staging, 0, MapMode.Read, MapFlags.None, out var mapped).CheckError();
            try
            {
                using var bgra = Mat.FromPixelData(crop.Height, crop.Width, MatType.CV_8UC4, mapped.DataPointer, mapped.RowPitch);
                return bgra.CvtColor(ColorConversionCodes.BGRA2BGR);
            }
            finally { context.Unmap(staging, 0); }
        }
    }
    public void Dispose()
    {
        closed = true;
        if (item != null) item.Closed -= ItemClosed;
        session?.Dispose(); pool?.Dispose(); staging?.Dispose();
        winrtDevice?.Dispose(); context?.Dispose(); device?.Dispose();
    }
}
