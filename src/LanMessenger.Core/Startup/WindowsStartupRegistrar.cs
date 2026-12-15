using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace LanMessenger.Core.Startup;

/// <summary>The minimal registry surface the Windows registrar needs, so tests can use a fake.</summary>
public interface IWindowsRunKey
{
    string? GetValue(string name);
    void SetValue(string name, string value);
    void DeleteValue(string name);
}

/// <summary>The per-user Run key: HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryRunKey : IWindowsRunKey
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public string? GetValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(name) as string;
    }

    public void SetValue(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        key.SetValue(name, value, RegistryValueKind.String);
    }

    public void DeleteValue(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}

/// <summary>
/// Starts the app through the per-user Run key. No administrator rights are needed, and disabling
/// removes only this app's value.
/// </summary>
public sealed class WindowsStartupRegistrar : IStartupRegistrar
{
    public const string ValueName = "LAN Messenger";

    private readonly IWindowsRunKey _key;

    public WindowsStartupRegistrar(string executablePath, IWindowsRunKey key)
    {
        ExecutablePath = executablePath;
        _key = key;
    }

    public string ExecutablePath { get; }

    public StringComparison PathComparison => StringComparison.OrdinalIgnoreCase;

    public StartupEntry Read()
    {
        var value = _key.GetValue(ValueName);
        if (string.IsNullOrWhiteSpace(value))
            return new StartupEntry(false, null);
        return new StartupEntry(true, ParseExecutable(value));
    }

    public StartupUpdate SetEnabled(bool enabled)
    {
        try
        {
            if (enabled)
                _key.SetValue(ValueName, BuildCommandLine(ExecutablePath));
            else
                _key.DeleteValue(ValueName);
            return StartupUpdate.Success(enabled);
        }
        catch (Exception ex)
        {
            return StartupUpdate.Failed($"Could not update the Windows startup entry: {ex.Message}", Read().Enabled);
        }
    }

    /// <summary>The quoted executable followed by <c>--background</c>.</summary>
    public static string BuildCommandLine(string executablePath) => $"{Quote(executablePath)} --background";

    /// <summary>
    /// Quotes one command-line argument the way CommandLineToArgvW understands it: backslashes are
    /// doubled only where they would otherwise escape the closing quote.
    /// </summary>
    public static string Quote(string value)
    {
        var builder = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                backslashes++;
                continue;
            }

            if (ch == '"')
                builder.Append('\\', backslashes * 2 + 1);
            else
                builder.Append('\\', backslashes);
            backslashes = 0;
            builder.Append(ch);
        }

        builder.Append('\\', backslashes * 2);
        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>Reads the first argument of a command line.</summary>
    public static string? ParseExecutable(string commandLine)
    {
        var text = commandLine.TrimStart();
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
            if (ch == '\\' && i + 1 < text.Length && text[i + 1] == '"')
            {
                builder.Append('"');
                i++;
                continue;
            }

            if (ch == '"')
                return builder.ToString();
            builder.Append(ch);
        }

        return null;
    }
}
