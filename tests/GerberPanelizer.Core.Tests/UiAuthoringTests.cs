using System.Globalization;
using System.Xml.Linq;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class UiAuthoringTests
{
    [Fact]
    public void SettingsWindowIsResizableAndWorkAreaDimensionsRemainEditable()
    {
        var root = FindRepositoryRoot();
        var document = XDocument.Load(Path.Combine(root, "src", "GerberPanelizer.App", "SettingsWindow.xaml"));
        var window = document.Root!;

        Assert.Equal("CanResize", window.Attribute("ResizeMode")?.Value);
        Assert.True(double.Parse(window.Attribute("MinWidth")!.Value, CultureInfo.InvariantCulture) >= 720);
        Assert.True(double.Parse(window.Attribute("MinHeight")!.Value, CultureInfo.InvariantCulture) >= 520);
        Assert.True(document.Descendants().Count(element => element.Name.LocalName == "ColumnDefinition" && element.Attribute("Width")?.Value == "150") >= 2);
    }

    [Fact]
    public void PanelPreviewCancelsDraggingWhileMachineMovementIsActive()
    {
        var root = FindRepositoryRoot();
        var mainWindow = XDocument.Load(Path.Combine(root, "src", "GerberPanelizer.App", "MainWindow.xaml"));
        var preview = mainWindow.Descendants().Single(element => element.Name.LocalName == "PanelPreviewControl");
        var source = File.ReadAllText(Path.Combine(root, "src", "GerberPanelizer.App", "PanelPreviewControl.cs"));

        Assert.Equal("{Binding CanModifyPanel}", preview.Attribute("CanModifyPlacements")?.Value);
        Assert.Contains("if (!CanModifyPlacements)", source, StringComparison.Ordinal);
        Assert.Contains("CancelPlacementDrag();", source, StringComparison.Ordinal);
        Assert.Contains("foreach (var placement in dragOriginOffsets.Keys) transientOffsets.Remove(placement);", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PanelMoveHistoryHasKeyboardShortcutsAndVisibleCommands()
    {
        var root = FindRepositoryRoot();
        var document = XDocument.Load(Path.Combine(root, "src", "GerberPanelizer.App", "MainWindow.xaml"));
        var keyBindings = document.Descendants().Where(element => element.Name.LocalName == "KeyBinding").ToList();

        Assert.Contains(keyBindings, binding => binding.Attribute("Key")?.Value == "Z" && binding.Attribute("Modifiers")?.Value == "Control" && binding.Attribute("Command")?.Value == "{Binding UndoPanelMoveCommand}");
        Assert.Contains(keyBindings, binding => binding.Attribute("Key")?.Value == "Y" && binding.Attribute("Modifiers")?.Value == "Control" && binding.Attribute("Command")?.Value == "{Binding RedoPanelMoveCommand}");
        Assert.Contains(document.Descendants(), element => element.Name.LocalName == "Button" && element.Attribute("Command")?.Value == "{Binding UndoPanelMoveCommand}");
        Assert.Contains(document.Descendants(), element => element.Name.LocalName == "Button" && element.Attribute("Command")?.Value == "{Binding RedoPanelMoveCommand}");
    }

    [Fact]
    public void MipecInterfaceIsCompleteButCannotSendMachineActions()
    {
        var root = FindRepositoryRoot();
        var mainWindow = XDocument.Load(Path.Combine(root, "src", "GerberPanelizer.App", "MainWindow.xaml"));
        var mipecView = XDocument.Load(Path.Combine(root, "src", "GerberPanelizer.App", "MipecMachineView.xaml"));
        var buttons = mipecView.Descendants().Where(element => element.Name.LocalName == "Button").ToList();

        Assert.Contains(mainWindow.Descendants(), element => element.Name.LocalName == "MipecMachineView");
        Assert.True(buttons.Count >= 35);
        Assert.All(buttons, button => Assert.Equal("False", button.Attribute("IsEnabled")?.Value));
        Assert.DoesNotContain(buttons, button => button.Attribute("Command") is not null);
        Assert.Equal(12, buttons.Count(button => button.Attribute("Style")?.Value == "{StaticResource MipecToolSlot}"));
        Assert.Contains(mipecView.Descendants(), element => element.Attribute("Text")?.Value == "{Binding Source={x:Static local:LocalizationService.Instance}, Path=[MipecDevelopmentMode]}");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GerberPanelizer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate the Gerber Panelizer repository root.");
    }
}
