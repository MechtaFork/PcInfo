using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PcInfo.App.Services;

/// <summary>
/// Отрисовка элемента в картинку без окна и без снимка экрана: отчёт PNG, кадры README и
/// законы вида пользуются одним этим кодом (снимок экрана мог бы захватить чужое окно).
/// </summary>
public static class Snapshot
{
    public static RenderTargetBitmap Render(FrameworkElement element, double width, double? height = null, double scale = 1)
    {
        // Два прохода с прокачкой очереди между ними: привязки свежего элемента без окна
        // доделываются отложенно, и первый проход видит пустой список (отчёт выходил 290 px).
        Layout(element, width, height);
        Pump(element.Dispatcher);
        var h = Layout(element, width, height);
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(element);
        bmp.Freeze();
        return bmp;
    }

    private static double Layout(FrameworkElement element, double width, double? height)
    {
        element.Measure(new Size(width, height ?? double.PositiveInfinity));
        var h = height ?? Math.Ceiling(element.DesiredSize.Height);
        element.Arrange(new Rect(0, 0, width, h));
        element.UpdateLayout();
        return h;
    }

    private static void Pump(System.Windows.Threading.Dispatcher d)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        d.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    public static void SavePng(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) enc.Save(fs);
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Буфер обмена бывает занят другой программой - не повод падать.</summary>
public static class ClipboardText
{
    public static bool Set(string text)
    {
        for (var i = 0; i < 5; i++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Thread.Sleep(40);
            }
        }
        return false;
    }
}
