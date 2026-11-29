// Сводка «Обзора» PcInfo текстом - для Telegram-бота n8n (команда /pc, Алексей 04.11).
//
//   PcInfo.Brief.exe [ru|en]
//
// Только чтение: датчики LibreHardwareMonitor (драйвер не ставится), счётчики Windows. Два замера через секунду:
// у счётчиков дисков и сети первое значение - ноль. Вывод UTF-8 в stdout, код 0; сбой - текст ошибки в stderr, код 1.
using System.Text;
using PcInfo.Core;
using PcInfo.Core.Overview;
using PcInfo.Platform;

Console.OutputEncoding = new UTF8Encoding(false);
var lang = args.Length > 0 && args[0].Equals("en", StringComparison.OrdinalIgnoreCase) ? Lang.En : Lang.Ru;
try
{
    var admin = false;
    try { admin = RealSources.Hardware().Privilege.IsAdministrator; } catch { }
    using var sensors = new LhmSensorSource(admin);
    using var stats = new SystemStatsSource();
    sensors.Read();
    stats.Read();
    Thread.Sleep(1000);
    var items = OverviewBuilder.Build(stats.Read(), sensors.Read(), lang);
    Console.WriteLine(OverviewText.Format(items, lang, admin, DateTime.Now));
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e.GetType().Name + ": " + e.Message);
    return 1;
}
