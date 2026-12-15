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
/// The StartupApproved\Run flag Task Manager and Settings write when a user turns a Run entry off.
/// The Run value stays in place; this marker decides whether Windows actually starts it.
/// </summary>
public interface IWindowsStartupApproval
{
    /// <summary>True when the OS marks this Run value as disabled by the user.</summary>
    bool IsDisabled(string name);

    /// <summary>Writes the enabled or disabled marker the OS understands.</summary>
    void SetDisabled(string name, bool disabled);

    /// <summary>Removes the marker entirely (the entry has no Run value any more).</summary>
    void Clear(string name);
}

/// <summary>HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run.</summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryStartupApproval : IWindowsStartupApproval
{
    private const string ApprovedKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    // A 12-byte binary value: 02 00 00 00 ... is enabled, 03 00 00 00 ... is disabled.
    private static readonly byte[] EnabledValue = [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] DisabledValue = [0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public bool IsDisabled(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath);
        return key?.GetValue(name) is byte[] { Length: > 0 } value && value[0] == DisabledValue[0];
    }

    public void SetDisabled(string name, bool disabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(ApprovedKeyPath);
        key.SetValue(name, disabled ? DisabledValue : EnabledValue, RegistryValueKind.Binary);
    }

    public void Clear(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, writable: true);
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
    private readonly IWindowsStartupApproval? _approval;

    public WindowsStartupRegistrar(string executablePath, IWindowsRunKey key, IWindowsStartupApproval? approval = null)
    {
        ExecutablePath = executablePath;
        _key = key;
        _approval = approval;
    }

    public string ExecutablePath { get; }

    public StringComparison PathComparison => StringComparison.OrdinalIgnoreCase;

    public StartupEntry Read()
    {
        var value = _key.GetValue(ValueName);
        if (string.IsNullOrWhiteSpace(value))
            return new StartupEntry(false, null);
        // Task Manager turns a Run entry off without deleting it: the value stays and the
        // StartupApproved marker says "disabled", so the setting must show off as well.
        if (_approval?.IsDisabled(ValueName) == true)
            return new StartupEntry(false, ParseExecutable(value));
        return new StartupEntry(true, ParseExecutable(value));
    }

    public StartupUpdate SetEnabled(bool enabled)
    {
        try
        {
            if (enabled)
            {
                _key.SetValue(ValueName, BuildCommandLine(ExecutablePath));
                // Enabling in Settings must really enable it, even after the user turned the same
                // entry off in Task Manager; only this explicit call ever clears that marker.
                _approval?.SetDisabled(ValueName, false);
            }
            else
            {
                _key.DeleteValue(ValueName);
                // Without the Run value the marker means nothing: clear it so a later enable works.
                _approval?.Clear(ValueName);
            }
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
