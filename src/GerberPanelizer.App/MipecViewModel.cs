using System.Collections.ObjectModel;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GerberPanelizer.Core.Formatting;
using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Panelization;
using Microsoft.Win32;

namespace GerberPanelizer.App;

public sealed class MipecViewModel : ObservableObject, IDisposable
{
    private readonly Window owner;
    private readonly Func<AppSettings> settings;
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer returnTimer;
    private readonly DispatcherTimer elapsedTimer;
    private readonly DispatcherTimer liveEvidenceTimer;
    private readonly MipecLiveToolEvidence liveTool = new();
    private readonly Stopwatch jobClock = new();
    private double progress;
    private readonly Func<IReadOnlyList<BoardPlacement>?>? panelForPreview;
    private readonly Func<bool>? panelSimulationAvailable;
    private readonly Func<bool>? validateMachine;
    private readonly Func<bool>? reserveMachine;
    private readonly Action? releaseMachine;
    private readonly Func<PcbSize>? panelWorkArea;
    private readonly Func<string[]> getPortNames;
    private readonly Func<string, IProgress<MipecRecordedStatus>, CancellationToken, Task>? monitorMachine;
    private int inspectionPending;
    private readonly ObservableCollection<MipecSessionDiagnostic> diagnostics = [];
    private readonly Stopwatch diagnosticClock = Stopwatch.StartNew();
    private MipecState? lastState;
    private string? lastBlock;
    private MipecReferenceRun? lastReference;
    private readonly MipecSimulator simulator = new();
    private readonly string libraryPath;
    private readonly string calibrationPath;
    private MipecToolLibrary library = new([]);
    private MipecTool? selectedTool;
    private IReadOnlyList<string> ports = [];
    private string? selectedPort;
    private string? status;
    private CancellationTokenSource? machineSession;
    private MipecRecordedStatus? liveStatus;
    private bool useSimulator;
    private bool? pendingSimulatorPreference;
    private bool disposed;
    private int selectedSlot;
    private int stepIndex = 2;
    private bool machineCoordinates;
    private bool libraryReadable = true;
    private static readonly double[] Steps = [0.01, 0.1, 1, 10];

