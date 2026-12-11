using System.Windows;
using GerberPanelizer.App;
using GerberPanelizer.Core.Exporting;
using GerberPanelizer.Core.Machines.Wegstr;
using System.Reflection;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var application = new Application();
        var result = 1;
        application.Startup += async (_, _) =>
        {
            try
            {
                if (args.Length == 2 && args[0] == "--hardware")
                {
                    await HardwareCheck(args[1]);
                    result = 0;
                    return;
                }
                var vm = new WegstrMachineViewModel(new Window(), () => new WegstrProgramSet([], []),
                    () => new WegstrDirectSettings(1000, 1000, 1000, 100, 2, 1, 1, 4), () => true, () => { });
                vm.ConnectCommand.Execute(null);
                await WaitFor(() => vm.IsConnected && vm.IsMachineReady);
                if (!vm.CanUseManualControls || !vm.CanJog) throw new Exception("Manual controls disabled after connect");
                vm.DisconnectCommand.Execute(null);
                vm.DisconnectCommand.Execute(null);
                if (vm.ConnectCommand.CanExecute(null)) throw new Exception("Connect enabled during disconnect");
                await WaitFor(() => vm.ConnectCommand.CanExecute(null));
                vm.ConnectCommand.Execute(null);
                await WaitFor(() => vm.IsConnected && vm.IsMachineReady);
                if (!vm.CanUseManualControls || !vm.CanJog) throw new Exception("Manual controls disabled after reconnect");
                typeof(WegstrMachineViewModel).GetProperty(nameof(vm.IsMachineReady))!.SetValue(vm, false);
                if (vm.CanUseManualControls) throw new Exception("Manual controls enabled before ready confirmation");
                var preflight = typeof(WegstrMachineViewModel).GetMethod("VerifyProbeReleasedBeforeRunAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await (Task)preflight.Invoke(vm, [CancellationToken.None])!;
                if (!vm.IsMachineReady || !vm.CanUseManualControls || !vm.CanJog) throw new Exception("Ready preflight did not restore manual controls");
                typeof(WegstrMachineViewModel).GetProperty(nameof(vm.IsMachineReady))!.SetValue(vm, false);
                var compiled = new WegstrCompiledProgram("test", [new WegstrCompiledBlock(0, [WegstrPacketCodec.SpindleOffPacket()], 3)], 3, 1, 0);
                var program = new WegstrPreparedProgram("test.txt", compiled, "");
                var run = typeof(WegstrMachineViewModel).GetMethod("RunAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                await (Task)run.Invoke(vm, [program, CancellationToken.None])!;
                if (vm.IsRunning || vm.Progress != 100 || !vm.IsMachineReady || !vm.CanUseManualControls || !vm.CanJog)
                    throw new Exception("Manual controls disabled after successful operation");
                await vm.DisposeAsync();
                Console.WriteLine("Simulator reconnect, concurrent disconnect, preflight and completed operation passed.");
                result = 0;
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            finally { application.Shutdown(); }
        };
        application.Run();
        return result;
    }

    private static async Task HardwareCheck(string port)
    {
        var type = typeof(WegstrMachineViewModel).Assembly.GetType("GerberPanelizer.App.SerialWegstrMachineLink", true)!;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var link = Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [port], null)!;
            try
            {
                await (Task)type.GetMethod("OpenAsync")!.Invoke(link, [CancellationToken.None])!;
                var exchange = type.GetMethod("ExchangeAsync")!;
                var off = (Task<WegstrControllerResponse>)exchange.Invoke(link, [WegstrPacketCodec.SpindleOffPacket(), false, CancellationToken.None])!;
                var response = await off;
                Console.WriteLine($"Connection {attempt + 1}: {response.Status}");
                if (response.Status != WegstrMachineStatus.Ready) throw new Exception("Controller is not ready; motion skipped");
                if (attempt == 1)
                {
                    var packet = new WegstrManualMotionPlanner().NextContinuousPacket(WegstrAxis.X, 1, 1, false);
                    var move = (Task<WegstrControllerResponse>)exchange.Invoke(link, [packet, false, CancellationToken.None])!;
                    var moved = await move;
                    Console.WriteLine($"Three X steps: {moved.Status}");
                    if (moved.Status != WegstrMachineStatus.Ready) throw new Exception("Movement not acknowledged");
                }
            }
            finally { await ((IAsyncDisposable)link).DisposeAsync(); }
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        if (!condition()) throw new TimeoutException("Timed out waiting for connection state");
    }
}
