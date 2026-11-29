using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RGBender;

internal static class DesktopColorSampler
{
    private const int SampleSide = 24;
    private const int SampleBytes = SampleSide * SampleSide * 4;
    private const int Halftone = 4;
    private const uint SourceCopy = 0x00CC0020;

    public static (RgbColor Left, RgbColor Right) Capture(int edgePercent)
    {
        int width = GetSystemMetrics(0);
        int height = GetSystemMetrics(1);
        int edgeWidth = Math.Max(1, width * edgePercent / 100);
        if (width <= 0 || height <= 0)
            throw new InvalidOperationException("Windows did not report a primary display.");

        nint screen = GetDC(0);
        if (screen == 0)
            throw new InvalidOperationException("Windows screen capture is unavailable.");

        nint memory = 0;
        nint bitmap = 0;
        nint previous = 0;
        try
        {
            memory = CreateCompatibleDC(screen);
            if (memory == 0)
                throw new Win32Exception();

            var header = new BitmapHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapHeader>(),
                Width = SampleSide,
                Height = -SampleSide,
                Planes = 1,
                BitCount = 32
            };
            bitmap = CreateDIBSection(memory, ref header, 0, out nint pixels, 0, 0);
            if (bitmap == 0 || pixels == 0)
                throw new Win32Exception();

            previous = SelectObject(memory, bitmap);
            if (previous == 0 || previous == -1)
                throw new Win32Exception();

            if (SetStretchBltMode(memory, Halftone) == 0 || !SetBrushOrgEx(memory, 0, 0, 0))
                throw new Win32Exception();

            var buffer = new byte[SampleBytes];
            return (SampleEdge(0), SampleEdge(width - edgeWidth));

            RgbColor SampleEdge(int left)
            {
                if (!StretchBlt(memory, 0, 0, SampleSide, SampleSide, screen, left, 0, edgeWidth, height, SourceCopy) ||
                    !GdiFlush())
                    throw new Win32Exception();

                Marshal.Copy(pixels, buffer, 0, buffer.Length);
                int red = 0, green = 0, blue = 0;
                for (int i = 0; i < buffer.Length; i += 4)
                {
                    blue += buffer[i];
                    green += buffer[i + 1];
                    red += buffer[i + 2];
                }

                int count = SampleSide * SampleSide;
                return new RgbColor((byte)(red / count), (byte)(green / count), (byte)(blue / count));
            }
        }
        finally
        {
            if (previous != 0 && previous != -1)
                SelectObject(memory, previous);
            if (bitmap != 0)
                DeleteObject(bitmap);
            if (memory != 0)
                DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint ImageSize;
        public int XPixelsPerMeter;
        public int YPixelsPerMeter;
        public uint ColorsUsed;
        public uint ImportantColors;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, uint usage, out nint pixels, nint section, uint offset);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint SelectObject(nint dc, nint obj);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint obj);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int SetStretchBltMode(nint dc, int mode);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetBrushOrgEx(nint dc, int x, int y, nint previousOrigin);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(nint destination, int xDest, int yDest, int widthDest, int heightDest,
        nint source, int xSrc, int ySrc, int widthSrc, int heightSrc, uint rasterOperation);

    [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlush();
}
