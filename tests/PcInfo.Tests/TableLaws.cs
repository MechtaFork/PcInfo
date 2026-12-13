using PcInfo.Core;
using PcInfo.Core.Hardware;
using PcInfo.Core.Sources;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// Таблицы перевода кодов в имена (JEDEC, PNP, шины, типы памяти): каждая строка таблицы
/// проверяется, неизвестный код проходит как есть или даёт null, а не выдуманное имя.
/// </summary>
public class TableLaws
{
    [Theory]
    [InlineData("DEL", "Dell")] [InlineData("SAM", "Samsung")] [InlineData("SEC", "Samsung")] [InlineData("GSM", "LG")]
    [InlineData("AUS", "ASUS")] [InlineData("ACR", "Acer")] [InlineData("BNQ", "BenQ")] [InlineData("AOC", "AOC")]
    [InlineData("PHL", "Philips")] [InlineData("HWP", "HP")] [InlineData("HPN", "HP")] [InlineData("LEN", "Lenovo")]
    [InlineData("VSC", "ViewSonic")] [InlineData("MSI", "MSI")] [InlineData("MSG", "MSI")] [InlineData("GBT", "Gigabyte")]
    [InlineData("SNY", "Sony")] [InlineData("AUO", "AU Optronics")] [InlineData("BOE", "BOE")] [InlineData("CMN", "Chimei Innolux")]
    [InlineData("LGD", "LG Display")] [InlineData("SHP", "Sharp")] [InlineData("IVM", "iiyama")] [InlineData("NEC", "NEC")]
    [InlineData("HSD", "HKC")] [InlineData("HKC", "HKC")] [InlineData("XMI", "Xiaomi")] [InlineData("ZZZ", "ZZZ")]
    public void Коды_производителей_мониторов(string pnp, string name) => Assert.Equal(name, Edid.VendorName(pnp));

    [Fact]
    public void Код_PNP_из_двух_байт_и_мусор_как_вопрос()
    {
        Assert.Equal("DEL", Edid.ManufacturerId(0x10, 0xAC));
        Assert.Equal("???", Edid.ManufacturerId(0x00, 0x00));
        Assert.Equal("???", Edid.ManufacturerId(0xFF, 0xFF));
    }

    [Theory]
    [InlineData("80CE", "Samsung")] [InlineData("CE00", "Samsung")] [InlineData("80CE000080CE", "Samsung")] [InlineData("Samsung", "Samsung")]
    [InlineData("80AD", "SK hynix")] [InlineData("AD00", "SK hynix")] [InlineData("80AD000080AD", "SK hynix")] [InlineData("Hynix", "SK hynix")] [InlineData("SK Hynix", "SK hynix")]
    [InlineData("802C", "Micron")] [InlineData("2C00", "Micron")] [InlineData("802C0000802C", "Micron")] [InlineData("Micron", "Micron")]
    [InlineData("859B", "Crucial")] [InlineData("9B05", "Crucial")] [InlineData("Crucial", "Crucial")]
    [InlineData("04CD", "G.Skill")] [InlineData("CD04", "G.Skill")] [InlineData("G-Skill", "G.Skill")] [InlineData("G.Skill", "G.Skill")]
    [InlineData("0198", "Kingston")] [InlineData("9801", "Kingston")] [InlineData("Kingston", "Kingston")]
    [InlineData("029E", "Corsair")] [InlineData("9E02", "Corsair")] [InlineData("Corsair", "Corsair")]
    [InlineData("04EF", "Team Group")] [InlineData("0443", "ADATA")] [InlineData("ADATA", "ADATA")] [InlineData("8551", "Qimonda")]
    [InlineData("0194", "Smart Modular")] [InlineData("051E", "Kingmax")] [InlineData("1E05", "Kingmax")] [InlineData("0783", "Transcend")]
    [InlineData("Patriot", "Patriot")]
    public void Коды_JEDEC_производителей_памяти(string raw, string name) => Assert.Equal(name, HardwareCollector.MemoryVendor(raw));

