using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcInfo.Platform;

/// <summary>
/// Действия Проводника над найденным файлом: открыть программой по умолчанию, показать в папке, свойства и настоящее
/// контекстное меню Проводника (IContextMenu - те же пункты, что по правой кнопке в Проводнике, включая чужие расширения).
/// </summary>
public static class ShellOps
{
    public static bool Open(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return true;
    }

    public static bool Select(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return false;
        using var p = Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = false });
        return true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string? lpVerb, lpFile, lpParameters, lpDirectory;
        public int nShow;
        public IntPtr hInstApp, lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon, hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);

    /// <summary>Окно «Свойства» Проводника.</summary>
    public static bool Properties(IntPtr hwnd, string path)
    {
        var info = new SHELLEXECUTEINFO { cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(), fMask = 0x0000000C /* INVOKEIDLIST */, hwnd = hwnd, lpVerb = "properties", lpFile = path, nShow = 1 };
        return ShellExecuteEx(ref info);
    }

    // ---- контекстное меню Проводника ----

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, out uint eaten, out IntPtr pidl, ref uint attrs);
        void EnumObjects(IntPtr hwnd, int flags, out IntPtr enumIdList);
        void BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        void BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        void CreateViewObject(IntPtr hwnd, ref Guid riid, out IntPtr ppv);
        void GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);
        void GetUIObjectOf(IntPtr hwnd, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr cmd, uint type, IntPtr reserved, IntPtr name, uint cch);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpDirectory;
        public int nShow;
        public uint dwHotKey;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.LPStr)] public string? lpTitle;
        public IntPtr lpVerbW;
        public string? lpParametersW, lpDirectoryW, lpTitleW;
        public int ptX, ptY;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr h);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr h, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr p);

    /// <summary>
    /// Показать меню Проводника для файла в точке экрана (пиксели) и выполнить выбранный пункт. Вернуть false, если меню
    /// не построилось (тогда окно показывает своё).
    /// </summary>
    public static bool ContextMenu(IntPtr hwnd, string path, int x, int y)
    {
        if (SHParseDisplayName(path, IntPtr.Zero, out var pidl, 0, out _) != 0 || pidl == IntPtr.Zero) return false;
        IntPtr folderPtr = IntPtr.Zero, menuPtr = IntPtr.Zero, hmenu = IntPtr.Zero;
        try
        {
            var iidFolder = typeof(IShellFolder).GUID;
            if (SHBindToParent(pidl, ref iidFolder, out folderPtr, out var child) != 0) return false;
            var folder = (IShellFolder)Marshal.GetObjectForIUnknown(folderPtr);
            var iidMenu = typeof(IContextMenu).GUID;
            folder.GetUIObjectOf(hwnd, 1, new[] { child }, ref iidMenu, IntPtr.Zero, out menuPtr);
            var menu = (IContextMenu)Marshal.GetObjectForIUnknown(menuPtr);
            hmenu = CreatePopupMenu();
            const uint first = 1, last = 0x7FFF;
            if (menu.QueryContextMenu(hmenu, 0, first, last, 0x00000000 /* CMF_NORMAL */) < 0) return false;
            var cmd = TrackPopupMenuEx(hmenu, 0x0100 /* TPM_RETURNCMD */ | 0x0002 /* TPM_RIGHTBUTTON */, x, y, hwnd, IntPtr.Zero);
            if (cmd == 0) return true; // закрыли без выбора
            var info = new CMINVOKECOMMANDINFOEX
            {
                cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(), fMask = 0x00004000 /* UNICODE */ | 0x20000000 /* PTINVOKE */, hwnd = hwnd,
                lpVerb = (IntPtr)(cmd - first), lpVerbW = (IntPtr)(cmd - first), nShow = 1, ptX = x, ptY = y,
            };
            menu.InvokeCommand(ref info);
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException) { return false; }
        finally
        {
            if (hmenu != IntPtr.Zero) DestroyMenu(hmenu);
            if (menuPtr != IntPtr.Zero) Marshal.Release(menuPtr);
            if (folderPtr != IntPtr.Zero) Marshal.Release(folderPtr);
            CoTaskMemFree(pidl);
        }
    }
}
