using System.IO;
using System.Text.RegularExpressions;

namespace GerberPanelizer.App;

internal static partial class UpdateCache
{
    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GerberPanelizer", "updates");

    public static void Prune(Version installedVersion, string? directory = null)
    {
        directory ??= DirectoryPath;
        try
        {
            var cache = new DirectoryInfo(directory);
            if (!cache.Exists || (cache.Attributes & FileAttributes.ReparsePoint) != 0 ||
                cache.Parent is { } parent && (parent.Attributes & FileAttributes.ReparsePoint) != 0) return;

            var installed = new Version(installedVersion.Major, installedVersion.Minor, Math.Max(0, installedVersion.Build));
            foreach (var file in cache.EnumerateFiles())
            {
                var match = SetupFileName().Match(file.Name);
                if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var version) || version > installed ||
                    (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;

                try { file.Delete(); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    AppLog.Warning($"Cached installer '{file.Name}' could not be removed.", exception);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLog.Warning("Could not inspect the cached installers.", exception);
        }
    }

    [GeneratedRegex(@"\AGerberPanelizer-(\d+\.\d+\.\d+)-win-x64-setup(?:-[a-f0-9]{32})?\.exe(?:\.partial)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetupFileName();
}
