namespace Messenger.App.Services;

/// <summary>Hands a saved path to the desktop: open it, or reveal it in the file manager.</summary>
public interface IFileLauncher
{
    void Open(string path);
    void ShowInFolder(string path);
}

public sealed class PlatformFileLauncher : IFileLauncher
{
    public void Open(string path) => Start(path);

    public void ShowInFolder(string path)
    {
        var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder))
            return;

        if (OperatingSystem.IsWindows() && File.Exists(path))
            Start("explorer.exe", $"/select,\"{path}\"");
        else if (OperatingSystem.IsMacOS() && File.Exists(path))
            Start("/usr/bin/open", ["-R", path]);
        else
            Start(folder);
    }

    private static void Start(string path, string? arguments = null)
    {
        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo(path)
            {
                UseShellExecute = true
            };
            if (arguments is not null)
                startInfo.Arguments = arguments;
            System.Diagnostics.Process.Start(startInfo);
        }
        catch (Exception)
        {
            // No file manager or no permission: the path itself is still shown in the UI.
        }
    }

    private static void Start(string path, IReadOnlyList<string> arguments)
    {
        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false };
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);
            System.Diagnostics.Process.Start(startInfo);
        }
        catch (Exception)
        {
        }
    }
}
