namespace LanMessenger.Core.Startup;

/// <summary>Picks the start-at-login mechanism for the operating system this process runs on.</summary>
public static class StartupRegistrars
{
    public static IStartupRegistrar CreateDefault(string? executablePath = null)
    {
        var path = executablePath ?? CurrentExecutablePath();
        if (OperatingSystem.IsWindows())
            return Windows(path);
        if (OperatingSystem.IsMacOS())
            return Mac(path);
        return new LinuxStartupRegistrar(path);
    }

    public static string CurrentExecutablePath() =>
        Environment.ProcessPath
        ?? throw new InvalidOperationException("Cannot find the path of the running executable.");

    /// <summary>Windows keeps the entry in HKCU\...\Run, which needs no administrator rights.</summary>
    public static WindowsStartupRegistrar Windows(string executablePath, IWindowsRunKey? key = null,
        IWindowsStartupApproval? approval = null)
    {
        if (key is null || approval is null)
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("The Windows Run key is only available on Windows.");
            key ??= new RegistryRunKey();
            approval ??= new RegistryStartupApproval();
        }

        return new WindowsStartupRegistrar(executablePath, key, approval);
    }

    public static MacStartupRegistrar Mac(string executablePath, string? homeDirectory = null) =>
        new(executablePath,
            homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static LinuxStartupRegistrar Linux(string executablePath, string? configHome = null) =>
        new(executablePath, configHome);
}
