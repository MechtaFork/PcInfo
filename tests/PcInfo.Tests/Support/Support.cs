using System.Windows;
using System.Windows.Threading;
using PcInfo.Core.Sources;

namespace PcInfo.Tests.Support;

/// <summary>
/// Один STA-поток со своим диспетчером на все тесты WPF (урок Paint: Application в
/// процессе один, свои потоки у тестов дрались за него). Окна не показываются никогда:
/// раскладывается и рисуется содержимое окна в картинку.
/// </summary>
internal static class WpfRunner
{
    private static readonly object Gate = new();
    private static Dispatcher? _dispatcher;

    private static Dispatcher Dispatcher
    {
        get
        {
            lock (Gate)
            {
                if (_dispatcher is not null) return _dispatcher;
                var ready = new ManualResetEventSlim();
                var thread = new Thread(() =>
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    foreach (var uri in new[]
                    {
                        "pack://application:,,,/PcInfo;component/Resources/Themes/EmeraldGlass.xaml",
                        "pack://application:,,,/PcInfo;component/Resources/ThemeExtras/EmeraldGlass.xaml",
                        "pack://application:,,,/PcInfo;component/Resources/Templates.xaml",
                    })
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(uri, UriKind.Absolute) });
                    _dispatcher = Dispatcher.CurrentDispatcher;
                    ready.Set();
                    Dispatcher.Run();
                })
                { IsBackground = true, Name = "PcInfo.Tests WPF" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.Wait(TimeSpan.FromSeconds(30));
                return _dispatcher!;
            }
        }
    }

    public static void Run(Action action) => Dispatcher.Invoke(action);

    public static T Invoke<T>(Func<T> func) => Dispatcher.Invoke(func);

    /// <summary>
    /// Ждать условия С ПОТОКА ТЕСТА (не изнутри Run): поток окна свободен и доделывает продолжения async-методов,
    /// запущенных на нём. Изнутри Run ждать нельзя - продолжения встают в очередь занятого диспетчера (под нагрузкой
    /// мутантов полный прогон «висел» на шаге 5).
    /// </summary>
    public static bool WaitFor(Func<bool> condition, int timeoutMs = 30000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (Invoke(condition)) return true;
            Thread.Sleep(10);
        }
        return Invoke(condition);
    }

    /// <summary>Дать диспетчеру доделать отложенное (привязки, раскладку).</summary>
    public static void Pump() => Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}

internal static class Fixtures
{
    public static string Dir => Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static string Text(string name) => File.ReadAllText(Path.Combine(Dir, name));

    public static HardwareSources Sources(string name) => FixtureSources.Load(Text(name));

    public static IEnumerable<string> All() => Directory.EnumerateFiles(Dir, "*.json").Select(Path.GetFileName)!;

    /// <summary>Папка репозитория (по файлу решения), для законов о файлах проекта.</summary>
    public static string RepoRoot
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "PcInfo.sln"))) d = d.Parent;
            return d?.FullName ?? throw new InvalidOperationException("нет PcInfo.sln выше " + AppContext.BaseDirectory);
        }
    }
}

/// <summary>Случайные «сырые» значения, какими бывают ответы WMI и мусор.</summary>
internal static class Gen
{
    public static object? Junk(Random r) => r.Next(16) switch
    {
        0 => null,
        1 => r.Next(),
        2 => (uint)r.Next(),
        3 => (ulong)r.NextInt64(),
        4 => -r.NextInt64(),
        5 => r.NextDouble() * 1e12 - 5e11,
        6 => double.NaN,
        7 => double.PositiveInfinity,
        8 => "",
        9 => "   ",
        10 => Str(r),
        11 => r.Next().ToString(System.Globalization.CultureInfo.InvariantCulture),
        12 => new ushort[] { (ushort)r.Next(65536), 0, (ushort)r.Next(65536) },
        13 => new byte[] { (byte)r.Next(256), 0 },
        14 => r.Next(2) == 0,
        _ => "To be filled by O.E.M.",
    };

    public static string Str(Random r)
    {
        var len = r.Next(0, 40);
        var chars = new char[len];
        for (var i = 0; i < len; i++) chars[i] = (char)r.Next(0, 0x500);
        return new string(chars);
    }

    public static WmiRow Row(Random r, IEnumerable<string> props) =>
        new(props.Where(_ => r.Next(5) > 0).Select(p => new KeyValuePair<string, object?>(p, Junk(r))));
}
