using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Effects;
using Engine.Multimedia.Rendering;
using SDL3;

namespace Engine.Viewer;

/// <summary>
/// Specialized qualification of presentation: a mixed frame of known color patches is shown in a
/// window and read back from the desktop, then compared with the offscreen readback. It catches a
/// second or missing sRGB encoding on the swapchain path, which offscreen capture cannot see.
/// Needs an unlocked, unobstructed, standard-dynamic-range desktop.
/// </summary>
public static partial class PresentCheck
{
    private const int Size = 256;
    private const int Tolerance = 2;

    public static object Run(string? backend, out bool passed)
    {
        SetProcessDPIAware();
        var white = new byte[64 * 128 * 4];
        for (var i = 0; i < white.Length; i += 4)
        {
            (white[i], white[i + 1], white[i + 2], white[i + 3]) = (255, 255, 255, 128);
        }

        var half = EffectVisual.Create(
            "half-white",
            8,
            90,
            [0],
            SpriteTimeline.Create([0], [null], [], null, loop: false),
            [new EffectImage(0, 0, new RgbaImage(64, 128, white))]);

        using var device = GraphicsDevice.Create(backend, debug: true);
        using var renderer = new SpriteRenderer(device, [], new RendererOptions { Effects = [half] });
        using var target = renderer.CreateTarget(Size, Size);
        using var window = new GameWindow(device, "Engine presentation check", Size, Size);
        SDL.SetWindowAlwaysOnTop(window.Handle, true);
        window.TakeFocus();

        // Gray 128 clear, with half white over its left half: 128 stays 128, the blend is 188 + gray.
        var camera = new Camera(0, 90, 8);
        var frame = new FramePreparer(renderer.Atlas, renderer.Effects);
        frame.Begin(camera, Size, Size);
        frame.AddEffect(new EffectInstance(1, half, new Vector3(-16, 0, -8)));
        frame.Complete();
        var clear = new Vector4(128 / 255f, 64 / 255f, 32 / 255f, 1);
        var presented = false;
        for (var i = 0; i < 30; i++)
        {
            SDL.PumpEvents();
            presented |= renderer.Render(target, frame, clear, window, waitForCompletion: true).Presented;
            SDL.Delay(20);
        }

        var offscreen = renderer.ReadPixels(target);
        var screen = Capture(window.NativeHandle, out var width, out var height);
        var samples = new List<object>();
        passed = presented;
        foreach (var (name, x, y) in new[] { ("blended", 0.125, 0.5), ("clear-beside", 0.75, 0.5), ("clear-above", 0.125, 0.1) })
        {
            var expected = offscreen[(int)(x * Size), (int)(y * Size)];
            var at = (((int)(y * height) * width) + (int)(x * width)) * 4;
            var (b, g, r) = (screen[at], screen[at + 1], screen[at + 2]);
            var matches = Math.Abs(expected.R - r) <= Tolerance && Math.Abs(expected.G - g) <= Tolerance && Math.Abs(expected.B - b) <= Tolerance;
            passed &= matches;
            samples.Add(new { name, offscreen = new int[] { expected.R, expected.G, expected.B }, screen = new int[] { r, g, b }, matches });
        }

        return new { passed, presented, clientWidth = width, clientHeight = height, tolerance = Tolerance, samples, gpu = device.Diagnostics };
    }

    /// <summary>The window's client area as composed on the desktop, BGRA, top row first.</summary>
    private static byte[] Capture(nint window, out int width, out int height)
    {
        Point origin = default;
        if (!GetClientRect(window, out var client) || !ClientToScreen(window, ref origin))
        {
            throw new InvalidOperationException("the window has no client area");
        }

        (width, height) = (client.Right - client.Left, client.Bottom - client.Top);
        var desktop = GetDC(0);
        var memory = CreateCompatibleDC(desktop);
        var bitmap = CreateCompatibleBitmap(desktop, width, height);
        try
        {
            var previous = SelectObject(memory, bitmap);
            const uint SourceCopy = 0x00CC0020;
            if (!BitBlt(memory, 0, 0, width, height, desktop, origin.X, origin.Y, SourceCopy))
            {
                throw new InvalidOperationException("the desktop cannot be read in this session");
            }

            SelectObject(memory, previous);
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            var pixels = new byte[width * height * 4];
            return GetDIBits(desktop, bitmap, 0, (uint)height, pixels, ref info, 0) == height
                ? pixels
                : throw new InvalidOperationException("the captured bitmap could not be read");
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            _ = ReleaseDC(0, desktop);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant, Colors;
    }

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessDPIAware();

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out Rect rect);

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint window, ref Point point);

    [LibraryImport("user32")]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32")]
    private static partial int ReleaseDC(nint window, nint context);

    [LibraryImport("gdi32")]
    private static partial nint CreateCompatibleDC(nint context);

    [LibraryImport("gdi32")]
    private static partial nint CreateCompatibleBitmap(nint context, int width, int height);

    [LibraryImport("gdi32")]
    private static partial nint SelectObject(nint context, nint value);

    [LibraryImport("gdi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);

    [LibraryImport("gdi32")]
    private static partial int GetDIBits(nint context, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapInfo info, uint usage);

    [LibraryImport("gdi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint value);

    [LibraryImport("gdi32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint context);
}
