using System.Xml;
using System.Xml.Linq;

namespace LanMessenger.Core.Startup;

/// <summary>
/// Starts the app through a LaunchAgent in ~/Library/LaunchAgents. The agent runs
/// <c>/usr/bin/open -g -a "&lt;app&gt;" --args --background</c>, so the bundle starts the normal way.
/// </summary>
public sealed class MacStartupRegistrar : IStartupRegistrar
{
    public const string Label = "org.lanmessenger.LanMessenger";

    private readonly string _executablePath;
    private readonly string _launchAgentsDirectory;

    public MacStartupRegistrar(string executablePath, string homeDirectory)
    {
        _executablePath = executablePath;
        _launchAgentsDirectory = Path.Combine(homeDirectory, "Library", "LaunchAgents");
    }

    public string PlistPath => Path.Combine(_launchAgentsDirectory, Label + ".plist");

    public string ExecutablePath => AppBundle(_executablePath) ?? _executablePath;

    public StringComparison PathComparison => StringComparison.Ordinal;

    /// <summary>The .app bundle this executable lives in, or null outside a bundle.</summary>
    public string? AppBundlePath => AppBundle(_executablePath);

    public StartupEntry Read()
    {
        if (!File.Exists(PlistPath))
            return new StartupEntry(false, null);
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
            using var reader = XmlReader.Create(PlistPath, settings);
            var document = XDocument.Load(reader);
            var key = document.Descendants("key").FirstOrDefault(element => element.Value == "ProgramArguments");
            var arguments = key?.ElementsAfterSelf("array").FirstOrDefault()?
                .Elements("string").Select(element => element.Value).ToList();
            if (arguments is not null)
            {
                for (var i = 0; i + 1 < arguments.Count; i++)
                {
                    if (arguments[i] == "-a")
                        return new StartupEntry(true, arguments[i + 1]);
                }
            }

            return new StartupEntry(true, null);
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
                if (File.Exists(PlistPath))
                    File.Delete(PlistPath);
                return StartupUpdate.Success(false);
            }

            var bundle = AppBundlePath;
            if (bundle is null)
            {
                return StartupUpdate.Failed(
                    "Move LAN Messenger to the Applications folder before turning on start at login.", wasEnabled);
            }

            if (IsTranslocatedOrTemporary(bundle))
            {
                return StartupUpdate.Failed(
                    "LAN Messenger is running from a temporary location. Move it to the Applications folder " +
                    "before turning on start at login.", wasEnabled);
            }

            Directory.CreateDirectory(_launchAgentsDirectory);
            var temp = PlistPath + ".tmp";
            File.WriteAllText(temp, BuildPlist(bundle));
            File.Move(temp, PlistPath, overwrite: true);
            return StartupUpdate.Success(true);
        }
        catch (Exception ex)
        {
            return StartupUpdate.Failed($"Could not update the macOS login item: {ex.Message}", wasEnabled);
        }
    }

    /// <summary>
    /// Finds the nearest ancestor directory whose name ends in .app. The path is cut as text, because
    /// Path.GetDirectoryName rewrites the separators of a macOS path when this runs on Windows.
    /// </summary>
    public static string? AppBundle(string executablePath)
    {
        var path = executablePath;
        int separator;
        while ((separator = path.LastIndexOfAny(['/', '\\'])) > 0)
        {
            path = path[..separator];
            if (path.EndsWith(".app", StringComparison.Ordinal))
                return path;
        }

        return null;
    }

    /// <summary>App Translocation and temporary folders produce a bundle path that will not exist later.</summary>
    public static bool IsTranslocatedOrTemporary(string appPath)
    {
        var path = appPath.Replace('\\', '/');
        return path.Contains("/AppTranslocation/", StringComparison.Ordinal) ||
               path.StartsWith("/private/var/folders/", StringComparison.Ordinal) ||
               path.StartsWith("/var/folders/", StringComparison.Ordinal) ||
               path.StartsWith("/tmp/", StringComparison.Ordinal);
    }

    /// <summary>The plist the agent loads at login.</summary>
    public static string BuildPlist(string appPath)
    {
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN",
                "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist",
                new XAttribute("version", "1.0"),
                new XElement("dict",
                    new XElement("key", "Label"),
                    new XElement("string", Label),
                    new XElement("key", "ProgramArguments"),
                    new XElement("array",
                        new XElement("string", "/usr/bin/open"),
                        new XElement("string", "-g"),
                        new XElement("string", "-a"),
                        new XElement("string", appPath),
                        new XElement("string", "--args"),
                        new XElement("string", "--background")),
                    new XElement("key", "RunAtLoad"),
                    new XElement("true"),
                    new XElement("key", "KeepAlive"),
                    new XElement("false"))));
        return document.Declaration + Environment.NewLine + document;
    }
}
