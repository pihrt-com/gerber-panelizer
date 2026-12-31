using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using GerberPanelizer.Build;
using GerberPanelizer.Core.Exporting;
using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.History;
using GerberPanelizer.Core.Importing;
using GerberPanelizer.Core.IO;
using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Models;
using GerberPanelizer.Core.Panelization;
using GerberPanelizer.Core.Projects;
using Microsoft.Win32;

namespace GerberPanelizer.App;

public sealed class MainViewModel : ObservableObject
{
    private const double PreviewWidth = 710;
    private const double PreviewHeight = 462;
    private readonly Window owner;
    private readonly DispatcherTimer machinePositionTimer;
    private readonly ManufacturingImporter importer = new();
    private readonly ShelfPanelizer panelizer = new();
    private readonly BoardStagingLayout stagingLayout = new();
    private readonly PanelExportService exporter = new();
    private readonly WegstrGCodeExportService wegstrExporter = new();
    private readonly UndoRedoHistory<PanelMoveHistoryEntry> panelMoveHistory = new(100);
    private static readonly HttpClient UpdateClient = new() { Timeout = TimeSpan.FromSeconds(10) };
    private AppSettings settings;
    private PanelizationResult? panelization;
    private string statusText;
    private string manufacturingSide = "Both";
    private string? projectPath;
    private ImportedBoardItemViewModel? selectedBoard;
    private bool isStatusLogExpanded;
    private bool isCheckingForUpdates;
    private double previewWorkspaceWidthMm;
    private double previewWorkspaceHeightMm;
    private WorkAreaPresetChoice? selectedWorkAreaPreset;
    private string? connectedMachine;
    private bool machinePositionDirty;
    private bool mipecPanelWasOpen;
    private bool mipecPanelWasCompleted;
    private int selectedMainTab;

