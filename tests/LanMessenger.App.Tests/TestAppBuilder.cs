using Avalonia;
using Avalonia.Headless;
using LanMessenger.App;

[assembly: AvaloniaTestApplication(typeof(LanMessenger.App.Tests.TestAppBuilder))]

namespace LanMessenger.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
