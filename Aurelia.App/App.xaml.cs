using Aurelia.Audio;
using Microsoft.UI.Xaml;

namespace Aurelia.App;

public partial class App : Application
{
    private Window? _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string? launchAudioPath = Environment.GetCommandLineArgs()
            .Skip(1)
            .FirstOrDefault(arg => !string.IsNullOrWhiteSpace(arg) &&
                File.Exists(arg) &&
                LocalPlayer.IsSupportedExtension(Path.GetExtension(arg)));
        _window = new MainWindow(launchAudioPath);
        _window.Activate();
    }
}
