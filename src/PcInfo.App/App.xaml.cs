using System.IO;
using System.Windows;
using System.Windows.Threading;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;

namespace PcInfo.App;

/// <summary>
/// Запуск. Ключи командной строки:
///   --smoke   проверка запуска: окно за краем экрана (x=-20000), без фокуса и панели задач,
///             настройки не читаются и не пишутся; собрать сведения, отрисовать все
///             страницы и выйти с кодом 0 (ошибка - 1). Им пользуется закон LaunchLaws.
///   --task verb arg   одно действие диспетчера задач от администратора (через UAC) и выход.
/// </summary>
public partial class App : Application
{
    public static bool Smoke { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Действие диспетчера задач от администратора (окно «Повторить от администратора» запускает PcInfo через UAC):
        // выполнить одно действие и выйти, окна нет.
        if (e.Args.Length >= 3 && e.Args[0] == "--task")
        {
            Shutdown(PcInfo.Platform.TaskActions.RunElevated(e.Args[1], e.Args[2]));
            return;
        }
        Smoke = e.Args.Contains("--smoke");
        DispatcherUnhandledException += OnUnhandled;
        if (Smoke) SettingsStore.Folder = null;

        var settings = SettingsStore.LoadAndMigrate();
        ThemeService.SetFx(settings.Fx);
        ThemeService.Apply(settings.Theme);
        var exe = Environment.ProcessPath ?? "PcInfo.exe";
        var vm = new MainViewModel(RealServices.Create(exe), settings);
        var win = new MainWindow(vm, persistPlacement: !Smoke);
        MainWindow = win;
        if (Smoke)
        {
            win.Left = -20000;
            win.Top = -20000;
            win.ShowActivated = false;
            win.ShowInTaskbar = false;
            win.Focusable = false;
            win.WindowStartupLocation = WindowStartupLocation.Manual;
            win.RunSmokeAndExit();
        }
        win.Show();
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var dir = SettingsStore.Folder ?? Path.GetTempPath();
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), $"{DateTime.Now:s} {e.Exception}\n");
        }
        catch { /* журнал не записался - не повод падать второй раз */ }
        if (Smoke)
        {
            Console.Error.WriteLine(e.Exception);
            Shutdown(1);
            e.Handled = true;
            return;
        }
        MessageBox.Show(e.Exception.Message, "PC Info", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
