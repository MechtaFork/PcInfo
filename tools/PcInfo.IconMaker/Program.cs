// Значок программы кодом: скруглённый квадрат с градиентом темы «Стеклянная» и микросхема.
//   dotnet run --project tools/PcInfo.IconMaker -- src/PcInfo.App/Assets/AppIcon.ico
// Пишет .ico с PNG-кадрами 16..256 и рядом AppIcon.png (256) для README.
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

var output = args.Length > 0 ? args[0] : "AppIcon.ico";
var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
var frames = new List<byte[]>();
var thread = new Thread(() =>
{
    foreach (var s in sizes) frames.Add(Png(Draw(s)));
});
thread.SetApartmentState(ApartmentState.STA);
thread.Start();
thread.Join();

using (var fs = File.Create(output))
using (var w = new BinaryWriter(fs))
{
    w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
    var offset = 6 + 16 * sizes.Length;
    for (var i = 0; i < sizes.Length; i++)
    {
        var s = sizes[i];
        w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
        w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32);
        w.Write(frames[i].Length); w.Write(offset);
        offset += frames[i].Length;
    }
    foreach (var f in frames) w.Write(f);
}
File.WriteAllBytes(Path.ChangeExtension(output, ".png"), frames[^1]);
Console.WriteLine($"{output}: {sizes.Length} кадров");

static BitmapSource Draw(int size)
{
    var v = new DrawingVisual();
    using (var dc = v.RenderOpen())
    {
        double s = size, r = s * 0.22;
        var grad = new LinearGradientBrush(Color.FromRgb(0x5B, 0x8D, 0xEF), Color.FromRgb(0x9D, 0x5B, 0xEF), new Point(0, 0), new Point(1, 1));
        dc.DrawRoundedRectangle(grad, null, new Rect(0, 0, s, s), r, r);
        // Микросхема: квадрат с выводами по сторонам.
        var white = Brushes.White;
        double c = s * 0.30, cs = s * 0.40;
        var pen = new Pen(white, Math.Max(1, s * 0.055)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var pins = size >= 32 ? 3 : 2;
        for (var i = 0; i < pins; i++)
        {
            var t = c + cs * (i + 1) / (pins + 1);
            dc.DrawLine(pen, new Point(t, c - s * 0.1), new Point(t, c));
            dc.DrawLine(pen, new Point(t, c + cs), new Point(t, c + cs + s * 0.1));
            dc.DrawLine(pen, new Point(c - s * 0.1, t), new Point(c, t));
            dc.DrawLine(pen, new Point(c + cs, t), new Point(c + cs + s * 0.1, t));
        }
        dc.DrawRoundedRectangle(white, null, new Rect(c, c, cs, cs), s * 0.05, s * 0.05);
        dc.DrawRoundedRectangle(grad, null, new Rect(c + cs * 0.28, c + cs * 0.28, cs * 0.44, cs * 0.44), s * 0.03, s * 0.03);
    }
    var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
    bmp.Render(v);
    return bmp;
}

static byte[] Png(BitmapSource b)
{
    var enc = new PngBitmapEncoder();
    enc.Frames.Add(BitmapFrame.Create(b));
    using var ms = new MemoryStream();
    enc.Save(ms);
    return ms.ToArray();
}
