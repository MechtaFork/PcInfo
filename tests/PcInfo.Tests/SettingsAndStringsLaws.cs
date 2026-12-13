using System.Text.RegularExpressions;
using PcInfo.Core;
using PcInfo.Core.Hardware;
using PcInfo.Core.Settings;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

public class SettingsLaws
{
    [Fact]
    public void Испорченный_файл_настроек_не_роняет_и_даёт_допустимые_значения()
    {
        var r = new Random(31);
        string[] keys = { "theme", "lang", "fx", "limit.cpu", "limit.gpu", "limit.storage", "limit.board", "disk.folder", "disk.size", "zzz", "" };
        for (var i = 0; i < 5000; i++)
        {
            var lines = Enumerable.Range(0, r.Next(0, 12)).Select(_ =>
                keys[r.Next(keys.Length)] + (r.Next(5) == 0 ? "" : "=") + (r.Next(3) == 0 ? Gen.Str(r) : r.Next(-1000, 5000).ToString()));
            var s = AppSettings.Parse(string.Join(r.Next(2) == 0 ? "\n" : "\r\n", lines));
            Assert.Contains(s.Theme, ThemeCatalog.All.Select(t => t.Id));
            Assert.Contains(s.DiskSizeMb, AppSettings.DiskSizes);
            foreach (var v in new[] { s.Limits.Cpu, s.Limits.Gpu, s.Limits.Storage, s.Limits.Board })
                Assert.InRange(v, Thresholds.Min, Thresholds.Max);
            Assert.Equal(s, AppSettings.Parse(s.Format()));
        }
        Assert.Equal(AppSettings.Default, AppSettings.Parse(null));
        Assert.Equal(AppSettings.Default, AppSettings.Parse("\0\0\0мусор"));
    }

    [Fact]
    public void Настройки_туда_и_обратно()
    {
        var s = new AppSettings("Oled", Lang.En, new Thresholds(95, 80, 60, 75), @"D:\Temp", 1024, Fx: false);
        Assert.Equal(s, AppSettings.Parse(s.Format()));
        Assert.Equal(120, AppSettings.Parse("limit.cpu=500").Limits.Cpu);
        Assert.Equal(30, AppSettings.Parse("limit.gpu=-4").Limits.Gpu);
        Assert.Equal(Thresholds.Default.Cpu, AppSettings.Parse("limit.cpu=NaN").Limits.Cpu);
        Assert.Equal("Cotton", AppSettings.Parse("theme= light ").Theme);
        Assert.Equal("TermAmber", AppSettings.Parse("theme=termamber").Theme);
        Assert.False(AppSettings.Parse("fx=0").Fx);
        Assert.True(AppSettings.Parse("fx=1").Fx);
        Assert.True(AppSettings.Parse("fx=мусор").Fx);
        Assert.True(AppSettings.Default.Fx);
    }

