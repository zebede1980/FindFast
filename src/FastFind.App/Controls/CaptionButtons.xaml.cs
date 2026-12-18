using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace FastFind.App.Controls;

public partial class CaptionButtons : UserControl
{
    public CaptionButtons() => InitializeComponent();

    private void Minimise(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(Window.GetWindow(this));
    private void Close(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(Window.GetWindow(this));

    private void ToggleSize(object sender, RoutedEventArgs e)
    {
        var window = Window.GetWindow(this);
        if (window.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(window);
        else SystemCommands.MaximizeWindow(window);
    }

    // Let Windows handle the maximise target, including the Windows 11 Snap Layouts flyout.
    // Register before WindowChrome so its generic caption hit test doesn't swallow this one.
    internal void Attach(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(window) is HwndSource source) source.AddHook(HitTestCaption);
        };
    }

    private IntPtr HitTestCaption(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_NCHITTEST = 0x84, HTMAXBUTTON = 9;
        if (message != WM_NCHITTEST || !MaxButton.IsVisible || !MaxButton.IsLoaded) return IntPtr.Zero;
        var screen = new Point((short)lParam.ToInt64(), (short)(lParam.ToInt64() >> 16));
        var point = MaxButton.PointFromScreen(screen);
        if (!new Rect(MaxButton.RenderSize).Contains(point)) return IntPtr.Zero;
        handled = true;
        return new IntPtr(HTMAXBUTTON);
    }
}
