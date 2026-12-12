using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PcInfo.App.Services;
using PcInfo.Core;

namespace PcInfo.App.ViewModels;

/// <summary>
/// Один тест за раз (этап 10, Алексей 30.10: «тесты можно запускать ПАРАЛЛЕЛЬНО - нельзя»). Тесты раздела регистрируются
/// своим флагом «идёт»; пока идёт один, остальные кнопки запуска бледные, а сверху подсказка «Идёт: ... - сначала Стоп».
/// Датчики идут всегда - это не тест. Полный и быстрый прогоны запускают тесты сами: на время своего шага они
/// разрешают ровно один тест (<see cref="Delegate"/>), остальные по-прежнему закрыты.
/// </summary>
public sealed partial class TestGate : ObservableObject, IDisposable
{
    private bool _langHooked;

    private readonly List<(string Name, string TitleKey, Func<bool> Running)> _tests = new();

    /// <summary>Какой тест сейчас запускает полный прогон (ему можно, пока идёт прогон).</summary>
    public string? Delegate { get; set; }

    /// <summary>Что идёт сейчас (верхний уровень: полный прогон, а не его шаг); null - ничего.</summary>
    [ObservableProperty] private string? _running;
    [ObservableProperty] private bool _isIdle = true;
    [ObservableProperty] private string _busyText = "";

    /// <summary>Смена «что идёт»: модели тестов пересчитывают свой CanStart.</summary>
    public event Action? Changed;

    public void Register(string name, string titleKey, INotifyPropertyChanged vm, Func<bool> running)
    {
        _tests.Add((name, titleKey, running));
        vm.PropertyChanged += (_, e) => { if (e.PropertyName is "IsRunning" or "IsStressing") Refresh(); };
        // Один раз на замок и снять в Dispose: подписка на каждый Register без отписки держала всё окно в памяти
        // (закон «20 окон подряд»: +4 МБ на окно).
        if (!_langHooked) { Loc.Instance.Changed += Refresh; _langHooked = true; }
        Refresh();
    }

    public void Dispose()
    {
        if (_langHooked) Loc.Instance.Changed -= Refresh;
        _langHooked = false;
    }

    public IReadOnlyList<string> RunningNames => _tests.Where(t => t.Running()).Select(t => t.Name).ToList();

    /// <summary>Можно ли запустить тест <paramref name="name"/>: ничего другого не идёт, или его запускает идущий прогон.</summary>
    public bool CanStart(string name)
    {
        var others = _tests.Where(t => t.Name != name && t.Running()).Select(t => t.Name).ToList();
        if (others.Count == 0) return true;
        return Delegate == name && others.All(o => o is "full" or "quick");
    }

    public void Refresh()
    {
        var names = RunningNames;
        var top = names.FirstOrDefault(n => n is "full" or "quick") ?? names.FirstOrDefault();
        Running = top;
        IsIdle = top is null;
        var lang = Loc.Instance.Lang;
        BusyText = top is null ? "" : Strings.F("Gate.Busy", lang, Strings.T(_tests.First(t => t.Name == top).TitleKey, lang));
        Changed?.Invoke();
    }
}
