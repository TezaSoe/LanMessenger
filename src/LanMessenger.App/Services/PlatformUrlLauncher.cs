namespace LanMessenger.App.Services;

/// <summary>Opens an https page in the user's browser. The app never downloads or runs an update itself.</summary>
public interface IUrlLauncher
{
    void OpenUrl(string url);
}

public sealed class PlatformUrlLauncher : IUrlLauncher
{
    public void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
        }
        catch (Exception)
        {
            // No browser available; the button simply does nothing.
        }
    }
}
