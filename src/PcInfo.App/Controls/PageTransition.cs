using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PcInfo.App.Controls;

/// <summary>
/// Смена страницы (задание 79): страница проявляется за 180 мс и чуть поднимается на 6 px - глаз видит, что открылось
/// новое; при выключенной анимации Windows («меньше движения») - сразу, без перехода.
/// </summary>
public static class PageTransition
{
    public static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(180);

    public static readonly Func<bool> SystemReducedMotion = () => !SystemParameters.ClientAreaAnimation;

    /// <summary>Выключена ли анимация (законы подставляют своё).</summary>
    public static Func<bool> ReducedMotion { get; set; } = SystemReducedMotion;

    /// <summary>Последний переход (законы): длительность или null - без перехода; страница.</summary>
    public static TimeSpan? LastDuration { get; private set; }
    private static WeakReference<FrameworkElement>? _last;
    public static FrameworkElement? LastTarget => _last is not null && _last.TryGetTarget(out var t) ? t : null; // слабая: статика не держит окно

    /// <summary>
    /// Показать страницу. <paramref name="live"/> - окно на экране: только тогда идёт анимация (непоказанное окно законов и
    /// кадров не тикает часами анимации - страница осталась бы прозрачной на снимке).
    /// </summary>
    public static void Play(FrameworkElement page, bool live)
    {
        _last = new WeakReference<FrameworkElement>(page);
        page.BeginAnimation(UIElement.OpacityProperty, null);
        if (page.RenderTransform is TranslateTransform old) old.BeginAnimation(TranslateTransform.YProperty, null);
        if (ReducedMotion())
        {
            LastDuration = null;
            page.Opacity = 1;
            page.RenderTransform = Transform.Identity;
            return;
        }
        LastDuration = Duration;
        if (!live) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        page.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        var shift = new TranslateTransform(0, 6);
        page.RenderTransform = shift;
        var slide = new DoubleAnimation(6, 0, Duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd };
        slide.Completed += (_, _) => page.RenderTransform = Transform.Identity;
        shift.BeginAnimation(TranslateTransform.YProperty, slide);
    }
}
