using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Panelization;

namespace GerberPanelizer.App;

internal sealed class MipecPlanWindow : Window
{
    private sealed record ToolChoice(int? Number, string Label, bool Automatic = false);

    private sealed class PlanRow(int number, MipecPlanOperation operation, IReadOnlyList<ToolChoice> choices,
        ToolChoice initialChoice, Action changed) : ObservableObject
    {
        private ToolChoice selection = initialChoice;
        private string slot = "—";
        private string check = string.Empty;

        public int Number { get; } = number;
        public string Operation { get; } = L($"MipecPlan{operation.Kind}");
        public string Elements { get; } = operation.Elements.ToString("N0");
        public string Moves { get; } = operation.EstimatedMoves?.ToString("N0") ?? "—";
        public string Diameter { get; } = operation.Diameter?.ToString("0.###") ?? "—";
        public string Area { get; } = operation.Bounds.IsEmpty ? "—"
            : $"{operation.Bounds.MinX:0.##}, {operation.Bounds.MinY:0.##} → {operation.Bounds.MaxX:0.##}, {operation.Bounds.MaxY:0.##}";
        public IReadOnlyList<ToolChoice> Choices { get; } = choices;
        public ToolChoice Selection
        {
            get => selection;
            set { if (value is not null && Choices.Contains(value) && SetProperty(ref selection, value)) changed(); }
        }
        public string Slot => slot;
        public string Check => check;
        public bool IsSkipped => !Selection.Automatic && Selection.Number is null;

        public void Update(MipecPlanOperation result)
        {
            SetProperty(ref slot, result.Tool?.Slot?.ToString() ?? "—", nameof(Slot));
            var text = L(IsSkipped ? "MipecPlanSkipOperation" : $"MipecMatch{result.ToolMatch}");
            if (selection.Automatic && result.Tool is { } tool)
                text = $"T{tool.Number} · {text}";
            if (result.HasDrillDiameterMismatch)
                text += $" · {string.Format(L("MipecDrillDiameterMismatch"), result.Tool!.Diameter, result.Diameter)}";
            SetProperty(ref check, text, nameof(Check));
        }
    }

