using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using WinRT;
using static Tower.Hammer.BrushCycle;

namespace Tower.Hammer;

// The only capture item is the already verified, dedicated Hammer top-level HWND.
// A hardware surface stays in memory. Only pixels within the chosen client rectangle leave this class.
internal static class WindowCapture
{
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IItemInterop
    {
        [PreserveSig] int CreateForWindow(nint window, ref Guid iid, out nint item);
    }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, nint versions, uint count,
        uint sdk, out nint device, out int level, nint context);
    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgi, out nint device);
    [StructLayout(LayoutKind.Sequential)]
    internal record struct Rect(int Left, int Top, int Right, int Bottom)
    {
        internal int Width => Right - Left;
        internal int Height => Bottom - Top;
    }
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Rect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out Rect value, int size);

    private static IDirect3DDevice Device()
    {
        nint device = 0, dxgi = 0, direct = 0;
        try
        {
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(0, 1, 0, 32, 0, 0, 7, out device, out _, 0));
            Guid guid = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(device, in guid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out direct));
            return MarshalInterface<IDirect3DDevice>.FromAbi(direct);
        }
        finally
        {
            if (direct != 0) Marshal.Release(direct);
            if (dxgi != 0) Marshal.Release(dxgi);
            if (device != 0) Marshal.Release(device);
        }
    }

    private static GraphicsCaptureItem Item(nint window)
    {
        var factory = GraphicsCaptureItem.As<IItemInterop>();
        Guid guid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        Marshal.ThrowExceptionForHR(factory.CreateForWindow(window, ref guid, out var item));
        try { return GraphicsCaptureItem.FromAbi(item); }
        finally { Marshal.Release(item); }
    }

    internal static Rect Crop(Rect window, Rect pane, int width, int height)
    {
        Require(window.Width == width && window.Height == height && pane.Width is >= 64 and <= 4096 &&
            pane.Height is >= 64 and <= 4096 && pane.Left >= window.Left && pane.Top >= window.Top &&
            pane.Right <= window.Right && pane.Bottom <= window.Bottom, "Uncertain pane bounds. Capture refused.");
        return new(pane.Left - window.Left, pane.Top - window.Top, pane.Right - window.Left, pane.Bottom - window.Top);
    }

    internal static Rect ResolveCrop(Rect outer, Rect visible, Rect pane, int width, int height)
    {
        bool outerMatches = outer.Width == width && outer.Height == height;
        bool visibleMatches = visible.Width == width && visible.Height == height;
        Require(!outerMatches || !visibleMatches || outer == visible, "Ambiguous frame origin. Capture refused.");
        return Crop(visibleMatches ? visible : outer, pane, width, height);
    }

    private static (Rect Outer, Rect Visible, Rect Pane) Measure(nint hwnd, nint pane)
    {
        Marshal.ThrowExceptionForHR(DwmGetWindowAttribute(hwnd, 9, out var visible, 16));
        Require(GetWindowRect(hwnd, out var outer), "Unknown frame bounds.");
        Require(GetClientRect(pane, out var client), "Unknown pane bounds.");
        int w = client.Width, h = client.Height;
        Require(ClientToScreen(pane, ref client), "Cannot locate the editor pane.");
        return (outer, visible, new(client.Left, client.Top, client.Left + w, client.Top + h));
    }

    internal static byte[] Read(nint hwnd, nint pane, Action guard)
    {
        Require(GraphicsCaptureSession.IsSupported(), "Windows Graphics Capture unavailable.");
        var dpi = SetThreadDpiAwarenessContext(-4);
        Require(dpi != 0, "Cannot establish physical pixel coordinates.");
        try
        {
            guard();
            var item = Item(hwnd);
            int w = item.Size.Width, h = item.Size.Height;
            Require(w is > 0 and <= 8192 && h is > 0 and <= 8192 && w * h <= 24000000, "Unsupported frame size.");
            var layout = Measure(hwnd, pane);
            using var device = Device();
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, item.Size);
            using var session = pool.CreateCaptureSession(item);
            session.IsCursorCaptureEnabled = false;
            guard();
            session.StartCapture();
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 3000)
            {
                Thread.Sleep(60);
                guard();
                using var frame = pool.TryGetNextFrame();
                if (frame == null) continue;
                int cw = frame.ContentSize.Width, ch = frame.ContentSize.Height;
                if (cw < 1 || ch < 1) continue;
                Require(Measure(hwnd, pane) == layout, "Layout changed.");
                var crop = ResolveCrop(layout.Outer, layout.Visible, layout.Pane, cw, ch);
                Require(cw <= w && ch <= h, "Frame does not fit the allocated surface.");
                using var bitmap = SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface).AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
                Require(bitmap.PixelWidth == w && bitmap.PixelHeight == h && bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8, "Unexpected capture surface.");
                var buffer = new global::Windows.Storage.Streams.Buffer((uint)(w * h * 4));
                bitmap.CopyToBuffer(buffer);
                int[] pixels = new int[crop.Width * crop.Height];
                var row = new byte[crop.Width * 4];
                for (int y = 0; y < crop.Height; y++)
                {
                    System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.CopyTo(
                        buffer, (uint)(((crop.Top + y) * w + crop.Left) * 4), row, 0, row.Length);
                    System.Buffer.BlockCopy(row, 0, pixels, (crop.Height - y - 1) * row.Length, row.Length);
                }
                guard();
                Require(Measure(hwnd, pane) == layout, "Pane changed during capture.");
                if (PaneImage.HasContent(pixels, crop.Width, crop.Height)) return PaneImage.Encode(pixels, crop.Width, crop.Height);
            }
            throw new IOException("No usable frame from the Hammer window. Nothing saved.");
        }
        finally { SetThreadDpiAwarenessContext(dpi); }
    }
}
