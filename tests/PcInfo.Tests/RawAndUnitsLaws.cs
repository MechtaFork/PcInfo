using System.Globalization;
using PcInfo.Core;
using PcInfo.Core.Sources;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Разбор «сырых» значений и единицы: любые входы, ни одного исключения, честные числа.</summary>
public class RawAndUnitsLaws
{
    [Fact]
    public void Мусор_любого_типа_не_роняет_разбор()
    {
        var r = new Random(11);
        for (var i = 0; i < 20000; i++)
        {
            var v = Gen.Junk(r);
            _ = Raw.Long(v);
            _ = Raw.Double(v);
            _ = Raw.Text(v);
            _ = Raw.Bool(v);
            _ = Raw.CimDate(v);
        }
    }

    [Fact]
    public void Целое_любого_вида_читается_одинаково()
    {
        var r = new Random(12);
        for (var i = 0; i < 5000; i++)
        {
            var n = r.NextInt64(0, uint.MaxValue);
            Assert.Equal(n, Raw.Long((uint)n));
            Assert.Equal(n, Raw.Long((ulong)n));
            Assert.Equal(n, Raw.Long(n.ToString(CultureInfo.InvariantCulture)));
            Assert.Equal(n, Raw.Long((double)n));
        }
        Assert.Null(Raw.Long(ulong.MaxValue));
        Assert.Null(Raw.Long(double.NaN));
        Assert.Null(Raw.Long("abc"));
        Assert.Null(Raw.Double(double.PositiveInfinity));
    }

    [Fact]
    public void Текст_без_нулей_и_двойных_пробелов_а_пустое_это_null()
    {
        Assert.Equal("AMD Ryzen 7", Raw.Text("  AMD   Ryzen  7\0\0 "));
        Assert.Null(Raw.Text("   "));
        Assert.Null(Raw.Text("\0\0"));
        Assert.Equal("DELL", Raw.Text(new ushort[] { 'D', 'E', 'L', 'L', 0, 'X' }));
        var r = new Random(13);
        for (var i = 0; i < 3000; i++)
        {
            var t = Raw.Text(Gen.Str(r));
            if (t is null) continue;
            Assert.DoesNotContain("  ", t);
            Assert.DoesNotContain('\0', t);
            Assert.Equal(t.Trim(), t);
        }
    }

    [Fact]
    public void Дата_CIM_туда_и_обратно_а_невозможная_дата_это_null()
    {
        var r = new Random(14);
        for (var i = 0; i < 3000; i++)
        {
            var d = new DateTime(1980, 1, 1).AddMinutes(r.NextInt64(0, 60L * 24 * 365 * 100));
            var s = d.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".000000+180";
            Assert.Equal(d, Raw.CimDate(s));
        }
        Assert.Null(Raw.CimDate("20231340000000.000000+000"));
        Assert.Null(Raw.CimDate("20230230000000.000000+000"));
        Assert.Null(Raw.CimDate("2023"));
        Assert.Null(Raw.CimDate("00000000000000.000000+000"));
        Assert.Equal(new DateTime(2024, 2, 29), Raw.CimDate("20240229"));
    }

    [Fact]
    public void Объём_в_двоичных_единицах_и_обратно_с_точностью_округления()
    {
        var r = new Random(15);
        string[] units = { "Б", "КБ", "МБ", "ГБ", "ТБ", "ПБ" };
        for (var i = 0; i < 20000; i++)
        {
            var bytes = (long)Math.Pow(2, r.NextDouble() * 52);
            var text = Units.Bytes(bytes, Lang.Ru);
            var parts = text.Split(' ');
            Assert.Equal(2, parts.Length);
            var value = double.Parse(parts[0], CultureInfo.GetCultureInfo("ru-RU"));
            var unit = Array.IndexOf(units, parts[1]);
            Assert.True(unit >= 0, text);
            Assert.True(value < 1024, $"{bytes} -> {text}: значение 1024 и больше должно уйти в следующую единицу");
            var back = value * Math.Pow(1024, unit);
            // Ошибка не больше половины последнего показанного знака (с запасом на перенос 1023,96 -> 1 ТБ).
            var halfStep = (value < 10 && unit > 0 ? 0.05 : 0.5) * Math.Pow(1024, unit);
            Assert.True(Math.Abs(back - bytes) <= halfStep * 1.0001 + 1, $"{bytes} -> {text}");
        }
        Assert.Equal("16 ГБ", Units.Bytes(17179869184, Lang.Ru));
        Assert.Equal("16 GB", Units.Bytes(17179869184, Lang.En));
        Assert.Equal("7,7 ГБ", Units.Bytes(8274313216, Lang.Ru));
        Assert.Equal("1 ТБ", Units.Bytes(1099511627776 - 1024, Lang.Ru));
        Assert.Equal("-", Units.Bytes(null, Lang.Ru));
        Assert.Equal("-", Units.Bytes(-5, Lang.Ru));
    }

    [Fact]
    public void Частоты_скорости_и_прочие_единицы()
    {
        Assert.Equal("3,4 ГГц", Units.Mhz(3400, Lang.Ru));
        Assert.Equal("3.4 GHz", Units.Mhz(3400, Lang.En));
        Assert.Equal("800 МГц", Units.Mhz(800, Lang.Ru));
        Assert.Equal("-", Units.Mhz(0, Lang.Ru));
        Assert.Equal("3200 МТ/с", Units.Mts(3200, Lang.Ru));
        Assert.Equal("240 Гц", Units.Hz(240, Lang.Ru));
        Assert.Equal("2,1 ГБ/с", Units.Rate(2.1 * 1024 * 1024 * 1024, Lang.Ru));
        Assert.Equal("512 МБ/с", Units.Rate(512.0 * 1024 * 1024, Lang.Ru));
        Assert.Equal("-", Units.Rate(double.NaN, Lang.Ru));
        Assert.Equal("34 КБ/с", Units.Rate(35e3, Lang.Ru));     // сеть: не «0 МБ/с»
        Assert.Equal("0 KB/s", Units.Rate(0, Lang.En));
        Assert.Equal("1 МБ/с", Units.Rate(1024 * 1024, Lang.Ru));
        Assert.Equal("1 532 ч", Units.Hours(1532, Lang.Ru));
        Assert.Equal("23,8\"", Units.Inches(Units.DiagonalInches(53, 29), Lang.Ru));
        Assert.Null(Units.DiagonalInches(0, 29));
        Assert.Equal("-", Units.Celsius(double.NaN, Lang.Ru));
        Assert.Equal("1920×1080", Units.Resolution(1920, 1080));
        Assert.Equal("-", Units.Resolution(0, 1080));
        Assert.Equal("07.10.2026", Units.Date(new DateTime(2026, 10, 7), Lang.Ru));
        Assert.Equal("2026-10-07", Units.Date(new DateTime(2026, 10, 7), Lang.En));
    }

    [Fact]
    public void В_числах_нет_неразрывных_пробелов()
    {
        var r = new Random(16);
        for (var i = 0; i < 2000; i++)
        {
            var t = Units.Hours(r.NextInt64(0, 10_000_000), Lang.Ru) + Units.Bytes(r.NextInt64(), Lang.Ru) + Units.Number(r.NextDouble() * 1e7, 2, Lang.Ru);
            Assert.DoesNotContain(' ', t);
            Assert.DoesNotContain(' ', t);
        }
    }
}
