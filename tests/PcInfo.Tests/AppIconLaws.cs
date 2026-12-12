using System.IO;
using System.Windows.Media.Imaging;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>
/// П-700: значок программы - из набора MechtaFork 2026 (тёмно-бирюзовый скруглённый квадрат, светлая микросхема с оранжевым
/// ядром) вместо прежнего сине-фиолетового; в .ico все кадры 16-256 (16 px - свой кадр, а не сжатый 256).
/// </summary>
public class AppIconLaws
{
    [Fact]
    public void Значок_MechtaFork_все_кадры_и_цвета_набора()
    {
        var path = Path.Combine(Fixtures.RepoRoot, "src", "PcInfo.App", "Assets", "AppIcon.ico");
        using var fs = File.OpenRead(path);
        var dec = new IconBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var sizes = dec.Frames.Select(f => f.PixelWidth).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { 16, 24, 32, 48, 64, 128, 256 }, sizes);
        var big = new FormatConvertedBitmap(dec.Frames.First(f => f.PixelWidth == 256), System.Windows.Media.PixelFormats.Bgra32, null, 0);
        (byte R, byte G, byte B, byte A) Px(int x, int y)
        {
            var p = new byte[4];
            big.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), p, 4, 0);
            return (p[2], p[1], p[0], p[3]);
        }
        var core = Px(128, 128);
        Assert.True(core.R > 200 && core.G is > 110 and < 210 && core.B < 120, $"ядро не оранжевое: {core}");
        var bg = Px(40, 128);
        Assert.True(Math.Max(bg.R, Math.Max(bg.G, bg.B)) < 110 && bg.G >= bg.R && bg.B < bg.G + 20, $"фон не тёмно-бирюзовый: {bg}");
        Assert.Equal(0, Px(0, 0).A); // угол прозрачный (скругление)
    }
}
