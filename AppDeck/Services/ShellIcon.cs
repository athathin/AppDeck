using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AppDeck.Services;

/// <summary>
/// A file's icon at a large size, with its transparency. A program's is read from its own file: Windows keeps the icon it once
/// showed for a path, also after an update brought another one. Everything else comes from Windows, as Explorer shows it.
/// </summary>
internal static class ShellIcon
{
    private static readonly Dictionary<string, BitmapSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static BitmapSource? Get(string path, int size, DateTime? written)
    {
        var key = $"{path}|{size}|{written?.Ticks}";
        if (Cache.TryGetValue(key, out var hit)) return hit;
        BitmapSource? image = null;
        try { image = Own(path, size) ?? Load(path, size); }
        catch (Exception e) { Log.Write(e, "Icon " + path); }
        return Cache[key] = image;
    }

    /// <summary>The icon inside a program; null when it has none.</summary>
    private static BitmapSource? Own(string path, int size)
    {
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        var icon = new IntPtr[1];
        if (PrivateExtractIcons(path, 0, size, size, icon, null, 1, 0) != 1 || icon[0] == IntPtr.Zero) return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(icon[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally { DestroyIcon(icon[0]); }
    }

    private static BitmapSource? Load(string path, int size)
    {
        if (!System.IO.File.Exists(path)) return null;
        var iid = typeof(IShellItemImageFactory).GUID;
        SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory);
        try
        {
            if (factory.GetImage(new Side { Width = size, Height = size }, 0x1 /* BIGGERSIZEOK */ | 0x4 /* ICONONLY */, out var bitmap) != 0) return null;
            try
            {
                var bm = new BITMAP();
                if (GetObject(bitmap, Marshal.SizeOf<BITMAP>(), ref bm) == 0) return null;
                int w = bm.Width, h = Math.Abs(bm.Height);
                var info = new BITMAPINFO
                {
                    Header = new BITMAPINFOHEADER
                    {
                        Size = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), Width = w, Height = -h, Planes = 1, BitCount = 32
                    }
                };
                var pixels = new byte[w * h * 4];
                var dc = GetDC(IntPtr.Zero);
                try
                {
                    if (GetDIBits(dc, bitmap, 0, (uint)h, pixels, ref info, 0) == 0) return null;
                }
                finally { ReleaseDC(IntPtr.Zero, dc); }
                // the shell's bitmap is premultiplied BGRA, top-down as asked
                var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
                source.Freeze();
                return source;
            }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Side size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Side { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER Header;
        // room for the 3 masks / a color table GetDIBits may write
        public uint C0, C1, C2, C3;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[]? ids, uint count, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr obj, int size, ref BITMAP bitmap);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, byte[] bits, ref BITMAPINFO info, uint usage);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
}
