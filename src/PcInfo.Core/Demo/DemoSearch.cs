using PcInfo.Core.Search;

namespace PcInfo.Core.Demo;

/// <summary>Индекс для кадров и законов вида «Поиска файлов»: постоянные имена и даты, без настоящих путей человека.</summary>
public static class DemoSearch
{
    public static readonly DateTime T0 = new(2026, 12, 12, 10, 30, 0, DateTimeKind.Utc);

    public static FileIndex Index()
    {
        var idx = new FileIndex { BuiltUtc = T0, UpdatedUtc = T0 };
        int Dir(int parent, string name, int days = 3) => idx.Add(parent, new IndexEntry(name, true, 0, T0.AddDays(-days), T0.AddDays(-days - 40), T0, FileAttributes.Directory));
        void File(int parent, string name, long size, int hours, FileAttributes a = FileAttributes.Archive) =>
            idx.Add(parent, new IndexEntry(name, false, size, T0.AddHours(-hours), T0.AddHours(-hours - 300), T0, a));
        var c = Dir(-1, @"C:\");
        var users = Dir(c, "Users");
        var demo = Dir(users, "Demo");
        var docs = Dir(demo, "Documents");
        var reports = Dir(docs, "Reports 2026");
        File(reports, "report-january.pdf", 1_482_113, 8200);
        File(reports, "report-november.pdf", 2_015_940, 610);
        File(reports, "report-december.docx", 88_231, 2);
        File(reports, "budget.xlsx", 412_008, 26);
        File(docs, "notes.txt", 3_212, 1);
        File(docs, "readme.md", 9_870, 50);
        var pics = Dir(demo, "Pictures");
        var trip = Dir(pics, "Cappadocia trip");
        for (var k = 1; k <= 12; k++) File(trip, $"IMG_{2040 + k}.jpg", 3_100_000 + k * 91_337, 400 + k);
        File(pics, "wallpaper.png", 6_822_004, 900);
        var music = Dir(demo, "Music");
        File(music, "track 01 - intro.mp3", 4_512_330, 3000);
        File(music, "track 02 - city.flac", 31_884_102, 3000);
        var video = Dir(demo, "Videos");
        File(video, "showreel-4k.mp4", 1_288_400_112, 72);
        File(video, "lecture-recording.mkv", 812_004_993, 160);
        var dl = Dir(demo, "Downloads", 0);
        File(dl, "setup-tool.exe", 54_220_100, 5);
        File(dl, "dataset.zip", 702_118_400, 30);
        File(dl, "report-draft.txt", 12_044, 3, FileAttributes.Archive | FileAttributes.ReadOnly);
        Dir(dl, "empty folder", 0);
        var app = Dir(demo, "AppData");
        idx.Update(app, new IndexEntry("AppData", true, 0, T0.AddDays(-1), T0.AddDays(-400), T0, FileAttributes.Directory | FileAttributes.Hidden));
        File(app, "settings.ini", 1_024, 4, FileAttributes.Hidden);
        var win = Dir(c, "Windows", 30);
        File(win, "explorer.exe", 5_412_864, 2400, FileAttributes.System | FileAttributes.Archive);
        File(win, "notepad.exe", 360_448, 2400, FileAttributes.System | FileAttributes.Archive);
        var d = Dir(-1, @"D:\");
        var proj = Dir(d, "Projects");
        var pc = Dir(proj, "PcInfo");
        File(pc, "PcInfo.sln", 4_221, 6);
        File(pc, "README.md", 18_904, 6);
        var backup = Dir(d, "Backup", 60);
        File(backup, "report-january.pdf", 1_482_113, 8200);
        File(backup, "photos-2025.zip", 4_912_330_112, 9000);
        idx.BuildOrders();
        return idx;
    }
}

/// <summary>Драйверы для кадров и законов вида (постоянные, как на обычном ПК).</summary>
public static class DemoDrivers
{
    public static IReadOnlyList<PcInfo.Core.Hardware.DriverInfo> List() => new PcInfo.Core.Hardware.DriverInfo[]
    {
        new("NVIDIA GeForce RTX 5060 Ti", "DISPLAY", "32.0.15.8180", new DateTime(2026, 11, 20), "NVIDIA", true),
        new("Realtek PCIe 2.5GbE Family Controller", "NET", "10.68.815.2023", new DateTime(2025, 8, 15), "Realtek", true),
        new("Intel(R) Wi-Fi 6 AX200 160MHz", "NET", "23.60.0.10", new DateTime(2025, 3, 2), "Intel", true),
        new("Realtek High Definition Audio", "MEDIA", "6.0.9600.1", new DateTime(2024, 9, 1), "Realtek", true),
        new("USB Root Hub (USB 3.0)", "USB", "10.0.26100.1", new DateTime(2006, 6, 21), "Microsoft", true),
        new("AMD GPIO Controller", "SYSTEM", "2.2.0.130", new DateTime(2023, 5, 10), "Advanced Micro Devices, Inc", true),
        new("Standard NVM Express Controller", "SCSIADAPTER", "10.0.26100.1", new DateTime(2006, 6, 21), "Microsoft", true),
        new("Samsung SSD 980 PRO 1TB", "DISKDRIVE", "10.0.26100.1", new DateTime(2006, 6, 21), "Microsoft", true),
        new("Old Gamepad Driver", "HIDCLASS", "1.0.0.3", new DateTime(2019, 1, 7), "Unknown Vendor", false),
    };
}
