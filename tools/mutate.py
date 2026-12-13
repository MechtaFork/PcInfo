"""Мутационная проверка: каждый закон ловит свой мутант.

    py -3.13 tools/mutate.py             # все мутанты
    py -3.13 tools/mutate.py 3 7         # только мутанты с этими номерами

Как устроено (грабли tst-mutate-in-place, tst-mutate-no-baseline, tst-mutant-string-count):
- исходники НЕ трогаются: весь проект копируется во временную папку, мутанты правят копию;
- сначала прогон без мутантов по тем же законам: красный - СТОП, код 2;
- строка мутанта должна встречаться в файле ровно один раз, иначе мутант «не применился» и
  считается ошибкой таблицы, а не пойманным;
- тяжёлое - с пониженным приоритетом и двумя потоками сборки.
Итог пишется в coverage/mutants.md.
"""
import os
import shutil
import subprocess
import sys
import tempfile
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
CORE = "src/PcInfo.Core/"
APP = "src/PcInfo.App/"  # 12.12 q2: без этого имени мутанты этапа 10 роняли весь скрипт (NameError, «мутанты: код 1» без строки итога)
IDLE = 0x00000040  # 13.12: прогоны агентов только с приоритетом Idle (было BELOW_NORMAL - поднимало dotnet над Idle родителя)

