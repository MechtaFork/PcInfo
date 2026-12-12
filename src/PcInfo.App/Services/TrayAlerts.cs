using PcInfo.Core;
using PcInfo.Core.Sensors;

namespace PcInfo.App.Services;

/// <summary>Значок в трее: показать всплывающее оповещение, сообщить о щелчке по нему.</summary>
public interface ITrayIcon : IDisposable
{
    void Show(string title, string text);
    event Action? Clicked;
}

/// <summary>
/// П-611, ответ Алексея на В-23 (12.12, «Вариант 2»): значок в трее ТОЛЬКО для оповещений о перегреве. Выключатель в
/// «Датчиках», по умолчанию выключен: выключено - значка нет вовсе; включено - значок есть, и на каждый эпизод перегрева
/// (OverheatMonitor - один раз на эпизод) всплывает оповещение; щелчок по нему или значку открывает «Датчики».
/// Значок создаёт фабрика (законы подставляют свою, без настоящего трея).
/// </summary>
public sealed class TrayAlerts : IDisposable
{
    private readonly Func<ITrayIcon> _make;
    private ITrayIcon? _icon;

    public TrayAlerts(Func<ITrayIcon> make) { _make = make; }

    public event Action? Open;
    public bool HasIcon => _icon is not null;
    public int Shown { get; private set; }

    public bool Enabled
    {
        get => _icon is not null;
        set
        {
            if (value && _icon is null) { _icon = _make(); _icon.Clicked += OnClicked; }
            else if (!value && _icon is not null) { _icon.Clicked -= OnClicked; _icon.Dispose(); _icon = null; }
        }
    }

    public void OnAlert(OverheatAlert a, Lang lang)
    {
        if (_icon is null) return;
        var text = Strings.F("Sensors.Overheat", lang, $"{a.Sensor.Device} / {a.Sensor.Name}",
            Units.Celsius(a.Sensor.Value, lang), Units.Celsius(a.Limit, lang));
        _icon.Show(Strings.T("Tray.Title", lang), text);
        Shown++;
    }

    private void OnClicked() => Open?.Invoke();

    public void Dispose() => Enabled = false;
}

/// <summary>Настоящий значок: NotifyIcon WinForms со значком программы.</summary>
public sealed class WinTrayIcon : ITrayIcon
{
    private readonly System.Windows.Forms.NotifyIcon _n;

    public WinTrayIcon()
    {
        var exe = Environment.ProcessPath;
        _n = new System.Windows.Forms.NotifyIcon
        {
            Icon = exe is not null ? System.Drawing.Icon.ExtractAssociatedIcon(exe) : System.Drawing.SystemIcons.Application,
            Text = "PcInfo",
            Visible = true,
        };
        _n.BalloonTipClicked += (_, _) => Clicked?.Invoke();
        _n.MouseClick += (_, _) => Clicked?.Invoke();
    }

    public event Action? Clicked;

    public void Show(string title, string text)
    {
        _n.BalloonTipTitle = title;
        _n.BalloonTipText = text.Length > 250 ? text[..250] : text;
        _n.BalloonTipIcon = System.Windows.Forms.ToolTipIcon.Warning;
        _n.ShowBalloonTip(8000);
    }

    public void Dispose() { _n.Visible = false; _n.Dispose(); }
}
