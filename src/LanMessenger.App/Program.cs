using Avalonia;
using LanMessenger.App.Services;

namespace LanMessenger.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseMacEmojiSpacing()
            .LogToTrace();
}
