using System.Runtime.InteropServices;
using PcInfo.Core.DiskUsage;

namespace PcInfo.Platform;

/// <summary>
/// Удаление ТОЛЬКО в Корзину Windows (SHFileOperation с FOF_ALLOWUNDO), без окон подтверждения Проводника: своё
/// подтверждение с итогом показывает программа. Занятые файлы пропускаются (Windows оставит их на месте).
/// </summary>
public sealed class ShellRecycler : IRecycler
{
    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400, FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO info);

    public int Recycle(IReadOnlyList<string> paths)
    {
        var sent = 0;
        // по одному: один занятый файл не должен отменять остальные; FOF_WANTNUKEWARNING - если Корзина не примет
        // (сетевой диск, слишком большой файл), Windows спросит, а не удалит молча насовсем
        foreach (var p in paths)
        {
            if (!File.Exists(p) && !Directory.Exists(p)) continue;
            var op = new SHFILEOPSTRUCT
            {
                wFunc = FO_DELETE, pFrom = p + "\0\0",
                fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
            };
            if (SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(p) && !Directory.Exists(p)) sent++;
        }
        return sent;
    }

    /// <summary>Сколько в Корзине (все диски): байт и объектов; не удалось - null.</summary>
    public static (long Bytes, long Files)? RecycleBinSize()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : null;
    }
}
