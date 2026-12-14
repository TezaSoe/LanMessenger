using System.Reflection;
using System.Runtime.InteropServices;
using LanMessenger.Core;

namespace LanMessenger.App.Services;

/// <summary>
/// Version and build facts read back from the assembly the build stamped from <c>VERSION</c>, so
/// the status line, Help &gt; About and the "already running" dialog cannot disagree.
/// </summary>
public static class AppInfo
{
    public const string RepositoryUrl = "https://github.com/TezaSoe/LanMessenger";
    public const string License = "MIT";

    public static string Version { get; } = ReadVersion();
    public static string Commit { get; } = ReadMetadata("Commit") ?? "unknown";
    public static string BuildDate { get; } = ReadMetadata("BuildDate") ?? ReadAssemblyDate();
    public static string DotNetVersion { get; } = RuntimeInformation.FrameworkDescription;
    public static string AvaloniaVersion { get; } = ReadAvaloniaVersion();
    public static string DataFolder { get; } = MessengerOptions.DefaultDataDirectory();

    private static Assembly Self => typeof(AppInfo).Assembly;

    private static string ReadVersion()
    {
        var informational = Self.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Split('+')[0].Trim();
        var version = Self.GetName().Version;
        return version is null ? "unknown" : version.ToString(3);
    }

    private static string? ReadMetadata(string key) =>
        Self.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?.Value;

    private static string ReadAvaloniaVersion()
    {
        var version = typeof(Avalonia.Application).Assembly.GetName().Version;
        return version is null ? "unknown" : version.ToString(3);
    }

    private static string ReadAssemblyDate()
    {
        try
        {
            return File.GetLastWriteTimeUtc(Self.Location).ToString("yyyy-MM-dd");
        }
        catch (Exception)
        {
            return "unknown";
        }
    }
}
