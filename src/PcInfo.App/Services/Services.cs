using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using PcInfo.Core;
using PcInfo.Core.Settings;

namespace PcInfo.App.Services;

/// <summary>
/// Подписи окна для привязок: {Binding [Nav.Hardware], Source={x:Static s:Loc.Instance}}.
/// Смена языка сообщает «Item[]» - все привязки к индексатору перечитываются сразу.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Instance { get; } = new();

    private Lang _lang = Lang.Ru;

    public Lang Lang
    {
        get => _lang;
        set
        {
            if (_lang == value) return;
            _lang = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Lang)));
            Changed?.Invoke();
        }
    }

    public string this[string key] => Strings.T(key, _lang);

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Для тех, кто строит тексты кодом (разделы, таблицы): перестроить.</summary>
    public event Action? Changed;
}

/// <summary>
/// Подмена словаря темы (как ThemeService Paint Pro и Calc Pro): словарь темы [0] (копия выгрузки Paint) и словарь добавок
/// PcInfo [1] (карточки, кнопки, подача) подменяются по пути; разметка берёт ключи через DynamicResource. Эффекты темы
/// (снег, иней, развёртка) рисует слой FxLayer окна; выключатель один, хранится в настройках (fx=).
/// </summary>
public static class ThemeService
{
    public static string Current { get; private set; } = ThemeCatalog.DefaultId;

    /// <summary>Эффекты темы включены.</summary>
    public static bool FxEnabled { get; private set; } = true;

    /// <summary>Смена темы или эффектов: окно перестраивает слой эффектов.</summary>
    public static event Action? Changed;

    /// <summary>Эффекты текущей темы, если включены (иначе пусто).</summary>
    public static IReadOnlyList<string> ActiveFx => FxEnabled ? ThemeCatalog.Get(Current).Fx : Array.Empty<string>();

    /// <summary>Словарь темы (копия Paint) и словарь добавок программы подменяются по пути.</summary>
    private static void Replace(System.Collections.ObjectModel.Collection<ResourceDictionary> merged, string folder, string theme, int insertAt)
    {
        var fresh = new ResourceDictionary { Source = new Uri($"pack://application:,,,/PcInfo;component/Resources{folder}{theme}.xaml") };
        for (var i = 0; i < merged.Count; i++)
            if (merged[i].Source?.OriginalString.Contains(folder, StringComparison.Ordinal) == true)
            {
                merged[i] = fresh;
                return;
            }
        merged.Insert(Math.Min(insertAt, merged.Count), fresh);
    }

    public static string Apply(string? id)
    {
        var theme = ThemeCatalog.Normalize(id);
        var app = Application.Current;
        if (app is not null)
        {
            Replace(app.Resources.MergedDictionaries, "/Themes/", theme, 0);
            Replace(app.Resources.MergedDictionaries, "/ThemeExtras/", theme, 1);
        }
        Current = theme;
        Changed?.Invoke();
        return theme;
    }

    public static bool SetFx(bool on)
    {
        FxEnabled = on;
        Changed?.Invoke();
        return on;
    }
}

/// <summary>
/// Файлы настроек в %APPDATA%\PcInfo. Folder = null - ничего не читать и не писать
/// (так работают тесты, кадры и проверка запуска: не трогают настройки человека).
/// </summary>
public static class SettingsStore
{
    public static string? Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PcInfo");

    private static string? FilePath(string name) => Folder is null ? null : Path.Combine(Folder, name);

    public static AppSettings Load()
    {
        var path = FilePath("settings.txt");
        if (path is null) return AppSettings.Default;
        try { return File.Exists(path) ? AppSettings.Parse(File.ReadAllText(path)) : AppSettings.Default; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return AppSettings.Default; }
    }

    public static void Save(AppSettings s) => Write("settings.txt", s.Format());

    /// <summary>
    /// Настройки при запуске: прочитать и, если в файле было не то, что получилось после разбора (старое имя темы
    /// «Glass» -> «EmeraldGlass», мусор), сразу пересохранить - перенос делается один раз (закон 3 задания 77).
    /// </summary>
    public static AppSettings LoadAndMigrate()
    {
        var path = FilePath("settings.txt");
        if (path is null) return AppSettings.Default;
        string? raw;
        try { raw = File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return AppSettings.Default; }
        var s = AppSettings.Parse(raw);
        if (raw is not null && raw.ReplaceLineEndings("\n") != s.Format()) Save(s);
        return s;
    }

    public static WindowPlacement.Placement? LoadWindow()
    {
        var path = FilePath("window.txt");
        if (path is null) return null;
        try { return File.Exists(path) ? WindowPlacement.Parse(File.ReadAllText(path)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void SaveWindow(WindowPlacement.Placement p) => Write("window.txt", WindowPlacement.Format(p));

    /// <summary>Место мини-окна датчиков (П-611): тот же формат, что у главного окна, свой файл.</summary>
    public static WindowPlacement.Placement? LoadMini()
    {
        var path = FilePath("mini.txt");
        if (path is null) return null;
        try { return File.Exists(path) ? WindowPlacement.Parse(File.ReadAllText(path)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void SaveMini(WindowPlacement.Placement p) => Write("mini.txt", WindowPlacement.Format(p));

    /// <summary>Запись через временный файл: убитый посреди записи процесс оставит старый файл.</summary>
    private static void Write(string name, string text)
    {
        var path = FilePath(name);
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Рабочие области мониторов в DIP, основной первым (как в Calc Pro).</summary>
    public static IReadOnlyList<WindowPlacement.Area> Screens()
    {
        var list = new List<(WindowPlacement.Area area, bool primary)>();
        var scale = GetDpiForSystem() / 96.0;
        if (scale <= 0) scale = 1;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Rect _, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var w = info.Work;
                list.Add((new WindowPlacement.Area(w.Left / scale, w.Top / scale, (w.Right - w.Left) / scale, (w.Bottom - w.Top) / scale),
                    (info.Flags & 1) != 0));
            }
            return true;
        }, IntPtr.Zero);
        return list.OrderByDescending(m => m.primary).Select(m => m.area).ToList();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Rect Monitor; public Rect Work; public uint Flags; }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