# (файл, было, стало, фильтр законов, что ломаем)
MUTANTS = [
    (CORE + "Sources/Raw.cs", "mo < 1 || mo > 12", "mo < 1 || mo > 13", "RawAndUnitsLaws", "дата: месяц 13"),
    (CORE + "Sources/Raw.cs", 'while (s.Contains("  ", StringComparison.Ordinal))', 'while (false && s.Contains("  ", StringComparison.Ordinal))', "RawAndUnitsLaws", "двойные пробелы остаются"),
    (CORE + "Units.cs", "if (Math.Round(v, v < 10 ? 1 : 0) >= 1024", "if (Math.Round(v, v < 10 ? 1 : 0) > 1024", "RawAndUnitsLaws", "«1024 ГБ» без переноса"),
    (CORE + "Units.cs", "s.Replace((char)0x00A0, ' ').Replace((char)0x202F, ' ')", "s", "RawAndUnitsLaws", "неразрывные пробелы в числах"),
    (CORE + "Hardware/HardwareCollector.cs", "if (cores is { } c && threads is { } t && t < c) threads = null;", "", "HardwareLaws", "потоков меньше ядер"),
    (CORE + "Hardware/HardwareCollector.cs", "if (build >= 22000 &&", "if (build >= 23000 &&", "HardwareLaws", "Windows 11 по сборке"),
    (CORE + "Hardware/HardwareCollector.cs", ".Where(g => g.Count() > 1)", ".Where(g => g.Count() > 2)", "HardwareLaws", "одинаковые слоты"),
    (CORE + "Hardware/HardwareCollector.cs", "long? vram = fromRegistry is > 0 ? fromRegistry", "long? vram = fromRegistry is > 0 && false ? fromRegistry", "HardwareLaws", "видеопамять не из реестра драйвера"),
    (CORE + "Hardware/HardwareCollector.cs", '"80CE" or "CE00" or "80CE000080CE" or "SAMSUNG" => "Samsung",', "", "HardwareLaws", "код JEDEC Samsung"),
    (CORE + "Hardware/HardwareCollector.cs", '"base board manufacturer", "type1productconfigid", "o.e.m.", "oem", "undefined", "unknown", "0", "123456789",', '"base board manufacturer", "type1productconfigid", "o.e.m.", "oem", "undefined", "0", "123456789",', "HardwareLaws", "«Unknown» как производитель"),
    (CORE + "Hardware/HardwareCollector.cs", 'var inst = Regex.Replace(parts[1], @"_\\d+$", "");', "var inst = parts[1];", "HardwareLaws", "ключ монитора с хвостом _0"),
    (CORE + "Hardware/Edid.cs", "var ha = data[o + 2] | ((data[o + 4] & 0xF0) << 4);", "var ha = data[o + 2] | ((data[o + 4] & 0xF0) << 3);", "EdidLaws", "ширина режима EDID"),
    (CORE + "Hardware/Edid.cs", "var checksumOk = (sum & 0xFF) == 0;", "var checksumOk = true;", "EdidLaws", "контрольная сумма EDID"),
    (CORE + "Sources/Fixture.cs", "if (e[o] == 0 && e[o + 1] == 0 && e[o + 3] == 0xFF)", "if (e[o] == 0 && e[o + 1] == 0 && e[o + 3] == 0xFE)", "ReportPrivacyLaws|EdidLaws", "серийник EDID в снимке"),
    (CORE + "Sources/Fixture.cs", '@"serial|uuid|', '@"uuid|', "ReportPrivacyLaws", "серийники WMI в снимке"),
    (CORE + "Sensors/Sensors.cs", "                Recount(s); // ушедшая точка могла быть минимумом или максимумом", "", "SensorHistoryLaws", "мин/макс после вытеснения"),
    (CORE + "Sensors/Sensors.cs", "if (s.LastSeen < cutoff) (dead ??= new()).Add(id);", "", "SensorHistoryLaws", "пропавший датчик копится"),
    (CORE + "Sensors/Sensors.cs", "if (v < limit - Hysteresis) _hot.Remove(r.Id);", "if (v < limit) _hot.Remove(r.Id);", "OverheatLaws", "без гистерезиса"),
    (CORE + "Sensors/Sensors.cs", "else if (v >= limit)", "else if (v > limit)", "OverheatLaws", "порог не включительно"),
    (CORE + "Ports/Ports.cs", "public static int Port(ReadOnlySpan<byte> dword) => (dword[0] << 8) | dword[1];", "public static int Port(ReadOnlySpan<byte> dword) => dword[0] | (dword[1] << 8);", "PortTableLaws", "порядок байт порта"),
    (CORE + "Ports/Ports.cs", "return (int)Math.Min(declared, (uint)fits);", "return (int)declared;", "PortTableLaws", "доверие заявленному числу строк"),
    (CORE + "Ports/Ports.cs", "entries = entries.Where(e => e.State is null or TcpState.Listen).ToList();", "", "PortTableLaws", "слушающие вперемешку с подключениями"),
    (CORE + "Ports/Devices.cs", "if (level > MaxDepth || !seen.Add(n.InstanceId)) return;", "if (level > MaxDepth) return;", "DeviceTreeLaws", "узлы дерева по кругу"),
    (CORE + "Ports/Devices.cs", 'n.InstanceId.StartsWith("HID\\\\", StringComparison.OrdinalIgnoreCase);', "false;", "DeviceTreeLaws", "HID-коллекции строками"),
    (CORE + "Bench/Bench.cs", "            DeleteQuietly(fs, path);", "", "DiskBenchLaws", "временный файл не удаляется"),
    (CORE + "Bench/Bench.cs", "var seqRead = Rate(blocks * o.SeqBlock, clock.Seconds - t0);", "var seqRead = Rate(blocks * o.RndBlock, clock.Seconds - t0);", "DiskBenchLaws", "скорость чтения"),
    (CORE + "Bench/Bench.cs", "if (a[i] != Pattern(seed, i, invert)) errors++;", "if (a[i] == Pattern(seed, i, invert)) errors++;", "MemoryBenchLaws", "проверка буфера"),
    (CORE + "Report/Report.cs", '("MAC", new Regex(@"\\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\\b"', '("MAC", new Regex(@"\\b([0-9A-Fa-f]{2}[:]){7}[0-9A-Fa-f]{2}\\b"', "ReportPrivacyLaws", "MAC не ищется"),
    (CORE + "Report/Report.cs", "s is not null && s.Trim().Length >= 4 && !OwnWords.Value.Contains(s.Trim().ToLowerInvariant());", "s is not null && s.Trim().Length >= 4;", "ReportPrivacyLaws", "имя «User» режет подписи"),
    (CORE + "Report/Report.cs", "return Privacy.Redact(sb.ToString(), secrets);", "return sb.ToString();", "ReportPrivacyLaws", "отчёт без вычистки"),
    (CORE + "Settings/AppSettings.cs", "double.IsFinite(v) ? Math.Clamp(Math.Round(v), Min, Max) : fallback;", "double.IsFinite(v) ? Math.Round(v) : fallback;", "SettingsLaws", "порог без пределов"),
    (CORE + "Hardware/InfoSections.cs", "if (g.Count == 0 && notes.Count == 0) notes.Add(Strings.T(\"Note.Nothing\", lang));", "", "HardwareLaws", "пустой раздел без пометки"),
    ("src/PcInfo.App/MainWindow.xaml.cs", "AdminText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;\n        ThemeName.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;", "", "ViewLaws", "кнопки заголовка на названии в узком окне"),
    ("src/PcInfo.App/Resources/Styles.xaml", '<Setter Property="Background" Value="{DynamicResource CardBg}"/>', '<Setter Property="Background" Value="{DynamicResource GlassBg}"/>', "ViewLaws|Stage10bLaws", "серая карточка светлой темы"),
    # Ревью 30.10 и замечания Алексея 25.10
    (CORE + "Sensors/SensorFrame.cs", "SensorKind.Clock or SensorKind.Power => !isAdmin,", "SensorKind.Clock => !isAdmin,", "SensorFrameLaws", "мощность 0 без прав как число"),
    (CORE + "Sensors/SensorFrame.cs", "for (var k = 2; !seen.Add(id); k++) id = r.Id + \"~\" + k;", "seen.Add(id);", "SensorFrameLaws", "одинаковые коды датчиков"),
    (CORE + "Sensors/SensorFrame.cs", "foreach (var (x, i) in g) list[i] = x with { Name = $\"{x.Name} {++k}\" };", "", "SensorFrameLaws", "одинаковые имена датчиков"),
    (CORE + "Sensors/SensorFrame.cs", "if (!cpuHasClock && windowsCpuMhz is { } mhz", "if (false && windowsCpuMhz is { } mhz", "SensorFrameLaws", "нет частоты CPU от Windows"),
    ("src/PcInfo.App/ViewModels/SensorsViewModel.cs", "if (rows.FirstOrDefault(r => step(r) && r.Points.Count > 0) is { } withData) return withData;", "if (rows.FirstOrDefault(r => step(r)) is { } withData) return withData;", "SensorsVmLaws", "график по умолчанию на молчащем датчике"),
    (CORE + "Sensors/Sensors.cs", "device.Contains(\"virtual\", StringComparison.OrdinalIgnoreCase)", "false", "SensorsVmLaws", "виртуальная память как оперативная"),
    (CORE + "Hardware/HardwareCollector.cs", "        if (modes.Count == 0) return wmiHz;", "        return wmiHz;", "HardwareReviewLaws", "частота экрана видеокарты из WMI"),
    (CORE + "Hardware/InfoSections.cs", "                // «Текущая частота» Win32_Processor у AMD всегда равна базовой - не показываем (ревью 30.10, В1);", "                (T(\"Row.CurClock\"), c.CurrentClockMhz is null ? null : Units.Mhz(c.CurrentClockMhz, lang)),", "HardwareReviewLaws", "«текущая частота» WMI"),
    (CORE + "Bench/Bench.cs", "var main = (bytes - (long)ints * sizeof(int)) / sizeof(long);", "var main = bytes / sizeof(long);", "MemoryReviewLaws", "тест памяти больше заявленного"),
    (CORE + "Bench/Bench.cs", "            main.Dispose(); // буферы вне кучи .NET - отдаются системе сразу", "", "MemoryReviewLaws", "буфер теста памяти не отдаётся"),
    (CORE + "Bench/Bench.cs", "buf.Span[..half].CopyTo(buf.Span[half..]), (long)half * 8);", "buf.Span[..half].CopyTo(buf.Span[half..]), (long)half * 16);", "MemoryReviewLaws", "копирование ×2"),
    (CORE + "Bench/Bench.cs", "if (freeBytes is { } free && free < bytes + MemoryPlan.Reserve)", "if (freeBytes is { } free && free < bytes)", "MemoryReviewLaws", "без запаса свободной памяти"),
    ("src/PcInfo.App/ViewModels/TestsViewModel.cs", "return a is { Length: > 0 } && a == Root(systemFolder);", "return false;", "TestsVmLaws", "нет предупреждения о системном диске"),
    (CORE + "Ports/Devices.cs", "return IsGeneric(n.Name) && !string.IsNullOrEmpty(bus)", "return false && !string.IsNullOrEmpty(bus)", "UsbNamesLaws", "общие имена USB"),
    (CORE + "Ports/Devices.cs", "return string.IsNullOrEmpty(m) || m.StartsWith('(') ? null : m;", "return string.IsNullOrEmpty(m) ? null : m;", "UsbNamesLaws", "поставщик драйвера как производитель"),
    (CORE + "Ports/Devices.cs", "return port is >= 1 and <= 255", "return port is >= 0 and <= 255", "UsbNamesLaws", "порт 0"),
    (CORE + "Ports/Devices.cs", "&& !IsRootHub(r.Node));", ");", "UsbNamesLaws", "корневые концентраторы в счётчике"),
    (CORE + "Ports/Devices.cs", ".GroupBy(p => p.Port).Select(g => g.First())", "", "UsbNamesLaws", "повтор свободного порта"),
    ("src/PcInfo.App/Resources/Styles.xaml", "RelativeSource={RelativeSource AncestorType=WrapPanel}}\" Value=\"Horizontal\">", "RelativeSource={RelativeSource AncestorType=WrapPanel}}\" Value=\"Vertical\">", "ViewReviewLaws", "полоска навигации в узком окне"),
    # П-592: 10 тем Paint Pro (задание 77) - перенос, эффекты, подача, читаемость, шрифт
    (CORE + "Settings/AppSettings.cs", '["Night"] = "Oled"', '["Night"] = "OceanGlass"', "SettingsLaws", "перенос «Ночной» не туда"),
    (CORE + "Settings/AppSettings.cs", 'public const string DefaultId = "BrandDark";', 'public const string DefaultId = "EmeraldGlass";', "SettingsLaws", "по умолчанию снова Изумрудное стекло (П-698)"),
    (CORE + "Settings/AppSettings.cs", "var hit = All.FirstOrDefault(x => string.Equals(x.Id, t, StringComparison.OrdinalIgnoreCase));", "var hit = All.FirstOrDefault(x => string.Equals(x.Id, t, StringComparison.Ordinal));", "SettingsLaws", "имя темы с учётом регистра"),
    (CORE + "Settings/AppSettings.cs", 'case "fx": s = s with { Fx = val != "0" }; break;', "", "SettingsLaws", "выключатель эффектов не читается"),
    (CORE + "Settings/AppSettings.cs", 'new ThemeInfo("Mac84", "Макинтош 84",', 'new ThemeInfo("Mac84", "Макинтош 1984",', "SettingsLaws", "имя темы не как в выборе"),
    ("src/PcInfo.App/Services/Services.cs", 'if (raw is not null && raw.ReplaceLineEndings("\\n") != s.Format()) Save(s);', "", "ThemeLaws", "перенос без пересохранения"),
    ("src/PcInfo.App/Services/Services.cs", "        FxEnabled = on;", "        FxEnabled = true;", "ThemeLaws", "эффекты не выключаются"),
    ("src/PcInfo.App/Controls/FxLayer.cs", 'private static readonly string[] FrontFx = { "scan" };', 'private static readonly string[] FrontFx = { "scan", "snow" };', "ThemeLaws", "снег поверх карточек"),
    ("src/PcInfo.App/Controls/FxLayer.cs", 'var want = Has("snow") && MotionAllowed();', 'var want = Has("snow");', "ThemeLaws", "снег при выключенной анимации Windows"),
    ("src/PcInfo.App/Controls/FxLayer.cs", 'var want = Has("snow") && MotionAllowed();', "var want = Active && MotionAllowed();", "ThemeLaws", "развёртка бежит (волна терминала)"),
    ("src/PcInfo.App/Controls/FxLayer.cs", "var all = Front ? LiveChart.Live.Concat(_holes) : _holes;", "var all = _holes;", "ThemeLaws", "развёртка над графиками"),
    ("src/PcInfo.App/MainWindow.xaml.cs", "        FxBack.AddHole(PageHeader);", "", "ThemeLaws", "снег под заголовком страницы"),
    ("src/PcInfo.App/MainWindow.xaml.cs", "        FxFront.Set(ThemeService.ActiveFx);", "        FxFront.Set(ThemeService.ActiveFx); Frame.Margin = new Thickness(ThemeService.ActiveFx.Count);", "ThemeLaws", "эффекты сдвигают раскладку"),
    ("src/PcInfo.App/MainWindow.xaml.cs", 'Name = (t.Id == _vm.Theme ? "✓ " : "") + ThemeCatalog.Name(t.Id, lang),', "Name = ThemeCatalog.Name(t.Id, lang),", "ThemeLaws", "нет галочки у текущей темы"),
    ("src/PcInfo.App/Resources/ThemeExtras/Retro95.xaml", '<SolidColorBrush x:Key="FlyoutHoverText" Color="#FFFFFFFF"/>', '<SolidColorBrush x:Key="FlyoutHoverText" Color="#FF000000"/>', "ViewLaws", "чёрный текст на синем пункте меню 95-го"),
    ("src/PcInfo.App/Resources/ThemeExtras/TermAmber.xaml", '<Visibility x:Key="Brackets">Visible</Visibility>', '<Visibility x:Key="Brackets">Collapsed</Visibility>', "ViewLaws|ThemeLaws", "терминал без скобок"),
    ("src/PcInfo.App/Resources/Themes/EmeraldGlass.xaml", '<SolidColorBrush x:Key="TextPrimary" Color="#FFE9FFF6"/>', '<SolidColorBrush x:Key="TextPrimary" Color="#FF04140F"/>', "ViewLaws", "текст цветом фона"),
    ("src/PcInfo.App/Resources/Themes/BrandDark.xaml", "<FontFamily x:Key=\"UiFont\">/PcInfo;component/Resources/Fonts/#Onest, Segoe UI</FontFamily>", "<FontFamily x:Key=\"UiFont\">Segoe UI</FontFamily>", "ThemeLaws", "шрифт фирменной темы пропал"),
    ("src/PcInfo.App/Resources/Styles.xaml", '<Border x:Name="Lo" BorderBrush="{DynamicResource BevelLo}" BorderThickness="0,0,1,1"/>\n                        <Border x:Name="Hi2"', '<Border x:Name="Lo" BorderBrush="{DynamicResource BevelLo}" BorderThickness="0"/>\n                        <Border x:Name="Hi2"', "ThemeLaws", "кнопка 95-го без объёма"),
    ("src/PcInfo.App/Resources/Styles.xaml", '<Border Background="{DynamicResource BtnShadow}" CornerRadius="{DynamicResource CtlRadius}" Margin="2,2,-2,-2"/>', "", "ThemeLaws", "кнопка Макинтоша без тени"),
    ("src/PcInfo.App/Resources/Styles.xaml", '<TextBlock Text="[ " Visibility="{DynamicResource Brackets}" VerticalAlignment="Center"/>', "", "ThemeLaws", "кнопка терминала без скобки"),
    # Этап 10 (Алексей 30.10): один тест за раз, срок доходит до теста, графики с нуля
    ("src/PcInfo.App/ViewModels/TestGate.cs", "        if (others.Count == 0) return true;", "        return true;", "Stage10", "тесты параллельно"),
    ("src/PcInfo.App/ViewModels/StressViewModel.cs", "        if (IsRunning || !(Gate?.CanStart(GateName) ?? true)) return;", "        if (IsRunning) return;", "Stage10", "стресс мимо замка"),
    ("src/PcInfo.App/ViewModels/StressViewModel.cs", "public static readonly int[] DurationMinutes = { 2, 5, 15, 30, 0 };", "public static readonly int[] DurationMinutes = { 5, 15, 30, 0 };", "Stage10", "нет срока 2 мин"),
    ("src/PcInfo.App/ViewModels/StressViewModel.cs", "_session = new StressSession(SelectedKind, Math.Max(1, Threads), DurationOverride ?? SelectedDuration, Priority);", "_session = new StressSession(SelectedKind, Math.Max(1, Threads), DurationOverride ?? TimeSpan.FromMinutes(2), Priority);", "Stage10", "срок не доходит до теста"),
    ("src/PcInfo.App/ViewModels/GpuViewModel.cs", "        ChartNow = 0;\n", "", "Stage10", "график нового прогона из середины"),
    (CORE + "Bench/CacheBench.cs", "var read = Measure(clock, secondsPerTest, ct, () => sink ^= Sum(buf.Span), bytes);", "var read = Measure(clock, secondsPerTest, ct, () => { long z = 0; var sp = buf.Span; for (var q = 0; q < sp.Length; q++) z += sp[q] * 3 + 1; sink ^= z; }, bytes);", "Stage10CacheLaws", "чтение кэша скалярным циклом (32 ГБ/с при записи 124)"),
    (CORE + "Bench/CacheBench.cs", "        for (; i < n; i++) a += Unsafe.Add(ref r, i);", "", "Stage10CacheLaws", "хвост векторов не сложен"),
    ("src/PcInfo.App/ViewModels/TestsViewModel.cs", '["LatCard"] = "lat",', '["LatCard"] = "mem",', "Stage10", "задержки не на своей вкладке"),
    ("src/PcInfo.App/Views/TestsView.xaml.cs", "if (FindName(name) is FrameworkElement e) e.Visibility = tab == vm.Tab ? Visibility.Visible : Visibility.Collapsed;", "if (FindName(name) is FrameworkElement e) e.Visibility = Visibility.Visible;", "Stage10", "вкладки ничего не прячут"),
    ("src/PcInfo.App/Controls/ScrollChain.cs", "(delta > 0 && offset <= 0.5)", "(delta > 0 && offset <= -1)", "ViewReviewLaws", "колесо у верхнего края"),
    ("src/PcInfo.App/Views/PortsView.xaml", "<Setter Property=\"c:ScrollChain.IsEnabled\" Value=\"True\"/>", "", "ViewReviewLaws", "списки без передачи колеса"),
    ("src/PcInfo.App/Views/SensorsView.xaml", "Visibility=\"{Binding SelectedEmpty, Converter={StaticResource BoolToVis}}\"", "Visibility=\"Collapsed\"", "ViewReviewLaws", "пустой график без подписи"),
    (CORE + "Sensors/ChartPick.cs", "if (lo > 0 && Math.Abs(points[lo - 1].T - t) <= Math.Abs(points[lo].T - t)) lo--;", "", "AlexeyRemarksLaws", "ближайшая точка - только справа"),
    (CORE + "Sensors/ChartPick.cs", "wallNow.AddSeconds(Math.Clamp(pointT - now, -86400, 86400))", "wallNow.AddSeconds(Math.Clamp(now - pointT, -86400, 86400))", "AlexeyRemarksLaws", "время точки в будущем"),
    ("src/PcInfo.App/ViewModels/SensorsViewModel.cs", "    private void Choose(SensorRowVm? row)\n    {\n        PickT = double.NaN;", "    private void Choose(SensorRowVm? row)\n    {", "AlexeyRemarksLaws", "точка остаётся у другого датчика"),
    ("src/PcInfo.App/Views/SensorsView.xaml.cs", "viewport > 0 && offset > Math.Max(160, viewport / 2)", "viewport > 0 && offset > 1e9", "AlexeyRemarksLaws", "нет кнопки «Наверх»"),
    (CORE + "Overview/Overview.cs", "Space(s.MemTotal is { } t && s.MemFree is { } f ? t - f : null, s.MemTotal)", "Space(s.MemFree, s.MemTotal)", "OverviewLaws", "свободная память как занятая"),
    (CORE + "Overview/Overview.cs", "total is > 0 && used is >= 0 && used <= total ? (used, total)", "total is > 0 && used is >= 0 ? (used, total)", "OverviewLaws", "занято больше всего"),
    (CORE + "Overview/Overview.cs", "new[] { \"Tctl\", \"Package\", \"Core Max\", \"Core Average\" }", "new[] { \"Package\", \"Core Max\", \"Core Average\" }", "OverviewLaws", "температура процессора не Tctl"),
    (CORE + "Overview/Overview.cs", "x >= 0 ? Math.Min(x, 100) : null;", "x >= 0 ? x : null;", "OverviewLaws", "проценты больше 100"),
    ("src/PcInfo.App/Views/OverviewView.xaml.cs", "width > 0 && width < StackWidth", "false", "OverviewLaws", "узкий «Обзор» в две колонки"),
    (CORE + "Units.cs", "if (mb < 1) return", "if (mb < 0) return", "RawAndUnitsLaws", "«0 МБ/с» у сети"),
    # Этап 6
    (CORE + "Bench/CpuStress.cs", "while (!token.IsCancellationRequested && (deadline is null || _clock.Elapsed < deadline))", "while (deadline is null || _clock.Elapsed < deadline)", "StressLaws", "Стоп не останавливает"),
    (CORE + "Bench/Throttle.cs", "                if (after < limit) crossT = rest[i].T;", "                crossT = rest[i].T;", "StressLaws", "провал шума как троттлинг"),
    (CORE + "Bench/Throttle.cs", "if (hot >= lim - 3) return ThrottleReason.Thermal;", "if (false) return ThrottleReason.Thermal;", "StressLaws", "перегрев не причина"),
    (CORE + "Bench/Throttle.cs", "if (pts.Count < 4) return new ThrottleResult(false, null, null, ThrottleReason.NoData", "if (pts.Count < 4) return new ThrottleResult(false, null, null, ThrottleReason.None", "StressLaws", "нет датчиков как «нет троттлинга»"),
    (CORE + "Bench/BenchHistory.cs", "catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException)", "catch (JsonException)", "StressLaws", "битая история роняет"),
    (CORE + "Bench/BenchHistory.cs", "var change = b / a - 1;", "var change = (b - a) / Math.Max(a, b);", "StressLaws", "сравнение несимметрично"),
    (CORE + "Bench/BenchHistory.cs", "!(key.Contains(\"latency\", StringComparison.OrdinalIgnoreCase) || ", "!(", "StressLaws", "задержка «больше - лучше»"),
    (CORE + "Bench/BoundedSeries.cs", "if (_points.Count <= Capacity) return;", "return;", "StressVmLaws", "ряд стресса без предела"),
    ("src/PcInfo.App/ViewModels/StressViewModel.cs", "        _sensors.SetFastPolling(true);", "", "StressVmLaws", "датчики не раз в 0,5 с"),
    ("src/PcInfo.App/ViewModels/StressViewModel.cs", "var previous = _history.Last(record.TestId);", "BenchRecord? previous = null;", "StressVmLaws", "нет сравнения с прошлым"),
    # Этап 7
    (CORE + "Bench/CpuScore.cs", "? units / seconds / referencePerSecond * 1000", "? units * seconds / referencePerSecond * 1000", "Stage7Laws", "балл растёт со временем"),
    (CORE + "Bench/CpuScore.cs", "return (med, med > 0 ? (sorted[^1] - sorted[0]) / med * 100 : 0);", "return (sorted[0], med > 0 ? (sorted[^1] - sorted[0]) / med * 100 : 0);", "Stage7Laws", "балл - худший, а не медиана"),
    (CORE + "Bench/CpuScore.cs", "return v.Count == 0 ? 0 : Math.Exp(v.Average(Math.Log));", "return v.Count == 0 ? 0 : v.Sum();", "Stage7Laws", "общий балл - сумма"),
    (CORE + "Bench/CacheBench.cs", "if (freeBytes is { } free) ram = Math.Min(ram, free - MemoryPlan.Reserve);", "", "Stage7Laws", "память кэш-теста больше свободной"),
    (CORE + "Bench/CacheBench.cs", "            if (b <= prev) return;", "", "Stage7Laws", "уровни кэша не по росту"),
    (CORE + "Bench/CacheBench.cs", "var b = Math.Min(want, cap) / 8 * 8;", "var b = want / 8 * 8;", "Stage7Laws", "стабильность берёт больше свободной"),
    (CORE + "Bench/CacheBench.cs", "for (var i = 0; i < s.Length; i++) if (s[i] != Pattern(pass, start + i)) e++;", "for (var i = 1; i < s.Length; i++) if (s[i] != Pattern(pass, start + i)) e++;", "Stage7Laws", "первая ячейка куска не проверяется"),
    (CORE + "Bench/CacheBench.cs", "            if (!double.IsFinite(d) || d <= thresholdSeconds) continue;", "            if (!double.IsFinite(d) || d < 0) continue;", "Stage7Laws", "каждый шаг - простой"),
    (CORE + "Bench/Bench.cs", "            var (rr32, rr32Ops) = Batched(file, o, slots, rnd, clock, ct, progress, \"Tests.RndReadQ32\", write: false);", "            var (rr32, rr32Ops) = Random(file, o, slots, rnd, clock, ct, progress, \"Tests.RndReadQ32\", write: false);", "Stage7Laws", "очередь 32 как по одному"),
    ("src/PcInfo.App/ViewModels/PerfViewModel.cs", "if (StabilityCap is { } cap) bytes = Math.Min(bytes, cap);", "", "PerfVmLaws", "предел проверки стабильности"),
    ("src/PcInfo.App/ViewModels/PerfViewModel.cs", "new InfoRow(\"DPC\", Strings.T(admin ? \"Lat.DpcLater\" : \"Lat.DpcAdmin\", lang)),", "new InfoRow(\"DPC\", Strings.T(\"Lat.DpcLater\", lang)),", "PerfVmLaws", "DPC без прав без пометки"),
    # Этап 8
    (CORE + "Gpu/Gpu.cs", ".Take(Math.Max(1, (int)Math.Ceiling(v.Count * 0.01)))", ".Take(Math.Max(1, (int)Math.Ceiling(v.Count * 0.5)))", "GpuLaws", "«1 % низких» по половине кадров"),
    ("src/PcInfo.Platform/D3D11Bench.cs", "v = mad(v, pa, pb);", "v = mad(v, pb, pa);", "GpuLaws", "шейдер считает не то"),
    ("src/PcInfo.App/ViewModels/GpuViewModel.cs", "var real = list.Where(a => !a.IsSoftware).ToList();", "var real = list.ToList();", "GpuVmLaws", "WARP в списке видеокарт"),
    ("src/PcInfo.App/ViewModels/GpuViewModel.cs", "if (r.Fp64Gflops is { } d) metrics[\"gpu.fp64\"] = d;", "metrics[\"gpu.fp64\"] = r.Fp64Gflops ?? 0;", "GpuVmLaws", "FP64 «0» вместо «не поддерживается»"),
    ("src/PcInfo.App/ViewModels/GpuViewModel.cs", "ThrottleAnalyzer.Analyze(_clock.Points, _temp.Points, _power.Points, limit)", "ThrottleAnalyzer.Analyze(_temp.Points, _temp.Points, _power.Points, limit)", "GpuVmLaws", "троттлинг видеокарты не по частоте"),
    # Этап 9
    (CORE + "Bench/Points.cs", "public double Total => (Cpu ?? 0) + (Memory ?? 0) + (Disk ?? 0) + (Gpu ?? 0);", "public double Total => (Cpu ?? 0) + (Memory ?? 0) + (Disk ?? 0);", "Stage9Laws", "общий балл без видеокарты"),
    (CORE + "Bench/Points.cs", "Get(m, \"mem.ram.latency\") is { } ns ? LatencyNs / ns : null", "Get(m, \"mem.ram.latency\") is { } ns ? ns / LatencyNs : null", "Stage9Laws", "задержка памяти «больше - лучше»"),
    (CORE + "Bench/FullRun.cs", "        return Privacy.Redact(sb.ToString(), secrets);", "        return sb.ToString();", "Stage9Laws", "отчёт тестов без вычистки"),
    (CORE + "Bench/FullRun.cs", "string E(string? s) => WebUtility.HtmlEncode(s ?? \"\");", "string E(string? s) => s ?? \"\";", "Stage9Laws", "HTML без экранирования"),
    ("src/PcInfo.App/ViewModels/FullRunViewModel.cs", "if (chosen.Count > 2) chosen.Where(r => r != row).OrderBy(r => r.Record.When).First().IsSelected = false;", "", "Stage9Laws", "выбрано больше двух"),
    ("src/PcInfo.App/ViewModels/FullRunViewModel.cs", "if (chosen[0].TestId != chosen[1].TestId)", "if (false)", "Stage9Laws", "сравнение разных тестов"),
    # 29.11: сводка «Обзора» текстом для бота n8n (/pc)
    (CORE + "Overview/OverviewText.cs", "return text.Length <= MaxLength ? text : text[..(MaxLength - 1)] + \"…\";", "return text;", "OverviewTextLaws", "сводка длиннее сообщения Telegram"),
    (CORE + "Overview/OverviewText.cs", "parts.Add(i.TempC is null && !isAdmin ?", "parts.Add(i.TempC is null && isAdmin ?", "OverviewTextLaws", "без прав - прочерк вместо причины"),
    (CORE + "Overview/OverviewText.cs", "if (i.Total is not null) parts.Add(L(\"видеопамять \", \"VRAM \") + Space(i, lang));", "", "OverviewTextLaws", "сводка без видеопамяти"),
    (CORE + "Overview/OverviewText.cs", "if (lines.Count == 1) lines.Add(", "if (false) lines.Add(", "OverviewTextLaws", "пустая сводка без «нет данных»"),
    (CORE + "Overview/OverviewText.cs", "foreach (var i in items.Where(i => i is not null))", "foreach (var i in items.Where(i => i is not null).Skip(1))", "OverviewTextLaws", "сводка теряет строку"),
    # --- этап 10, вторая часть (заход 10): таблицы, карточка, баллы, трассировка, сцены, видео, DPC, температура, утечка ---
    (CORE + "Bench/BenchTables.cs", "if (any) rows.Add(cells);", "rows.Add(cells);", "Stage10bLaws", "пустые строки таблицы видны"),
    (CORE + "Bench/BenchTables.cs", "var p = prevOnly ? null : Cell(old, key, u, lang);", "var p = Cell(old, key, u, lang);", "Stage10bLaws", "прошлый прогон дважды"),
    (CORE + "Bench/BenchTables.cs", "CellUnit.MBps => v / 1e6,", "CellUnit.MBps => v / 1e3,", "Stage10bLaws", "МБ/с не в мегабайтах"),
    (CORE + "Bench/BenchTables.cs", "_ => a < 10 ? 2 : a < 100 ? 1 : 0,", "_ => 2,", "Stage10bLaws", "знаки после запятой у больших чисел"),
    (CORE + "Bench/BenchTables.cs", 'return u.Length == 0 ? Strings.T(c.TitleKey, lang) : Strings.T(c.TitleKey, lang) + ", " + u;', "return Strings.T(c.TitleKey, lang);", "Stage10bLaws", "единица не в заголовке"),
    (CORE + "Bench/BenchHistory.cs", "if (!_session.Contains(last)) return (null, last);", "", "Stage10bLaws", "прошлый прогон как этот"),
    (CORE + "Bench/BenchHistory.cs", 'r.TestId.StartsWith(testId + ".", StringComparison.Ordinal);', "r.TestId.StartsWith(testId, StringComparison.Ordinal);", "Stage10bLaws", "чужой тест по префиксу"),
    (CORE + "Bench/ScoreCard.cs", "v is { } b ? Math.Clamp(b / total, 0, 1) : 0", "v is { } b ? Math.Clamp(b / 1e6, 0, 1) : 0", "Stage10bLaws", "полоски не доли общего"),
    (CORE + "Bench/ScoreCard.cs", "var prev = records.LastOrDefault(r => r.TestId == latest.TestId", "var prev = records.LastOrDefault(r => r.TestId is FullId or QuickId", "Stage10bLaws", "быстрый сравнивается с полным"),
    (CORE + "Bench/Points.cs", "return relative / 1000 * t.ReferencePerSecond / w.Unit * w.Weight;", "return relative / 1000 * w.Weight;", "Stage9Laws", "балл теста без объёма работы"),
    (CORE + "Bench/Points.cs", 'Get(m, "mem.ram.latency") is { } ns ? LatencyNs / ns : null,', 'Get(m, "mem.ram.latency") is { } ns ? ns : null,', "Stage9Laws", "задержка больше - балл больше"),
    (CORE + "Bench/Points.cs", "if (parts.Any) d[\"pts.total\"] = parts.Total;", "if (parts.Any) d[\"pts.total\"] = parts.Total - (parts.Disk ?? 0);", "Stage9Laws", "общий не сумма частей"),
    (CORE + "Gpu/RayTracer.cs", "through *= albedo;\n            }\n            else if (mat == 1)", "\n            }\n            else if (mat == 1)", "Stage10bLaws", "матовый не поглощает свет"),
    (CORE + "Gpu/RayTracer.cs", "public static uint Seed(int pixel, int sample) => Pcg(unchecked((uint)pixel * 9781u + (uint)sample * 6271u + 1u));", "public static uint Seed(int pixel, int sample) => Pcg(unchecked((uint)pixel * 9781u + (uint)Environment.TickCount * 6271u + 1u));", "Stage10bLaws", "картинка зависит от времени"),
    (CORE + "Gpu/RayTracer.cs", "if (onImage is not null && (now - lastImage >= 0.25 || now - start >= req.Seconds))", "if (onImage is not null && now - start >= req.Seconds)", "Stage10bLaws", "картинка не проявляется по ходу"),
    ("src/PcInfo.Platform/D3D11Scenes.cs", "if (showing && now - lastShow >= 1.0 / 60)", "if (showing)", "Stage10bLaws", "показ каждого кадра"),
    ("src/PcInfo.Platform/D3D11Scenes.cs", "float on = step(0.55, hash21(id + floor(p.xz / 8.0) * 13.1))", "float on = 0.0 * step(0.55, hash21(id + floor(p.xz / 8.0) * 13.1))", "Stage10bLaws", "окна города не горят"),
    (CORE + "Video/Video.cs", "return Math.Clamp((1 - fps / sourceFps) * 100, 0, 100);", "return Math.Clamp((1 - fps / sourceFps) * 100, -100, 100);", "Stage10bLaws", "успевает - пропуски меньше нуля"),
    (APP + "ViewModels/VideoViewModel.cs", "if (engine == VideoEngine.Gpu && !hasHw) { if (n == 1) notes.Add(Strings.T(\"Video.NoHwDecoder\", lang)); continue; }", "", "Stage10bLaws", "без видеоблока - декодер видеокарты всё равно"),
    (APP + "ViewModels/VideoViewModel.cs", "if (engine == VideoEngine.Gpu && !_caps!.HasHwEncoder(codec)) { notes.Add(Strings.F(\"Video.SkipNoHw\", lang, name)); continue; }", "", "Stage10bLaws", "без кодировщика - без пометки"),
    (CORE + "Bench/Dpc.cs", "if (sortedDrivers[mid].Base <= routine) { found = mid; lo = mid + 1; }", "if (sortedDrivers[mid].Base < routine) { found = mid; lo = mid + 1; }", "Stage10bLaws", "адрес начала драйвера - чужой"),
    (CORE + "Bench/Dpc.cs", "if (!double.IsFinite(e.Microseconds) || e.Microseconds < 0 || e.Microseconds > 1e7) continue;", "", "Stage10bLaws", "битые длительности DPC"),
    (CORE + "Bench/Dpc.cs", "if (e.IsInterrupt) { interrupts++; continue; }", "if (e.IsInterrupt) { interrupts++; }", "Stage10bLaws", "прерывания в DPC"),
    (APP + "ViewModels/PerfViewModel.cs", "DpcUnavailable? dpcWhy = _services.Dpc is null ? DpcUnavailable.Failed : admin ? null : DpcUnavailable.NotAdmin;", "DpcUnavailable? dpcWhy = _services.Dpc is null ? DpcUnavailable.Failed : null;", "Stage10bLaws", "DPC без прав администратора"),
    (CORE + "Bench/TempStart.cs", "var fansLate = fs is { } a && fe is { } b && b > 0 && a < b * FanLag;", "var fansLate = false;", "Stage10bLaws", "вентиляторы не причина"),
    (CORE + "Bench/TempStart.cs", "if (rise < MinRiseC)", "if (rise < -1)", "Stage10bLaws", "горка без подъёма"),
    (APP + "ViewModels/TestGate.cs", "if (_langHooked) Loc.Instance.Changed -= Refresh;", "", "StabilityLaws", "замок тестов держит окно (утечка)"),
    (APP + "ViewModels/TestsViewModel.cs", "if (_relabelTabs is not null) Loc.Instance.Changed -= _relabelTabs;", "", "StabilityLaws", "вкладки держат окно (утечка)"),
    # --- этап 11 (заход 10): место на диске, кеш и мусор, дубликаты, кеш скана, экспорт, MFT ---
    (CORE + "DiskUsage/DiskTree.cs", 'foreach (var c in n.Children) { size += c.Size; count += c.Files; }', 'foreach (var c in n.Children) { size += c.IsDir ? 0 : c.Size; count += c.Files; }', "Stage11Laws", "размер папки без подпапок"),
    (CORE + "DiskUsage/DiskTree.cs", 'n.Children.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size)', 'n.Children.Sort((a, b) => b.Size != a.Size ? a.Size.CompareTo(b.Size)', "Stage11Laws", "дети по возрастанию"),
    (CORE + "DiskUsage/DiskTree.cs", '                dir.Denied = true;\n', '', "Stage11Laws", "недоступная без пометки"),
    (CORE + "DiskUsage/DiskTree.cs", '            ct.ThrowIfCancellationRequested();\n            List<FsEntry> entries;', '            List<FsEntry> entries;', "Stage11Laws", "отмена не проверяется"),
    (CORE + "DiskUsage/DiskTree.cs", 'if (heap.Count > count) heap.Dequeue();', '', "Stage11Laws", "крупнейшие - все подряд"),
    (CORE + "DiskUsage/Treemap.cs", 'var scale = r.Area / total;', 'var scale = r.Area / total * 0.9;', "Stage11Laws", "площади не пропорциональны"),
    (CORE + "DiskUsage/Treemap.cs", '                if (next > best) break;\n', '', "Stage11Laws", "не квадратичная раскладка (полоски)"),
    (CORE + "DiskUsage/Treemap.cs", 'rect = new TRect(rect.X + w, rect.Y, Math.Max(0, rect.W - w), rect.H);', 'rect = new TRect(rect.X + w / 2, rect.Y, Math.Max(0, rect.W - w), rect.H);', "Stage11Laws", "плитки наложены"),
    (CORE + "DiskUsage/Treemap.cs", 'if (t.Rect.Contains(x, y) && (best is null || t.Depth > best.Value.Depth)) best = t;', 'if (t.Rect.Contains(x, y) && best is null) best = t;', "Stage11Laws", "щелчок - не самая глубокая плитка"),
    (CORE + "DiskUsage/Junk.cs", 'return roots.Any(r => n.StartsWith(Norm(r), StringComparison.OrdinalIgnoreCase) && n.Length > Norm(r).Length);', 'return roots.Any(r => n.StartsWith(r, StringComparison.OrdinalIgnoreCase));', "Stage11Laws", "белый список по префиксу имени"),
    (CORE + "DiskUsage/Junk.cs", 'if (n.Contains("\\\\..\\\\", StringComparison.Ordinal)) return false;', '', "Stage11Laws", "выход из белого списка через .."),
    (CORE + "DiskUsage/Junk.cs", 'if ((nowUtc - e.LastWriteUtc).TotalDays < hit.Location.MinAgeDays) continue;', '', "Stage11Laws", "свежие установщики в удаление"),
    (CORE + "DiskUsage/Junk.cs", 'if (string.IsNullOrWhiteSpace(v)) return null;', 'if (string.IsNullOrWhiteSpace(v)) v = "C:";', "Stage11Laws", "нет переменной - корень диска"),
    ('src/PcInfo.App/ViewModels/DiskViewModel.cs', 'row.IsChecked = row.CanCheck && h.Location.Safety == JunkSafety.Safe;', 'row.IsChecked = row.CanCheck;', "Stage11Laws", "«проверьте сами» с галочкой"),
    ('src/PcInfo.App/ViewModels/DiskViewModel.cs', '        if (!Confirm(ask)) return 0;\n', '', "Stage11Laws", "удаление без подтверждения"),
    ('src/PcInfo.App/ViewModels/DiskViewModel.cs', 'CanCheck = h.Location.Safety != JunkSafety.ShowOnly && _services.Recycler is not null,', 'CanCheck = _services.Recycler is not null,', "Stage11Laws", "Корзину можно очистить"),
    (CORE + "DiskUsage/DiskExtras.cs", 'foreach (var (h, paths) in full.Where(kv => kv.Value.Count > 1))', 'foreach (var (h, paths) in heads.ToDictionary(kv => kv.Key, kv => kv.Value.Select(n => n.Path).ToList()).Where(kv => kv.Value.Count > 1))', "Stage11Laws", "дубликаты по первым 64 КБ"),
    (CORE + "DiskUsage/DiskExtras.cs", 'if (rd.ReadInt32() != Version) return null;', 'rd.ReadInt32();', "Stage11Laws", "чужая версия кеша"),
    (CORE + "DiskUsage/DiskExtras.cs", 's.IndexOfAny(new[] { \',\', \'"\', \'\\n\', \';\' }) >= 0', 'false', "Stage11Laws", "CSV без кавычек"),
    (CORE + "DiskUsage/DiskExtras.cs", 'return Report.Privacy.Redact(sb.ToString(), Array.Empty<string>());', 'return sb.ToString();', "Stage11Laws", "HTML с именем пользователя"),
    (CORE + "DiskUsage/Mft.cs", 'if (BinaryPrimitives.ReadUInt16LittleEndian(rec[end..]) != usn) return false;', '', "MftLaws", "недописанный сектор не замечен"),
    (CORE + "DiskUsage/Mft.cs", 'foreach (var n in all) if (n.Namespace != 2 &&', 'foreach (var n in all) if (n.Namespace != 9 &&', "MftLaws", "имя DOS 8.3 вместо настоящего"),
    (CORE + "DiskUsage/Mft.cs", 'if (r.DataSize is { } s) extSize[r.BaseRecord] = s;', '', "MftLaws", "размер из продолжения записи"),
    (CORE + "DiskUsage/Mft.cs", '            if (!r.InUse) continue;\n', '', "MftLaws", "удалённые файлы в дереве"),
    (CORE + "DiskUsage/Mft.cs", 'if ((runs[i + lenBytes + offBytes] & 0x80) != 0) delta |= -1L << (8 * offBytes);', '', "MftLaws", "смещение отрезка без знака"),
    (CORE + "DiskUsage/Mft.cs", 'else if (type == AttrData && nameLen == 0) size = vLen;', 'else if (type == AttrData) size = vLen;', "MftLaws", "поток Zone.Identifier как размер"),
    (CORE + "Tasks/TaskMath.cs", 'Math.Clamp(value, 0, 100));', 'value);', "Stage12bLaws", 'движок ГП больше 100 %'),   # q22m: лишняя скобка - не собирался
    (CORE + "Tasks/TaskMath.cs", 'Value: Math.Min(100, g.Sum(s => s.Percent))', 'Value: g.Sum(s => s.Percent)', "Stage12bLaws", 'движок без предела 100'),
    (CORE + "Tasks/TaskMath.cs", 'g => g.Max(e => e.Value));', 'g => g.Sum(e => e.Value));', "Stage12bLaws", 'тип движка - сумма, а не самый занятый'),
    (CORE + "Tasks/TaskMath.cs", 'if (!res.TryGetValue(g.Key.Pid, out var old) || v > old.Item1)', 'if (!res.TryGetValue(g.Key.Pid, out var old) || v < old.Item1)', "Stage12bLaws", 'ГП процесса - наименее занятый движок'),
    (CORE + "Tasks/TaskMath.cs", 'Ok(gpu) * 0.6', '-Ok(gpu) * 0.6', "Stage12bLaws", 'энергия падает с ГП'),
    (CORE + "Tasks/TaskMath.cs", 'g.Min(r => r.Group), g.OrderBy', 'g.Max(r => r.Group), g.OrderBy', "Stage12bLaws", 'приложение с окном в фоновых'),
    (CORE + "Tasks/TaskMath.cs", 'return ordered.ThenBy(g => g.MinPid).ToList();', 'return ordered.ToList();', "Stage12bLaws", 'группы прыгают при равных'),
    (CORE + "Tasks/TaskMath.cs", 'sessions.GroupBy(s => s.SessionId).Select(g => g.First())', 'sessions', "Stage12bLaws", 'повтор сеанса удваивает'),
    (CORE + "Tasks/TaskMath.cs", 'items.Where(s => s.Pid is not (0 or 4)).GroupBy', 'items.GroupBy', "Stage12bLaws", 'простой системы в журнале'),
    (CORE + "Tasks/TaskMath.cs", '(value[0] & 1) == 0;', 'value[0] == 2;', "Stage12bLaws", 'флаг автозагрузки 06 - выключен'),
    (CORE + "Tasks/TaskMath.cs", 'b[0] = enabled ? (byte)2 : (byte)3;', 'b[0] = enabled ? (byte)2 : (byte)2;', "Stage12bLaws", 'выключение не пишется'),
    (CORE + "Tasks/TaskMath.cs", 'if (c < 0 || c >= Math.Min(64, count)) return 0;', 'if (c < 0) return 0;', "Stage12bLaws", 'сходство с несуществующим ЦП'),
    (CORE + "Overview/PerfExtra.cs", 'var modified = Math.Clamp(m.Modified ?? 0, 0, total - avail);', 'var modified = m.Modified ?? 0;', "Stage12bLaws", 'изменённая память без предела'),
    (CORE + "Overview/PerfExtra.cs", 'Math.Max(0, m.Installed.Value - m.Total.Value)', 'm.Installed.Value - m.Total.Value', "Stage12bLaws", 'зарезервировано меньше нуля'),
    (CORE + "Overview/PerfExtra.cs", '"VideoEncode", "VideoDecode" };', '"VideoDecode", "VideoEncode" };', "Stage12bLaws", 'порядок движков не как в Диспетчере'),
    (CORE + "Overview/PerfExtra.cs", 'if (Reserved(m) is > 0 and var rs)', 'if (Reserved(m) is { } rs)', "Stage12bLaws", '«зарезервировано 0 Б»'),
    ("src/PcInfo.Platform/TaskSource.cs", 'if (i > 0) return c[..(i + 4)];', 'if (i > 0) return c;', "Stage12bLaws", 'путь автозагрузки с аргументами'),
    ("src/PcInfo.Platform/TaskSource.cs", 'var g = (sp > 0 ? rest[..sp] : rest).Trim(\'"\');', 'var g = rest.Trim(\'"\');', "Stage12bLaws", 'группа svchost с хвостом -p'),
    ("src/PcInfo.Platform/TaskSource.cs", 'var st = Marshal.ReadInt32(p, 2 * IntPtr.Size + 4);', 'var st = Marshal.ReadInt32(p, 2 * IntPtr.Size);', "Stage12bLaws", 'состояние службы со сдвигом'),
    ("src/PcInfo.Platform/TaskSource.cs", '        _extra[(s.Pid, s.StartUtc)] = e;\n', '', "Stage12bLaws", 'сведения процесса без кеша'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'if (items.Any(ProcessMath.IsCritical) && !Confirm(', 'if (false && !Confirm(', "Stage12bLaws", 'системный процесс без предупреждения'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'if (!Confirm(Strings.F(critical ?', 'if (false && !Confirm(Strings.F(critical ?', "Stage12bLaws", 'дерево без подтверждения'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'if (p == ProcPriority.Realtime && !Confirm(', 'if (false && !Confirm(', "Stage12bLaws", 'реальное время без вопроса'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'if (mask == 0) { Status = T("Task.AffinityNone"); return false; }', '', "Stage12bLaws", 'сходство без ЦП'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'PendingAdmin = verb.Length > 0 ? (verb, arg) : null;', 'PendingAdmin = null;', "Stage12bLaws", 'нет «Повторить от администратора»'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'if (!start && !Confirm(', 'if (false && !Confirm(', "Stage12bLaws", 'служба останавливается без вопроса'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'if (!_vms.TryGetValue(key, out var vm)) _vms[key] = vm = new TaskRowVm(key);', 'var vm = new TaskRowVm(key);', "Stage12bLaws", 'выбор прыгает при обновлении'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'var on = !s.Enabled;', 'var on = s.Enabled;', "Stage12bLaws", 'автозагрузка не переключается'),
    ("src/PcInfo.App/ViewModels/TasksViewModel.cs", 'while (n < Columns.Count - 1 && used + scale[n] * ColWidth <= _avail)', 'while (n < Columns.Count - 1 && used <= _avail)', "Stage12bLaws", 'колонки налезают в узком окне'),
    ("src/PcInfo.App/MainWindow.xaml.cs", '        _vm.Tasks.Compact = compact;\n', '', "Stage12bLaws", 'узкое окно не знает диспетчер'),
    ("src/PcInfo.App/MainWindow.xaml.cs", "else if (key is >= Key.NumPad1 and <= Key.NumPad9) n = key - Key.NumPad1;", "else if (key is >= Key.NumPad1 and <= Key.NumPad9) n = key - Key.D1;", "Stage12bLaws", 'цифры справа ведут не туда (прежний «Ctrl+9 на несуществующую» при 10 страницах равносилен)'),
    ("src/PcInfo.App/ViewModels/OverviewViewModel.cs", 'if (i.Kind == OverviewKind.Memory && more.Any(', 'if (false && more.Any(', "Stage12bLaws", 'память: «Занято» дважды'),
    (CORE + "ShellBags/ShellItems.cs", '(lang == Lang.Ru ? n.Ru : n.En)', 'n.Ru', "Stage13Laws", 'имя корня без перевода'),
    (CORE + "ShellBags/ShellItems.cs", 'return new ShellItem(ShellItemKind.Drive, drive + "\\\\", Damaged: damaged);', 'return new ShellItem(ShellItemKind.Drive, drive, Damaged: damaged);', "Stage13Laws", 'диск без обратной косой'),
    (CORE + "ShellBags/ShellItems.cs", 'var nameAt = ver >= 9 ? 46 : ver >= 8 ? 42 : ver >= 7 ? 38 : 20;', 'var nameAt = ver >= 9 ? 46 : ver >= 8 ? 46 : ver >= 7 ? 38 : 20;', "Stage13Laws", 'имя в блоке v8 не с того места'),
    (CORE + "ShellBags/ShellItems.cs", 'mft = refLow | (long)refHigh << 32;', 'mft = refLow;', "Stage13Laws", 'старшие биты MFT'),
    (CORE + "ShellBags/ShellItems.cs", 'seq = BinaryPrimitives.ReadUInt16LittleEndian(e[26..]);', 'seq = BinaryPrimitives.ReadUInt16LittleEndian(e[24..]);', "Stage13Laws", 'последовательность MFT не та'),
    (CORE + "ShellBags/ShellItems.cs", 'created = Dos(e[8..]);', 'created = Dos(e[12..]);', "Stage13Laws", 'создание = доступ'),
    (CORE + "ShellBags/ShellItems.cs", 'year = 1980 + (date >> 9);', 'year = 1970 + (date >> 9);', "Stage13Laws", 'год DOS от 1970'),
    (CORE + "ShellBags/ShellItems.cs", 'if (day is < 1 or > 31 || month is < 1 or > 12 ||', 'if (day is < 1 or > 31 ||', "Stage13Laws", 'месяц 13 в дате DOS'),
    (CORE + "ShellBags/ShellItems.cs", 'for (var i = 3; i <= Math.Min(6, b.Length - 1); i++)', 'for (var i = 3; i <= Math.Min(4, b.Length - 1); i++)', "Stage13Laws", 'сетевой путь не найден'),
    (CORE + "ShellBags/ShellItems.cs", 'return FileEntry(b[10..], b[12], damaged);', 'return FileEntry(b[3..], b[5], damaged);', "Stage13Laws", 'делегат без подписи CFSF'),
    (CORE + "ShellBags/ShellItems.cs", 'catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or ArgumentException or DecoderFallbackException)', 'catch (Exception e) when (e is DecoderFallbackException)', "Stage13Laws", 'битая запись роняет'),
    (CORE + "ShellBags/BagTree.cs", '        ShellItemKind.Drive => item.Name,\n', '', "Stage13Laws", 'диск не начинает путь'),
    (CORE + "ShellBags/BagTree.cs", 'if (!res.Contains(v)) res.Add(v);', 'res.Add(v);', "Stage13Laws", 'повторы в MRUListEx'),
    (CORE + "ShellBags/BagTree.cs", '            if (v < 0) break;\n', '            if (v < 0) continue;\n', "Stage13Laws", 'MRUListEx после -1'),
    (CORE + "ShellBags/BagTree.cs", '.Where(n => n != number)', '.Where(n => n != number + 1)', "Stage13Laws", 'очистка убирает не тот номер MRU'),
    (CORE + "ShellBags/BagTree.cs", 'pos == 0 ? node.LastWriteUtc : null', 'node.LastWriteUtc', "Stage13Laws", 'время открытия у всех соседей'),
    (CORE + "ShellBags/BagTree.cs", '            if (isRemovable(root)) return FolderPresence.Removable;\n', '', "Stage13Laws", 'флешка - «нет на диске»'),
    (CORE + "ShellBags/RegfHive.cs", 'var name = (flags & 0x20) != 0 ?', 'var name = (flags & 0x20) == 0 ?', "Stage13Laws", 'имя ключа не в той кодировке'),
    (CORE + "ShellBags/RegfHive.cs", 'data = c.Slice(8, size).ToArray();', 'data = c.Slice(9, size).ToArray();', "Stage13Laws", 'короткое значение со сдвигом'),
    (CORE + "ShellBags/RegfHive.cs", "else if (c[0] == 'r' && c[1] == 'i')", 'else if (false)', "Stage13Laws", 'список ri не читается'),
    (CORE + "ShellBags/RegfHive.cs", "if (dc.Length >= 4 && dc[0] == 'd' && dc[1] == 'b' && size > 16344) data = BigData(dc, size);", 'if (false) data = BigData(dc, size);', "Stage13Laws", 'большое значение db'),
    (CORE + "ShellBags/BagSources.cs", 'var d = TimeZoneInfo.ConvertTimeFromUtc(u, tz).Date;', 'var d = u.Date;', "Stage13Laws", 'шкала по дням UTC'),
    (APP + "ViewModels/FoldersViewModel.cs", '            cleaner.Backup(e.ParentKey, file);\n            cleaner.Remove(e.ParentKey, e.ValueName);\n', '            cleaner.Remove(e.ParentKey, e.ValueName);\n            cleaner.Backup(e.ParentKey, file);\n', "Stage13Laws", 'удаление раньше копии'),
    (APP + "ViewModels/FoldersViewModel.cs", 'if (!Confirm(Strings.F("Bag.CleanAsk"', 'if (false && !Confirm(Strings.F("Bag.CleanAsk"', "Stage13Laws", 'очистка без вопроса'),
    (APP + "ViewModels/FoldersViewModel.cs", 'Selected is { Entry.Source: "NTUSER" or "UsrClass" }', 'Selected is not null', "Stage13Laws", 'офлайн-куст можно чистить'),
    (APP + "ViewModels/FoldersViewModel.cs", 'k = k.Contains(\'\\\\\') ? k[..k.LastIndexOf(\'\\\\\')] : "")', 'k = "")', "Stage13Laws", 'фильтр дерева без родителей'),
    (APP + "ViewModels/FoldersViewModel.cs", '                if (vm.CanExpand && !vm.IsExpanded) hiddenUnder = e.KeyPath;\n', '', "Stage13Laws", 'свёрнутая ветка не прячет детей'),
    (APP + "ViewModels/FoldersViewModel.cs", '.OrderByDescending(OfflineHives.When)', '.OrderBy(OfflineHives.When)', "Stage13Laws", 'таблица - старое сверху'),
    (APP + "ViewModels/FoldersViewModel.cs", "e.Item.ShortName?.Contains('~') != true", 'e.Item.ShortName is null', "Stage13Laws", 'короткое имя заглавными дублем'),
    (APP + "ViewModels/FoldersViewModel.cs", 'public bool HideType => Compact || HasSelection;', 'public bool HideType => Compact;', "Stage13Laws", 'колонка вида налезает при подробностях'),
    # этап 14: поиск файлов (живой источник, страница)
    (CORE + 'Search/FileIndex.cs', 'return c != 0 ? c : a.CompareTo(b); // равные - по номеру: устойчиво', 'return c;', 'Stage14Laws', 'равные имена без устойчивого порядка'),
    (CORE + 'Search/FileIndex.cs', "if (path.Length > r.Length && !r.EndsWith('\\\\') && path[r.Length] != '\\\\') continue;", '', 'Stage14bLaws', 'корень «D:\\x» находит «D:\\xy»'),
    (CORE + 'Search/FileIndex.cs', '            if (IsDir(i)) _orders[(int)SearchSort.Path] = null;\n', '', 'Stage14Laws', 'переименование папки не пересчитывает порядок по пути'),
    (CORE + 'Search/FileIndex.cs', '            var moved = new[] { SearchSort.Size, SearchSort.Modified, SearchSort.Created };\n            RemoveOrdered(i, moved);', '            var moved = new[] { SearchSort.Size, SearchSort.Modified, SearchSort.Created };', 'Stage14bLaws', 'изменённый файл не переставляется по размеру'),
    (CORE + 'Search/FileIndex.cs', 'if (parent >= k) return null; // родитель всегда раньше ребёнка', 'if (parent > k) return null;', 'Stage14Laws', 'битый файл индекса с петлёй родителей'),
    (CORE + 'Search/Query.cs', "if (c is '<' or '>' && sb.Length > 0 && sb[^1] == ':') { sb.Append(c); continue; }", '', 'Stage14Laws', 'size:>1gb разбирается как группа'),
    (CORE + 'Search/Query.cs', "if (v.StartsWith('>')) return ((Bytes(v[1..]) ?? -1) + 1, long.MaxValue);", "if (v.StartsWith('>')) return ((Bytes(v[1..]) ?? -1), long.MaxValue);", 'Stage14Laws', 'size:> включает границу'),
    (CORE + 'Search/Query.cs', 'var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));', 'var monday = today.AddDays(-(int)today.DayOfWeek);', 'Stage14Laws', 'неделя с воскресенья'),
    (CORE + 'Search/Query.cs', '                if (idx.IsDir(i)) return false;\n                    var l = idx.Lower(i);', '                    var l = idx.Lower(i);', 'Stage14Laws', 'ext: находит папки'),
    (CORE + 'Search/Query.cs', 'if (idx.IsDir(i) || idx.Size(i) > 20L << 20) continue;', 'if (idx.IsDir(i)) continue;', 'Stage14Laws', 'content: читает огромные файлы'),
    (CORE + 'Search/Query.cs', 'var at = desc ? from - k : from + k;', 'var at = from + k;', 'Stage14Laws', 'обратная сортировка не обратная'),
    (CORE + 'Search/IndexBuilder.cs', 'if (e.IsDir && Excluded(sub, exclude)) continue; // исключённая папка не входит и сама', '', 'Stage14bLaws', 'исключённая папка в индексе'),
    (CORE + 'Search/IndexBuilder.cs', "path.Length >= x.Length && path.StartsWith(x, StringComparison.OrdinalIgnoreCase) && (path.Length == x.Length || path[x.Length] == '\\\\')", 'path.StartsWith(x, StringComparison.OrdinalIgnoreCase)', 'Stage14bLaws', 'исключение «C:\\Temp» режет «C:\\Temp2»'),
    (CORE + 'Search/IndexBuilder.cs', 'if (items is null) { denied++; continue; }', 'if (items is null) continue;', 'Stage14bLaws', 'папки без доступа не считаются'),
    (CORE + 'Search/IndexBuilder.cs', 'if (c.IsDir && Excluded(c.Path, exclude)) continue;', '', 'Stage14bLaws', 'MFT-дерево без исключений'),
    (CORE + 'Search/IndexBuilder.cs', 'if (newParent == idx.Parent(old) && newParent >= 0)', 'if (newParent >= 0)', 'Stage14bLaws', 'перенос в другую папку как переименование'),
    (CORE + 'Search/IndexBuilder.cs', '                    if (clash >= 0 && clash != old) idx.Remove(clash); // заменили существующий\n', '', 'Stage14bLaws', 'переименование поверх файла - два одинаковых'),
    (CORE + 'Search/IndexBuilder.cs', 'if (at < 0) return Create(idx, c.Path, walker, exclude);\n                if (walker.Stat(c.Path) is not { } e) return idx.Remove(at) > 0;\n                idx.Update(at, e);', 'if (at < 0) return Create(idx, c.Path, walker, exclude);\n                if (walker.Stat(c.Path) is not { } e) return idx.Remove(at) > 0;', 'Stage14bLaws', 'изменение размера не доходит'),
    (CORE + 'Search/IndexBuilder.cs', '            // перенесли папку целиком - её содержимое тоже', '            if (true) return true;\n            // перенесли папку целиком - её содержимое тоже', 'Stage14bLaws', 'перенесённая папка без содержимого'),
    (CORE + 'Search/IndexBuilder.cs', 'if (c.Kind == ChangeKind.Changed && lastChanged.TryGetValue(c.Path, out var at) && at == res.Count - 1) continue;', 'if (c.Kind == ChangeKind.Changed && lastChanged.ContainsKey(c.Path)) continue;', 'Stage14bLaws', 'склейка через чужие события'),
    (CORE + 'Search/IndexBuilder.cs', 'w.Renamed += (_, e) => _queue.Enqueue(new FsChange(ChangeKind.Renamed, e.FullPath, e.OldFullPath));', '', 'Stage14bLaws', 'наблюдатель не видит переименований'),
    (CORE + 'Search/IndexBuilder.cs', '        File.Move(tmp, file, overwrite: true);', '        File.Copy(tmp, file, overwrite: true);', 'Stage14bLaws', 'временный файл индекса остаётся'),
    (CORE + 'Search/SearchSettings.cs', '        if (Exclude.Count == 0) sb.Append("exclude=\\n"); // пустой список - тоже выбор, не «по умолчанию»', '', 'Stage14bLaws', 'пустые исключения становятся по умолчанию'),
    (CORE + 'Search/SearchSettings.cs', 'list.AddRange(History.Where(h => !string.Equals(h, q, StringComparison.Ordinal)));', 'list.AddRange(History);', 'Stage14bLaws', 'повторы в истории'),
    (CORE + 'Search/SearchSettings.cs', "if (q.Length == 0 || q.Contains('\\n')) return this;", "if (q.Contains('\\n')) return this;", 'Stage14bLaws', 'пустой запрос в истории'),
    (CORE + 'Search/SearchSettings.cs', 'var list = Bookmarks.Where(b => !string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();', 'var list = Bookmarks.ToList();', 'Stage14bLaws', 'две закладки с одним именем'),
    (CORE + 'Search/SearchSettings.cs', 's.IndexOfAny(new[] { \',\', \'"\', \'\\n\', \'\\r\' }) >= 0', "s.IndexOfAny(new[] { '\\n', '\\r' }) >= 0", 'Stage14bLaws', 'CSV: запятая в имени без кавычек'),
    (CORE + 'Search/SearchSettings.cs', "if ((a & FileAttributes.Hidden) != 0) sb.Append('H');", '', 'Stage14bLaws', 'атрибут «скрытый» не пишется'),
    (APP + 'ViewModels/SearchViewModel.cs', '        if (!_settings.Hidden) parts.Add(new QNot(new QTerm("attrib", "H")));\n', '', 'Stage14bLaws', 'скрытые видны при выключенном'),
    (APP + 'ViewModels/SearchViewModel.cs', 'Descending = col is SearchSort.Size or SearchSort.Modified or SearchSort.Created;', 'Descending = false;', 'Stage14bLaws', 'размер - сначала мелкие'),
    (APP + 'ViewModels/SearchViewModel.cs', 'if (!Confirm(Strings.F("Find.RecycleAsk", lang, r.Path))) return false;', '', 'Stage14bLaws', 'Корзина без вопроса'),
    (APP + 'ViewModels/SearchViewModel.cs', '        idx.Remove(r.Id);\n        _dirty = true;', '        _dirty = true;', 'Stage14bLaws', 'удалённое остаётся в результатах'),
    (APP + 'ViewModels/SearchViewModel.cs', 'if (IndexFile is { } f && IndexStore.Load(f) is { } saved)', 'if (false && IndexFile is { } f && IndexStore.Load(f) is { } saved)', 'Stage14bLaws', 'перезапуск без сохранённого индекса'),
    (APP + 'ViewModels/SearchViewModel.cs', '        _watcher?.Dispose();\n        _watcher = null;\n        SaveIfDirty();', '        SaveIfDirty();', 'Stage14bLaws', 'наблюдатель живёт после закрытия'),
    (APP + 'Views/SearchView.xaml', 'Visibility="{Binding Compact, Converter={StaticResource BoolToCollapsedInverse}}"/>\n                    <TextBlock Style="{StaticResource Value}" FontSize="15"', '/>\n                    <TextBlock Style="{StaticResource Value}" FontSize="15"', 'Stage14bLaws', 'главная кнопка обрезана в узком окне'),
    (APP + 'Views/SearchView.xaml.cs', '        if (Vm is { } vm) vm.Compact = compact;\n', '', 'Stage14bLaws', 'узкое окно - колонки налезают'),
    # П-617: вид и удобство
    (APP + 'MainWindow.xaml.cs', '            NavColumn.Width = GridLength.Auto;\n            NavColumn.MinWidth = 208;\n', '            NavColumn.Width = new GridLength(208);\n', 'UiUx617Laws', 'колонка навигации режет длинный пункт'),
    (APP + 'Controls/PageTransition.cs', 'TimeSpan.FromMilliseconds(180)', 'TimeSpan.FromMilliseconds(400)', 'UiUx617Laws', 'переход страницы 400 мс'),
    (APP + 'Controls/PageTransition.cs', '        if (ReducedMotion())\n', '        if (false)\n', 'UiUx617Laws', 'переход при выключенной анимации'),
    (APP + 'Resources/Styles.xaml', '<Trigger Property="IsKeyboardFocused" Value="True">\n                            <Setter TargetName="Box"', '<Trigger Property="IsMouseCaptured" Value="True">\n                            <Setter TargetName="Box"', 'UiUx617Laws', 'галочка без видимого фокуса'),
    (APP + 'MainWindow.xaml', '\n                                 ToolTip="{Binding [Nav.Overview.Hint], Source={x:Static s:Loc.Instance}}"', '', 'UiUx617Laws', 'пункт навигации без подсказки'),
    # П-611: журнал датчиков, прогноз износа, PDF
    (CORE + 'Report/Extras611.cs', '        while (_rows.Count > MaxRows) _rows.RemoveFirst();\n', '', 'Stage611Laws', 'журнал без предела строк'),
    (CORE + 'Report/Extras611.cs', '        if (!Recording) return;\n', '', 'Stage611Laws', 'журнал пишет без записи'),
    (CORE + 'Report/Extras611.cs', 'if (r.Value is not { } v || !double.IsFinite(v)) continue;', 'if (r.Value is not { } v) continue;', 'Stage611Laws', 'NaN в журнале'),
    (CORE + 'Report/Extras611.cs', 's.IndexOfAny(new[] { \';\', \'"\', \'\\n\', \'\\r\' }) >= 0', 's.IndexOfAny(new[] { \'"\', \'\\n\', \'\\r\' }) >= 0', 'Stage611Laws', '«;» в имени датчика без кавычек'),
    (CORE + 'Report/Extras611.cs', 'if (w <= 0 || w > 100 || h < 100) return null;', 'if (w <= 0 || w > 100) return null;', 'Stage611Laws', 'прогноз по паре часов'),
    (CORE + 'Report/Extras611.cs', 'return h * (100.0 - w) / w;', 'return h * 100.0 / w;', 'Stage611Laws', 'прогноз без уже стёртого'),
    (CORE + 'Report/Extras611.cs', 'if (years > 50) return', 'if (years > 500) return', 'Stage611Laws', '«больше 50 лет» не пишется'),
    (CORE + 'Report/Extras611.cs', 'foreach (var o in offsets) W($"{o:D10} 00000 n \\n");', 'foreach (var o in offsets) W($"{o + 1:D10} 00000 n \\n");', 'Stage611Laws', 'PDF: таблица xref мимо объектов'),
    (CORE + 'Report/Extras611.cs', '|| p.Rgb.Length != p.Width * p.Height * 3) throw', '|| false) throw', 'Stage611Laws', 'PDF: пиксели не сходятся с размером'),
    (CORE + 'Hardware/InfoSections.cs', '                (T("Row.Forecast"), PcInfo.Core.Report.DiskForecast.Text(d.Smart?.WearPercent, d.Smart?.PowerOnHours, lang)),\n', '', 'Stage611Laws', 'нет строки прогноза у диска'),
    (APP + 'ViewModels/SensorsViewModel.cs', '        if (Logging) Log.Clear();\n', '', 'Stage611Laws', 'новая запись журнала с хвостом старой'),
    (CORE + 'Hardware/Drivers.cs', '            if (!seen.Add(id)) continue;\n', '', 'Stage611Laws', 'драйвер устройства дважды'),
    (CORE + 'Hardware/Drivers.cs', '            if (string.IsNullOrWhiteSpace(name)) continue;\n', '            name ??= "";\n', 'Stage611Laws', 'драйвер без имени строкой'),
    (CORE + 'Hardware/Drivers.cs', 'd.Signed == false ? Strings.T("Drv.Unsigned", lang) : null', 'null', 'Stage611Laws', 'неподписанный драйвер без пометки'),
    (APP + 'ViewModels/HardwareViewModel.cs', 'Sections = _drivers is null ? list : list.Append(Drivers.Section(_drivers, _driversStatus, Loc.Instance.Lang)).ToList();', 'Sections = list;', 'Stage611Laws', 'раздела драйверов нет на странице'),
    # П-611 (В-23, «Вариант 2»): трей только для оповещений о перегреве и мини-окно датчиков поверх игр
    (CORE + 'Settings/AppSettings.cs', 'case "tray.alerts": s = s with { TrayAlerts = val == "1" }; break;', 'case "tray.alerts": s = s with { TrayAlerts = val != "0" }; break;', 'Stage611bLaws', 'мусор включает трей'),
    (CORE + 'Settings/AppSettings.cs', '            "tray.alerts=" + (TrayAlerts ? "1" : "0"),\n', '', 'Stage611bLaws', 'трей не запоминается'),
    (CORE + 'Settings/AppSettings.cs', 'bool HelpSeen = false, bool TrayAlerts = false)', 'bool HelpSeen = false, bool TrayAlerts = true)', 'Stage611bLaws', 'трей включён по умолчанию'),
    (APP + 'Services/TrayAlerts.cs', '        if (_icon is null) return;\n', '        _icon ??= _make();\n', 'Stage611bLaws', 'оповещение при выключенном трее'),
    (APP + 'Services/TrayAlerts.cs', 'if (value && _icon is null)', 'if (value)', 'Stage611bLaws', 'повторное включение плодит значки'),
    (APP + 'Services/TrayAlerts.cs', '{ _icon.Clicked -= OnClicked; _icon.Dispose(); _icon = null; }', '{ _icon.Dispose(); _icon = null; }', 'Stage611bLaws', 'старый значок открывает окно'),
    (APP + 'Services/TrayAlerts.cs', 'private void OnClicked() => Open?.Invoke();', 'private void OnClicked() { }', 'Stage611bLaws', 'щелчок по оповещению ничего не открывает'),
    (CORE + 'Sensors/MiniSensors.cs', ' && !SensorRules.IsThreshold(r.Name)', '', 'Stage611bLaws', 'мини-окно берёт пороги паспорта NVMe'),
    (CORE + 'Sensors/MiniSensors.cs', 'r.Value is double v && double.IsFinite(v)', 'r.Value is double v', 'Stage611bLaws', 'мини-окно берёт NaN'),
    (CORE + 'Sensors/MiniSensors.cs', 't >= limit));', 't > limit));', 'Stage611bLaws', 'ровно на пороге не горячо'),
    (CORE + 'Sensors/MiniSensors.cs', 'return total?.Value ?? cpu.Average(r => r.Value!.Value);', 'return cpu.Max(r => r.Value!.Value);', 'Stage611bLaws', 'загрузка процессора - максимум ядра'),
    (CORE + 'Sensors/MiniSensors.cs', 'Math.Clamp(x, 0, 100).ToString(', 'x.ToString(', 'Stage611bLaws', 'загрузка больше 100 %'),
    (CORE + 'Sensors/MiniSensors.cs', 'Temp("disk.temp", Max(DeviceKind.Storage, SensorKind.Temperature), limits.Storage);', 'Temp("disk.temp", Max(DeviceKind.Storage, SensorKind.Temperature), limits.Cpu);', 'Stage611bLaws', 'диск по порогу процессора'),
    (APP + 'Views/SensorsView.xaml', '<CheckBox x:Name="TrayAlertsBox" Style="{StaticResource Tick}" ', '<CheckBox x:Name="TrayAlertsBox" ', 'UiUx617Laws', 'флажок трея системный - чёрный на тёмном'),
    (APP + 'Views/SearchView.xaml', '<CheckBox Style="{StaticResource Tick}" Content="{Binding [Find.Hotkey]', '<CheckBox Content="{Binding [Find.Hotkey]', 'UiUx617Laws', 'флажок поиска системный'),
    (APP + 'Views/MiniSensorsWindow.cs', '            _vm.Applied -= OnFrame;\n', '', 'Stage611bLaws', 'закрытое мини-окно слушает кадры'),
    (APP + 'Views/MiniSensorsWindow.cs', '        Topmost = true;\n', '', 'Stage611bLaws', 'мини-окно не поверх'),
    (APP + 'Views/MiniSensorsWindow.cs', 'if (r.Hot) value.SetResourceReference(TextBlock.ForegroundProperty, "Danger");', '', 'Stage611bLaws', 'горячее без цвета'),
    (APP + 'MainWindow.xaml.cs', '        if (Mini is not null) { Mini.Activate(); return; }\n', '', 'Stage611bLaws', 'второе мини-окно'),
    (APP + 'ViewModels/SensorsViewModel.cs', '            if (value == _settings().TrayAlerts) return;\n', '', 'Stage611bLaws', 'выключатель трея шлёт повторы'),
    ("src/PcInfo.App/MainWindow.xaml", 'Background="{Binding Swatch}" BorderBrush="{Binding SwatchBorder}"', 'BorderBrush="{Binding SwatchBorder}"', "ThemeLaws", "мини-значок темы без заливки"),
    ("src/PcInfo.App/MainWindow.xaml.cs", 'fill.GradientStops.Add(new System.Windows.Media.GradientStop(((System.Windows.Media.SolidColorBrush)d["Accent"]).Color, 0.5));', 'fill.GradientStops.Add(new System.Windows.Media.GradientStop(((System.Windows.Media.SolidColorBrush)d["AppBase"]).Color, 0.5));', "ThemeLaws", "мини-значок темы без акцента"),
    (APP + 'Views/TestsView.xaml', 'Focusable="False" Margin="-3,-3,0,0">\n        <StackPanel Margin="3,3,8,12">', 'Focusable="False">\n        <StackPanel Margin="0,0,8,12">', 'FocusRingLaws', 'П-701 вкладки «Тестов» вплотную к краю - кольцо срезано'),
    (APP + 'Views/TestsView.xaml', '<StackPanel Margin="3,3,8,12">', '<StackPanel Margin="0,3,8,12">', 'FocusRingLaws', 'П-701 запас под кольцо только сверху (слева срезано)'),
    ('src/PcInfo.App/MainWindow.xaml', 'x:Name="HelpPanel" Grid.Row="1" Style="{StaticResource Flyout}" BorderBrush="{DynamicResource Accent}" BorderThickness="1.5"', 'x:Name="HelpPanel" Grid.Row="1" Style="{StaticResource Flyout}"', 'HelpCardLaws', 'П-702 справка без рамки акцента'),
    ('src/PcInfo.App/MainWindow.xaml', '<Border x:Name="HelpMessageFrame" BorderBrush="{DynamicResource TextDim}" BorderThickness="1" Opacity="0.5"', '<Border x:Name="HelpMessageFrame" BorderBrush="{DynamicResource TextDim}" BorderThickness="1" Opacity="0.1"', 'HelpCardLaws', 'П-702 рамка сообщения бледная'),
    ('src/PcInfo.App/ViewModels/MainViewModel.cs', '        RaiseHelp(); // П-702', '        // П-702', 'HelpCardLaws', 'П-702 справка не переводится при смене языка'),
    ('src/PcInfo.Core/Strings.cs', 'rows.Add(dash > 0 ? new HelpKey(item[..dash].Trim(), item[(dash + 3)..].Trim()) : new HelpKey("", item));', 'rows.Add(dash > 0 ? new HelpKey(item[..dash].Trim(), item[(item.LastIndexOf(" - ", StringComparison.Ordinal) + 3)..].Trim()) : new HelpKey("", item));', 'HelpCardLaws', 'П-702 описание клавиши режется по последнему «-»'),
    ('src/PcInfo.Core/Strings.cs', '            if (item.Length == 0) continue;\n', '', 'HelpCardLaws', 'П-702 пустой пункт клавиш - пустая строка'),
]


