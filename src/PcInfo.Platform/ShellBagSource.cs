using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PcInfo.Core.ShellBags;

namespace PcInfo.Platform;

/// <summary>
/// История папок из живого реестра текущего пользователя (только чтение): ветки BagMRU в NTUSER (Software\Microsoft\Windows\Shell)
/// и UsrClass (Local Settings\...\Shell) снимаются в память вместе со временем записи ключей (RegQueryInfoKey) - ключи сразу
/// закрываются. Очистка - отдельный класс, только по выбору и после копии .reg.
/// </summary>
public sealed class ShellBagSource : IShellBagSource
{
    public const string NtUserPath = @"Software\Microsoft\Windows\Shell\BagMRU";
    public const string UsrClassPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\BagMRU";

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryInfoKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle key, IntPtr cls, IntPtr clsLen, IntPtr reserved, IntPtr subKeys,
        IntPtr maxSubKeyLen, IntPtr maxClassLen, IntPtr values, IntPtr maxValueNameLen, IntPtr maxValueLen, IntPtr security, out long lastWrite);

    public IReadOnlyList<BagRoot> Live()
    {
        var res = new List<BagRoot>();
        foreach (var (name, path) in new[] { ("NTUSER", NtUserPath), ("UsrClass", UsrClassPath) })
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(path);
                if (k is not null) res.Add(new BagRoot(name, @"HKCU\" + path, Snapshot(k, "BagMRU", 0), true));
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { /* ветка закрыта */ }
        }
        return res;
    }

    public static MemNode Snapshot(RegistryKey k, string name, int depth)
    {
        DateTime? lw = null;
        try { if (RegQueryInfoKey(k.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var ft) == 0 && ft > 0) lw = DateTime.FromFileTimeUtc(ft); }
        catch (Exception e) when (e is ArgumentOutOfRangeException or ObjectDisposedException) { }
        var node = new MemNode(name, lw);
        foreach (var v in k.GetValueNames())
            if (k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is { } val) node.Values[v] = val;
        if (depth >= BagTree.MaxDepth) return node;
        foreach (var s in k.GetSubKeyNames())
        {
            try
            {
                using var sk = k.OpenSubKey(s);
                if (sk is not null) node.Children.Add(Snapshot(sk, s, depth + 1));
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return node;
    }
}

/// <summary>
/// Очистка выбранных записей истории папок в живом реестре текущего пользователя: сначала копия родительского ключа в .reg
/// (reg.exe export), потом удаление значения и подключа записи и номера из MRUListEx. Только HKCU, только выбранное.
/// </summary>
public sealed class ShellBagCleaner : IBagCleaner
{
    public string Backup(string keyPath, string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var psi = new ProcessStartInfo("reg.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "export", keyPath, file, "/y" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.WaitForExit(30000);
        if (p.ExitCode != 0 || !File.Exists(file)) throw new IOException("reg export: " + p.StandardError.ReadToEnd().Trim());
        return file;
    }

    public void Remove(string parentKey, string valueName)
    {
        if (!parentKey.StartsWith(@"HKCU\", StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException("only HKCU");
        using var k = Registry.CurrentUser.OpenSubKey(parentKey[5..], writable: true) ?? throw new IOException("key not found");
        var n = int.Parse(valueName, System.Globalization.CultureInfo.InvariantCulture);
        k.DeleteValue(valueName, throwOnMissingValue: false);
        k.DeleteSubKeyTree(valueName, throwOnMissingSubKey: false);
        if (k.GetValue("MRUListEx") is byte[] mru) k.SetValue("MRUListEx", BagTree.RemoveFromMru(mru, n), RegistryValueKind.Binary);
    }
}