    // П-592: 10 тем выбора Алексея 11.12 в порядке меню, перенос старых 5 (решение 11.12, В-21), мусор - по умолчанию.
    [Fact]
    public void Тем_десять_как_в_Paint_старые_переносятся_мусор_по_умолчанию()
    {
        Assert.Equal(new[] { "EmeraldGlass", "Sunset", "OceanGlass", "Cotton", "BrandDark", "WinterNight", "Oled", "TermAmber", "Mac84", "Retro95" },
            ThemeCatalog.All.Select(t => t.Id).ToArray());
        Assert.Equal("BrandDark", ThemeCatalog.DefaultId); // П-698
        foreach (var (old, to) in new[] { ("Glass", "EmeraldGlass"), ("Formal", "BrandDark"), ("Light", "Cotton"), ("Night", "Oled"), ("Warm", "Sunset"),
                     ("glass", "EmeraldGlass"), (" WARM ", "Sunset"), ("Dark", "BrandDark"), ("dark", "BrandDark") })
            Assert.Equal(to, ThemeCatalog.Normalize(old));
        foreach (var junk in new[] { null, "", "нет такой", "__proto__", "toString", "Glass2", "emerald-glass" })
            Assert.Equal("BrandDark", ThemeCatalog.Normalize(junk));
        // перенос устойчив: перенесённое имя переносится в себя же (повторный запуск ничего не меняет)
        foreach (var t in ThemeCatalog.All) Assert.Equal(t.Id, ThemeCatalog.Normalize(ThemeCatalog.Normalize(t.Id.ToLowerInvariant())));
        Assert.Equal("Изумрудное стекло", ThemeCatalog.Name("Glass", Lang.Ru));
        Assert.Equal("Retro 95", ThemeCatalog.Name("Retro95", Lang.En));
        Assert.Contains("снег", ThemeCatalog.Note("WinterNight", Lang.Ru));
        foreach (var t in ThemeCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(t.Ru) || string.IsNullOrWhiteSpace(t.En) || string.IsNullOrWhiteSpace(t.NoteRu) || string.IsNullOrWhiteSpace(t.NoteEn), t.Id);
            Assert.Contains(t.Style, new[] { "modern", "brand", "winter", "crt", "mac84", "win95" });
        }
        Assert.Equal(new[] { "snow", "frost" }, ThemeCatalog.Get("WinterNight").Fx);
        Assert.Equal(new[] { "scan" }, ThemeCatalog.Get("TermAmber").Fx);
        Assert.Equal(2, ThemeCatalog.All.Count(t => t.Fx.Length > 0));
    }

    // Имена, подача и эффекты - как в выборе Алексея (tools/themes/themes-10.json, копия из репо Paint): разошлось - красный.
    [Fact]
    public void Каталог_тем_совпадает_с_выбором_Алексея()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures.RepoRoot, "tools", "themes", "themes-10.json")));
        var src = doc.RootElement.GetProperty("themes").EnumerateArray().ToArray();
        Assert.Equal(ThemeCatalog.All.Count, src.Length);
        for (var i = 0; i < src.Length; i++)
        {
            var t = ThemeCatalog.All[i];
            var id = src[i].GetProperty("id").GetString()!;
            Assert.Equal(string.Concat(id.Split('-').Select(w => char.ToUpperInvariant(w[0]) + w[1..])), t.Id);
            Assert.Equal(src[i].GetProperty("name").GetString(), t.Ru);
            var tok = src[i].GetProperty("tokens");
            Assert.Equal(tok.GetProperty("style").GetString(), t.Style);
            Assert.Equal(tok.GetProperty("fx").EnumerateArray().Select(x => x.GetString()).ToArray(), t.Fx);
        }
    }

    [Fact]
    public void Окно_всегда_открывается_на_видимом_экране()
    {
        var r = new Random(32);
        for (var i = 0; i < 5000; i++)
        {
            var screens = Enumerable.Range(0, r.Next(1, 4)).Select(k => new WindowPlacement.Area(k * 1920 + r.Next(-50, 50), r.Next(-100, 100),
                r.Next(800, 3840), r.Next(600, 2160))).ToList();
            var saved = r.Next(6) == 0 ? null : new WindowPlacement.Placement(
                r.Next(4) == 0 ? null : r.Next(-30000, 30000), r.Next(4) == 0 ? null : r.Next(-30000, 30000),
                r.Next(-100, 9000), r.Next(-100, 9000), r.Next(2) == 0);
            var p = WindowPlacement.Restore(saved, screens, 1200, 800, 640, 520);
            Assert.InRange(p.Width, 640, Math.Max(screens.Max(s => s.Width), 1200));
            Assert.InRange(p.Height, 520, Math.Max(screens.Max(s => s.Height), 800));
            if (p.Left is { } x && p.Top is { } y)
                Assert.Contains(screens, s => x >= s.X - 0.5 && y >= s.Y - 0.5 && x < s.X + s.Width && y < s.Y + s.Height);
            Assert.Equal(p, WindowPlacement.Parse(WindowPlacement.Format(p)) is { } back ? back : p);
        }
        Assert.Null(WindowPlacement.Parse("мусор"));
    }
}

