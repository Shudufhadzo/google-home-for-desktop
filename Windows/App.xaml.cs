using Microsoft.UI.Xaml;

namespace HomeManager.WindowsApp;

public partial class App : Application
{
    private MainWindow? window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
        DesktopShared.WindowHost.Open(window, "Home Manager", 1200, 820, 540, 540);
    }
}
