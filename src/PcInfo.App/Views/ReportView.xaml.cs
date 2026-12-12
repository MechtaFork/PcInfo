using System.IO;
using System.Windows;
using System.Windows.Controls;
using PcInfo.App.Services;
using PcInfo.App.ViewModels;
using PcInfo.Core;

namespace PcInfo.App.Views;

public partial class ReportView : UserControl
{
    public ReportView() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>Отчёт картинкой: свежий ReportCard шириной 920, в два раза чётче экрана.</summary>
    public static System.Windows.Media.Imaging.BitmapSource RenderPng(MainViewModel vm)
    {
        var card = new ReportCard { DataContext = vm };
        return Snapshot.Render(card, 920, null, 2);
    }

    private void OnSavePng(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "my-pc.png", Filter = "PNG|*.png", DefaultExt = ".png" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            Snapshot.SavePng(RenderPng(vm), dlg.FileName);
            vm.ShowToast(Strings.F("Report.Saved", Loc.Instance.Lang, Path.GetFileName(dlg.FileName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.ShowToast(Strings.F("Tests.Failed", Loc.Instance.Lang, ex.Message));
        }
    }

    /// <summary>Картинка отчёта в пиксели RGB для PDF (П-611).</summary>
    public static PcInfo.Core.Report.PdfWriter.Page ToPage(System.Windows.Media.Imaging.BitmapSource bmp)
    {
        var src = new System.Windows.Media.Imaging.FormatConvertedBitmap(bmp, System.Windows.Media.PixelFormats.Rgb24, null, 0);
        var stride = src.PixelWidth * 3;
        var px = new byte[stride * src.PixelHeight];
        src.CopyPixels(px, stride, 0);
        return new PcInfo.Core.Report.PdfWriter.Page(px, src.PixelWidth, src.PixelHeight);
    }

    private void OnSavePdf(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "my-pc.pdf", Filter = "PDF|*.pdf", DefaultExt = ".pdf" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllBytes(dlg.FileName, PcInfo.Core.Report.PdfWriter.FromImages(new[] { ToPage(RenderPng(vm)) }));
            vm.ShowToast(Strings.F("Report.Saved", Loc.Instance.Lang, Path.GetFileName(dlg.FileName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.ShowToast(Strings.F("Tests.Failed", Loc.Instance.Lang, ex.Message));
        }
    }

    private void OnSaveText(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = "my-pc.md", Filter = "Markdown|*.md|Text|*.txt", DefaultExt = ".md" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, vm.ReportText);
            vm.ShowToast(Strings.F("Report.Saved", Loc.Instance.Lang, Path.GetFileName(dlg.FileName)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.ShowToast(Strings.F("Tests.Failed", Loc.Instance.Lang, ex.Message));
        }
    }

    private void OnCopyText(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        vm.ShowToast(ClipboardText.Set(vm.ReportText) ? Strings.T("Top.Copied", Loc.Instance.Lang) : Strings.F("Tests.Failed", Loc.Instance.Lang, "clipboard"));
    }
}
