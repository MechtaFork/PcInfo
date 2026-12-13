using System.IO;
using PcInfo.Platform;

namespace PcInfo.App.ViewModels;

/// <summary>Настоящие источники Windows.</summary>
public static class RealServices
{
    public static AppServices Create(string exePath)
    {
        var privilege = new PrivilegeSource();
        bool Admin()
        {
            try { return privilege.IsAdministrator; }
            catch { return false; }
        }
        var ports = new IpHelperPortSource();
        return new AppServices(
            RealSources.Hardware,
            () => new LhmSensorSource(Admin()),
            ports,
            new ProcessInfoSource(),
            new UsbSource(),
            new BenchFileSystem(),
            Admin,
            exePath) { FreeMemory = MemoryStatus.FreeBytes, Stats = () => new SystemStatsSource(), BenchHistoryPath = PcInfo.Core.Bench.BenchHistory.DefaultPath(), Gpu = new D3D11Bench(), Video = new MfVideoBench(), Dpc = new EtwDpcSource(Admin),
                FastScan = (root, p, ct) => MftScanner.Applies(root, Admin()) ? MftScanner.TryScan(root, p, ct) : null,
                Recycler = new ShellRecycler(), RecycleBinSize = ShellRecycler.RecycleBinSize,
                DiskCacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcInfo", "diskscan"),
                Tasks = new TaskSource(), ProcControl = new ProcessControl(), TaskActions = new TaskActions(exePath),
                ShellBags = new ShellBagSource(), BagCleaner = new ShellBagCleaner(),
                SearchDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcInfo", "search"), SearchWatch = true,
                ShellOpen = ShellOps.Open, ShellSelect = ShellOps.Select, ShellMenu = ShellOps.ContextMenu, ShellProperties = ShellOps.Properties };
    }
}
