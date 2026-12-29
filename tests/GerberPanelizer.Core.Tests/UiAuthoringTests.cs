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
    public void MainPanelUsesSharedMachineOverlayAndOffersSimulationControls()
    {
        var root = FindRepositoryRoot();
        var window = XDocument.Load(Path.Combine(root, "src", "GerberPanelizer.App", "MainWindow.xaml"));
        Assert.Contains(window.Descendants(), element => element.Name.LocalName == "TabControl" &&
            element.Attribute("SelectedIndex")?.Value == "{Binding SelectedMainTab}");
        var preview = Assert.Single(window.Descendants(), element => element.Name.LocalName == "PanelPreviewControl");
        Assert.Equal("{Binding ShowMachinePosition}", preview.Attribute("ShowMachinePosition")?.Value);
        Assert.Equal("{Binding MachinePositionHistory}", preview.Attribute("MachinePath")?.Value);
        var operations = window.Descendants().Where(element => element.Name.LocalName == "Button" &&
            element.Attribute("Command")?.Value == "{Binding MipecMachine.ActionCommand}").Select(element => element.Attribute("CommandParameter")?.Value);
        Assert.Equal(new[] { "Pause", "Start", "Stop" }, operations);
        Assert.Equal("{Binding PanelPins}", preview.Attribute("PanelPins")?.Value);
        Assert.Equal("{Binding PanelMagazine}", preview.Attribute("PanelMagazine")?.Value);
        var wegstr = Assert.Single(window.Descendants(), element =>
            element.Attribute("Visibility")?.Value == "{Binding WegstrPanelSimulationVisibility}");
        Assert.Equal(new[] { "{Binding WegstrMachine.PauseCommand}", "{Binding WegstrMachine.StartCommand}", "{Binding WegstrMachine.StopCommand}" },
            wegstr.Elements().Where(element => element.Name.LocalName == "Button").Select(element => element.Attribute("Command")?.Value));
    }

    [Fact]
    public void MipecInterfaceUsesOnlySimulatorActionsAndSharedWegstrLabels()
    {
        var root = FindRepositoryRoot();
        var mainWindow = XDocument.Load(Path.Combine(root, "src", "GerberPanelizer.App", "MainWindow.xaml"));
        var mipecView = XDocument.Load(Path.Combine(root, "src", "GerberPanelizer.App", "MipecMachineView.xaml"));
        var buttons = mipecView.Descendants().Where(element => element.Name.LocalName is "Button" or "RepeatButton").ToList();

        Assert.Contains(mainWindow.Descendants(), element => element.Name.LocalName == "MipecMachineView");
        Assert.True(buttons.Count >= 30);
        Assert.All(buttons, button => Assert.Equal("{Binding ActionCommand}", button.Attribute("Command")?.Value));
        Assert.Equal(6, buttons.Count(button => button.Name.LocalName == "RepeatButton"));
        Assert.Contains(buttons, button => button.Attribute("CommandParameter")?.Value == "Connect" &&
            button.Attribute("Content")?.Value == "{Binding ConnectionButtonText}");
        foreach (var key in new[] { "WegstrDisconnect", "WegstrGoToZero", "WegstrStartContinue", "WegstrPause", "WegstrStop" })
            Assert.Contains(buttons, button => button.Attribute("Content")?.Value.EndsWith($"Path=[{key}]}}", StringComparison.Ordinal) == true);
        var source = File.ReadAllText(Path.Combine(root, "src", "GerberPanelizer.App", "MipecViewModel.cs"));
        Assert.Contains("MipecSimulator", source, StringComparison.Ordinal);
        Assert.Contains("WegstrUsbConnected", source, StringComparison.Ordinal);
        Assert.DoesNotContain("SerialPort", source, StringComparison.Ordinal);
    }

    [Fact]
    public void DirectMachineControlsHaveHelpInEverySupportedLanguage()
    {
        var app = Path.Combine(FindRepositoryRoot(), "src", "GerberPanelizer.App");
        var dictionaries = new[] { "cs", "en", "de", "fr" }.Select(language =>
            XDocument.Load(Path.Combine(app, "Resources", $"Strings.{language}.xaml"))).ToArray();
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var view in new[] { "MipecMachineView.xaml", "WegstrMachineView.xaml" })
        {
            var controls = XDocument.Load(Path.Combine(app, view)).Descendants().Where(element =>
                element.Name.LocalName is "Button" or "RepeatButton" or "ToggleButton" or "CheckBox" or
                "TextBox" or "ComboBox" or "ListBox" or "Slider" or "ProgressBar");
            Assert.All(controls, control =>
            {
                var tooltip = Assert.IsType<XAttribute>(control.Attribute("ToolTip")).Value;
                var start = tooltip.IndexOf("Path=[", StringComparison.Ordinal) + "Path=[".Length;
                var key = tooltip[start..tooltip.IndexOf(']', start)];
                Assert.All(dictionaries, dictionary => Assert.Contains(dictionary.Root!.Elements(),
                    resource => resource.Attribute(xaml + "Key")?.Value == key && !string.IsNullOrWhiteSpace(resource.Value)));
            });
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GerberPanelizer.sln"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate the Gerber Panelizer repository root.");
    }
}
