using System.Windows;
using GerberPanelizer.App;
using GerberPanelizer.Core.Exporting;
using GerberPanelizer.Core.Machines.Wegstr;
using System.Reflection;
using System.IO;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Models;
using GerberPanelizer.Core.Panelization;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--mipec"]) return MipecSmoke();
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
                var options = new WegstrDirectSettings(1000, 1000, 1000, 100, 2, 1, 1, 4, SimulationIntervalMs: 20);
                var vm = new WegstrMachineViewModel(new Window(), () => new WegstrProgramSet([], []), () => options, () => true, () => { });
                if (vm.UseSimulator || vm.HardwareControlsVisibility != Visibility.Visible)
                    throw new Exception("Wegstr simulator must start off by default");
                vm.ApplySimulatorPreference(true);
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
                options = options with { SimulationIntervalMs = 2000 };
                var link = typeof(WegstrMachineViewModel).GetField("link", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
                var exchange = link.GetType().GetMethod("ExchangeAsync")!;
                using (var cancellation = new CancellationTokenSource(250))
                {
                    try
                    {
                        await (Task)exchange.Invoke(link, [WegstrPacketCodec.SpindleOffPacket(), false, cancellation.Token])!;
                        throw new Exception("Wegstr simulator ignored the updated response interval");
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                }
                options = options with { SimulationIntervalMs = 20 };
                vm.ApplySimulatorPreference(false);
                if (!vm.UseSimulator) throw new Exception("Changing preferences switched an active Wegstr session");
                vm.DisconnectCommand.Execute(null);
                await WaitFor(() => vm.ConnectionModeEnabled);
                if (vm.UseSimulator) throw new Exception("The Wegstr mode preference was not applied after disconnecting");
                await vm.DisposeAsync();
                Console.WriteLine("Simulator reconnect, concurrent disconnect, preflight and completed operation passed.");
                await VerifyMachineReservation();
                VerifyUpdateCleanup();
                Console.WriteLine("Machine session exclusivity, built-in preset and update cache checks passed.");
                result = 0;
            }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            finally { application.Shutdown(); }
        };
        application.Run();
        return result;
    }

    private static async Task VerifyMachineReservation()
    {
        var view = new MainViewModel(new Window());
        var type = typeof(MainViewModel);
        var presetField = type.GetField("selectedWorkAreaPreset", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var errorMethod = type.GetMethod("MachineConnectionError", BindingFlags.Instance | BindingFlags.NonPublic)!;
        string? Error(string machine) => (string?)errorMethod.Invoke(view, [machine]);
        var wegstr = view.WorkAreaPresets.Single(preset => preset is { IsBuiltIn: true, Name: WorkAreaPreset.WegstrName });
        var mipec = view.WorkAreaPresets.Single(preset => preset is { IsBuiltIn: true, Name: WorkAreaPreset.MipecName });
        try
        {
            presetField.SetValue(view, new WorkAreaPresetChoice(wegstr.Name, wegstr.WidthMm, wegstr.HeightMm, false));
            if (Error(wegstr.Name) is null) throw new Exception("Custom work area accepted for Wegstr");
            presetField.SetValue(view, wegstr);
            if (Error(mipec.Name) is null || Error(wegstr.Name) is not null) throw new Exception("Incorrect work area check");
            view.WegstrMachine.ApplySimulatorPreference(true);
            view.WegstrMachine.ConnectCommand.Execute(null);
            if (!view.IsWegstrSessionActive || view.CanChangeMachineWorkArea || Error(mipec.Name) is null)
                throw new Exception("Wegstr did not reserve the machine session during connection");
            await WaitFor(() => view.WegstrMachine.IsConnected);
            view.WegstrMachine.DisconnectCommand.Execute(null);
            await WaitFor(() => !view.IsWegstrSessionActive && view.CanChangeMachineWorkArea);

            presetField.SetValue(view, mipec);
            view.MipecMachine.UseSimulator = true;
            view.MipecMachine.ActionCommand.Execute("Connect");
            if (!view.IsMipecSessionActive || !view.MipecMachine.SimulatorConnected || Error(wegstr.Name) is null)
                throw new Exception("MIPEC simulator did not reserve the machine session");
            view.MipecMachine.ActionCommand.Execute("Disconnect");
            if (view.IsMipecSessionActive || !view.CanChangeMachineWorkArea)
                throw new Exception("MIPEC did not release its session after disconnecting");
        }
        finally
        {
            view.MipecMachine.Dispose();
            await view.WegstrMachine.DisposeAsync();
        }
    }

    private static void VerifyUpdateCleanup()
    {
        var folder = Directory.CreateTempSubdirectory("panelizer-update-smoke-");
        try
        {
            string[] oldFiles = ["GerberPanelizer-0.3.15-win-x64-setup.exe", $"GerberPanelizer-0.3.16-win-x64-setup-{Guid.NewGuid():N}.exe.partial"];
            string[] retained = ["GerberPanelizer-0.3.18-win-x64-setup.exe", "settings.json", "mipec-tools.json", "project.gpanel", "OtherApp-0.3.15-setup.exe"];
            foreach (var name in oldFiles.Concat(retained)) File.WriteAllText(Path.Combine(folder.FullName, name), "cache test");
            var updater = typeof(MainViewModel).Assembly.GetType("GerberPanelizer.App.UpdateCache")!;
            updater.GetMethod("Prune")!.Invoke(null, [new Version(0, 3, 17), folder.FullName]);
            if (oldFiles.Any(name => File.Exists(Path.Combine(folder.FullName, name))) ||
                retained.Any(name => !File.Exists(Path.Combine(folder.FullName, name))))
                throw new Exception("Update cache cleanup deleted the wrong files");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static int MipecSmoke()
    {
        // Provide the shared style keys without starting the main window or loading user settings.
        var application = new Application();
        application.Resources[typeof(Button)] = new Style(typeof(Button));
        application.Resources["PrimaryButton"] = new Style(typeof(Button));
        application.Resources["BorderBrush"] = Brushes.Transparent;
        application.Resources["MutedTextBrush"] = Brushes.Gray;
        var path = Path.Combine(Path.GetTempPath(), $"mipec-smoke-{Guid.NewGuid():N}.json");
        try
        {
            new MipecToolLibrary([new MipecTool(1, "Smoke drill", "Drill", 0.8, 30, 0, "", 1)]).Save(path);
            var configuration = new AppSettings();
            var owner = new Window();
            string[] portNames = ["COM9", "COM4"];
            string? openedPort = null;
            IProgress<MipecRecordedStatus>? liveProgress = null;
            var confirmations = new List<string>();
            var allowConfirmation = true;
            var reply = new TaskCompletionSource<MipecRecordedStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var vm = new MipecViewModel(owner, () => configuration, path, () => [], () => portNames,
                async (port, progress, token) =>
                {
                    openedPort = port;
                    liveProgress = progress;
                    progress.Report(await reply.Task.WaitAsync(token));
                    await Task.Delay(Timeout.Infinite, token);
                }, confirmAction: (message, _) => { confirmations.Add(message); return allowConfirmation; });
            var view = new MipecMachineView { DataContext = vm };
            Window? faultDiagnostics = null;
            foreach (var language in new[] { "cs", "en", "de", "fr" })
            {
                LocalizationService.Instance.SetLanguage(language);
                Render();
                CheckCardAlignment();
                var connect = ButtonFor("Connect");
                if (!Equals(connect.Content, LocalizationService.Instance["WegstrConnect"]))
                    throw new Exception($"Incorrect shared connect label in {language}");
                if (!ButtonFor("ImportTools").IsEnabled) throw new Exception("Import must be available while disconnected");
                CheckWrappedCaption("ImportTools");
                if (vm.DisconnectedStatusVisibility != Visibility.Visible || vm.ControllerStatusVisibility != Visibility.Collapsed)
                    throw new Exception("Disconnected MIPEC must show one status message");
            }

            var portPicker = LogicalChildren(view).OfType<ComboBox>().Single(comboBox => ReferenceEquals(comboBox.ItemsSource, vm.Ports));
            var magazine = LogicalChildren(view).OfType<ListBox>().Single(list => ReferenceEquals(list.ItemsSource, vm.MagazinePositions));
            if (magazine.Items.Count != 12 || vm.MagazinePositions.Any(position => position.Occupancy != MipecOccupancy.Unknown))
                throw new Exception("All twelve MIPEC positions must start with unverified occupancy");
            var slotRows = Enumerable.Range(0, 12).Select(index => ((ListBoxItem)magazine.ItemContainerGenerator.ContainerFromIndex(index))
                .TranslatePoint(new Point(), magazine).Y).Distinct().Count();
            if (slotRows != 1) throw new Exception("MIPEC magazine positions must fit on one row");
            if (!portPicker.Items.Cast<string>().SequenceEqual(new[] { "COM4", "COM9" }) || !Equals(portPicker.SelectedItem, "COM4"))
                throw new Exception("MIPEC port picker did not load the sorted COM list");
            portPicker.SelectedItem = "COM9";
            Execute("RefreshPorts");
            if (vm.SelectedPort != "COM9" || !Equals(portPicker.SelectedItem, "COM9") || vm.Connected)
                throw new Exception("Refreshing MIPEC ports did not retain the selection while offline");
            portNames = ["COM4"];
            Execute("RefreshPorts");
            if (vm.SelectedPort != "COM4" || !Equals(portPicker.SelectedItem, "COM4"))
                throw new Exception("MIPEC port picker did not replace an unavailable port");
            portNames = [];
            Execute("RefreshPorts");
            if (vm.SelectedPort is not null || portPicker.HasItems)
                throw new Exception("MIPEC port picker did not clear the selection when no ports were available");

            if (ButtonFor("Jog X +").IsEnabled) throw new Exception("Jog enabled while disconnected");
            if (!ButtonFor("PreviewPanel").IsEnabled || !ButtonFor("Diagnostics").IsEnabled)
                throw new Exception("Offline MIPEC entry points should be available while disconnected");
            if (ButtonFor("Connect").IsEnabled) throw new Exception("Live Connect was enabled without a port");

            portNames = ["COM4", "COM9"];
            Execute("RefreshPorts");
            portPicker.SelectedItem = "COM9";
            Execute("Connect");
            if (openedPort != "COM9" || vm.Connected || portPicker.IsEnabled || vm.CanChangeMode)
                throw new Exception("Live connection selected the wrong port or showed connected before a valid reply");
            var livePayload = new byte[52];
            livePayload[0x2C] = 1;
            livePayload[0x2E] = 1;
            reply.SetResult(new(0, 4, MipecState.Idle, 17, livePayload));
            WaitUntil(() => vm.Connected);
            if (vm.SimulatorConnected || vm.State != LocalizationService.Instance["MipecStateIdle"] || !vm.LiveVectorIndex.Contains("17"))
                throw new Exception("Live controller status was not shown separately from the simulator");
            if (vm.Cover != LocalizationService.Instance["MipecCoverOpen"])
                throw new Exception("Live cover was not decoded from the accepted sample");
            if (!ButtonFor("LiveCalibration").IsEnabled)
                throw new Exception("Rack calibration is unavailable in live mode");
            if (LogicalChildren(view).OfType<ButtonBase>().Any(button =>
                Equals(button.CommandParameter, "LiveConfirmTool") || Equals(button.CommandParameter, "LiveClearTool")))
                throw new Exception("Physical tool confirmation must not be offered without hardware feedback");
            if (!string.IsNullOrEmpty(vm.Collet) || !string.IsNullOrEmpty(vm.Tool) || vm.CanStartPanelSimulation)
                throw new Exception("Live mode inferred tool or collet feedback or enabled simulation");
            var subsequentPayload = (byte[])livePayload.Clone();
            subsequentPayload[0x2E] = 0;
            liveProgress!.Report(new(0, 4, MipecState.Idle, 17, subsequentPayload));
            Render();
            foreach (var action in new[] { "Reference", "Reference Z", "Jog X +", "SpindleOn", "SpindleOff",
                "Open", "Close", "Lubricate", "Take", "Return", "Change", "Start", "Stop" })
                if (ButtonFor(action).IsEnabled) throw new Exception($"Live read-only mode enabled {action}");
            _ = new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
            var assembly = typeof(MipecViewModel).Assembly;
            var diagnostics = assembly.GetType("GerberPanelizer.App.MipecDiagnosticsWindow", throwOnError: true)!;
            var log = typeof(MipecViewModel).GetField("diagnostics", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm);
            var diagnosticWindow = (Window)Activator.CreateInstance(diagnostics, owner, log, vm)!;
            if (diagnosticWindow.Title != LocalizationService.Instance["MipecDiagnostics"])
                throw new Exception("MIPEC diagnostics window failed to initialize");
            diagnosticWindow.Show();
            var diagnosticGrid = LogicalChildren(diagnosticWindow).OfType<DataGrid>().Single();
            var readController = LogicalChildren(diagnosticWindow).OfType<Button>().Single(button => Equals(button.CommandParameter, "LiveReadouts"));
            if (!ReferenceEquals(readController.Command, vm.ActionCommand) ||
                LogicalChildren(view).OfType<Button>().Any(button => Equals(button.CommandParameter, "LiveReadouts")))
                throw new Exception("Controller read action must live in the unified diagnostic window");
            if (!diagnosticGrid.Items.Cast<object>().Any(row => Equals(row.GetType().GetProperty("Event")!.GetValue(row), LocalizationService.Instance["MipecCover"])))
                throw new Exception("Unified diagnostics omitted safety status");
            var beforeDiagnostic = diagnosticGrid.Items.Count;
            liveProgress!.Report(new(0, 9, MipecState.NoAir, 18, new byte[52]));
            WaitUntil(() => diagnosticGrid.Items.Count > beforeDiagnostic);
            var diagnosticRow = diagnosticGrid.Items[diagnosticGrid.Items.Count - 1];
            var diagnosticEvent = (string)diagnosticRow.GetType().GetProperty("Event")!.GetValue(diagnosticRow)!;
            if (!diagnosticEvent.Contains(LocalizationService.Instance["MipecStateNoAir"]) ||
                vm.Cover != LocalizationService.Instance["MipecCoverUnconfirmed"])
                throw new Exception("Live state transition or unconfirmed cover did not reach diagnostics");
            var diagnosticTime = (string)diagnosticRow.GetType().GetProperty("Time")!.GetValue(diagnosticRow)!;
            if (!DateTimeOffset.TryParseExact(diagnosticTime, "yyyy-MM-dd HH:mm:ss.fff zzz",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var diagnosticDate) ||
                Math.Abs((diagnosticDate - DateTimeOffset.Now).TotalSeconds) > 15)
                throw new Exception("MIPEC diagnostics lost the actual date, milliseconds or time zone");
            var relativeTime = diagnostics.GetMethod("FormatTime", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [TimeSpan.FromDays(2) + TimeSpan.FromMilliseconds(3723004)]);
            if (!Equals(relativeTime, "2.01:02:03.004"))
                throw new Exception("Relative replay timing must retain days and milliseconds");
            var livePlanner = assembly.GetType("GerberPanelizer.App.MipecPlanWindow", throwOnError: true)!;
            var livePlanWindow = (Window)Activator.CreateInstance(livePlanner, owner, Array.Empty<BoardPlacement>(),
                vm.Tools, vm, configuration.MipecMachiningProfile())!;
            livePlanWindow.Show();
            var productionButton = LogicalChildren(livePlanWindow).OfType<Button>().Single(button =>
                Equals(button.Content, LocalizationService.Instance["MipecStartProduction"]));
            if (productionButton.Visibility != Visibility.Visible || productionButton.IsEnabled ||
                !LogicalChildren(livePlanWindow).OfType<TextBlock>().Any(block => block.Text == LocalizationService.Instance["MipecProductionUnavailable"]))
                throw new Exception("Connected live job must explain unavailable physical production without offering simulation");
            livePlanWindow.Close();
            diagnosticWindow.Close();
            if (vm.ControllerStatusVisibility != Visibility.Visible || vm.SimulatorStatusVisibility != Visibility.Collapsed)
                throw new Exception("Live status showed undocumented simulator-only fields");
            vm.ApplySimulatorPreference(true);
            if (vm.UseSimulator) throw new Exception("Simulator preference changed an open session");
            Execute("Disconnect");
            WaitUntil(() => vm.CanChangeMode);
            if (vm.Connected || vm.LiveVectorIndex.Length != 0 || vm.Cover != LocalizationService.Instance["MipecCoverUnconfirmed"])
                throw new Exception("Disconnect did not clear the live status");
            if (!vm.UseSimulator || vm.HardwareControlsVisibility != Visibility.Collapsed)
                throw new Exception("The saved simulator mode was not applied after disconnecting");
            vm.UseSimulator = false;
            Render();

            reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Execute("Connect");
            reply.SetException(new TimeoutException());
            WaitUntil(() => vm.CanChangeMode);
            if (vm.Connected || vm.Status != LocalizationService.Instance["MipecLiveNoReply"])
                throw new Exception("Live timeout did not clear communication and show the error");

            vm.UseSimulator = true;
            faultDiagnostics = (Window)Activator.CreateInstance(diagnostics, owner, log, vm)!;
            faultDiagnostics.Show();
            Render();
            foreach (var language in new[] { "cs", "en", "de", "fr" })
            {
                LocalizationService.Instance.SetLanguage(language);
                Render();
                CheckWrappedCaption("Fault Emergency");
            }
            Execute("Connect");
            if (vm.SimulatorStatusVisibility != Visibility.Visible)
                throw new Exception("Connected simulator must show its named status fields");
            if (!Equals(ButtonFor("Connect").Content, LocalizationService.Instance["WegstrUsbConnected"]))
                throw new Exception("MIPEC simulator did not show the shared USB connection label");
            if (vm.MagazinePositions[0].Occupancy != MipecOccupancy.Occupied ||
                vm.MagazinePositions[11].Occupancy != MipecOccupancy.Empty)
                throw new Exception("MIPEC magazine did not show occupied and empty positions");
            if (ButtonFor("Jog X +").IsEnabled) throw new Exception("Jog enabled before referencing");
            Execute("Reference Z");
            if (vm.ReferenceProgressVisibility != Visibility.Visible || ButtonFor("Jog X +").IsEnabled)
                throw new Exception("Simulated Z reference did not show progress and block jog");
            WaitUntil(() => vm.ReferenceProgressVisibility == Visibility.Collapsed);
            if (ButtonFor("Jog X +").IsEnabled) throw new Exception("Z reference incorrectly enabled XYZ jog");
            Execute("Reference");
            WaitUntil(() => ButtonFor("Jog X +").IsEnabled);
            if (!vm.ReferenceResult.Contains(LocalizationService.Instance["MipecReferenceCompleted"]))
                throw new Exception("Simulated all-axis reference did not report completion");
            if (!ButtonFor("SpindleOn").IsEnabled)
                throw new Exception("The simulator must offer tool loading when the operator starts an empty spindle");
            var jogButtons = LogicalChildren(view).OfType<RepeatButton>().ToArray();
            if (jogButtons.Length != 6 || jogButtons.Any(button => button.ClickMode != ClickMode.Press || button.Delay < button.Interval))
                throw new Exception("All six MIPEC jog axes must repeat while pressed");
            Execute("Jog X +");
            if (vm.X != 1d.ToString("F3")) throw new Exception("Simulated jog did not update the coordinate");
            Execute("Jog X +");
            Execute("Jog Y +");
            Execute("Jog Z -");
            var beforeReturn = (vm.X, vm.Y, vm.Z);
            vm.ActionCommand.Execute("GoToZero");
            if ((vm.X, vm.Y, vm.Z) != beforeReturn || ButtonFor("Jog X +").IsEnabled || !ButtonFor("Stop").IsEnabled)
                throw new Exception("MIPEC return must begin without teleporting and block competing moves");
            WaitUntil(() => vm.Z != beforeReturn.Z);
            WaitUntil(() => vm.Status == LocalizationService.Instance["WegstrStatusReturnedZero"]);
            var zero = 0d.ToString("F3");
            if ((vm.X, vm.Y, vm.Z) != (zero, zero, zero)) throw new Exception("MIPEC return did not reach XYZ work zero");
            magazine.SelectedIndex = 11;
            Render();
            if (vm.SelectedSlot != 11 || ButtonFor("Take").IsEnabled)
                throw new Exception("Selecting the empty MIPEC position did not update tool actions");
            magazine.SelectedIndex = 0;
            Render();
            Execute("Take");
            if (magazine.SelectedIndex != 0 || vm.MagazinePositions[0].Occupancy != MipecOccupancy.Empty)
                throw new Exception("Taking the tool did not clear the selected magazine position");
            CheckCardAlignment();
            if (vm.Spindle != LocalizationService.Instance["MipecSpindleStopped"])
                throw new Exception("Spindle did not show an explicit Off state");
            Execute("SpindleOn");
            if (vm.Spindle != LocalizationService.Instance["MipecSpindleRunning"])
                throw new Exception("Spindle did not show an explicit On state");
            Execute("SpindleOff");
            Execute("Release");
            if (vm.Collet != LocalizationService.Instance["MipecColletOpen"] || vm.MagazinePositions[0].Occupancy != MipecOccupancy.Empty)
                throw new Exception("Manual release did not leave the collet open and rack slot empty");
            allowConfirmation = false;
            Execute("RestoreTool");
            if (vm.MagazinePositions[0].Occupancy != MipecOccupancy.Empty)
                throw new Exception("Declining manual placement changed the inventory");
            allowConfirmation = true;
            Execute("RestoreTool");
            if (vm.MagazinePositions[0].Occupancy != MipecOccupancy.Occupied || vm.Collet != LocalizationService.Instance["MipecColletOpen"])
                throw new Exception("Manual placement did not restore the assigned slot independently from the collet");
            Execute("Close");
            Execute("Take");
            var internalSimulator = (MipecSimulator)typeof(MipecViewModel).GetField("simulator", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
            confirmations.Clear();
            allowConfirmation = false;
            Execute("Lubricate");
            if (internalSimulator.IsLubricating || vm.Spindle != LocalizationService.Instance["MipecSpindleStopped"])
                throw new Exception("Declining the lubrication start changed spindle state");
            allowConfirmation = true;
            confirmations.Clear();
            Execute("Lubricate");
            if (confirmations.Count != 1 || !confirmations[0].Contains("T1") || !confirmations[0].Contains("01:50") ||
                !vm.LubricationStatus.Contains("1/9") || !vm.LubricationStatus.Contains("25"))
                throw new Exception("Lubrication repeated the known-tool question or omitted stage and countdown information");
            internalSimulator.AdvanceLubrication(TimeSpan.FromSeconds(40));
            Render();
            if (vm.Spindle != LocalizationService.Instance["MipecSpindleStopped"] || !vm.LubricationStatus.Contains("4/9") ||
                vm.LubricationProgress is < 30 or > 40 || ButtonFor("Jog X +").IsEnabled)
                throw new Exception("Lubrication pause did not show spindle Off and keep movement blocked");
            CheckCardAlignment();
            Execute("Stop");
            if (vm.LubricationStatus != LocalizationService.Instance["MipecLubricationInterrupted"])
                throw new Exception("STOP did not interrupt lubrication");
            Execute("Lubricate");
            internalSimulator.AdvanceLubrication(TimeSpan.FromMinutes(2));
            Render();
            if (vm.LubricationStatus != LocalizationService.Instance["MipecLubricationCompleted"] || vm.LubricationProgress != 100 ||
                vm.Spindle != LocalizationService.Instance["MipecSpindleStopped"])
                throw new Exception("Completed lubrication did not reach 100% with the spindle off");
            CheckCardAlignment();
            if (LogicalChildren(view).OfType<ButtonBase>().Any(button => Equals(button.CommandParameter, "Prepare")) || ButtonFor("Start").IsEnabled)
                throw new Exception("The MIPEC demo job is still available");
            Execute("Fault Cover");
            if (ButtonFor("Start").IsEnabled || ButtonFor("Jog X +").IsEnabled)
                throw new Exception("Cover fault failed to block movement");
            Execute("Disconnect");
            if (vm.MagazinePositions.Any(position => position.Occupancy != MipecOccupancy.Unknown))
                throw new Exception("Disconnected MIPEC must not show simulated occupancy");
            var jogStep = LogicalChildren(view).OfType<ComboBox>().Single(box => box.Items.Count == 4 &&
                box.Items[0] is ComboBoxItem { Content: "0.01 mm" });
            if (jogStep.ActualWidth > 120 || vm.MagazinePositions[0].Kind != MipecToolKind.Drill)
                throw new Exception("MIPEC step size or tool kind badge did not propagate");

            var planner = assembly.GetType("GerberPanelizer.App.MipecPlanWindow", throwOnError: true)!;
            const string drill = "M48\nMETRIC,TZ,000.000\nT1C0.800\nT2C1.000\n%\nT1\nX2000Y1000\nT2\nX3000Y2000\nM30\n";
            const string outline = "%MOMM*%\n%FSLAX34Y34*%\n%ADD10C,0.200*%\nD10*X0Y0D02*X100000Y0D01*X100000Y50000D01*X0Y50000D01*X0Y0D01*M02*";
            var bounds = new PcbBounds(0, 0, 10, 5);
            var board = new ImportedBoard("mipec-smoke", "Test", [
                new("drill.drl", "", ManufacturingLayerKind.Drill, FileFormat.Excellon, drill, bounds, []),
                new("outline.gko", "", ManufacturingLayerKind.Profile, FileFormat.Gerber, outline, bounds, []),
            ], bounds);
            var planWindow = (Window)Activator.CreateInstance(planner, owner,
                new[] { new BoardPlacement(board, new PcbPoint(3, 5)) }, vm.Tools,
                vm, configuration.MipecMachiningProfile())!;
            if (planWindow.Title != LocalizationService.Instance["MipecPanelJobPreview"])
                throw new Exception("Offline panel preview window failed to initialize");
            planWindow.Show();
            var planGrid = LogicalChildren(planWindow).OfType<DataGrid>().Single();
            WaitUntil(() => planGrid.Items.Count == 3);
            var startSimulation = LogicalChildren(planWindow).OfType<Button>().Single(button =>
                Equals(button.Content, LocalizationService.Instance["MipecStartProduction"]));
            if (startSimulation.IsEnabled || startSimulation.Visibility != Visibility.Collapsed) throw new Exception("Panel simulation was available with an unassigned operation");
            planGrid.UpdateLayout();
            for (var index = 0; index < 2; index++)
            {
                var row = planGrid.Items[index];
                var selector = VisualChildren(planGrid).OfType<ComboBox>().Single(box => ReferenceEquals(box.DataContext, row));
                if (!selector.IsEnabled) throw new Exception("MIPEC preview tool selection is disabled");
                selector.SetCurrentValue(Selector.SelectedItemProperty, selector.Items[2]);
                Render();
                var slot = row.GetType().GetProperty("Slot")?.GetValue(row);
                if (!ReferenceEquals(row, planGrid.Items[index]) || !Equals(slot, "1"))
                    throw new Exception($"MIPEC preview row {index + 1} has slot {slot} after selecting {selector.SelectedItem}.");
            }
            var mismatch = string.Format(LocalizationService.Instance["MipecDrillDiameterMismatch"], 0.8, 1.0);
            var secondHole = planGrid.Items[1];
            var check = secondHole.GetType().GetProperty("Check")?.GetValue(secondHole) as string;
            if (check?.Contains(mismatch) != true) throw new Exception("Manual drill substitution did not warn about diameter");
            var omitted = planGrid.Items[2];
            if (!Equals(omitted.GetType().GetProperty("Check")?.GetValue(omitted), LocalizationService.Instance["MipecPlanSkipOperation"]))
                throw new Exception("Outline was not explicitly marked as skipped");
            if (startSimulation.IsEnabled || startSimulation.Visibility != Visibility.Collapsed || vm.Connected ||
                vm.CanStartPanelSimulation || !LogicalChildren(planWindow).OfType<TextBlock>()
                    .Any(block => block.Text == LocalizationService.Instance["MipecConnectBeforeJob"]))
                throw new Exception("Assigned tools must not enable an offline job or connect a simulator");
            var assignedDrill = MipecPanelPlanner.AssignTools(MipecPanelPlanner.ReadGeometry(
                [new BoardPlacement(board, new PcbPoint(3, 5))]), vm.Tools);
            var standalonePlan = MipecPanelSimulation.Build(assignedDrill with
                { Operations = assignedDrill.Operations.Take(1).ToArray() });
            vm.UseSimulator = false;
            if (vm.StartPanelSimulation(standalonePlan) is null || vm.UseSimulator || vm.Connected)
                throw new Exception("Direct job start implicitly selected or connected simulation");
            vm.UseSimulator = true;
            if (vm.StartPanelSimulation(standalonePlan) is null || vm.Connected || startSimulation.IsEnabled)
                throw new Exception("Checking Simulator without connecting it enabled job start");
            Execute("Connect");
            Render();
            if (!startSimulation.IsEnabled || startSimulation.Visibility != Visibility.Visible ||
                !Equals(startSimulation.Content, LocalizationService.Instance["MipecStartPanelSimulation"]))
                throw new Exception("Explicit simulator connection did not enable the assigned job");
            Execute("Disconnect");
            Render();
            if (startSimulation.IsEnabled || startSimulation.Visibility != Visibility.Collapsed ||
                vm.StartPanelSimulation(standalonePlan) is null || vm.Connected)
                throw new Exception("Disconnect did not invalidate a prepared job");
            Execute("Connect");
            Render();
            startSimulation.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, startSimulation));
            WaitUntil(() => vm.IsPanelSimulationOpen);
            WaitUntil(() => vm.PanelFrame is { Phase: MipecPanelPhase.Pickup } &&
                vm.Collet == LocalizationService.Instance["MipecColletOpen"]);
            vm.ActionCommand.Execute("Pause");
            if (!vm.CanResumePanelSimulation) throw new Exception("Panel simulation pause is unavailable");
            WaitUntil(() => vm.ElapsedTime != "00:00:00");
            vm.ActionCommand.Execute("Start");
            WaitUntil(() => vm.PanelFrame is { Phase: MipecPanelPhase.Machining, Position: { X: 6, Y: 7, Z: < 0 } });
            WaitUntil(() => vm.PanelFrame is { Phase: MipecPanelPhase.Return });
            if (!vm.IsPanelSimulationOpen || vm.Progress >= 100)
                throw new Exception("MIPEC reported completion before the return sequence");
            WaitUntil(() => !vm.IsPanelSimulationOpen);
            if (!vm.IsPanelSimulationCompleted || vm.MagazinePositions[0].Occupancy != MipecOccupancy.Occupied ||
                vm.Progress != 100 || vm.ElapsedTime == "00:00:00")
                throw new Exception("Completed MIPEC simulation lost progress or elapsed time");
            vm.ActionCommand.Execute("Disconnect");

            faultDiagnostics.Close();
            faultDiagnostics = null;

            // Tool lists contain only compatible kinds, including for milling rows.
            MipecTool[] mixedTools = [vm.Tools[0], new(2, "Smoke mill", "Mill", 1, 30, 0, "", 2), new(3, "Smoke engraver", "Engraver", .2, 30, 0, "", 3)];
            var filterWindow = (Window)Activator.CreateInstance(planner, owner,
                new[] { new BoardPlacement(board, new PcbPoint(3, 5)) }, mixedTools, vm, configuration.MipecMachiningProfile())!;
            filterWindow.Show();
            var filterGrid = LogicalChildren(filterWindow).OfType<DataGrid>().Single();
            WaitUntil(() => filterGrid.Items.Count == 3);
            filterGrid.UpdateLayout();
            for (var index = 0; index < filterGrid.Items.Count; index++)
            {
                var row = filterGrid.Items[index];
                var choices = (System.Collections.IEnumerable)row.GetType().GetProperty("Choices")!.GetValue(row)!;
                var numbers = choices.Cast<object>().Select(choice => (int?)choice.GetType().GetProperty("Number")!.GetValue(choice)).Where(number => number.HasValue).ToArray();
                if (!numbers.SequenceEqual(index < 2 ? new int?[] { 1 } : new int?[] { 2 }))
                    throw new Exception("Job selector offered an incompatible tool kind");
            }
            filterWindow.Close();

            var calibrationType = assembly.GetType("GerberPanelizer.App.MipecCalibrationWindow", true)!;
            var calibrationWindow = (Window)Activator.CreateInstance(calibrationType, owner, MipecMagazineCalibration.CreateDefault(), path + ".calibration")!;
            var coordinateFields = LogicalChildren(calibrationWindow).OfType<TextBox>().ToArray();
            if (coordinateFields.Length != 48 || !coordinateFields.All(field => !string.IsNullOrWhiteSpace(field.Text)))
                throw new Exception("Default rack calibration did not fill all 12 positions");
            coordinateFields[0].Text = "99";
            var defaultsButton = LogicalChildren(calibrationWindow).OfType<Button>().Single(button => Equals(button.Content, LocalizationService.Instance["MipecCalibrationDefaults"]));
            defaultsButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if (!GerberPanelizer.Core.Formatting.FlexibleDoubleParser.TryParse(coordinateFields[0].Text, out var firstX) || firstX != 5.968)
                throw new Exception("Restore defaults did not reset the edited rack position");
            calibrationWindow.Close();

            var updaterType = assembly.GetType("GerberPanelizer.App.UpdateAvailableWindow", true)!;
            foreach (var language in new[] { "cs", "en", "de", "fr" })
            {
                LocalizationService.Instance.SetLanguage(language);
                foreach (var hasInstaller in new[] { true, false })
                {
                    const string changes = "## Changes\n\n- Tool compatibility fixed.\n<script>inert text</script>";
                    var updateOffer = (Window)Activator.CreateInstance(updaterType, new Version(0, 3, 22), hasInstaller, changes)!;
                    var notes = LogicalChildren(updateOffer).OfType<TextBox>().Single();
                    if (notes.Text != changes || !notes.IsReadOnly || notes.TextWrapping != TextWrapping.Wrap || updateOffer.ResizeMode != ResizeMode.CanResize)
                        throw new Exception("Update offer omitted or executed release notes instead of displaying selectable text");
                    updateOffer.Close();
                }
                var missingNotes = (Window)Activator.CreateInstance(updaterType, new Version(0, 3, 22), true, null)!;
                if (LogicalChildren(missingNotes).OfType<TextBox>().Single().Text != LocalizationService.Instance["UpdateNotesMissing"])
                    throw new Exception("Update offer omitted the missing-notes fallback");
                missingNotes.Close();
            }

            var editorType = assembly.GetType("GerberPanelizer.App.MipecToolEditor", throwOnError: true)!;
            var editor = (Window)Activator.CreateInstance(editorType, owner, vm.Tools[0])!;
            var typePicker = LogicalChildren(editor).OfType<ComboBox>().Single(box => box.IsEditable);
            Render();
            if (typePicker.Items.Count != 4 || typePicker.Text != LocalizationService.Instance["MipecToolKindDrill"])
                throw new Exception("The MIPEC type dropdown did not show the current translated type");
            editor.Close();

            var settings = new SettingsWindow(configuration);
            var settingsVm = (SettingsViewModel)settings.DataContext;
            settingsVm.MipecMaterialThicknessMm = 2.2;
            settingsVm.MipecSafeZMm = 4.5;
            settingsVm.MipecIsolationDepthMm = -0.12;
            settingsVm.MipecIsolationOffsetMm = 0.25;
            settingsVm.MipecOutlineDepthMm = -2.4;
            settingsVm.MipecDrillingDepthMm = -2.5;
            settingsVm.MipecMillingFeedMmPerMinute = 500;
            settingsVm.MipecPlungeFeedMmPerMinute = 250;
            var savedSettings = (AppSettings)typeof(SettingsViewModel).GetMethod("ToSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(settingsVm, null)!;
            var roundTrip = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(savedSettings))!;
            var restoredVm = new SettingsViewModel(roundTrip, new Window());
            var restoredSettings = (AppSettings)typeof(SettingsViewModel).GetMethod("ToSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(restoredVm, null)!;
            if (restoredSettings.MipecMachiningProfile() != new MipecMachiningProfile
                { MaterialThicknessMm = 2.2, SafeZMm = 4.5, IsolationDepthMm = -0.12, IsolationOffsetMm = 0.25,
                  OutlineDepthMm = -2.4, DrillingDepthMm = -2.5, MillingFeedMmPerMinute = 500, PlungeFeedMmPerMinute = 250 } ||
                restoredSettings.WegstrDrillingDepthMm != configuration.WegstrDrillingDepthMm)
                throw new Exception("MIPEC settings did not round-trip independently from Wegstr");
            var presets = settingsVm.WorkAreaPresets;
            if (!presets.Any(p => p.Name == WorkAreaPreset.WegstrName && !p.IsEditable && p.WidthMm == 140 && p.HeightMm == 200) ||
                !presets.Any(p => p.Name == WorkAreaPreset.MipecName && !p.IsEditable && p.WidthMm == 220 && p.HeightMm == 150) ||
                !presets.Any(p => p.IsEditable))
                throw new Exception("Fixed machine work areas or editable custom work areas are missing");
            var fixturePreview = new PanelPreviewControl
            {
                PanelWidthMm = 220, PanelHeightMm = 150, WorkspaceWidthMm = 220, WorkspaceHeightMm = 150,
                PanelPins = WorkAreaPreset.MipecPins,
            };
            fixturePreview.Measure(new Size(460, 320));
            fixturePreview.Arrange(new Rect(0, 0, 460, 320));
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(460, 320, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(fixturePreview);
            var pixels = new byte[460 * 320 * 4];
            bitmap.CopyPixels(pixels, 460 * 4, 0);
            var hasPinRed = Enumerable.Range(0, pixels.Length / 4)
                .Any(index => pixels[4 * index] == 27 && pixels[4 * index + 1] == 27 && pixels[4 * index + 2] == 153);
            if (!hasPinRed) throw new Exception("No fixture pin marker was rendered on the panel");
            var tabs = LogicalChildren(settings).OfType<TabItem>().ToArray();
            foreach (var (language, machineLabel) in new[]
                { ("cs", "Stroj MIPEC"), ("en", "MIPEC machine"), ("de", "MIPEC-Maschine"), ("fr", "Machine MIPEC") })
            {
                LocalizationService.Instance.SetLanguage(language);
                Render();
                if (tabs.Length != 3 || !Equals(tabs[1].Header, LocalizationService.Instance["WegstrMachine"]) ||
                    !Equals(tabs[2].Header, machineLabel))
                    throw new Exception($"Incorrect machine settings tabs in {language}");
                var checkbox = LogicalChildren(tabs[2]).OfType<CheckBox>().Single();
                if (!Equals(checkbox.Content, LocalizationService.Instance["WegstrSimulatorLabel"]))
                    throw new Exception($"Missing shared simulator checkbox in MIPEC settings in {language}");
                checkbox.SetCurrentValue(CheckBox.IsCheckedProperty, true);
                if (settings.DataContext is not SettingsViewModel { MipecUseSimulator: true })
                    throw new Exception("The MIPEC simulator checkbox did not update settings");
                var wegstrCheckbox = LogicalChildren(tabs[1]).OfType<CheckBox>().Single(box =>
                    Equals(box.Content, LocalizationService.Instance["WegstrSimulatorLabel"]));
                var wegstrInterval = LogicalChildren(tabs[1]).OfType<NumericInput>().Single(input =>
                    Equals(input.ToolTip, LocalizationService.Instance["WegstrSimulationIntervalHint"]));
                wegstrCheckbox.SetCurrentValue(CheckBox.IsCheckedProperty, true);
                wegstrInterval.SetCurrentValue(NumericInput.IntValueProperty, 85);
                if (settings.DataContext is not SettingsViewModel { WegstrUseSimulator: true, WegstrSimulationIntervalMs: 85 })
                    throw new Exception("The Wegstr simulator controls did not update settings");
            }
            var mipecInputs = LogicalChildren(tabs[2]).OfType<NumericInput>().ToArray();
            if (mipecInputs.Length != 9) throw new Exception("MIPEC machining settings fields are missing");
            var safeInput = mipecInputs.Single(input => Equals(input.ToolTip, LocalizationService.Instance["MachineSettingHintWegstrSafeZMm"]));
            safeInput.SetCurrentValue(NumericInput.DoubleValueProperty, 3.75);
            if (settingsVm.MipecSafeZMm != 3.75) throw new Exception("MIPEC safe Z editor is not bound to settings");
            var oldSettings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}");
            if (oldSettings?.MipecMachiningProfile().IsValid != true)
                throw new Exception("Legacy settings received invalid MIPEC machining defaults");
            if (oldSettings is not { WegstrUseSimulator: false, WegstrSimulationIntervalMs: 59 })
                throw new Exception("Legacy settings received incorrect Wegstr simulator defaults");
            owner.Close();
            Console.WriteLine("MIPEC WPF bindings, four languages, simulated controls, settings, and mocked live connection passed.");
            return 0;

            void Render()
            {
                view.Measure(new Size(1360, 710));
                view.Arrange(new Rect(0, 0, 1360, 710));
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            }

            ButtonBase ButtonFor(string parameter) => LogicalChildren(view).Concat(faultDiagnostics is null ? [] : LogicalChildren(faultDiagnostics)).OfType<ButtonBase>()
                .Single(button => Equals(button.CommandParameter, parameter));

            void CheckCardAlignment()
            {
                var spindle = (FrameworkElement)ButtonFor("SpindleOn");
                var collet = (FrameworkElement)ButtonFor("Open");
                if (Math.Abs(spindle.TranslatePoint(new Point(), view).Y - collet.TranslatePoint(new Point(), view).Y) > .5 ||
                    Math.Abs(spindle.ActualHeight - collet.ActualHeight) > .5)
                    throw new Exception("Spindle and collet primary buttons are not aligned");
                var lubrication = (FrameworkElement)ButtonFor("Lubricate");
                var release = (FrameworkElement)ButtonFor("Release");
                if (Math.Abs(lubrication.TranslatePoint(new Point(), view).Y - release.TranslatePoint(new Point(), view).Y) > .5 ||
                    Math.Abs(lubrication.ActualHeight - release.ActualHeight) > .5)
                    throw new Exception("Spindle and collet secondary buttons are not aligned");
                if (Math.Abs(((FrameworkElement)view.FindName("SpindleCard")).ActualHeight -
                    ((FrameworkElement)view.FindName("ColletCard")).ActualHeight) > .5)
                    throw new Exception("Spindle and collet card heights differ");
            }

            void CheckWrappedCaption(string parameter)
            {
                var button = ButtonFor(parameter);
                var caption = VisualChildren(button).OfType<TextBlock>().Single();
                var formatted = new FormattedText(caption.Text, System.Globalization.CultureInfo.CurrentCulture, caption.FlowDirection,
                    new Typeface(caption.FontFamily, caption.FontStyle, caption.FontWeight, caption.FontStretch), caption.FontSize,
                    Brushes.Black, VisualTreeHelper.GetDpi(caption).PixelsPerDip) { MaxTextWidth = caption.ActualWidth };
                if (caption.TextWrapping != TextWrapping.Wrap || caption.ActualWidth <= 0 || caption.ActualHeight + 1 < formatted.Height)
                    throw new Exception($"MIPEC button caption is clipped: {caption.Text}");
            }

            void Execute(string parameter)
            {
                var button = ButtonFor(parameter);
                if (!button.IsEnabled || button.Command is null || !button.Command.CanExecute(parameter))
                    throw new Exception($"MIPEC control unavailable: {parameter}");
                view.Dispatcher.Invoke(() => button.Command.Execute(parameter), DispatcherPriority.Normal);
                Render();
            }

            void WaitUntil(Func<bool> condition)
            {
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(3))
                {
                    Thread.Sleep(10);
                    Render();
                }
                if (!condition()) throw new TimeoutException("MIPEC UI state did not update");
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally { File.Delete(path); }
    }

    private static IEnumerable<DependencyObject> LogicalChildren(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in LogicalChildren(child)) yield return descendant;
        }
    }

    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in VisualChildren(child)) yield return descendant;
        }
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