    public MainViewModel(Window owner)
    {
        this.owner = owner;
        machinePositionTimer = new DispatcherTimer(DispatcherPriority.Background, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        machinePositionTimer.Tick += OnMachinePositionTimerTick;
        settings = AppSettingsService.Load();
        previewWorkspaceWidthMm = settings.WorkAreaWidthMm;
        previewWorkspaceHeightMm = settings.WorkAreaHeightMm;
        statusText = L("StatusReady");
        Layers = new([new("Drill", "LayerDrill", settings.DrillColor), new("Top", "LayerTop", settings.TopLayerColor), new("Bottom", "LayerBottom", settings.BottomLayerColor), new("Outline", "LayerOutline", settings.OutlineColor), new("Silkscreen", "LayerSilkscreen", settings.SilkscreenColor)]);
        WorkAreaPresets = [];
        ReloadWorkAreaPresets();
        ImportCommand = new(_ => ImportFiles(), _ => CanModifyPanel);
        NewProjectCommand = new(_ => NewProject(), _ => CanModifyPanel);
        SaveProjectCommand = new(_ => SaveProject());
        LoadProjectCommand = new(_ => LoadProject(), _ => CanChangeMachineWorkArea);
        DeleteBoardCommand = new(board => DeleteBoard(board as ImportedBoardItemViewModel ?? SelectedBoard), _ => SelectedBoard is not null && CanModifyPanel);
        CloneBoardCommand = new(board => CloneBoard(board as ImportedBoardItemViewModel ?? SelectedBoard), _ => SelectedBoard is not null && CanModifyPanel);
        DeletePlacementCommand = new(DeletePlacement, _ => CanModifyPanel);
        MovePlacementCommand = new(MovePlacement, _ => CanModifyPanel);
        UndoPanelMoveCommand = new(_ => UndoPanelMove(), _ => CanModifyPanel && panelMoveHistory.CanUndo);
        RedoPanelMoveCommand = new(_ => RedoPanelMove(), _ => CanModifyPanel && panelMoveHistory.CanRedo);
        ToggleStatusLogCommand = new(_ => IsStatusLogExpanded = !IsStatusLogExpanded);
        SelectSideCommand = new(side => SelectSide(side as string), _ => CanModifyPanel);
        PanelizeCommand = new(_ => Panelize(), _ => Boards.Any(board => board.IsIncluded) && CanModifyPanel);
        ExportCommand = new(_ => Export(), _ => panelization is { Placements.Count: > 0 });
        ExportWegstrCommand = new(_ => ExportWegstr(), _ => panelization is { Placements.Count: > 0 });
        ExportTrackMakerCommand = new(_ => ExportTrackMaker(), _ => panelization is { Placements.Count: > 0 });
        PrintCommand = new(_ => Print());
        OpenSettingsCommand = new(_ => OpenSettings(), _ => CanChangeMachineWorkArea);
        CheckForUpdatesCommand = new(_ => CheckForUpdates(showCurrentResult: true), _ => !IsCheckingForUpdates);
        WegstrMachine = new WegstrMachineViewModel(owner, PrepareWegstrPrograms,
            () => new WegstrDirectSettings(settings.WegstrCalibrationX, settings.WegstrCalibrationY, settings.WegstrCalibrationZ,
                settings.WegstrSpeedPercent, settings.WegstrSafeZMm, settings.WegstrAutoLevelRasterMm,
                settings.WegstrAutoLevelSafeZMm, settings.WegstrAutoLevelZBacklashSteps, settings.WegstrUseSimulator,
                settings.WegstrSimulationIntervalMs), () => settings.WegstrSafetyNoticeAcknowledged, AcknowledgeWegstrSafetyNotice,
            () => ValidateMachine(WorkAreaPreset.WegstrName), () => ReserveMachine(WorkAreaPreset.WegstrName),
            () => ReleaseMachine(WorkAreaPreset.WegstrName));
        MipecMachine = new MipecViewModel(owner, () => settings,
            panelForPreview: () => TryGetPanelPlacements(out var placements) ? placements : null,
            panelWorkArea: () => new PcbSize(WorkAreaWidthMm, WorkAreaHeightMm),
            validateMachine: () => ValidateMachine(WorkAreaPreset.MipecName),
            reserveMachine: () => ReserveMachine(WorkAreaPreset.MipecName),
            releaseMachine: () => ReleaseMachine(WorkAreaPreset.MipecName));
        MipecMachine.PanelSimulationChanged += OnMipecPanelSimulationChanged;
        WegstrMachine.PropertyChanged += OnWegstrMachinePropertyChanged;
        owner.Loaded += OnOwnerLoaded;
        AddStatus(StatusSeverity.Information, statusText, [L("DiagnosticsLogPath", AppLog.LogFilePath)]);
    }

    private void AcknowledgeWegstrSafetyNotice()
    {
        settings.WegstrSafetyNoticeAcknowledged = true;
        AppSettingsService.Save(settings);
    }

    public ObservableCollection<LayerItemViewModel> Layers { get; }
    public ObservableCollection<WorkAreaPresetChoice> WorkAreaPresets { get; }
    public ObservableCollection<ImportedBoardItemViewModel> Boards { get; } = [];
    public ObservableCollection<PlacementPreviewItemViewModel> PlacementPreviews { get; } = [];
    public ObservableCollection<StatusEntryViewModel> StatusEntries { get; } = [];
    public ObservableCollection<PcbPoint> MachinePositionHistory { get; } = [];
    public RelayCommand ImportCommand { get; }
    public RelayCommand NewProjectCommand { get; }
    public RelayCommand SaveProjectCommand { get; }
    public RelayCommand LoadProjectCommand { get; }
    public RelayCommand DeleteBoardCommand { get; }
    public RelayCommand CloneBoardCommand { get; }
    public RelayCommand DeletePlacementCommand { get; }
    public RelayCommand MovePlacementCommand { get; }
    public RelayCommand UndoPanelMoveCommand { get; }
    public RelayCommand RedoPanelMoveCommand { get; }
    public RelayCommand ToggleStatusLogCommand { get; }
    public RelayCommand SelectSideCommand { get; }
    public RelayCommand PanelizeCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand ExportWegstrCommand { get; }
    public RelayCommand ExportTrackMakerCommand { get; }
    public RelayCommand PrintCommand { get; }
    public RelayCommand OpenSettingsCommand { get; }
    public RelayCommand CheckForUpdatesCommand { get; }
    public WegstrMachineViewModel WegstrMachine { get; }
    public MipecViewModel MipecMachine { get; }
    public string VersionCaption => $"v{BuildStamp.Version}";
    public string BuildCaption => $"{BuildStamp.DateUtc} · {BuildStamp.Revision}";
    public string WorkAreaCaption => $"{settings.WorkAreaWidthMm:0.##} × {settings.WorkAreaHeightMm:0.##} mm";
    public double WorkAreaWidthMm => settings.WorkAreaWidthMm;
    public double WorkAreaHeightMm => settings.WorkAreaHeightMm;
    public IReadOnlyList<PanelPin> PanelPins => SelectedWorkAreaPreset is { IsBuiltIn: true, Name: WorkAreaPreset.MipecName }
        ? WorkAreaPreset.MipecPins : [];
    public Visibility PanelPinsVisibility => PanelPins.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public WorkAreaPresetChoice? SelectedWorkAreaPreset
    {
        get => selectedWorkAreaPreset;
        set
        {
            if (!CanChangeMachineWorkArea || value is null) return;
            if (!SetProperty(ref selectedWorkAreaPreset, value)) return;
            settings.ActiveWorkAreaPresetName = value.Name;
            settings.WorkAreaWidthMm = value.WidthMm;
            settings.WorkAreaHeightMm = value.HeightMm;
            AppSettingsService.Save(settings);
            OnPropertyChanged(nameof(WorkAreaCaption));
            OnPropertyChanged(nameof(WorkAreaWidthMm));
            OnPropertyChanged(nameof(WorkAreaHeightMm));
            OnPropertyChanged(nameof(PanelPins));
            OnPropertyChanged(nameof(PanelPinsVisibility));
            OnPropertyChanged(nameof(PanelMagazine));
            OnPropertyChanged(nameof(MipecPanelSimulationVisibility));
            OnPropertyChanged(nameof(MachinePositionYMillimetres));
            OnPropertyChanged(nameof(MachinePositionCaption));
            if (Boards.Count == 0) ClearPanelization(); else StageAllBoards();
            AddStatus(StatusSeverity.Information, L("StatusWorkAreaPresetSelected", value.Name, WorkAreaCaption));
        }
    }
    public double PreviewWorkspaceWidthMm => previewWorkspaceWidthMm;
    public double PreviewWorkspaceHeightMm => previewWorkspaceHeightMm;
    public MipecPanelMagazine? PanelMagazine => SelectedWorkAreaPreset is { IsBuiltIn: true, Name: WorkAreaPreset.MipecName }
        ? new MipecPanelMagazine(new PcbSize(WorkAreaWidthMm, WorkAreaHeightMm)) : null;
    public IReadOnlyList<BoardPlacement> RenderPlacements => panelization?.Placements ?? Array.Empty<BoardPlacement>();
    public int SelectedMainTab { get => selectedMainTab; set => SetProperty(ref selectedMainTab, value); }
    public double MachinePositionXMillimetres => MipecMachine.IsPanelSimulationOpen && MipecMachine.PanelFrame is { } frame
        ? frame.Position.X : WegstrMachine.PositionXMillimetres;
    public double MachinePositionYMillimetres => MipecMachine.IsPanelSimulationOpen && MipecMachine.PanelFrame is { } frame
        ? frame.Position.Y : WegstrMachine.PositionYMillimetres + WorkAreaHeightMm;
    public string MachinePositionCaption => MipecMachine.IsPanelSimulationOpen && MipecMachine.PanelFrame is { } frame
        ? L("MipecPanelSimulationPosition", frame.ToolNumber, frame.Phase == MipecPanelPhase.Machining
            ? L($"MipecPlan{frame.Operation}") : $"{L($"MipecPanelPhase{frame.Phase}")} · {L("MipecToolSlotLabel")} {frame.Slot}",
            frame.Position.X, frame.Position.Y, frame.Position.Z)
        : L("WegstrMachinePosition", MachinePositionXMillimetres, MachinePositionYMillimetres);
    public string MachinePositionColor => settings.WegstrMachinePositionColor;
    public bool ShowMachinePosition => WegstrMachine.IsRunning || MipecMachine.IsPanelSimulationOpen;
    public Visibility MachinePositionVisibility => ShowMachinePosition ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MipecPanelSimulationVisibility => PanelMagazine is not null && (MipecMachine.IsPanelSimulationOpen || MipecMachine.IsPanelSimulationCompleted) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WegstrPanelSimulationVisibility => WegstrMachine.UseSimulator && WegstrMachine.IsRunning
        ? Visibility.Visible : Visibility.Collapsed;
    public bool IsWegstrSessionActive => connectedMachine == WorkAreaPreset.WegstrName;
    public bool IsMipecSessionActive => connectedMachine == WorkAreaPreset.MipecName;
    public bool CanChangeMachineWorkArea => connectedMachine is null && CanModifyPanel;

    private string? MachineConnectionError(string machine)
    {
        if (connectedMachine is { } active && active != machine) return L("DirectMachineBusy", active);
        if (SelectedWorkAreaPreset is { IsBuiltIn: true } preset && preset.Name == machine) return null;
        return L("DirectMachineRequiresPreset", machine);
    }

    private bool ValidateMachine(string machine)
    {
        if (MachineConnectionError(machine) is not { } error) return true;
        MessageBox.Show(owner, error, machine, MessageBoxButton.OK, MessageBoxImage.Error);
        return false;
    }

    private bool ReserveMachine(string machine)
    {
        if (!ValidateMachine(machine) || connectedMachine is not null) return false;
        connectedMachine = machine;
        NotifyMachineSessionChanged();
        return true;
    }

    private void ReleaseMachine(string machine)
    {
        if (connectedMachine != machine) return;
        connectedMachine = null;
        NotifyMachineSessionChanged();
    }

    private void NotifyMachineSessionChanged()
    {
        OnPropertyChanged(nameof(IsWegstrSessionActive));
        OnPropertyChanged(nameof(IsMipecSessionActive));
        OnPropertyChanged(nameof(CanChangeMachineWorkArea));
        LoadProjectCommand.RaiseCanExecuteChanged();
        OpenSettingsCommand.RaiseCanExecuteChanged();
    }
    public bool CanModifyPanel => !WegstrMachine.IsRunning && !WegstrMachine.IsManualMoving && !MipecMachine.IsPanelSimulationOpen;
    public string ManufacturingSide
    {
        get => manufacturingSide;
        private set
        {
            if (!SetProperty(ref manufacturingSide, value)) return;
            OnPropertyChanged(nameof(IsTopSideSelected));
            OnPropertyChanged(nameof(IsBottomSideSelected));
            OnPropertyChanged(nameof(IsBothSidesSelected));
        }
    }
    public bool IsTopSideSelected => ManufacturingSide == "Top";
    public bool IsBottomSideSelected => ManufacturingSide == "Bottom";
    public bool IsBothSidesSelected => ManufacturingSide == "Both";
    public string StatusText { get => statusText; private set => SetProperty(ref statusText, value); }
    public ImportedBoardItemViewModel? SelectedBoard
    {
        get => selectedBoard;
        set { if (SetProperty(ref selectedBoard, value)) RefreshBoardCommands(); }
    }
    public bool IsStatusLogExpanded { get => isStatusLogExpanded; set => SetProperty(ref isStatusLogExpanded, value); }
    public bool IsCheckingForUpdates
    {
        get => isCheckingForUpdates;
        private set
        {
            if (SetProperty(ref isCheckingForUpdates, value)) CheckForUpdatesCommand.RaiseCanExecuteChanged();
        }
    }
    public Visibility BoardPreviewVisibility => PlacementPreviews.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyPreviewVisibility => PlacementPreviews.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

    private static string L(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, LocalizationService.Instance[key], values);

    private void OnWegstrMachinePropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName == nameof(WegstrMachineViewModel.PositionXMillimetres))
        {
            if (!WegstrMachine.IsRunning) return;
            machinePositionDirty = true;
            if (!machinePositionTimer.IsEnabled) machinePositionTimer.Start();
        }
        else if (eventArgs.PropertyName == nameof(WegstrMachineViewModel.IsRunning))
        {
            if (WegstrMachine.IsRunning)
            {
                MachinePositionHistory.Clear();
                machinePositionDirty = true;
                PublishMachinePosition();
                if (!machinePositionTimer.IsEnabled) machinePositionTimer.Start();
            }
            else
            {
                PublishMachinePosition();
                machinePositionTimer.Stop();
            }
            OnPropertyChanged(nameof(MachinePositionVisibility));
            OnPropertyChanged(nameof(ShowMachinePosition));
            OnPropertyChanged(nameof(WegstrPanelSimulationVisibility));
            OnPropertyChanged(nameof(MipecPanelSimulationVisibility));
            OnPropertyChanged(nameof(PanelMagazine));
            OnPropertyChanged(nameof(PreviewWorkspaceHeightMm));
        }
        if (eventArgs.PropertyName is nameof(WegstrMachineViewModel.IsRunning) or nameof(WegstrMachineViewModel.IsManualMoving))
        {
            OnPropertyChanged(nameof(CanModifyPanel));
            RefreshPanelMutationCommands();
        }
    }

    private void OnMipecPanelSimulationChanged()
    {
        var open = MipecMachine.IsPanelSimulationOpen;
        var completed = MipecMachine.IsPanelSimulationCompleted;
        if (!open && !mipecPanelWasOpen && completed == mipecPanelWasCompleted) return;
        if (open && !mipecPanelWasOpen)
        {
            MachinePositionHistory.Clear();
            SelectedMainTab = 0;
        }

        if (MipecMachine.PanelFrame is { } frame) RecordMachinePosition(new(frame.Position.X, frame.Position.Y));
        OnPropertyChanged(nameof(MachinePositionXMillimetres));
        OnPropertyChanged(nameof(MachinePositionYMillimetres));
        OnPropertyChanged(nameof(MachinePositionCaption));
        if (mipecPanelWasOpen == open && mipecPanelWasCompleted == completed) return;

        mipecPanelWasOpen = open;
        mipecPanelWasCompleted = completed;
        OnPropertyChanged(nameof(ShowMachinePosition));
        OnPropertyChanged(nameof(MachinePositionVisibility));
        OnPropertyChanged(nameof(MipecPanelSimulationVisibility));
        OnPropertyChanged(nameof(PanelMagazine));
        OnPropertyChanged(nameof(PreviewWorkspaceHeightMm));
        OnPropertyChanged(nameof(CanModifyPanel));
        RefreshPanelMutationCommands();
        if (completed)
            AddStatus(StatusSeverity.Success, L("MipecPanelSimulationCompleted"));
    }

    private void OnMachinePositionTimerTick(object? sender, EventArgs eventArgs) => PublishMachinePosition();

    private void PublishMachinePosition()
    {
        if (!machinePositionDirty) return;
        RecordMachinePosition(new(MachinePositionXMillimetres, MachinePositionYMillimetres));
        machinePositionDirty = false;
        OnPropertyChanged(nameof(MachinePositionXMillimetres));
        OnPropertyChanged(nameof(MachinePositionYMillimetres));
        OnPropertyChanged(nameof(MachinePositionCaption));
    }

    private void RecordMachinePosition(PcbPoint position)
    {
        if (MachinePositionHistory.Count > 0 && Distance(MachinePositionHistory[^1], position) < .15) return;
        if (MachinePositionHistory.Count >= 6000) MachinePositionHistory.RemoveAt(0);
        MachinePositionHistory.Add(position);
    }

    private static double Distance(PcbPoint first, PcbPoint second) => Math.Sqrt(Math.Pow(first.X - second.X, 2) + Math.Pow(first.Y - second.Y, 2));

    private void ImportFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = $"{L("FilterProductionData")}|*.zip;*.rar;*.gbr;*.ger;*.gtl;*.gbl;*.gko;*.gm1;*.gml;*.gto;*.gbo;*.gts;*.gbs;*.gtp;*.gbp;*.drl;*.drd;*.xln;*.exc;*.txt|{L("FilterArchives")}|*.zip;*.rar|{L("FilterGerberExcellon")}|*.gbr;*.ger;*.gtl;*.gbl;*.gko;*.gm1;*.gml;*.gto;*.gbo;*.gts;*.gbs;*.gtp;*.gbp;*.drl;*.drd;*.xln;*.exc;*.txt|{L("FilterAllFiles")}|*.*", Title = LocalizationService.Instance["ImportFiles"] };
        if (dialog.ShowDialog(owner) != true) return;
        ImportFiles(dialog.FileNames);
    }

    public void ImportFiles(IEnumerable<string> sourcePaths)
    {
        if (!CanModifyPanel) return;
        var paths = sourcePaths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0) return;
        try
        {
            var results = new List<ImportResult>();
            results.AddRange(paths.Where(IsArchive).Select(path => importer.ImportFiles([path])));
            var looseFiles = paths.Where(path => !IsArchive(path)).ToArray();
            if (looseFiles.Length > 0) results.Add(importer.ImportFiles(looseFiles));
            var boards = AssignUnknownLayers(results.SelectMany(result => result.Boards).ToList());
            if (boards is null) return;
            foreach (var board in boards) AddBoard(board);
            if (boards.Count > 0) StageBoards(boards, preserveExisting: true);
            var issues = results.SelectMany(result => result.Issues).ToList();
            AddImportStatus(boards, issues);
            if (boards.Count > 0) AddStatus(StatusSeverity.Information, L("StatusBoardsStaged", boards.Count));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AddStatus(StatusSeverity.Error, L("StatusImportFailed", exception.Message), exception: exception);
        }
    }

    private List<ImportedBoard>? AssignUnknownLayers(List<ImportedBoard> boards)
    {
        var unknownFiles = boards.SelectMany(board => board.Files).Where(file => file.Format == FileFormat.Gerber && file.Layer == ManufacturingLayerKind.Unknown).ToArray();
        if (unknownFiles.Length == 0) return boards;
        var dialog = new LayerAssignmentWindow(unknownFiles) { Owner = owner };
        if (dialog.ShowDialog() != true) return null;
        var assignments = dialog.Items.ToDictionary(item => item.File.SourcePath, item => item.Layer, StringComparer.OrdinalIgnoreCase);
        return boards.Select(board => board with { Files = board.Files.Select(file => assignments.TryGetValue(file.SourcePath, out var layer) ? file with { Layer = layer } : file).ToArray() }).ToList();
    }

    private static bool IsArchive(string path) => Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".rar", StringComparison.OrdinalIgnoreCase);

    private void AddImportStatus(IReadOnlyCollection<ImportedBoard> boards, IReadOnlyCollection<ImportIssue> issues)
    {
        var errors = issues.Count(issue => issue.IsError);
        var warnings = issues.Count - errors;
        var details = issues.Select(issue => $"{Path.GetFileName(issue.Source)}: {issue.Message}");
        AddStatus(boards.Count == 0 ? (errors > 0 ? StatusSeverity.Error : StatusSeverity.Warning) : (errors > 0 ? StatusSeverity.Warning : StatusSeverity.Success),
            boards.Count == 0 ? (errors > 0 ? L("StatusNoBoardImported", errors) : L("StatusNoLayersRecognised")) : L("StatusImported", boards.Count, boards.Sum(board => board.Files.Count), errors, warnings), details);
    }

    private void AddBoard(ImportedBoard board, bool included = true)
    {
        var item = new ImportedBoardItemViewModel(board, included);
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(ImportedBoardItemViewModel.IsIncluded)) return;
            PanelizeCommand.RaiseCanExecuteChanged();
            if (item.IsIncluded) StageBoards([item.Board], preserveExisting: true);
            else DeletePlacementForBoard(item.Board);
        };
        Boards.Add(item);
        RefreshBoardCommands();
    }

    private void NewProject()
    {
        if (Boards.Count > 0 && MessageBox.Show(owner, LocalizationService.Instance["NewProjectConfirm"], LocalizationService.Instance["NewProject"], MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Boards.Clear(); SelectedBoard = null; projectPath = null; ManufacturingSide = "Both"; ClearPanelization(); WegstrMachine.ClearPreparedOperations(); RefreshBoardCommands();
        AddStatus(StatusSeverity.Information, L("StatusNewProject"));
    }

    private void SaveProject()
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            var dialog = new SaveFileDialog { Filter = $"{L("FilterProject")}|*.gpanel", DefaultExt = ".gpanel", FileName = "panel-project.gpanel", Title = LocalizationService.Instance["SaveProject"] };
            if (dialog.ShowDialog(owner) != true) return;
            projectPath = dialog.FileName;
        }
        try { PanelProjectStore.Save(projectPath, BuildProject(projectPath)); AddStatus(StatusSeverity.Success, L("StatusProjectSaved", Path.GetFileName(projectPath))); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) { AddStatus(StatusSeverity.Error, L("StatusProjectSaveFailed", exception.Message), exception: exception); }
    }

    private PanelProject BuildProject(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        return new PanelProject
        {
            ManufacturingSide = ManufacturingSide,
            WorkAreaWidthMm = settings.WorkAreaWidthMm,
            WorkAreaHeightMm = settings.WorkAreaHeightMm,
            BuiltInWorkArea = SelectedWorkAreaPreset is { IsBuiltIn: true } preset ? preset.Name : null,
            Boards = Boards.Select(board => new PanelProjectBoard { InstanceId = board.InstanceId, DisplayName = board.Name, IsIncluded = board.IsIncluded, SourcePaths = board.SourcePaths.Select(source => Path.GetRelativePath(directory, source)).ToList() }).ToList(),
            Placements = (panelization?.Placements ?? []).Select(placement => new PanelProjectPlacement { BoardInstanceId = placement.Board.Id, OffsetX = placement.Offset.X, OffsetY = placement.Offset.Y, RotationDegrees = placement.RotationDegrees, MirrorMode = placement.MirrorMode.ToString() }).ToList(),
        };
    }

    private void LoadProject()
    {
        if (!CanChangeMachineWorkArea) return;
        var dialog = new OpenFileDialog { Filter = $"{L("FilterProject")}|*.gpanel|{L("FilterAllFiles")}|*.*", Title = LocalizationService.Instance["LoadProject"] };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            var project = PanelProjectStore.Load(dialog.FileName);
            ApplyProjectWorkArea(project);
            LoadProjectBoards(project, Path.GetDirectoryName(dialog.FileName)!);
            projectPath = dialog.FileName;
            ManufacturingSide = project.ManufacturingSide is "Top" or "Bottom" or "Both" ? project.ManufacturingSide : "Both";
            RestorePlacements(project.Placements);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) { AddStatus(StatusSeverity.Error, L("StatusProjectLoadFailed", exception.Message), exception: exception); }
    }

    private void LoadProjectBoards(PanelProject project, string directory)
    {
        Boards.Clear(); ClearPanelization(); WegstrMachine.ClearPreparedOperations();
        var missing = new List<string>(); var failures = new List<string>();
        foreach (var entry in project.Boards)
        {
            if (entry.SourcePaths.Count == 0) { failures.Add(L("StatusProjectNoSources", entry.DisplayName)); continue; }
            var paths = entry.SourcePaths.Select(path => ResolveProjectSource(directory, path)).ToArray();
            var unavailable = paths.Where(path => !File.Exists(path)).ToArray();
            if (unavailable.Length > 0) { missing.AddRange(unavailable.Select(path => Path.GetFileName(path) ?? path)); continue; }
            var result = importer.ImportFiles(paths);
            if (result.Boards.Count == 0) { failures.AddRange(result.Issues.Select(issue => $"{entry.DisplayName}: {issue.Message}")); continue; }
            AddBoard(result.Boards[0] with { Id = entry.InstanceId, DisplayName = entry.DisplayName, SourceFilePaths = paths }, entry.IsIncluded);
            failures.AddRange(result.Issues.Select(issue => $"{entry.DisplayName}: {issue.Message}"));
        }
        var details = missing.Concat(failures).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        AddStatus(details.Count == 0 ? StatusSeverity.Success : StatusSeverity.Warning, L("StatusProjectLoaded", Boards.Count, missing.Count), details);
    }

    private static string ResolveProjectSource(string directory, string relativePath)
    {
        if (Path.IsPathRooted(relativePath)) throw new InvalidDataException(L("StatusProjectAbsoluteSource"));
        return Path.GetFullPath(Path.Combine(directory, relativePath));
    }

    private void RestorePlacements(IEnumerable<PanelProjectPlacement> saved)
    {
        var boards = Boards.ToDictionary(item => item.InstanceId, StringComparer.OrdinalIgnoreCase);
        var placements = saved.Where(item => boards.ContainsKey(item.BoardInstanceId)).Select(item => new BoardPlacement(FilterBoardForManufacturingSide(boards[item.BoardInstanceId].Board), new PcbPoint(item.OffsetX, item.OffsetY), item.RotationDegrees, Enum.TryParse<BoardMirrorMode>(item.MirrorMode, true, out var mirrorMode) ? mirrorMode : BoardMirrorMode.None)).ToList();
        if (placements.Count == 0) { StageAllBoards(); return; }
        panelization = new(placements, [], GetUsedBounds(placements)); RebuildPlacementPreviews(); OnPropertyChanged(nameof(RenderPlacements)); RefreshExportCommands();
    }

    private void ApplyProjectWorkArea(PanelProject project)
    {
        if (project.WorkAreaWidthMm <= 0 || project.WorkAreaHeightMm <= 0) return;
        settings.WorkAreaWidthMm = project.WorkAreaWidthMm;
        settings.WorkAreaHeightMm = project.WorkAreaHeightMm;
        var matchingPreset = project.BuiltInWorkArea is { } machine
            ? settings.WorkAreaPresets.FirstOrDefault(preset => preset.IsBuiltIn && preset.Name == machine)
            : settings.WorkAreaPresets.FirstOrDefault(preset => !preset.IsBuiltIn &&
                Math.Abs(preset.WidthMm - project.WorkAreaWidthMm) < .000001 && Math.Abs(preset.HeightMm - project.WorkAreaHeightMm) < .000001);
        if (matchingPreset is { IsBuiltIn: true })
        {
            settings.WorkAreaWidthMm = matchingPreset.WidthMm;
            settings.WorkAreaHeightMm = matchingPreset.HeightMm;
        }
        settings.ActiveWorkAreaPresetName = matchingPreset?.Name;
        selectedWorkAreaPreset = matchingPreset is null ? null : WorkAreaPresets.FirstOrDefault(preset => string.Equals(preset.Name, matchingPreset.Name, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(SelectedWorkAreaPreset));
        OnPropertyChanged(nameof(PanelMagazine));
        OnPropertyChanged(nameof(MipecPanelSimulationVisibility));
        OnPropertyChanged(nameof(WorkAreaCaption));
        OnPropertyChanged(nameof(WorkAreaWidthMm));
        OnPropertyChanged(nameof(WorkAreaHeightMm));
        OnPropertyChanged(nameof(PanelPins));
        OnPropertyChanged(nameof(PanelPinsVisibility));
    }

    private void DeleteBoard(ImportedBoardItemViewModel? board)
    {
        if (board is null) return;
        DeletePlacementForBoard(board.Board); Boards.Remove(board); if (ReferenceEquals(SelectedBoard, board)) SelectedBoard = null;
        RebuildPlacementPreviews(); RefreshBoardCommands(); AddStatus(StatusSeverity.Information, L("StatusBoardDeleted", board.Name));
    }

    private void CloneBoard(ImportedBoardItemViewModel? board)
    {
        if (board is null) return;
        var clone = board.Board with { Id = Guid.NewGuid().ToString("N"), DisplayName = L("BoardCopyName", board.Name) };
        AddBoard(clone, board.IsIncluded);
        SelectedBoard = Boards.Last(); StageBoards([clone], preserveExisting: true); AddStatus(StatusSeverity.Success, L("StatusBoardCloned", board.Name));
    }

    private void DeletePlacement(object? parameter)
    {
        ClearPanelMoveHistory();
        if (parameter is BoardPlacement placement)
        {
            DeletePlacementForBoard(placement.Board);
            return;
        }
        if (parameter is not PlacementSelectionRequest selection || panelization is null) return;
        var boardIds = selection.Placements.Select(item => item.Board.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remaining = panelization.Placements.Where(item => !boardIds.Contains(item.Board.Id)).ToList();
        if (remaining.Count == panelization.Placements.Count) return;
        panelization = new(remaining, panelization.UnplacedBoards, GetUsedBounds(remaining));
        WegstrMachine.ClearPreparedOperations();
        RebuildPlacementPreviews(); OnPropertyChanged(nameof(RenderPlacements)); RefreshExportCommands();
    }
    private void DeletePlacementForBoard(ImportedBoard board)
    {
        ClearPanelMoveHistory();
        if (panelization is null) return;
        var remaining = panelization.Placements.Where(placement => !string.Equals(placement.Board.Id, board.Id, StringComparison.OrdinalIgnoreCase)).ToList();
        if (remaining.Count == panelization.Placements.Count) return;
        panelization = new(remaining, panelization.UnplacedBoards, GetUsedBounds(remaining)); WegstrMachine.ClearPreparedOperations(); RebuildPlacementPreviews(); OnPropertyChanged(nameof(RenderPlacements)); RefreshExportCommands();
    }
    private void MovePlacement(object? request)
    {
        if (panelization is null) return;
        var moves = request switch
        {
            PlacementMoveRequest move => new[] { move },
            PlacementBatchMoveRequest batch => batch.Moves,
            _ => [],
        };
        if (moves.Count == 0) return;
        var before = panelization.Placements.ToDictionary(placement => placement.Board.Id, placement => placement.Offset, StringComparer.OrdinalIgnoreCase);
        var offsets = moves.ToDictionary(move => move.Placement.Board.Id, move => move.RequestedOffset, StringComparer.OrdinalIgnoreCase);
        var placements = panelization.Placements.Select(placement => offsets.TryGetValue(placement.Board.Id, out var offset) ? placement with { Offset = offset } : placement).ToList();
        if (placements.Any(placement => offsets.ContainsKey(placement.Board.Id) && IntersectsPin(placement)))
        {
            AddStatus(StatusSeverity.Warning, L("PanelPinCollision"));
            return;
        }
        var after = placements.ToDictionary(placement => placement.Board.Id, placement => placement.Offset, StringComparer.OrdinalIgnoreCase);
        if (before.All(pair => after.TryGetValue(pair.Key, out var offset) && offset.Equals(pair.Value))) return;
        panelMoveHistory.Record(new PanelMoveHistoryEntry(before, after));
        panelization = new(placements, panelization.UnplacedBoards, GetUsedBounds(placements));
        WegstrMachine.ClearPreparedOperations();
        RebuildPlacementPreviews(); OnPropertyChanged(nameof(RenderPlacements));
        RefreshPanelHistoryCommands();
        AddStatus(StatusSeverity.Information, moves.Count == 1 ? L("StatusBoardMoved", moves[0].Placement.Board.DisplayName) : L("StatusBoardsMoved", moves.Count));
    }

    private void UndoPanelMove()
    {
        if (!CanModifyPanel || !panelMoveHistory.TryUndo(out var entry) || entry is null) return;
        ApplyPanelMoveSnapshot(entry.Before);
    }

    private void RedoPanelMove()
    {
        if (!CanModifyPanel || !panelMoveHistory.TryRedo(out var entry) || entry is null) return;
        ApplyPanelMoveSnapshot(entry.After);
    }

    private void ApplyPanelMoveSnapshot(IReadOnlyDictionary<string, PcbPoint> offsets)
    {
        if (panelization is null || panelization.Placements.Count != offsets.Count || panelization.Placements.Any(placement => !offsets.ContainsKey(placement.Board.Id)))
        {
            ClearPanelMoveHistory();
            return;
        }
        var placements = panelization.Placements.Select(placement => placement with { Offset = offsets[placement.Board.Id] }).ToList();
        panelization = new(placements, panelization.UnplacedBoards, GetUsedBounds(placements));
        WegstrMachine.ClearPreparedOperations();
        RebuildPlacementPreviews(); OnPropertyChanged(nameof(RenderPlacements)); RefreshExportCommands(); RefreshPanelHistoryCommands();
    }

    private void SelectSide(string? side)
    {
        var selectedSide = side ?? "Both";
        if (ManufacturingSide == selectedSide)
        {
            OnPropertyChanged(nameof(IsTopSideSelected));
            OnPropertyChanged(nameof(IsBottomSideSelected));
            OnPropertyChanged(nameof(IsBothSidesSelected));
            return;
        }
        ManufacturingSide = selectedSide;
        StageAllBoards();
        AddStatus(StatusSeverity.Information, L("StatusManufacturingSide", L($"Side{ManufacturingSide}")));
    }
    private void Panelize()
    {
        ClearPanelMoveHistory();
        var selected = Boards.Where(board => board.IsIncluded).Select(board => FilterBoardForManufacturingSide(board.Board)).ToList();
        if (selected.Count == 0) { AddStatus(StatusSeverity.Warning, L("StatusSelectBoard")); return; }
        try
        {
            var panelSize = new PcbSize(settings.WorkAreaWidthMm, settings.WorkAreaHeightMm);
            var arranged = panelizer.Arrange(selected, new(panelSize, settings.SafetyMarginMm, settings.BoardSpacingMm) { Pins = PanelPins },
                settings.AllowRotation);
            var mirrorMode = GetCurrentMirrorMode();
            var placed = arranged.Placements.Select(placement => placement with { MirrorMode = mirrorMode }).ToList();
            var staged = stagingLayout.Arrange(arranged.UnplacedBoards, panelSize, settings.BoardSpacingMm, mirrorMode);
            var visiblePlacements = placed.Concat(staged.Placements).ToList();
            panelization = new(visiblePlacements, arranged.UnplacedBoards, GetUsedBounds(visiblePlacements));
            MachinePositionHistory.Clear();
            WegstrMachine.ClearPreparedOperations();
            RebuildPlacementPreviews(); OnPropertyChanged(nameof(RenderPlacements)); RefreshExportCommands();
            AddStatus(arranged.UnplacedBoards.Count == 0 ? StatusSeverity.Success : StatusSeverity.Warning, arranged.UnplacedBoards.Count == 0 ? L("StatusPanelized", placed.Count, WorkAreaCaption) : L("StatusPanelizedUnplaced", placed.Count, arranged.UnplacedBoards.Count, WorkAreaCaption));
        }
        catch (ArgumentException exception) { AddStatus(StatusSeverity.Error, L("StatusPanelSettingsInvalid", exception.Message), exception: exception); }
    }

    private void StageAllBoards() => StageBoards(Boards.Select(board => board.Board), preserveExisting: false);

    private void StageBoards(IEnumerable<ImportedBoard> boards, bool preserveExisting)
    {
        ClearPanelMoveHistory();
        var existing = preserveExisting ? panelization?.Placements.ToList() ?? [] : [];
        var panelSize = new PcbSize(settings.WorkAreaWidthMm, settings.WorkAreaHeightMm);
        var gap = Math.Max(5, settings.BoardSpacingMm);
        var stagedToRight = existing.Where(placement => !placement.Bounds.IsEmpty && placement.Bounds.MinX >= settings.WorkAreaWidthMm).ToList();
        var firstColumnX = stagedToRight.Count == 0 ? settings.WorkAreaWidthMm + gap : stagedToRight.Max(placement => placement.Bounds.MaxX) + gap;
        var filtered = boards.Select(FilterBoardForManufacturingSide).ToList();
        var staged = stagingLayout.Arrange(filtered, panelSize, settings.BoardSpacingMm, GetCurrentMirrorMode(), firstColumnX);
        var placements = existing.Concat(staged.Placements).ToList();
        panelization = new(placements, [], GetUsedBounds(placements));
        WegstrMachine.ClearPreparedOperations();
        RebuildPlacementPreviews();
        OnPropertyChanged(nameof(RenderPlacements));
        RefreshExportCommands();
    }

    private BoardMirrorMode GetCurrentMirrorMode() => ManufacturingSide == "Bottom" && Enum.TryParse<BoardMirrorMode>(settings.BottomMirrorPolicy, true, out var mirrorMode) ? mirrorMode : BoardMirrorMode.None;

    private void RebuildPlacementPreviews()
    {
        PlacementPreviews.Clear(); foreach (var placement in panelization?.Placements ?? []) PlacementPreviews.Add(CreatePreview(placement));
        UpdatePreviewWorkspaceSize();
        OnPropertyChanged(nameof(BoardPreviewVisibility)); OnPropertyChanged(nameof(EmptyPreviewVisibility));
    }

    private void UpdatePreviewWorkspaceSize()
    {
        var panelSize = new PcbSize(settings.WorkAreaWidthMm, settings.WorkAreaHeightMm);
        var reserve = stagingLayout.Arrange(Boards.Select(board => FilterBoardForManufacturingSide(board.Board)), panelSize, settings.BoardSpacingMm, GetCurrentMirrorMode());
        var used = GetUsedBounds(panelization?.Placements ?? []);
        var gap = Math.Max(5, settings.BoardSpacingMm);
        var width = Math.Max(reserve.WorkspaceSize.Width, used.IsEmpty ? panelSize.Width : used.MaxX + gap);
        var height = Math.Max(reserve.WorkspaceSize.Height, used.IsEmpty ? panelSize.Height : used.MaxY + gap);
        if (Math.Abs(previewWorkspaceWidthMm - width) > .000001) { previewWorkspaceWidthMm = width; OnPropertyChanged(nameof(PreviewWorkspaceWidthMm)); }
        if (Math.Abs(previewWorkspaceHeightMm - height) > .000001) { previewWorkspaceHeightMm = height; OnPropertyChanged(nameof(PreviewWorkspaceHeightMm)); }
    }
    private PlacementPreviewItemViewModel CreatePreview(BoardPlacement placement)
    {
        var b = placement.Bounds; var x = b.MinX / settings.WorkAreaWidthMm * PreviewWidth; var y = b.MinY / settings.WorkAreaHeightMm * PreviewHeight;
        return new(placement.Board.DisplayName, x, PreviewHeight - y - Math.Max(3, b.Height / settings.WorkAreaHeightMm * PreviewHeight), Math.Max(3, b.Width / settings.WorkAreaWidthMm * PreviewWidth), Math.Max(3, b.Height / settings.WorkAreaHeightMm * PreviewHeight));
    }
    private ImportedBoard FilterBoardForManufacturingSide(ImportedBoard board) => ManufacturingSide == "Both" ? board : board with { Files = board.Files.Where(file => file.Layer is ManufacturingLayerKind.Profile or ManufacturingLayerKind.Drill || IsSelectedSideLayer(file.Layer)).ToList() };
    private bool IsSelectedSideLayer(ManufacturingLayerKind layer) => ManufacturingSide switch { "Top" => layer is ManufacturingLayerKind.CopperTop or ManufacturingLayerKind.SolderMaskTop or ManufacturingLayerKind.SilkScreenTop or ManufacturingLayerKind.PasteTop, "Bottom" => layer is ManufacturingLayerKind.CopperBottom or ManufacturingLayerKind.SolderMaskBottom or ManufacturingLayerKind.SilkScreenBottom or ManufacturingLayerKind.PasteBottom, _ => true };

    private bool TryGetPanelPlacements(out IReadOnlyList<BoardPlacement> placements)
    {
        placements = [];
        if (panelization is not { Placements.Count: > 0 }) { AddStatus(StatusSeverity.Warning, L("StatusNoBoardsOnPanel")); return false; }
        var panelSize = new PcbSize(settings.WorkAreaWidthMm, settings.WorkAreaHeightMm);
        var crossing = panelization.Placements.Count(placement => PanelPlacementRules.Classify(placement, panelSize) == PanelPlacementState.CrossingBoundary);
        if (crossing > 0) { AddStatus(StatusSeverity.Warning, L("StatusBoardsCrossPanelBoundary", crossing)); return false; }
        if (panelization.Placements.Any(IntersectsPin)) { AddStatus(StatusSeverity.Warning, L("PanelPinCollision")); return false; }
        placements = panelization.Placements.Where(placement => PanelPlacementRules.Classify(placement, panelSize) == PanelPlacementState.Inside).ToList();
        if (placements.Count == 0) { AddStatus(StatusSeverity.Warning, L("StatusNoBoardsOnPanel")); return false; }
        return true;
    }

    private bool IntersectsPin(BoardPlacement placement)
    {
        if (PanelPins is not { Count: > 0 } pins) return false;
        var bounds = placement.Bounds;
        return pins.Any(pin => pin.Intersects(bounds));
    }

    private void Export()
    {
        if (!TryGetPanelPlacements(out var panelPlacements)) return;
        var dialog = new SaveFileDialog { Filter = $"{L("FilterZipArchive")}|*.zip", DefaultExt = ".zip", FileName = "panelized-production-data.zip", Title = LocalizationService.Instance["Export"], OverwritePrompt = false };
        if (dialog.ShowDialog(owner) != true) return;
        if (Directory.Exists(dialog.FileName)) { AddStatus(StatusSeverity.Error, L("StatusExportFailed", L("ExportTargetIsDirectory"))); return; }
        if (File.Exists(dialog.FileName) && MessageBox.Show(owner, L("ExportOverwriteText", dialog.FileName), L("ExportOverwriteTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        var temporaryArchivePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dialog.FileName))!, $".{Path.GetFileNameWithoutExtension(dialog.FileName)}-{Guid.NewGuid():N}.tmp");
        try
        {
            var result = exporter.Export(temporaryArchivePath, panelPlacements);
            File.Move(temporaryArchivePath, dialog.FileName, overwrite: true);
            AddStatus(result.Warnings.Count == 0 ? StatusSeverity.Success : StatusSeverity.Warning, L("StatusExported", result.Entries.Count, Path.GetFileName(dialog.FileName), result.Warnings.Count), result.Warnings);
            MessageBox.Show(owner, L("ExportSuccessText", dialog.FileName), L("ExportSuccessTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) { AddStatus(StatusSeverity.Error, L("StatusExportFailed", exception.Message), exception: exception); }
        finally
        {
            if (File.Exists(temporaryArchivePath)) File.Delete(temporaryArchivePath);
        }
    }

    private void ExportWegstr()
    {
        if (!TryGetPanelPlacements(out var panelPlacements)) return;
        var dialog = new SaveFileDialog { Filter = $"{L("FilterZipArchive")}|*.zip", DefaultExt = ".zip", FileName = "wegstr-machine.zip", Title = LocalizationService.Instance["ExportWegstr"], OverwritePrompt = false };
        if (dialog.ShowDialog(owner) != true) return;
        if (Directory.Exists(dialog.FileName)) { AddStatus(StatusSeverity.Error, L("StatusWegstrExportFailed", L("ExportTargetIsDirectory"))); return; }
        if (File.Exists(dialog.FileName) && MessageBox.Show(owner, L("ExportOverwriteText", dialog.FileName), L("ExportOverwriteTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var temporaryArchivePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dialog.FileName))!, $".{Path.GetFileNameWithoutExtension(dialog.FileName)}-{Guid.NewGuid():N}.tmp");
        try
        {
            var profile = CreateWegstrProfile();
            var result = wegstrExporter.Export(temporaryArchivePath, panelPlacements, profile);
            File.Move(temporaryArchivePath, dialog.FileName, overwrite: true);
            AddStatus(result.Warnings.Count == 0 ? StatusSeverity.Success : StatusSeverity.Warning, L("StatusWegstrExported", result.Entries.Count, Path.GetFileName(dialog.FileName), result.Warnings.Count), result.Warnings);
            MessageBox.Show(owner, L("WegstrExportSuccessText", dialog.FileName), L("ExportSuccessTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentOutOfRangeException) { AddStatus(StatusSeverity.Error, L("StatusWegstrExportFailed", exception.Message), exception: exception); }
        finally
        {
            if (File.Exists(temporaryArchivePath)) File.Delete(temporaryArchivePath);
        }
    }

    private WegstrProgramSet PrepareWegstrPrograms()
    {
        if (!TryGetPanelPlacements(out var panelPlacements)) throw new InvalidOperationException(L("StatusNoBoardsOnPanel"));
        return wegstrExporter.BuildPrograms(panelPlacements, CreateWegstrProfile());
    }

    private WegstrMachineProfile CreateWegstrProfile() => new()
    {
        WorkAreaWidthMillimetres = settings.WorkAreaWidthMm,
        WorkAreaHeightMillimetres = settings.WorkAreaHeightMm,
        MaterialThicknessMillimetres = settings.WegstrMaterialThicknessMm,
        SafeZMillimetres = settings.WegstrSafeZMm,
        IsolationDepthMillimetres = settings.WegstrIsolationDepthMm,
        IsolationOffsetMillimetres = settings.WegstrIsolationOffsetMm,
        OutlineDepthMillimetres = settings.WegstrOutlineDepthMm,
        OutlineToolDiameterMillimetres = settings.WegstrOutlineToolDiameterMm,
        DrillingDepthMillimetres = settings.WegstrDrillingDepthMm,
        MillingFeedMillimetresPerMinute = settings.WegstrMillingFeedMmPerMinute,
        PlungeFeedMillimetresPerMinute = settings.WegstrPlungeFeedMmPerMinute,
        SpindleRpm = settings.WegstrSpindleRpm,
        MillingToolNumber = settings.WegstrMillingToolNumber,
        IncludeDrilling = settings.WegstrIncludeDrilling,
        IncludeOutline = settings.WegstrIncludeOutline,
        IncludeOutlineInCopper = settings.WegstrIncludeOutlineInCopper,
    };

    private void ExportTrackMaker()
    {
        if (!TryGetPanelPlacements(out var panelPlacements)) return;
        var dialog = new SaveFileDialog { Filter = $"{L("FilterZipArchive")}|*.zip", DefaultExt = ".zip", FileName = "panelized-trackmaker-board.zip", Title = LocalizationService.Instance["ExportTrackMaker"], OverwritePrompt = false };
        if (dialog.ShowDialog(owner) != true) return;
        if (Directory.Exists(dialog.FileName)) { AddStatus(StatusSeverity.Error, L("StatusTrackMakerExportFailed", L("ExportTargetIsDirectory"))); return; }
        if (File.Exists(dialog.FileName) && MessageBox.Show(owner, L("ExportOverwriteText", dialog.FileName), L("ExportOverwriteTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        var temporaryArchivePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dialog.FileName))!, $".{Path.GetFileNameWithoutExtension(dialog.FileName)}-{Guid.NewGuid():N}.tmp");
        try
        {
            var result = exporter.Export(temporaryArchivePath, panelPlacements, PanelExportLayout.TrackMaker);
            File.Move(temporaryArchivePath, dialog.FileName, overwrite: true);
            AddStatus(result.Warnings.Count == 0 ? StatusSeverity.Success : StatusSeverity.Warning, L("StatusTrackMakerExported", result.Entries.Count, Path.GetFileName(dialog.FileName), result.Warnings.Count), result.Warnings);
            MessageBox.Show(owner, L("TrackMakerExportSuccessText", dialog.FileName), L("ExportSuccessTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) { AddStatus(StatusSeverity.Error, L("StatusTrackMakerExportFailed", exception.Message), exception: exception); }
        finally
        {
            if (File.Exists(temporaryArchivePath)) File.Delete(temporaryArchivePath);
        }
    }

    private void OnOwnerLoaded(object sender, RoutedEventArgs eventArgs)
    {
        owner.Loaded -= OnOwnerLoaded;
        UpdateCache.Prune(Version.Parse(BuildStamp.Version));
        CheckForUpdates(showCurrentResult: false);
    }

    private async void CheckForUpdates(bool showCurrentResult)
    {
        IsCheckingForUpdates = true;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/pihrt-com/gerber-panelizer/releases/latest");
            request.Headers.UserAgent.ParseAdd("GerberPanelizer/1.0");
            using var response = await UpdateClient.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
            var tagName = document.RootElement.GetProperty("tag_name").GetString() ?? string.Empty;
            var releaseUrl = document.RootElement.GetProperty("html_url").GetString() ?? "https://github.com/pihrt-com/gerber-panelizer/releases";
            if (!Version.TryParse(tagName.TrimStart('v', 'V'), out var latestVersion)) throw new InvalidDataException("GitHub release does not contain a valid version tag.");
            var currentVersion = Version.Parse(BuildStamp.Version);
            if (latestVersion > currentVersion)
            {
                AddStatus(StatusSeverity.Information, L("StatusUpdateAvailable", latestVersion));
                var setupAsset = FindSetupInstaller(document.RootElement);
                var dialog = new UpdateAvailableWindow(latestVersion, setupAsset is not null,
                    document.RootElement.TryGetProperty("body", out var releaseBody) && releaseBody.ValueKind == JsonValueKind.String
                        ? releaseBody.GetString() : null) { Owner = owner };
                dialog.ShowDialog();
                switch (dialog.Action)
                {
                    case UpdateAction.Download when setupAsset is not null:
                        await DownloadSetupInstallerAsync(setupAsset, installAfterDownload: false);
                        break;
                    case UpdateAction.DownloadAndInstall when setupAsset is not null:
                        await DownloadSetupInstallerAsync(setupAsset, installAfterDownload: true);
                        break;
                    case UpdateAction.OpenReleasePage:
                        Process.Start(new ProcessStartInfo(releaseUrl) { UseShellExecute = true });
                        break;
                }
            }
            else
            {
                AddStatus(StatusSeverity.Success, L("StatusUpdateCurrent", currentVersion));
                if (showCurrentResult) MessageBox.Show(owner, L("UpdateCurrent", currentVersion), L("UpdateCheck"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
        {
            AddStatus(StatusSeverity.Warning, L("StatusUpdateFailed", exception.Message), exception: exception);
            if (showCurrentResult) MessageBox.Show(owner, L("UpdateFailed", exception.Message), L("UpdateCheck"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    private async Task DownloadSetupInstallerAsync(GitHubReleaseAsset asset, bool installAfterDownload)
    {
        if (!Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out var downloadUri) || downloadUri.Scheme != Uri.UriSchemeHttps || !downloadUri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("GitHub release setup asset does not have a trusted HTTPS download URL.");
        var safeFileName = Path.GetFileName(asset.Name);
        if (string.IsNullOrWhiteSpace(safeFileName) || !safeFileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("GitHub release setup asset has an invalid filename.");

        string destination;
        if (installAfterDownload)
        {
            var updateDirectory = UpdateCache.DirectoryPath;
            Directory.CreateDirectory(updateDirectory);
            destination = Path.Combine(updateDirectory, $"{Path.GetFileNameWithoutExtension(safeFileName)}-{Guid.NewGuid():N}.exe");
        }
        else
        {
            var dialog = new SaveFileDialog { FileName = safeFileName, DefaultExt = ".exe", Filter = LocalizationService.Instance["WindowsInstallerFilter"], Title = LocalizationService.Instance["UpdateDownload"] };
            if (dialog.ShowDialog(owner) != true) return;
            destination = dialog.FileName;
        }

        var temporaryPath = destination + ".partial";
        try
        {
            using var response = await UpdateClient.GetAsync(downloadUri, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync();
            await AtomicFileWriter.CopyAndMoveAsync(source, temporaryPath, destination);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            AddStatus(StatusSeverity.Error, L("UpdateDownloadFailed", exception.Message), exception: exception);
            MessageBox.Show(owner, L("UpdateDownloadFailed", exception.Message), L("UpdateCheck"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!installAfterDownload)
        {
            AddStatus(StatusSeverity.Success, L("StatusUpdateDownloaded", destination));
            MessageBox.Show(owner, L("UpdateDownloaded", destination), L("UpdateCheck"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true });
            AddStatus(StatusSeverity.Success, L("StatusUpdateInstallerStarted", Path.GetFileName(destination)));
            ((App)Application.Current).StartUpdateInstallerShutdown();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AddStatus(StatusSeverity.Error, L("UpdateInstallerStartFailed", exception.Message), exception: exception);
            MessageBox.Show(owner, L("UpdateInstallerStartFailed", exception.Message), L("UpdateCheck"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static GitHubReleaseAsset? FindSetupInstaller(JsonElement release)
    {
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var urlElement) ? urlElement.GetString() : null;
            if (name is not null && url is not null && name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase)) return new GitHubReleaseAsset(name, url);
        }
        return null;
    }
    private void Print()
    {
        if (!TryGetPanelPlacements(out var panelPlacements)) return;
        new PanelPrintPreviewWindow(owner, panelPlacements, Layers, WorkAreaWidthMm, WorkAreaHeightMm).ShowDialog();
        AddStatus(StatusSeverity.Information, L("StatusPrintPreviewOpened"));
    }
    private void OpenSettings()
    {
        if (!CanChangeMachineWorkArea) return;
        var dialog = new SettingsWindow(settings) { Owner = owner };
        if (dialog.ShowDialog() != true) return;
        var previousMipecMode = settings.MipecUseSimulator;
        var previousWegstrMode = settings.WegstrUseSimulator;
        settings = AppSettingsService.Load();
        if (previousMipecMode != settings.MipecUseSimulator)
            MipecMachine.ApplySimulatorPreference(settings.MipecUseSimulator);
        if (previousWegstrMode != settings.WegstrUseSimulator)
            WegstrMachine.ApplySimulatorPreference(settings.WegstrUseSimulator);
        ApplyLayerColors();
        OnPropertyChanged(nameof(MachinePositionColor));
        OnPropertyChanged(nameof(WorkAreaCaption));
        OnPropertyChanged(nameof(WorkAreaWidthMm));
        OnPropertyChanged(nameof(WorkAreaHeightMm));
        ReloadWorkAreaPresets();
        if (Boards.Count == 0) ClearPanelization(); else StageAllBoards();
        AddStatus(StatusSeverity.Information, L("StatusSettingsSaved"));
    }

    private void ReloadWorkAreaPresets()
    {
        AppSettingsService.NormalizeWorkAreaPresets(settings);
        WorkAreaPresets.Clear();
        foreach (var preset in settings.WorkAreaPresets) WorkAreaPresets.Add(new WorkAreaPresetChoice(preset.Name, preset.WidthMm, preset.HeightMm, preset.IsBuiltIn));
        selectedWorkAreaPreset = WorkAreaPresets.FirstOrDefault(preset => string.Equals(preset.Name, settings.ActiveWorkAreaPresetName, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(SelectedWorkAreaPreset));
        OnPropertyChanged(nameof(PanelMagazine));
        OnPropertyChanged(nameof(MipecPanelSimulationVisibility));
        OnPropertyChanged(nameof(PanelPins));
        OnPropertyChanged(nameof(PanelPinsVisibility));
    }

    private void ApplyLayerColors()
    {
        Layers[0].SetColor(settings.DrillColor);
        Layers[1].SetColor(settings.TopLayerColor);
        Layers[2].SetColor(settings.BottomLayerColor);
        Layers[3].SetColor(settings.OutlineColor);
        Layers[4].SetColor(settings.SilkscreenColor);
    }
    private void AddStatus(StatusSeverity severity, string message, IEnumerable<string>? details = null, Exception? exception = null)
    {
        var detailItems = details?.Where(detail => !string.IsNullOrWhiteSpace(detail)).ToArray() ?? [];
        StatusText = message; StatusEntries.Insert(0, new(DateTimeOffset.Now, severity, message, detailItems));
        var logMessage = detailItems.Length == 0 ? message : $"{message}{Environment.NewLine}{string.Join(Environment.NewLine, detailItems)}";
        if (severity == StatusSeverity.Warning) AppLog.Warning(logMessage, exception);
        if (severity == StatusSeverity.Error) AppLog.Error(logMessage, exception);
        while (StatusEntries.Count > 100) StatusEntries.RemoveAt(StatusEntries.Count - 1);
    }
    private void ClearPanelization() { ClearPanelMoveHistory(); panelization = null; PlacementPreviews.Clear(); MachinePositionHistory.Clear(); previewWorkspaceWidthMm = settings.WorkAreaWidthMm; previewWorkspaceHeightMm = settings.WorkAreaHeightMm; OnPropertyChanged(nameof(PreviewWorkspaceWidthMm)); OnPropertyChanged(nameof(PreviewWorkspaceHeightMm)); OnPropertyChanged(nameof(BoardPreviewVisibility)); OnPropertyChanged(nameof(EmptyPreviewVisibility)); OnPropertyChanged(nameof(RenderPlacements)); RefreshExportCommands(); }
    private void RefreshExportCommands() { ExportCommand.RaiseCanExecuteChanged(); ExportWegstrCommand.RaiseCanExecuteChanged(); ExportTrackMakerCommand.RaiseCanExecuteChanged(); }
    private void RefreshBoardCommands() { PanelizeCommand.RaiseCanExecuteChanged(); DeleteBoardCommand.RaiseCanExecuteChanged(); CloneBoardCommand.RaiseCanExecuteChanged(); }
    private void RefreshPanelMutationCommands()
    {
        ImportCommand.RaiseCanExecuteChanged(); NewProjectCommand.RaiseCanExecuteChanged(); LoadProjectCommand.RaiseCanExecuteChanged();
        DeleteBoardCommand.RaiseCanExecuteChanged(); CloneBoardCommand.RaiseCanExecuteChanged(); DeletePlacementCommand.RaiseCanExecuteChanged(); MovePlacementCommand.RaiseCanExecuteChanged(); RefreshPanelHistoryCommands();
        SelectSideCommand.RaiseCanExecuteChanged(); PanelizeCommand.RaiseCanExecuteChanged(); OpenSettingsCommand.RaiseCanExecuteChanged();
    }
    private void ClearPanelMoveHistory() { panelMoveHistory.Clear(); RefreshPanelHistoryCommands(); }
    private void RefreshPanelHistoryCommands() { UndoPanelMoveCommand.RaiseCanExecuteChanged(); RedoPanelMoveCommand.RaiseCanExecuteChanged(); }
    private static PcbBounds GetUsedBounds(IEnumerable<BoardPlacement> placements) => placements.Aggregate(PcbBounds.Empty, (bounds, placement) => bounds.Include(placement.Bounds));
    private sealed record PanelMoveHistoryEntry(IReadOnlyDictionary<string, PcbPoint> Before, IReadOnlyDictionary<string, PcbPoint> After);
    private sealed record GitHubReleaseAsset(string Name, string DownloadUrl);
}

public sealed class LayerItemViewModel : ObservableObject
{
    private bool isVisible = true;
    private Brush brush;
    private readonly string localizationKey;

    public LayerItemViewModel(string identifier, string localizationKey, string color)
    {
        Identifier = identifier;
        this.localizationKey = localizationKey;
        brush = CreateBrush(color);
        LocalizationService.Instance.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is "Item[]" or nameof(LocalizationService.Language)) OnPropertyChanged(nameof(Name));
        };
    }

    public string Identifier { get; }
    public string Name => LocalizationService.Instance[localizationKey];
    public Brush Brush { get => brush; private set => SetProperty(ref brush, value); }
    public bool IsVisible { get => isVisible; set => SetProperty(ref isVisible, value); }

    public void SetColor(string color) => Brush = CreateBrush(color);

    private static Brush CreateBrush(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;
}
public sealed class WorkAreaPresetChoice : ObservableObject
{
    public WorkAreaPresetChoice(string name, double widthMm, double heightMm, bool isBuiltIn)
    {
        Name = name;
        WidthMm = widthMm;
        HeightMm = heightMm;
        IsBuiltIn = isBuiltIn;
        LocalizationService.Instance.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is "Item[]" or nameof(LocalizationService.Language)) OnPropertyChanged(nameof(DisplayName));
        };
    }

    public string Name { get; }
    public double WidthMm { get; }
    public double HeightMm { get; }
    public bool IsBuiltIn { get; }
    public string DisplayName => $"{LocalizationService.Instance.LocalizeWorkAreaName(Name)} ({WidthMm:0.##} × {HeightMm:0.##} mm)";
}
public sealed class ImportedBoardItemViewModel : ObservableObject
{
    private bool isIncluded;
    public ImportedBoardItemViewModel(ImportedBoard board, bool isIncluded = true)
    {
        Board = board;
        this.isIncluded = isIncluded;
        LocalizationService.Instance.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is "Item[]" or nameof(LocalizationService.Language)) OnPropertyChanged(nameof(Detail));
        };
    }
    public ImportedBoard Board { get; } public string InstanceId => Board.Id; public IReadOnlyList<string> SourcePaths => Board.SourceFilePaths; public string Name => Board.DisplayName;
    public string Detail => Board.Bounds.IsEmpty
        ? string.Format(CultureInfo.CurrentCulture, LocalizationService.Instance["BoardDetailNoOutline"], Board.Files.Count)
        : string.Format(CultureInfo.CurrentCulture, LocalizationService.Instance["BoardDetail"], Board.Bounds.Width, Board.Bounds.Height, Board.Files.Count);
    public bool IsIncluded { get => isIncluded; set => SetProperty(ref isIncluded, value); }
}
public enum StatusSeverity { Information, Success, Warning, Error }
public sealed class StatusEntryViewModel(DateTimeOffset timestamp, StatusSeverity severity, string message, IReadOnlyList<string> details)
{
    public DateTimeOffset Timestamp { get; } = timestamp; public StatusSeverity Severity { get; } = severity; public string Message { get; } = message; public IReadOnlyList<string> Details { get; } = details; public bool HasDetails => Details.Count > 0;
}
public sealed record PlacementPreviewItemViewModel(string Name, double Left, double Top, double Width, double Height);
