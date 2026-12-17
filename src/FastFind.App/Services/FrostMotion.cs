using System.Windows;
using System.Windows.Media.Animation;

namespace FastFind.App.Services;

internal static class FrostMotion
{
    // Animate only the composited opacity. Never animate list layout or delay input.
    public static void Reveal(UIElement element)
    {
        if (!element.IsVisible || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(.72, 1, TimeSpan.FromMilliseconds(145))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    public static void OnExpansion(UIElement element)
    {
        element.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) Reveal(element);
        };
    }
}
