using System.Windows;
using System.Windows.Controls;
using PcInfo.App.Controls;
using PcInfo.App.ViewModels;
using PcInfo.App.Views;
using PcInfo.Core;
using PcInfo.Core.Sensors;
using PcInfo.Tests.Support;
using Xunit;

namespace PcInfo.Tests;

/// <summary>Замечания Алексея 25.10: точка графика (время и значение), кнопка «Наверх».</summary>
[Collection("wpf")]
public class AlexeyRemarksLaws
{
    [Fact]
    public void Ближайшая_точка_на_случайных_рядах()
    {
        var r = new Random(351);
        for (var run = 0; run < 500; run++)
        {
            var n = r.Next(0, 60);
            var t = 0.0;
            var pts = new List<SensorPoint>();
            for (var i = 0; i < n; i++) pts.Add(new SensorPoint(t += 0.2 + r.NextDouble() * 3, r.NextDouble() * 100));
            var q = r.NextDouble() * (t + 20) - 10;
            var got = ChartPick.Nearest(pts, q);
            if (n == 0) { Assert.Equal(-1, got); continue; }
            var best = pts.Select((p, i) => (d: Math.Abs(p.T - q), i)).Min().d;
            Assert.Equal(best, Math.Abs(pts[got].T - q), 9);
        }
        Assert.Equal(-1, ChartPick.Nearest(new[] { new SensorPoint(1, 1) }, double.NaN));
        Assert.Equal(-1, ChartPick.Nearest(null, 1));
    }

    [Fact]
    public void Время_точки_по_часам_графика()
    {
        var wall = new DateTime(2026, 10, 30, 14, 5, 0);
        Assert.Equal(new DateTime(2026, 10, 30, 14, 3, 27), ChartPick.WallTime(1000 - 93, 1000, wall));
        Assert.Equal("14:03:27 · 52 °C", ChartPick.Label(new SensorPoint(907, 52), 1000, wall, "52 °C"));
        Assert.Equal(wall, ChartPick.WallTime(double.NaN, 1000, wall));
        Assert.Equal("-5 мин", LiveChart.WindowLabel(300, Lang.Ru));
        Assert.Equal("-60 s", LiveChart.WindowLabel(60, Lang.En));
    }

    // Алексей 25.10: «на графике можно было нажать на точку - там точное время, когда эта точка была, и температура».
    [Fact]
    public void Щелчок_по_графику_даёт_время_и_значение_точки()
    {
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness(wallClock: () => new DateTime(2026, 10, 30, 14, 5, 0));
            try
            {
                var cpuTemp = ui.Vm.Sensors.Groups.SelectMany(g => g.Rows).First(r => r.Reading.Kind == SensorKind.Temperature);
                ui.Vm.Sensors.Select(cpuTemp);
                ui.Vm.Sensors.Apply(150, new[] { cpuTemp.Reading with { Value = 61.4 } });
                ui.Render(AppPage.Sensors, 1280, 800);
                var chart = (LiveChart)((FrameworkElement)ui.Window.FindName("SensorsPage")).FindName("BigChart");
                chart.PickAt(chart.ActualWidth); // правый край - последняя точка
                ui.Render(AppPage.Sensors, 1280, 800);
                Assert.Equal(150, ui.Vm.Sensors.PickT);
                Assert.Equal("14:05:00 · " + SensorsViewModel.Format(61.4, SensorKind.Temperature), chart.PickedLabel);
                chart.PickAt(chart.ActualWidth * (1 - 100.0 / 300)); // 100 с назад
                ui.Render(AppPage.Sensors, 1280, 800);
                Assert.StartsWith("14:03:2", chart.PickedLabel); // 14:03:20 ± шаг точек
                // Другой датчик - выбор точки сброшен.
                ui.Vm.Sensors.Select(ui.Vm.Sensors.Groups.SelectMany(g => g.Rows).First(r => r != cpuTemp));
                Assert.True(double.IsNaN(ui.Vm.Sensors.PickT));
                ui.Render(AppPage.Sensors, 1280, 800);
                Assert.Null(chart.PickedLabel);
            }
            finally { ui.Close(); }
        });
    }

    // Алексей 25.10: «внизу меню, когда выбираю, кого посмотреть - кнопка наверх».
    [Fact]
    public void Кнопка_наверх_видна_после_прокрутки_и_возвращает_к_началу()
    {
        Assert.False(SensorsView.ShowTop(0, 500));
        Assert.False(SensorsView.ShowTop(150, 500));
        Assert.True(SensorsView.ShowTop(400, 500));
        Assert.False(SensorsView.ShowTop(400, 0));
        WpfRunner.Run(() =>
        {
            var ui = new UiHarness();
            try
            {
                ui.Render(AppPage.Sensors, 640, 600);
                var page = (SensorsView)ui.Window.FindName("SensorsPage");
                var scroll = (ScrollViewer)page.FindName("Scroll");
                var top = (Button)page.FindName("TopButton");
                Assert.Equal(Visibility.Collapsed, top.Visibility);
                Assert.True(scroll.ScrollableHeight > 400, $"список короткий: {scroll.ScrollableHeight}");
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight);
                scroll.UpdateLayout();
                WpfRunner.Pump();
                Assert.Equal(Visibility.Visible, top.Visibility);
                page.OnTop(null, null);
                scroll.UpdateLayout();
                WpfRunner.Pump();
                Assert.Equal(0, scroll.VerticalOffset);
                Assert.Equal(Visibility.Collapsed, top.Visibility);
            }
            finally { ui.Close(); }
        });
    }
}
