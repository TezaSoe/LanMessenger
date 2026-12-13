using Avalonia;
using Avalonia.Headless;
using Messenger.App;

[assembly: AvaloniaTestApplication(typeof(Messenger.App.Tests.TestAppBuilder))]

namespace Messenger.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}