    [Fact]
    public void Типы_и_форм_факторы_памяти()
    {
        var types = new Dictionary<long, string> { [20] = "DDR", [21] = "DDR2", [24] = "DDR3", [26] = "DDR4", [27] = "LPDDR", [28] = "LPDDR2",
            [29] = "LPDDR3", [30] = "LPDDR4", [34] = "DDR5", [35] = "LPDDR5" };
        foreach (var (code, name) in types) Assert.Equal(name, HardwareCollector.MemoryType(code));
        Assert.Null(HardwareCollector.MemoryType(0));
        Assert.Null(HardwareCollector.MemoryType(null));
        Assert.Equal("DIMM", HardwareCollector.FormFactor(8));
        Assert.Equal("SO-DIMM", HardwareCollector.FormFactor(12));
        Assert.Null(HardwareCollector.FormFactor(0));
        Assert.Null(HardwareCollector.MemoryVendor(null));
        Assert.Null(HardwareCollector.MemoryVendor("Unknown"));
    }

    [Fact]
    public void Шины_носители_состояние_производители_видеокарт()
    {
        var bus = new Dictionary<long, string> { [1] = "SCSI", [3] = "ATA", [6] = "Fibre Channel", [7] = "USB", [8] = "RAID", [9] = "iSCSI",
            [10] = "SAS", [11] = "SATA", [12] = "SD", [13] = "MMC", [15] = "VHD", [16] = "Storage Spaces", [17] = "NVMe" };
        foreach (var (code, name) in bus) Assert.Equal(name, HardwareCollector.BusName(code));
        Assert.Null(HardwareCollector.BusName(99));
        Assert.Equal(DiskMedia.Hdd, HardwareCollector.MediaOf(3));
        Assert.Equal(DiskMedia.Ssd, HardwareCollector.MediaOf(4));
        Assert.Equal(DiskMedia.Scm, HardwareCollector.MediaOf(5));
        Assert.Equal(DiskMedia.Unknown, HardwareCollector.MediaOf(0));
        Assert.Equal("ok", HardwareCollector.HealthOf(0));
        Assert.Equal("warning", HardwareCollector.HealthOf(1));
        Assert.Equal("bad", HardwareCollector.HealthOf(2));
        Assert.Null(HardwareCollector.HealthOf(5));
        Assert.Equal("NVIDIA", HardwareCollector.VendorOf(0x10DE));
        Assert.Equal("AMD", HardwareCollector.VendorOf(0x1002));
        Assert.Equal("AMD", HardwareCollector.VendorOf(0x1022));
        Assert.Equal("Intel", HardwareCollector.VendorOf(0x8086));
        Assert.Equal("Microsoft", HardwareCollector.VendorOf(0x1414));
        Assert.Equal("Qualcomm", HardwareCollector.VendorOf(0x5143));
        Assert.Null(HardwareCollector.VendorOf(0x1234));
        Assert.Equal("AMD", HardwareCollector.CpuVendor("AuthenticAMD"));
        Assert.Equal("Intel", HardwareCollector.CpuVendor("GenuineIntel"));
        Assert.Equal("VIA", HardwareCollector.CpuVendor("VIA"));
        Assert.Equal((0x10DEu, 0x2D04u), HardwareCollector.PciIds(@"PCI\VEN_10DE&DEV_2D04&SUBSYS_1"));
        Assert.Null(HardwareCollector.PciIds("USB\\VID_1"));
        Assert.Null(HardwareCollector.PciIds(null));
        foreach (var k in new[] { SourceStatus.AccessDenied, SourceStatus.NotAvailable, SourceStatus.Error })
            Assert.Equal(k switch { SourceStatus.AccessDenied => NoteKind.NeedsAdmin, SourceStatus.NotAvailable => NoteKind.NotAvailable, _ => NoteKind.ReadError },
                HardwareCollector.KindOf(k));
        Assert.Equal("SSD", InfoSections.MediaName(DiskMedia.Ssd, Lang.Ru));
        Assert.Equal("HDD", InfoSections.MediaName(DiskMedia.Hdd, Lang.En));
        Assert.Equal("SCM", InfoSections.MediaName(DiskMedia.Scm, Lang.En));
        Assert.Null(InfoSections.MediaName(DiskMedia.Unknown, Lang.En));
    }

    [Fact]
    public void Заглушки_производителей_все()
    {
        foreach (var j in new[] { "to be filled by o.e.m.", "To Be Filled By OEM", "default string", "system product name", "system manufacturer",
                     "system version", "not applicable", "not specified", "none", "n/a", "x.x", "base board product name",
                     "base board manufacturer", "type1productconfigid", "o.e.m.", "oem", "undefined", "unknown", "0", "123456789", "" })
            Assert.Null(HardwareCollector.Clean(j));
        Assert.Null(HardwareCollector.Clean(null));
    }

