using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace DesktopShared;

internal static class WindowHost
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    public static void Open(Window window, string title, int initialWidth, int initialHeight,
                            int minWidth, int minHeight)
    {
        var app = window.AppWindow;
        window.Title = title;
        app.SetIcon(Path.Combine(AppContext.BaseDirectory, "App.ico"));
        var area = DisplayArea.GetFromWindowId(app.Id, DisplayAreaFallback.Primary).WorkArea;
        var scale = Math.Max(1, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window)) / 96d);
        int width = Math.Min(area.Width, (int)(initialWidth * scale));
        int height = Math.Min(area.Height, (int)(initialHeight * scale));
        if (app.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min(width, (int)(minWidth * scale));
            presenter.PreferredMinimumHeight = Math.Min(height, (int)(minHeight * scale));
        }
        app.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
                                        area.Y + (area.Height - height) / 2, width, height));
        window.Activate();
    }
}
