using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace OpenFilesCompanion;

static class FileIcons
{
    static readonly Dictionary<string, string> cache = new(StringComparer.OrdinalIgnoreCase);

    public static string Get(string extension)
    {
        if (cache.TryGetValue(extension, out var cached)) return cached;
        // USEFILEATTRIBUTES reads the association, not a local or remote document.
        var result = SHGetFileInfo(extension.Length == 0 ? "file" : "." + extension, 0x80, out var info,
            (uint)Marshal.SizeOf<ShellFileInfo>(), 0x100 | 0x10);
        if (result == IntPtr.Zero || info.Icon == IntPtr.Zero)
            throw new InvalidOperationException("Windows could not load the file-type icon.");
        try
        {
            using var icon = Icon.FromHandle(info.Icon);
            using var image = icon.ToBitmap();
            using var stream = new MemoryStream();
            image.Save(stream, ImageFormat.Png);
            return cache[extension] = "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
        }
        finally { DestroyIcon(info.Icon); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyIcon(IntPtr icon);
}