    [Fact]
    public void Числа_любого_типа()
    {
        Assert.Equal(5, Raw.Long((short)5));
        Assert.Equal(5, Raw.Long((ushort)5));
        Assert.Equal(5, Raw.Long((byte)5));
        Assert.Equal(-5, Raw.Long((sbyte)-5));
        Assert.Equal(1, Raw.Long(true));
        Assert.Equal(0, Raw.Long(false));
        Assert.Equal(3, Raw.Long(2.6f));
        Assert.Null(Raw.Long(float.NaN));
        Assert.Equal(7, Raw.Long(7.4m));
        Assert.Null(Raw.Long(decimal.MaxValue));
        Assert.Null(Raw.Long("18446744073709551615"));
        Assert.Equal(12, Raw.Long(" 12.4 "));
        Assert.Null(Raw.Long(new object()));
        Assert.Null(Raw.Long(1e30));
        Assert.Equal(2.5, Raw.Double(2.5f));
        Assert.Null(Raw.Double(float.NaN));
        Assert.Equal(1.5, Raw.Double(" 1.5 "));
        Assert.Null(Raw.Double("x"));
        Assert.Null(Raw.Double(null));
        Assert.Equal(3.0, Raw.Double(3));
        Assert.True(Raw.Bool("True"));
        Assert.Null(Raw.Bool("да"));
        Assert.True(Raw.Bool(1u));
        Assert.Null(Raw.Bool(null));
        Assert.Null(Raw.Bool(new object()));
        Assert.Equal("3.5", Raw.Text(3.5));
        Assert.Equal("a, b", Raw.Text(new[] { "a", " ", "b" }));
        Assert.Null(Raw.Text(Array.Empty<ushort>()));
        Assert.Equal("AB", Raw.Text(new byte[] { 65, 66, 0, 67 }));
        Assert.Equal("Ab", Raw.Text(new ushort[] { 65, 7, 98 }));
        Assert.Equal("System.Object", Raw.Text(new object()));
        Assert.Equal(new DateTime(2024, 5, 6), Raw.CimDate("20240506256099.000000+000")); // время мусорное - только дата
        Assert.Null(Raw.CimDate("2024AB06"));
        Assert.Null(Raw.CimDate("17000101"));
        var row = new WmiRow(("A", 1), ("a", 2));
        Assert.Equal(2, row.Long("A"));
        Assert.Null(row.Double("нет"));
        Assert.Null(row.Bool("нет"));
        Assert.Equal(SourceStatus.AccessDenied, WmiResult.Fail(SourceStatus.AccessDenied, "x").Status);
    }

    [Fact]
    public void Единицы_края()
    {
        Assert.Equal("-", Units.Mts(null, Lang.Ru));
        Assert.Equal("3200 MT/s", Units.Mts(3200, Lang.En));
        Assert.Equal("-", Units.Hz(0, Lang.Ru));
        Assert.Equal("60 Hz", Units.Hz(60, Lang.En));
        Assert.Equal("800 MHz", Units.Mhz(800, Lang.En));
        Assert.Equal("45 °C", Units.Celsius(45.2, Lang.Ru));
        Assert.Equal("-", Units.Percent(null, Lang.Ru));
        Assert.Equal("7 %", Units.Percent(7, Lang.Ru));
        Assert.Equal("2.1 GB/s", Units.Rate(2.1 * 1024 * 1024 * 1024, Lang.En));
        Assert.Equal("5.5 MB/s", Units.Rate(5.5 * 1024 * 1024, Lang.En));
        Assert.Equal("-", Units.Rate(-1, Lang.En));
        Assert.Equal("-", Units.Inches(null, Lang.Ru));
        Assert.Equal("-", Units.Date(null, Lang.Ru));
        Assert.Equal("-", Units.Hours(-1, Lang.Ru));
        Assert.Equal("1,532 h", Units.Hours(1532, Lang.En));
        Assert.Equal("512 Б", Units.Bytes(512, Lang.Ru));
        Assert.Equal("-", Units.Mhz(null, Lang.Ru));
    }
}
