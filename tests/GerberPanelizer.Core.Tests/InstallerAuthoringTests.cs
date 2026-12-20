using System.Xml.Linq;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class InstallerAuthoringTests
{
    [Fact]
    public void MajorUpgradePreservesManagedShortcutsForSharedComponents()
    {
        XNamespace wix = "http://wixtoolset.org/schemas/v4/wxs";
        var document = XDocument.Load(Path.Combine(FindRepositoryRoot(), "installer", "Product.wxs"));
        var package = document.Root!.Element(wix + "Package")!;

        Assert.Equal("afterInstallExecute", package.Element(wix + "MajorUpgrade")!.Attribute("Schedule")!.Value);
        var removedFiles = package.Descendants(wix + "RemoveFile").Select(element => element.Attribute("Name")?.Value).ToList();
        Assert.DoesNotContain("Gerber Panelizer.lnk", removedFiles);
        Assert.Contains("GerberPanelizer.lnk", removedFiles);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GerberPanelizer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate the Gerber Panelizer repository root.");
    }
}
