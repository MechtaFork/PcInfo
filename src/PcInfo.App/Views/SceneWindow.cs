using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PcInfo.App.Services;
using PcInfo.Core;
using PcInfo.Core.Gpu;

namespace PcInfo.App.Views;

/// <summary>Дочернее окно Win32 внутри WPF: в него видеокарта выводит кадр сцены (WPF поверх такого окна не рисует).</summary>
public sealed class SceneSurface : HwndHost
{
    private const int WsChild = 0x40000000, WsVisible = 0x10000000, WsClipSiblings = 0x04000000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(int exStyle, string cls, string name, int style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    public nint ChildHwnd { get; private set; }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        ChildHwnd = CreateWindowEx(0, "static", "", WsChild | WsVisible | WsClipSiblings, 0, 0, 16, 16, hwndParent.Handle, 0, 0, 0);
        return new HandleRef(this, ChildHwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DestroyWindow(hwnd.Handle);
        ChildHwnd = 0;
    }
}

/// <summary>
/// Окно сцены видеокарты (этап 10, Алексей 30.10: «сцену ВИДНО (окно / весь экран, FPS и время кадра поверх)»).
/// Обычное окно 960×540 или весь экран без рамки; Esc или крестик закрывают показ - тест идёт дальше без окна.
/// Надпись поверх кадра пишет сама видеокарта (Direct2D): поток рисования берёт только строки, без WPF.
/// </summary>
public sealed class SceneWindow : Window, ISceneHost
{
    private readonly SceneSurface _surface = new();
    private volatile bool _open;
    private volatile string _title = "";
    private readonly Lang _lang;

    /// <param name="fullScreen">весь экран без рамки</param>
    /// <param name="offscreen">для проверок: за краем экрана, без фокуса и панели задач (окна у Алексея не всплывают)</param>
    public SceneWindow(bool fullScreen, bool offscreen = false)
    {
        _lang = Loc.Instance.Lang;
        Title = Strings.T("Scene.Window", _lang);
        Background = Brushes.Black;
        Content = _surface;
        ShowInTaskbar = !offscreen;
        if (offscreen)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -20000;
            Top = -20000;
            Width = 480;
            Height = 270;
            ShowActivated = false;
            WindowStyle = WindowStyle.ToolWindow;
        }
        else if (fullScreen)
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            Topmost = true;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = 976;
            Height = 579;
        }
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Closed += (_, _) => _open = false;
    }

    /// <summary>Открыть (окно показывается и создаёт дочернее окно для кадра).</summary>
    public SceneWindow Open()
    {
        Show();
        UpdateLayout();
        _open = _surface.ChildHwnd != 0;
        return this;
    }

    public nint Hwnd => _surface.ChildHwnd;
    public bool IsOpen => _open;

    public void SetTitle(string title) => _title = title;

    public string Overlay(double fps, double frameMs) =>
        _title + "\n" + Strings.F("Scene.Overlay", _lang, Units.Number(fps, 0, _lang), Units.Number(frameMs, frameMs < 10 ? 2 : 1, _lang));

    void ISceneHost.Close()
    {
        _open = false;
        if (Dispatcher.CheckAccess()) Close();
        else Dispatcher.Invoke(Close);
    }
}
