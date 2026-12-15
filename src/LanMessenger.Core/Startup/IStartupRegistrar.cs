namespace LanMessenger.Core.Startup;

/// <summary>
/// What the operating system currently has for "start at login". <see cref="Enabled"/> is true whenever
/// an entry exists, even if it names an old installation; <see cref="TargetPath"/> is the path read from
/// it, or null when the entry cannot be parsed.
/// </summary>
public readonly record struct StartupEntry(bool Enabled, string? TargetPath);

/// <summary>The outcome of enabling or disabling the start-at-login entry.</summary>
public sealed record StartupUpdate(bool Ok, bool Enabled, string? Error = null)
{
    public static StartupUpdate Success(bool enabled) => new(true, enabled);

    public static StartupUpdate Failed(string error, bool enabled) => new(false, enabled, error);
}

/// <summary>
/// One start-at-login mechanism per operating system. The OS entry is the source of truth: this reads
/// what is really there, and never caches a guess.
/// </summary>
public interface IStartupRegistrar
{
    /// <summary>The path this installation should be started from.</summary>
    string ExecutablePath { get; }

    /// <summary>How to compare a path read back from the OS with <see cref="ExecutablePath"/>.</summary>
    StringComparison PathComparison { get; }

    StartupEntry Read();

    StartupUpdate SetEnabled(bool enabled);
}

public static class StartupEntrySync
{
    /// <summary>
    /// Updates an existing entry that points at an older installation. A missing entry is never
    /// created, so a user who turned the entry off in the OS stays off.
    /// </summary>
    public static StartupUpdate RefreshStaleEntry(IStartupRegistrar registrar)
    {
        var entry = registrar.Read();
        if (!entry.Enabled)
            return StartupUpdate.Success(false);
        if (entry.TargetPath is null ||
            string.Equals(entry.TargetPath, registrar.ExecutablePath, registrar.PathComparison))
            return StartupUpdate.Success(true);
        return registrar.SetEnabled(true);
    }
}
