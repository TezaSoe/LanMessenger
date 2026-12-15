using System.Text;

namespace LanMessenger.Core.Startup;

/// <summary>
/// Starts the app through a freedesktop autostart entry in <c>$XDG_CONFIG_HOME/autostart</c>
/// (or <c>~/.config/autostart</c>).
/// </summary>
public sealed class LinuxStartupRegistrar : IStartupRegistrar
{
    private readonly string _executablePath;
    private readonly string _autostartDirectory;

    public LinuxStartupRegistrar(string executablePath, string? configHome = null)
    {
        _executablePath = executablePath;
        var home = string.IsNullOrWhiteSpace(configHome) ? DefaultConfigHome() : configHome;
        _autostartDirectory = Path.Combine(home, "autostart");
    }

    public string DesktopEntryPath => Path.Combine(_autostartDirectory, "lanmessenger.desktop");

    public string ExecutablePath => _executablePath;

    public StringComparison PathComparison => StringComparison.Ordinal;

    public StartupEntry Read()
    {
        if (!File.Exists(DesktopEntryPath))
            return new StartupEntry(false, null);
        try
        {
            var exec = File.ReadLines(DesktopEntryPath)
                .Select(line => line.Trim())
                .FirstOrDefault(line => line.StartsWith("Exec=", StringComparison.Ordinal));
            if (exec is null)
                return new StartupEntry(true, null);
            return new StartupEntry(true, ParseExecutable(exec["Exec=".Length..]));
        }
        catch (Exception)
        {
            return new StartupEntry(true, null);
        }
    }

    public StartupUpdate SetEnabled(bool enabled)
    {
        var wasEnabled = Read().Enabled;
        try
        {
            if (!enabled)
            {
                if (File.Exists(DesktopEntryPath))
                    File.Delete(DesktopEntryPath);
                return StartupUpdate.Success(false);
            }

            Directory.CreateDirectory(_autostartDirectory);
            var temp = DesktopEntryPath + ".tmp";
            File.WriteAllText(temp, BuildDesktopEntry(_executablePath), new UTF8Encoding(false));
            File.Move(temp, DesktopEntryPath, overwrite: true);
            return StartupUpdate.Success(true);
        }
        catch (Exception ex)
        {
            return StartupUpdate.Failed($"Could not update the autostart entry: {ex.Message}", wasEnabled);
        }
    }

    public static string BuildDesktopEntry(string executablePath) =>
        "[Desktop Entry]" + Environment.NewLine +
        "Type=Application" + Environment.NewLine +
        "Name=LAN Messenger" + Environment.NewLine +
        "Comment=LAN messenger for the local network" + Environment.NewLine +
        $"Exec={QuoteArgument(executablePath)} --background" + Environment.NewLine +
        "Terminal=false" + Environment.NewLine +
        "X-GNOME-Autostart-enabled=true" + Environment.NewLine;

    /// <summary>
    /// Quotes one Exec argument as the Desktop Entry specification requires: the result is always
    /// double-quoted, and backslash, backtick, dollar and double quote are escaped inside.
    /// </summary>
    public static string QuoteArgument(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '`': builder.Append("\\`"); break;
                case '$': builder.Append("\\$"); break;
                default: builder.Append(ch); break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>Reads the first argument of an Exec value, whether quoted or bare.</summary>
    public static string? ParseExecutable(string exec)
    {
        var text = exec.TrimStart();
        if (text.Length == 0)
            return null;
        if (text[0] != '"')
        {
            var space = text.IndexOf(' ');
            return space < 0 ? text : text[..space];
        }

        var builder = new StringBuilder();
        for (var i = 1; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\' && i + 1 < text.Length)
            {
                builder.Append(text[i + 1]);
                i++;
                continue;
            }

            if (ch == '"')
                return builder.ToString();
            builder.Append(ch);
        }

        return null;
    }

    private static string DefaultConfigHome()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
            return xdg;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config");
    }
}