public class StringsLaws
{
    [Fact]
    public void У_каждой_подписи_оба_языка_без_длинного_тире_и_с_теми_же_подстановками()
    {
        var ph = new Regex(@"\{\d\}");
        foreach (var key in Strings.Keys)
        {
            var (ru, en) = Strings.Pair(key);
            Assert.False(string.IsNullOrWhiteSpace(ru), key);
            Assert.False(string.IsNullOrWhiteSpace(en), key);
            Assert.DoesNotContain('\u2014', ru + en);
            Assert.Equal(ph.Matches(ru).Select(m => m.Value).OrderBy(x => x), ph.Matches(en).Select(m => m.Value).OrderBy(x => x));
            Assert.Matches("[А-Яа-яЁё0-9A-Za-z]", ru);
        }
    }

    [Fact]
    public void Неизвестный_ключ_виден_как_есть_и_не_роняет()
    {
        Assert.Equal("Нет.Ключа", Strings.T("Нет.Ключа", Lang.Ru));
        Assert.Equal(Lang.En, Strings.ParseLang(" EN "));
        Assert.Equal(Lang.Ru, Strings.ParseLang("de"));
    }

    [Fact]
    public void Все_ключи_из_кода_есть_в_словаре()
    {
        // Ключи, которые код собирает из частей («Sec.» + id, «Note.» + вид, «Kind.» + тип).
        foreach (var id in new[] { "cpu", "gpu", "memory", "disks", "smart", "board", "monitors", "windows" })
            Assert.NotEqual("Sec." + id, Strings.T("Sec." + id, Lang.Ru));
        foreach (var k in Enum.GetNames<NoteKind>()) Assert.NotEqual("Note." + k, Strings.T("Note." + k, Lang.Ru));
        foreach (var k in Enum.GetNames<PcInfo.Core.Sensors.SensorKind>()) Assert.NotEqual("Kind." + k, Strings.T("Kind." + k, Lang.Ru));
        foreach (var h in new[] { "ok", "warning", "bad" }) Assert.NotEqual("Health." + h, Strings.T("Health." + h, Lang.Ru));
        foreach (var p in Enum.GetNames<PcInfo.App.ViewModels.AppPage>()) Assert.NotEqual("Nav." + p, Strings.T("Nav." + p, Lang.En));
        // И все «Строки.Ключ» в разметке и коде окна.
        var root = Fixtures.RepoRoot;
        var used = new HashSet<string>();
        var re = new Regex(@"\[([A-Z][A-Za-z]+(\.[A-Za-z0-9]+)+)\]|""([A-Z][A-Za-z]+(\.[A-Za-z0-9]+)+)""");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".xaml") || f.EndsWith(".cs")) && !f.Contains(@"\obj\") && !f.Contains(@"\bin\")))
            foreach (Match m in re.Matches(File.ReadAllText(file)))
                used.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[3].Value);
        var known = Strings.Keys.ToHashSet();
        var prefixes = known.Select(k => k.Split('.')[0]).ToHashSet();
        var missing = used.Where(u => prefixes.Contains(u.Split('.')[0]) && !known.Contains(u) && !u.EndsWith('.')).ToList();
        Assert.True(missing.Count == 0, "нет в словаре: " + string.Join(", ", missing));
    }

    [Fact]
    public void Разделы_на_двух_языках_одинаковы_по_строению()
    {
        foreach (var src in new[] { Fixtures.Sources("pc-home.json"), Synthetic.Sources() })
        {
            var s = HardwareCollector.Collect(src);
            var ru = InfoSections.Build(s, Lang.Ru);
            var en = InfoSections.Build(s, Lang.En);
            Assert.Equal(ru.Select(x => (x.Id, x.Groups.Count, x.Notes.Count, x.Groups.Sum(g => g.Rows.Count))),
                         en.Select(x => (x.Id, x.Groups.Count, x.Notes.Count, x.Groups.Sum(g => g.Rows.Count))));
            Assert.DoesNotContain('\u2014', InfoSections.ToText(ru) + InfoSections.ToText(en));
        }
    }
}