def sh(args, cwd, quiet=True):
    return subprocess.run(args, cwd=cwd, creationflags=IDLE if os.name == "nt" else 0,
                          stdout=subprocess.PIPE if quiet else None, stderr=subprocess.STDOUT if quiet else None, text=True,
                          encoding="utf-8", errors="replace")


def test(work, flt):
    expr = "|".join(f"FullyQualifiedName~PcInfo.Tests.{f}" for f in flt.split("|"))
    return sh(["dotnet", "test", "tests/PcInfo.Tests", "--nologo", "-m:2", "--filter", f"({expr})&Kind!=Launch"], work)


def main():
    only = {int(a) for a in sys.argv[1:] if a.isdigit()}
    work = tempfile.mkdtemp(prefix="pcinfo-mutate-")
    shutil.copytree(ROOT, work, dirs_exist_ok=True,
                    ignore=shutil.ignore_patterns("bin", "obj", ".git", "coverage", "dist", "TestResults"))
    print("копия:", work)
    try:
        # Таблица: строка каждого мутанта ровно один раз в своём файле.
        bad = []
        for i, (f, old, new, flt, what) in enumerate(MUTANTS, 1):
            text = open(os.path.join(work, f), encoding="utf-8", newline="").read()
            if "\r\n" in text and "\n" in old and "\r\n" not in old: old = old.replace("\n", "\r\n")  # файл в CRLF (autocrlf) - строки таблицы в LF
            n = text.count(old)
            if n != 1:
                bad.append(f"{i}: «{what}» - строка найдена {n} раз в {f}")
        if bad:
            print("ТАБЛИЦА МУТАНТОВ НЕ СХОДИТСЯ С КОДОМ:\n" + "\n".join(bad))
            sys.exit(3)
        filters = "|".join(sorted({p for m in MUTANTS for p in m[3].split("|")}))
        r = sh(["dotnet", "build", "tests/PcInfo.Tests", "--nologo", "-m:2", "-v", "q"], work)
        if r.returncode != 0:
            print(r.stdout[-3000:])
            sys.exit(2)
        base = test(work, filters)
        if base.returncode != 0:
            print("БЕЗ МУТАНТОВ КРАСНО - СТОП\n" + base.stdout[-3000:])
            sys.exit(2)
        results = []
        for i, (f, old, new, flt, what) in enumerate(MUTANTS, 1):
            if only and i not in only:
                continue
            path = os.path.join(work, f)
            orig = open(path, encoding="utf-8", newline="").read()
            if "\r\n" in orig and "\n" in old and "\r\n" not in old: old, new = old.replace("\n", "\r\n"), new.replace("\n", "\r\n")
            open(path, "w", encoding="utf-8", newline="").write(orig.replace(old, new))
            t0 = time.time()
            r = test(work, flt)
            open(path, "w", encoding="utf-8", newline="").write(orig)
            build_failed = "error CS" in r.stdout or "error MC" in r.stdout
            caught = r.returncode != 0 and not build_failed
            status = "пойман" if caught else ("не собрался" if build_failed else "ВЫЖИЛ")
            results.append((i, what, flt, status))
            print(f"{i:2}. {what}: {status} ({time.time() - t0:.0f} с)", flush=True)
        survivors = [r for r in results if r[3] != "пойман"]
        lines = ["# Мутанты", "", "Считает `tools/mutate.py` на копии проекта; без мутантов законы зелёные.", "",
                 "| № | Что сломано | Законы | Итог |", "|---|---|---|---|"]
        lines += [f"| {i} | {w} | {f} | {s} |" for i, w, f, s in results]
        lines += ["", f"Поймано {len(results) - len(survivors)} из {len(results)}."]
        if not only:
            os.makedirs(os.path.join(ROOT, "coverage"), exist_ok=True)
            with open(os.path.join(ROOT, "coverage", "mutants.md"), "w", encoding="utf-8", newline="\n") as fh:
                fh.write("\n".join(lines) + "\n")
        print(lines[-1])
        sys.exit(1 if survivors else 0)
    finally:
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    main()