    public MipecViewModel(Window owner, Func<AppSettings> settings, string? libraryPath = null,
        Func<IReadOnlyList<BoardPlacement>?>? panelForPreview = null, Func<string[]>? getPortNames = null,
        Func<string, IProgress<MipecRecordedStatus>, CancellationToken, Task>? monitorMachine = null,
        Func<bool>? panelSimulationAvailable = null, Func<PcbSize>? panelWorkArea = null,
        Func<bool>? validateMachine = null, Func<bool>? reserveMachine = null, Action? releaseMachine = null)
    {
        this.owner = owner;
        this.settings = settings;
        useSimulator = settings().MipecUseSimulator;
        this.panelForPreview = panelForPreview;
        this.panelSimulationAvailable = panelSimulationAvailable;
        this.panelWorkArea = panelWorkArea;
        this.validateMachine = validateMachine;
        this.reserveMachine = reserveMachine;
        this.releaseMachine = releaseMachine;
        this.getPortNames = getPortNames ?? ComPortDiscovery.GetNames;
        this.monitorMachine = monitorMachine;
        this.libraryPath = libraryPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GerberPanelizer", "mipec-tools.json");
        calibrationPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(this.libraryPath))!, "mipec-rack-calibration.json");
        liveEvidenceTimer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        liveEvidenceTimer.Tick += (_, _) =>
        {
            if (liveTool.Expire(diagnosticClock.Elapsed)) Refresh();
        };
        timer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(MipecSimulator.PanelTickMilliseconds) };
        timer.Tick += (_, _) => Run(MipecAction.Advance);
        elapsedTimer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        elapsedTimer.Tick += (_, _) => OnPropertyChanged(nameof(ElapsedTime));
        returnTimer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
        returnTimer.Tick += (_, _) =>
        {
            if (simulator.IsReferencing) simulator.AdvanceReference();
            else if (simulator.IsLubricating) simulator.AdvanceLubrication();
            else AdvanceReturnToZero();
        };
        ActionCommand = new(Perform, CanPerform);
        simulator.Changed += SimulatorChanged;
        LocalizationService.Instance.PropertyChanged += LanguageChanged;
        try
        {
            if (File.Exists(this.libraryPath)) library = MipecToolLibrary.Load(this.libraryPath);
        }
        catch (Exception exception) when (IsFileError(exception))
        {
            libraryReadable = false;
            ShowFileError(exception);
        }
        simulator.LoadLibrary(library);
        RefreshPorts();
    }

    public RelayCommand ActionCommand { get; }
    public event Action? PanelSimulationChanged;
    public bool IsPanelSimulationOpen => simulator.IsPanelSimulationOpen;
    public bool IsPanelSimulationCompleted => simulator.IsPanelSimulationCompleted;
    public MipecPanelFrame? PanelFrame => simulator.PanelFrame;
    public MipecPanelMagazine? PanelMagazine => simulator.PanelMagazine;
    public bool CanStartPanelSimulation => !disposed && libraryReadable && machineSession is null &&
        !simulator.IsReturningToZero && !simulator.IsLubricating &&
        Snapshot.State is MipecState.Unknown or MipecState.NotReferenced or MipecState.Idle &&
        (panelSimulationAvailable?.Invoke() ?? true);
    public bool CanPausePanelSimulation => IsPanelSimulationOpen && Snapshot.State == MipecState.Active;
    public bool CanResumePanelSimulation => IsPanelSimulationOpen && Snapshot.State == MipecState.Pause;
    public IReadOnlyList<string> Ports => ports;
    public string? SelectedPort
    {
        get => selectedPort;
        set { if (SetProperty(ref selectedPort, value)) ActionCommand.RaiseCanExecuteChanged(); }
    }

    public bool UseSimulator
    {
        get => useSimulator;
        set
        {
            if (!CanChangeMode || !SetProperty(ref useSimulator, value)) return;
            status = null;
            Refresh();
        }
    }

    public bool CanChangeMode => machineSession is null && !SimulatorConnected;
    public bool CanSelectPort => CanChangeMode && !UseSimulator;
    public Visibility HardwareControlsVisibility => UseSimulator ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SimulatorControlsVisibility => UseSimulator ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ControllerStatusVisibility => Connected ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DisconnectedStatusVisibility => Connected ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SimulatorStatusVisibility => SimulatorConnected ? Visibility.Visible : Visibility.Collapsed;
    public string DisconnectedStatus => L(status ?? "MipecNoStatus");
    public string ConnectionHint => L(UseSimulator ? "MipecSimulationHint" : "MipecLiveHint");

    public void ApplySimulatorPreference(bool enabled)
    {
        pendingSimulatorPreference = enabled;
        Refresh();
    }

    private void RefreshPorts()
    {
        var previous = SelectedPort;
        ports = getPortNames().OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        OnPropertyChanged(nameof(Ports));
        SelectedPort = ports.FirstOrDefault(name => StringComparer.OrdinalIgnoreCase.Equals(name, previous)) ?? ports.FirstOrDefault();
    }

    public IReadOnlyList<MipecTool> Tools => library.Tools;
    public MipecTool? SelectedTool
    {
        get => selectedTool;
        set { if (SetProperty(ref selectedTool, value)) ActionCommand.RaiseCanExecuteChanged(); }
    }

    public int StepIndex
    {
        get => stepIndex;
        set { if (SetProperty(ref stepIndex, Math.Clamp(value, 0, Steps.Length - 1))) Refresh(); }
    }

    public int SelectedSlot
    {
        get => selectedSlot;
        set { if (SetProperty(ref selectedSlot, value)) Refresh(); }
    }

    public IReadOnlyList<MipecMagazinePosition> MagazinePositions { get; } = Enumerable.Range(1, MipecToolLibrary.SlotCount)
        .Select(number => new MipecMagazinePosition(number)).ToArray();
    public bool SimulatorConnected => simulator.Snapshot.Connected;
    public bool Connected => SimulatorConnected || liveStatus is not null;
    public string ConnectionButtonText => L(Connected ? "WegstrUsbConnected" : "WegstrConnect");
    public string ConnectedLabel => Flag(Connected);
    public string LiveToolLabel => liveTool.ToolNumber is int number && liveTool.CanConfirm(diagnosticClock.Elapsed)
        ? string.Format(CultureInfo.CurrentCulture, L("MipecLiveToolConfirmed"), number)
        : L("MipecLiveToolUnknown");
    private MipecSnapshot Snapshot => simulator.Snapshot;
    public string State => simulator.IsReturningToZero ? L("MipecReturningToZero")
        : L($"MipecState{(UseSimulator ? Snapshot.State : liveStatus?.State ?? MipecState.Unknown)}");
    public string LiveVectorIndex => liveStatus is { } sample
        ? string.Format(CultureInfo.CurrentCulture, L("MipecLiveVectorIndex"), sample.VectorIndex) : string.Empty;
    public string LiveRawCoordinates => liveStatus?.RawPosition is { } p && liveStatus.State is not MipecState.NotReferenced and not MipecState.Referencing
        ? string.Format(CultureInfo.CurrentCulture, L("MipecLiveRawCoordinates"), p.X, p.Y, p.Z) : string.Empty;
    public string LiveRawIo => liveStatus is { } sample
        ? string.Format(CultureInfo.CurrentCulture, L("MipecLiveRawIo"), sample.InputBitmap, sample.OutputBitmap, sample.CoverCode)
        : string.Empty;
    public string Cover => SimulatorConnected ? Flag(Snapshot.CoverClosed) : L(CoverStatusKey(liveStatus));
    internal static string CoverStatusKey(MipecRecordedStatus? sample) =>
        sample?.CoverOpen == true ? "MipecCoverOpen" : "MipecCoverUnconfirmed";
    public Visibility ReferenceResultVisibility => UseSimulator && simulator.ReferenceRun is not null
        ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ReferenceProgressVisibility => simulator.IsReferencing ? Visibility.Visible : Visibility.Collapsed;
    public double ReferenceProgress => (simulator.ReferenceRun?.Progress ?? 0) * 100;
    public string ReferenceResult
    {
        get
        {
            if (simulator.ReferenceRun is not { } run) return string.Empty;
            var scope = L(run.ZOnly ? "MipecReferenceZ" : "MipecReferenceAll");
            var result = run.ResultKey switch
            {
                null => $"{L("MipecStateReferencing")} · {ReferenceProgress:N0}%",
                "MipecReferenceCompleted" or "MipecReferenceStopped" => L(run.ResultKey),
                _ => $"{L("MipecReferenceInterrupted")} · {L(run.ResultKey)}",
            };
            return $"{scope} · {result}";
        }
    }
    public string LubricationStatus => simulator.LubricationStatusKey is { } key ? L(key) : string.Empty;
    public Visibility LubricationStatusVisibility => UseSimulator && simulator.LubricationStatusKey is not null
        ? Visibility.Visible : Visibility.Collapsed;
    public string Air => Flag(Snapshot.AirAvailable);
    public string Referenced => Flag(Snapshot.Referenced);
    public string Collet => Snapshot.ColletClosed switch { true => L("MipecColletClosed"), false => L("MipecColletOpen"), null => L("MipecUnknown") };
    public string Spindle => Snapshot.Connected ? Flag(Snapshot.SpindleOn) : L("MipecUnknown");
    public string Tool => Snapshot.ToolState == MipecSpindleTool.Loaded ? $"T{Snapshot.ToolNumber}" : L($"MipecTool{Snapshot.ToolState}");
    public string X => Position(Snapshot.Position.X, Snapshot.Origin.X);
    public string Y => Position(Snapshot.Position.Y, Snapshot.Origin.Y);
    public string Z => Position(Snapshot.Position.Z, Snapshot.Origin.Z);
    public string CoordinateMode => L(machineCoordinates ? "MipecMachineCoordinates" : "MipecWorkCoordinates");
    public double Progress => progress;
    public string ElapsedTime
    {
        get
        {
            var elapsed = jobClock.Elapsed;
            return $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        }
    }
    public string Status => simulator.IsReturningToZero ? L("MipecReturningToZero") : status is { } key ? L(key) : UseSimulator
        ? L(simulator.Check(MipecAction.Jog, "X") ?? "MipecSimulationHint") : ConnectionHint;
    public string CoverFault => FaultLabel("MipecCover", MipecFault.Cover);
    public string AirFault => FaultLabel("MipecCompressedAir", MipecFault.Air);
    public string ReferenceFault => FaultLabel("MipecReferenced", MipecFault.Reference);
    public string EmergencyFault => FaultLabel("MipecStateEmergency", MipecFault.Emergency);

    private string FaultLabel(string key, MipecFault fault) => $"{L(key)} · {(simulator.HasFault(fault) ? L("MipecYes") : L("MipecNo"))}";
    private static string Flag(bool? value) => L(value switch { true => "MipecYes", false => "MipecNo", null => "MipecUnknown" });
    private string Position(double coordinate, double origin) => SimulatorConnected
        ? (machineCoordinates ? coordinate : coordinate - origin).ToString("F3", CultureInfo.CurrentCulture) : "—";

    private bool CanPerform(object? parameter)
    {
        if (disposed || parameter is not string key) return false;
        return key switch
        {
            "Connect" => CanChangeMode && (UseSimulator ? libraryReadable : !string.IsNullOrWhiteSpace(SelectedPort)),
            "Disconnect" => SimulatorConnected || machineSession is { IsCancellationRequested: false },
            "Coordinates" or "Rapid" => SimulatorConnected,
            "AddTool" => CanChangeMode && libraryReadable,
            "EditTool" or "DeleteTool" => CanChangeMode && SelectedTool is not null,
            "ImportTools" => CanChangeMode,
            "ExportTools" => libraryReadable,
            "Diagnostics" => true,
            "LiveReadouts" => !UseSimulator && liveStatus is not null && monitorMachine is null &&
                machineSession is { IsCancellationRequested: false } && Volatile.Read(ref inspectionPending) == 0,
            "LiveConfirmTool" => !UseSimulator && SelectedTool is not null && liveTool.CanConfirm(diagnosticClock.Elapsed),
            "LiveClearTool" => !UseSimulator && liveTool.ToolNumber.HasValue,
            "LiveCalibration" => !UseSimulator,
            "RefreshPorts" => CanSelectPort,
            "PreviewPanel" => panelForPreview is not null,
            "SpindleOn" => UseSimulator && SimulatorConnected &&
                (simulator.Check(MipecAction.SpindleOn) is null ||
                 Snapshot.ToolState == MipecSpindleTool.Empty && simulator.Check(MipecAction.Jog, "Z") is null),
            "Lubricate" => UseSimulator && SimulatorConnected && !Snapshot.SpindleOn &&
                simulator.Check(MipecAction.Jog, "Z") is null,
            _ when key.StartsWith("Fault ", StringComparison.Ordinal) => SimulatorConnected,
            _ => UseSimulator && SimulatorConnected && ParseAction(key, out var action, out var axis, out var delta) &&
                (action != MipecAction.GoToZero || Snapshot.Position != Snapshot.Origin) &&
                simulator.Check(action, axis, delta, SelectedSlot + 1) is null,
        };
    }

    private void Perform(object? parameter)
    {
        if (parameter is not string key || !CanPerform(key)) return;
        if (key == "Connect" && reserveMachine?.Invoke() == false) return;
        if (ParseAction(key, out var action, out var axis, out var delta))
        {
            if (action == MipecAction.SpindleOn && Snapshot.ToolState == MipecSpindleTool.Empty &&
                !OfferSimulatorTool(L("MipecSpindleOn"))) return;
            Run(action, axis, delta);
            return;
        }
        if (CanChangeMode || UseSimulator) status = null;
        switch (key)
        {
            case "Connect" when !UseSimulator: _ = MonitorMachineAsync(SelectedPort!); break;
            case "Connect":
                status = null;
                jobClock.Reset();
                progress = 0;
                StepIndex = settings().MipecStepIndex;
                simulator.Connect();
                break;
            case "Disconnect" when machineSession is not null:
                liveStatus = null;
                liveTool.Reset();
                status = "MipecLiveDisconnecting";
                machineSession.Cancel();
                break;
            case "Disconnect":
                simulator.Disconnect();
                releaseMachine?.Invoke();
                break;
            case "RefreshPorts": RefreshPorts(); break;
            case "Coordinates": machineCoordinates = !machineCoordinates; break;
            case "Lubricate": LubricateSpindle(); break;
            case "Rapid": StepIndex = Steps.Length - 1; break;
            case "AddTool": EditTool(null); break;
            case "EditTool": EditTool(SelectedTool); break;
            case "DeleteTool":
                if (SelectedTool is { } tool && Confirm("MipecConfirmDeleteTool")) SaveLibrary(library.Remove(tool.Number));
                break;
            case "ImportTools": ImportTools(); break;
            case "ExportTools": ExportTools(); break;
            case "Diagnostics": new MipecDiagnosticsWindow(owner, diagnostics).ShowDialog(); break;
            case "LiveReadouts": Volatile.Write(ref inspectionPending, 1); break;
            case "LiveConfirmTool": ConfirmLiveTool(); break;
            case "LiveClearTool": liveTool.Clear(); break;
            case "LiveCalibration": EditLiveCalibration(); break;
            case "PreviewPanel":
                if (validateMachine?.Invoke() == false) break;
                if (panelForPreview?.Invoke() is { } placements)
                    new MipecPlanWindow(owner, placements, Tools, () => CanStartPanelSimulation, StartPanelSimulation).ShowDialog();
                else
                    MessageBox.Show(owner, L("MipecPanelUnavailable"), L("MipecPanelJobPreview"), MessageBoxButton.OK, MessageBoxImage.Warning);
                break;
            default:
                if (key.StartsWith("Fault ", StringComparison.Ordinal) && Enum.TryParse<MipecFault>(key[6..], out var fault))
                    simulator.ToggleFault(fault);
                break;
        }
        Refresh();
    }

    public string? StartPanelSimulation(MipecPanelSimulation plan)
    {
        if (validateMachine?.Invoke() == false || !CanStartPanelSimulation) return "MipecPanelSimulationUnavailable";
        if (!SimulatorConnected)
        {
            UseSimulator = true;
            Perform("Connect");
            if (!SimulatorConnected) return "MipecPanelSimulationUnavailable";
        }
        if (Snapshot.Referenced != true && simulator.Execute(MipecAction.Reference) is { } referenceError)
            return referenceError;
        if (simulator.PreparePanelSimulation(plan, settings().MipecSimulationTickMs, panelWorkArea?.Invoke()) is { } preparationError)
            return preparationError;
        jobClock.Reset();
        return simulator.Execute(MipecAction.Start);
    }

    private void LubricateSpindle()
    {
        var title = L("MipecLubricate");
        if (Snapshot.ToolNumber is int current)
        {
            if (!ConfirmStep("MipecLubricationConfirmTool", current)) return;
        }
        else if (!OfferSimulatorTool(title)) return;

        if (Snapshot.ToolNumber is int loaded && ConfirmStep("MipecLubricationConfirmStart", loaded) &&
            simulator.StartLubrication() is { } reason)
            ShowSpindleError(title, reason);

        bool ConfirmStep(string key, int number) => MessageBox.Show(owner, string.Format(L(key), number), title,
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    }

    private bool OfferSimulatorTool(string title)
    {
        var candidate = simulator.Slots.FirstOrDefault(slot => slot.Occupancy == MipecOccupancy.Occupied);
        if (candidate?.Assignment is not { } tool)
        {
            ShowSpindleError(title, "MipecLubricationNoTool");
            return false;
        }
        if (MessageBox.Show(owner, string.Format(L("MipecLubricationLoadTool"), tool.Number), title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return false;
        if (simulator.Execute(MipecAction.Take, slot: candidate.Position) is not { } reason) return true;
        ShowSpindleError(title, reason);
        return false;
    }

    private void ShowSpindleError(string title, string reason)
    {
        AddDiagnostic(reason);
        MessageBox.Show(owner, L(reason), title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ConfirmLiveTool()
    {
        if (SelectedTool is not { } tool) return;
        var revision = liveTool.Revision;
        var confirmation = string.Format(CultureInfo.CurrentCulture, L("MipecLiveToolPrompt"), tool.Number, tool.Name);
        if (MessageBox.Show(owner, confirmation, L("MipecLiveConfirmTool"), MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!liveTool.Confirm(tool.Number, revision, diagnosticClock.Elapsed))
            MessageBox.Show(owner, L("MipecLiveToolStateChanged"), L("MipecLiveConfirmTool"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void EditLiveCalibration()
    {
        try
        {
            MipecMagazineCalibration calibration;
            try { calibration = MipecMagazineCalibration.Load(calibrationPath); }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                calibration = new([]);
            }
            new MipecCalibrationWindow(owner, calibration, calibrationPath).ShowDialog();
        }
        catch (Exception exception) when (IsFileError(exception))
        {
            AppLog.Warning("MIPEC rack calibration could not be opened.", exception);
            MessageBox.Show(owner, L("MipecLiveCalibrationFileError"), L("MipecLiveCalibration"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task MonitorMachineAsync(string port)
    {
        using var session = new CancellationTokenSource();
        machineSession = session;
        Volatile.Write(ref inspectionPending, 0);
        liveTool.Reset();
        liveEvidenceTimer.Start();
        status = "MipecLiveConnecting";
        Refresh();
        var progress = new Progress<MipecRecordedStatus>(sample =>
        {
            if (disposed || !ReferenceEquals(machineSession, session) || session.IsCancellationRequested) return;
            if (liveStatus is not { } previous || previous.StateCode != sample.StateCode ||
                previous.CoverOpen != sample.CoverOpen || previous.OutputBitmap != sample.OutputBitmap)
                AppendDiagnostic(new(diagnosticClock.Elapsed, sample.State,
                    liveStatus is null ? "MipecLiveConnected" : "MipecReplayStableStatus",
                    IsLive: true, Sample: sample, PreviousState: liveStatus?.State));
            liveStatus = sample;
            liveTool.Observe(sample, diagnosticClock.Elapsed);
            status = "MipecLiveConnected";
            Refresh();
        });

        try
        {
            if (monitorMachine is not null)
            {
                await monitorMachine(port, progress, session.Token);
            }
            else
            {
                var wire = new Progress<MipecWireEvent>(frame =>
                {
                    if (disposed || !ReferenceEquals(machineSession, session)) return;
                    AppendDiagnostic(new(diagnosticClock.Elapsed, null, "MipecLiveSource", IsLive: true, Wire: frame));
                });
                await MipecStatusConnection.MonitorAsync(port, progress, wire,
                    () => Interlocked.Exchange(ref inspectionPending, 0) != 0, session.Token);
            }
            status = "MipecLiveDisconnected";
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            status = "MipecLiveDisconnected";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or InvalidDataException or TimeoutException)
        {
            AppLog.Warning($"MIPEC status connection on {port} closed.", exception);
            status = exception is TimeoutException or InvalidDataException ? "MipecLiveNoReply" : "MipecLiveError";
        }
        finally
        {
            liveStatus = null;
            liveTool.Reset();
            liveEvidenceTimer.Stop();
            machineSession = null;
            releaseMachine?.Invoke();
            if (!disposed)
            {
                AppendDiagnostic(new(diagnosticClock.Elapsed, null, status ?? "MipecLiveDisconnected", IsLive: true));
                Refresh();
            }
        }
    }

    private bool ParseAction(string key, out MipecAction action, out string? axis, out double delta)
    {
        var parts = key.Split(' ');
        axis = parts.Length > 1 ? parts[1] : null;
        delta = parts.Length > 2 && parts[2] == "-" ? -Steps[StepIndex] : Steps[StepIndex];
        return Enum.TryParse(parts[0], out action) && Enum.IsDefined(action);
    }

    private void Run(MipecAction action, string? axis = null, double delta = 0)
    {
        var stopsReturn = action == MipecAction.Stop && simulator.IsReturningToZero;
        var wasPanelSimulating = simulator.IsPanelSimulationOpen;
        status = action == MipecAction.Reference ? simulator.StartReference(axis) :
            simulator.Execute(action, axis, delta, SelectedSlot + 1);
        if (status is not null) AddDiagnostic(status);
        else if (stopsReturn) status = "MipecReturnZeroStopped";
        else if (wasPanelSimulating && action == MipecAction.Advance && IsPanelSimulationCompleted)
            status = "MipecPanelSimulationCompleted";
        Refresh();
    }

    private void AdvanceReturnToZero()
    {
        if (!simulator.IsReturningToZero) return;
        var reason = simulator.AdvanceReturnToZero();
        if (simulator.IsReturningToZero) return;
        status = reason ?? "WegstrStatusReturnedZero";
        if (reason is not null) AddDiagnostic(reason);
        Refresh();
    }

    private void SimulatorChanged()
    {
        var block = simulator.Check(MipecAction.Jog, "X");
        if (lastState != Snapshot.State) AddDiagnostic(null);
        if (block is not null && block != lastBlock) AddDiagnostic(block);
        if (simulator.ReferenceRun is { ResultKey: not null } run && run != lastReference)
            AddDiagnostic(run.ResultKey);
        lastReference = simulator.ReferenceRun;
        lastState = Snapshot.State;
        lastBlock = block;
        if (Snapshot.Total > 0)
            progress = IsPanelSimulationCompleted ? 100 : Math.Min(99.9, Snapshot.Progress * 100d / Snapshot.Total);
        if (IsPanelSimulationOpen)
        {
            jobClock.Start();
            elapsedTimer.Start();
        }
        else
        {
            jobClock.Stop();
            elapsedTimer.Stop();
        }
        Refresh();
        PanelSimulationChanged?.Invoke();
    }

    private void AddDiagnostic(string? block) => AppendDiagnostic(new(
        diagnosticClock.Elapsed, Snapshot.State, block ?? "MipecSimulatorStateChanged"));

    private void AppendDiagnostic(MipecSessionDiagnostic entry)
    {
        if (diagnostics.Count >= 250) diagnostics.RemoveAt(0);
        diagnostics.Add(entry);
    }

    private void Refresh()
    {
        if (CanChangeMode && pendingSimulatorPreference is bool preference)
        {
            pendingSimulatorPreference = null;
            useSimulator = preference;
            status = null;
        }
        if (Snapshot.State == MipecState.Active) timer.Start();
        else timer.Stop();
        if (simulator.IsReturningToZero || simulator.IsReferencing || simulator.IsLubricating)
        {
            var interval = TimeSpan.FromMilliseconds(simulator.IsReferencing
                ? Math.Clamp(settings().MipecSimulationTickMs, 20, 2000)
                : simulator.IsLubricating ? MipecSimulator.DefaultSimulationIntervalMs : MipecSimulator.PanelTickMilliseconds);
            if (returnTimer.Interval != interval) returnTimer.Interval = interval;
            returnTimer.Start();
        }
        else returnTimer.Stop();
        foreach (var slot in simulator.Slots)
            MagazinePositions[slot.Position - 1].Update(slot);
        OnPropertyChanged(string.Empty);
        ActionCommand.RaiseCanExecuteChanged();
    }

    private void LanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => Refresh();

    private void EditTool(MipecTool? existing)
    {
        var editor = new MipecToolEditor(owner, existing);
        while (editor.ShowDialog() == true)
        {
            try
            {
                SaveLibrary(library.SaveTool(existing?.Number, editor.Tool!));
                return;
            }
            catch (InvalidDataException exception)
            {
                ShowFileError(exception);
                var draft = editor.Tool;
                editor = new MipecToolEditor(owner, draft);
            }
        }
    }

    private bool Confirm(string key) => MessageBox.Show(owner, L(key), L("MipecToolDatabase"),
        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void ImportTools()
    {
        var dialog = new OpenFileDialog { Filter = $"{L("MipecToolJsonFilter")}|*.json", Title = L("MipecImportTools"), DefaultExt = ".json" };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            var imported = MipecToolLibrary.Load(dialog.FileName);
            if ((Tools.Count == 0 && libraryReadable) || Confirm("MipecConfirmImportTools")) SaveLibrary(imported);
        }
        catch (Exception exception) when (IsFileError(exception)) { ShowFileError(exception); }
    }

    private void ExportTools()
    {
        var dialog = new SaveFileDialog { Filter = $"{L("MipecToolJsonFilter")}|*.json", DefaultExt = ".json",
            FileName = "mipec-tools.json", Title = L("MipecExportTools") };
        if (dialog.ShowDialog(owner) != true) return;
        try { library.Save(dialog.FileName); }
        catch (Exception exception) when (IsFileError(exception)) { ShowFileError(exception); }
    }

    private void SaveLibrary(MipecToolLibrary value)
    {
        try
        {
            var number = SelectedTool?.Number;
            Directory.CreateDirectory(Path.GetDirectoryName(libraryPath)!);
            value.Save(libraryPath);
            library = value;
            libraryReadable = true;
            simulator.LoadLibrary(value);
            SelectedTool = number is null ? null : Tools.FirstOrDefault(tool => tool.Number == number);
        }
        catch (Exception exception) when (IsFileError(exception)) { ShowFileError(exception); }
    }

    private void ShowFileError(Exception exception)
    {
        AppLog.Warning("MIPEC tool library operation failed.", exception);
        var key = exception is InvalidDataException && exception.Message.StartsWith("Mipec", StringComparison.Ordinal)
            ? exception.Message : "MipecLibraryError";
        status = key;
        if (owner.IsLoaded) MessageBox.Show(owner, L(key), L("MipecToolDatabase"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static bool IsFileError(Exception exception) => exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;
    internal static string L(string key) => LocalizationService.Instance[key];

    public void Dispose()
    {
        disposed = true;
        machineSession?.Cancel();
        timer.Stop();
        returnTimer.Stop();
        elapsedTimer.Stop();
        liveEvidenceTimer.Stop();
        liveTool.Reset();
        jobClock.Stop();
        LocalizationService.Instance.PropertyChanged -= LanguageChanged;
    }
}

public sealed class MipecMagazinePosition(int number) : ObservableObject
{
    private MipecOccupancy occupancy;
    private string toolLabel = string.Empty;
    private string description = string.Empty;
    private MipecToolKind kind;

    public int Number { get; } = number;
    public MipecOccupancy Occupancy => occupancy;
    public string ToolLabel => toolLabel;
    public string Description => description;
    public MipecToolKind Kind => kind;

    internal void Update(MipecSlot slot)
    {
        SetProperty(ref occupancy, slot.Occupancy, nameof(Occupancy));
        var tool = slot.Assignment is { } assignment ? $"T{assignment.Number}" : string.Empty;
        SetProperty(ref toolLabel, tool, nameof(ToolLabel));
        SetProperty(ref kind, slot.Assignment?.Kind ?? MipecToolKind.Other, nameof(Kind));
        var summary = $"{MipecViewModel.L("MipecToolSlotLabel")} {Number} · {MipecViewModel.L($"MipecSlot{Occupancy}")}";
        if (slot.Assignment is { } assigned)
        {
            var type = assigned.Kind == MipecToolKind.Other && !string.IsNullOrWhiteSpace(assigned.Type) &&
                !string.Equals(assigned.Type, nameof(MipecToolKind.Other), StringComparison.OrdinalIgnoreCase)
                ? assigned.Type : MipecViewModel.L($"MipecToolKind{assigned.Kind}");
            summary += $" · {tool} {assigned.Name} · {type}";
        }
        SetProperty(ref description, summary, nameof(Description));
    }
}

internal sealed class MipecToolEditor : Window
{
    private sealed record TypeChoice(MipecToolKind Kind, string Label);
    public MipecTool? Tool { get; private set; }

    public MipecToolEditor(Window owner, MipecTool? tool)
    {
        Owner = owner;
        Title = MipecViewModel.L("MipecToolDatabase");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        var panel = new StackPanel { Margin = new Thickness(18) };
        Content = panel;
        var number = Add("MipecToolNumber", tool?.Number);
        var name = Add("WorkAreaPresetName", tool?.Name, "MachineHintToolName");
        panel.Children.Add(new TextBlock { Text = MipecViewModel.L("MipecToolType"), Margin = new Thickness(0, 7, 0, 2) });
        var types = Enum.GetValues<MipecToolKind>().OrderBy(kind => kind == MipecToolKind.Other)
            .Select(kind => new TypeChoice(kind, MipecViewModel.L($"MipecToolKind{kind}"))).ToArray();
        var type = new ComboBox { ToolTip = MipecViewModel.L("MachineHintToolType"), IsEditable = true, ItemsSource = types, DisplayMemberPath = nameof(TypeChoice.Label) };
        TextSearch.SetTextPath(type, nameof(TypeChoice.Label));
        if (tool is not null)
        {
            if (tool.Kind != MipecToolKind.Other || string.Equals(tool.Type, nameof(MipecToolKind.Other), StringComparison.OrdinalIgnoreCase))
                type.SelectedItem = types.Single(choice => choice.Kind == tool.Kind);
            else type.Text = tool.Type;
        }
        panel.Children.Add(type);
        var diameter = Add("MipecToolDiameter", tool?.Diameter);
        var length = Add("MipecToolLength", tool?.Length);
        var offset = Add("MipecToolOffset", tool?.LengthOffset ?? 0);
        var note = Add("MipecToolNote", tool?.Note);
        panel.Children.Add(new TextBlock { Text = MipecViewModel.L("MipecToolSlotLabel"), Margin = new Thickness(0, 7, 0, 2) });
        var slot = new ComboBox
        {
            ItemsSource = new[] { "—" }.Concat(Enumerable.Range(1, MipecToolLibrary.SlotCount).Select(i => i.ToString())),
            SelectedIndex = tool?.Slot ?? 0,
            ToolTip = MipecViewModel.L("MachineHintToolSlot"),
        };
        panel.Children.Add(slot);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(new Button { Content = MipecViewModel.L("Cancel"), ToolTip = MipecViewModel.L("MachineHintCancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var save = new Button { Content = MipecViewModel.L("Save"), ToolTip = MipecViewModel.L("MachineHintSave"), IsDefault = true };
        save.Click += (_, _) =>
        {
            if (!int.TryParse(number.Text, out var id) ||
                !FlexibleDoubleParser.TryParse(diameter.Text, out var d) ||
                !FlexibleDoubleParser.TryParse(length.Text, out var len) ||
                !FlexibleDoubleParser.TryParse(offset.Text, out var correction))
            {
                MessageBox.Show(this, MipecViewModel.L("MipecInvalidTool"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var typeText = type.Text.Trim();
            var selectedType = types.FirstOrDefault(choice => string.Equals(choice.Label, typeText, StringComparison.CurrentCultureIgnoreCase));
            Tool = new(id, name.Text.Trim(), selectedType?.Kind.ToString() ?? typeText, d, len, correction, note.Text.Trim(),
                slot.SelectedIndex > 0 ? slot.SelectedIndex : null);
            DialogResult = true;
        };
        buttons.Children.Add(save);
        panel.Children.Add(buttons);

        TextBox Add(string key, object? value, string? hint = null)
        {
            panel.Children.Add(new TextBlock { Text = MipecViewModel.L(key), Margin = new Thickness(0, 7, 0, 2) });
            var box = new TextBox { Text = Convert.ToString(value, CultureInfo.CurrentCulture) ?? "", ToolTip = MipecViewModel.L(hint ?? $"MachineHint{key}") };
            panel.Children.Add(box);
            return box;
        }
    }
}