    public MipecPlanWindow(Window owner, IReadOnlyList<BoardPlacement> boards, IReadOnlyList<MipecTool> tools,
        MipecViewModel machine, MipecMachiningProfile profile)
    {
        Owner = owner;
        Title = L("MipecPanelJobPreview");
        Width = 1180;
        Height = 470;
        MinWidth = 680;
        MinHeight = 330;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel { Margin = new Thickness(16) };
        Content = panel;
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        top.Children.Add(new TextBlock { Text = L("MipecJobPreviewHint"), TextWrapping = TextWrapping.Wrap });
        top.Children.Add(new TextBlock { Text = string.Format(L("MipecMachiningSummary"), profile.MaterialThicknessMm, profile.SafeZMm,
            profile.IsolationDepthMm, profile.OutlineDepthMm, profile.DrillingDepthMm), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        var noTool = new ToolChoice(null, L("MipecPlanSkipOperation"));
        var autoTool = new ToolChoice(null, L("MipecPlanAutomaticTool"), Automatic: true);
        IReadOnlyList<ToolChoice> ChoicesFor(MipecOperationKind operation)
        {
            ToolChoice[] compatible = [noTool, .. tools.Where(tool => MipecPanelPlanner.IsToolCompatible(operation, tool))
                .Select(tool => new ToolChoice(tool.Number, $"T{tool.Number} · {tool.Name} · {tool.Diameter:0.###} mm"))];
            return operation == MipecOperationKind.Drill ? [autoTool, .. compatible] : compatible;
        }
        var summary = new TextBlock { Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap };
        top.Children.Add(summary);
        var actions = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
        DockPanel.SetDock(actions, Dock.Bottom);
        panel.Children.Add(actions);
        var start = new Button { Content = machine.PanelStartLabel, ToolTip = L("MachineHintStart"), IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
        ToolTipService.SetShowOnDisabled(start, true);
        DockPanel.SetDock(start, Dock.Right);
        actions.Children.Add(start);
        var simulationStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        actions.Children.Add(simulationStatus);

        var grid = new DataGrid { ToolTip = L("MipecJobPreviewHint"), IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserSortColumns = false };
        foreach (var (key, property) in new[]
        {
            ("MipecOrder", nameof(PlanRow.Number)), ("WegstrOperations", nameof(PlanRow.Operation)),
            ("MipecSourceElements", nameof(PlanRow.Elements)), ("MipecEstimatedMoves", nameof(PlanRow.Moves)),
            ("MipecToolDiameter", nameof(PlanRow.Diameter)), ("MipecPanelArea", nameof(PlanRow.Area)),
        })
            grid.Columns.Add(new DataGridTextColumn { Header = L(key), Binding = new Binding(property) });
        var picker = new FrameworkElementFactory(typeof(ComboBox));
        picker.SetValue(ToolTipService.ToolTipProperty, L("MachineHintOperationTool"));
        picker.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(PlanRow.Choices)));
        picker.SetBinding(Selector.SelectedItemProperty, new Binding(nameof(PlanRow.Selection)) { Mode = BindingMode.OneWay });
        picker.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((sender, _) =>
        {
            if (sender is ComboBox { DataContext: PlanRow row, SelectedItem: ToolChoice selection })
                row.Selection = selection;
        }));
        picker.SetValue(ItemsControl.DisplayMemberPathProperty, nameof(ToolChoice.Label));
        picker.SetValue(AutomationProperties.NameProperty, L("MipecToolNumber"));
        grid.Columns.Add(new DataGridTemplateColumn { Header = L("MipecToolNumber"), Width = 200,
            CellTemplate = new DataTemplate { VisualTree = picker } });
        grid.Columns.Add(new DataGridTextColumn { Header = L("MipecToolSlotLabel"), Binding = new Binding(nameof(PlanRow.Slot)) });
        grid.Columns.Add(new DataGridTextColumn { Header = L("MipecToolCheck"), Binding = new Binding(nameof(PlanRow.Check)) });
        panel.Children.Add(grid);
        MipecPanelPlan? geometry = null;
        MipecPanelPlan? selectedPlan = null;
        PlanRow[] rows = [];
        var closed = false;
        var preparing = false;
        machine.PropertyChanged += ConnectionChanged;
        Closed += (_, _) => { closed = true; machine.PropertyChanged -= ConnectionChanged; };
        void ConnectionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (!preparing) Refresh();
        }
        start.Click += async (_, _) =>
        {
            if (selectedPlan is not { } plan || !MipecPanelSimulation.CanBuild(plan, profile) || !machine.CanStartPanelSimulation) return;
            preparing = true;
            start.IsEnabled = false;
            grid.IsEnabled = false;
            simulationStatus.Text = L("MipecPanelSimulationPreparing");
            MipecPanelSimulation? simulation = null;
            string? preparationError = null;
            try
            {
                simulation = await Task.Run(() => MipecPanelSimulation.Build(plan, profile)).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArithmeticException or ArgumentException)
            {
                preparationError = (exception.Message.StartsWith("MipecPanelSimulation", StringComparison.Ordinal) || exception.Message == "MipecInvalidMachiningSettings")
                    ? exception.Message : "MipecPanelSimulationNoGeometry";
                AppLog.Warning("MIPEC panel simulation could not construct virtual toolpaths.", exception);
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (closed) return;
                var error = simulation is null ? preparationError : machine.StartPanelSimulation(simulation);
                if (error is null)
                {
                    Close();
                    return;
                }
                preparing = false;
                grid.IsEnabled = true;
                Refresh();
                if (machine.CanStartPanelSimulation) simulationStatus.Text = L(error);
            });
        };
        Refresh();
        ContentRendered += async (_, _) =>
        {
            if (geometry is not null) return;
            summary.Text = L("MipecPlanReading");
            try
            {
                geometry = await Task.Run(() => MipecPanelPlanner.ReadGeometry(boards));
                if (closed) return;
                rows = geometry.Operations.Select((operation, i) => operation.Kind == MipecOperationKind.Drill
                    ? new PlanRow(i + 1, operation, ChoicesFor(operation.Kind), autoTool, Refresh)
                    : new PlanRow(i + 1, operation, ChoicesFor(operation.Kind), noTool, Refresh)).ToArray();
                Refresh();
                grid.ItemsSource = rows;
            }
            catch (Exception exception) when (exception is FormatException or OverflowException or InvalidOperationException or ArgumentException)
            {
                if (!closed) summary.Text = L("MipecPlanReadError");
                AppLog.Warning("MIPEC panel preview could not read source geometry.", exception);
            }
        };

        void Refresh()
        {
            if (closed) return;
            start.Content = machine.PanelStartLabel;
            start.Visibility = machine.PanelStartVisibility;
            if (geometry is null) { simulationStatus.Text = machine.PanelStartStatus; return; }
            var overrides = rows.Where(row => !row.Selection.Automatic)
                .ToDictionary(row => row.Number - 1, row => row.Selection.Number);
            var plan = MipecPanelPlanner.AssignTools(geometry, tools, overrides: overrides);
            for (var index = 0; index < rows.Length; index++) rows[index].Update(plan.Operations[index]);
            var included = plan with { Operations = plan.Operations.Where((_, index) => !rows[index].IsSkipped).ToArray() };
            selectedPlan = included;
            var sequence = new List<string>();
            int? previous = null;
            foreach (var operation in included.Operations)
            {
                int? number = operation.ToolMatch == MipecToolMatch.Assigned ? operation.Tool?.Number : null;
                if (number != previous || sequence.Count == 0) sequence.Add(number is int tool ? $"T{tool}" : "—");
                previous = number;
            }
            summary.Text = string.Format(L("MipecPlanSummary"), plan.Boards,
                included.Operations.Count, plan.SourceWarnings, string.Join(" → ", sequence));
            start.IsEnabled = MipecPanelSimulation.CanBuild(included, profile) && machine.CanStartPanelSimulation;
            simulationStatus.Text = !machine.Connected || !machine.SimulatorConnected ? machine.PanelStartStatus :
                !profile.IsValid ? L("MipecInvalidMachiningSettings") : included.Operations.Count == 0 ? L("MipecPlanNothingSelected") :
                !MipecPanelSimulation.CanBuild(included) ? L("MipecPanelSimulationNeedsTools")
                : !start.IsEnabled ? machine.PanelStartStatus : string.Empty;
        }
    }

    private static string L(string key) => LocalizationService.Instance[key];
}
