using System.IO.Ports;

namespace GerberPanelizer.App;

internal static class ComPortDiscovery
{
    public static string[] GetNames() => SerialPort.GetPortNames();
}
