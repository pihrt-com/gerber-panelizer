using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Panelization;

namespace GerberPanelizer.App;

internal sealed class MipecPlanWindow : Window
{
    private sealed record ToolChoice(int? Number, string Label);
    private sealed record PlanRow(int Number, string Operation, string Elements, string Moves, string Diameter, string Area,
        string Tool, string Slot, string Check);

    public MipecPlanWindow(Window owner, IReadOnlyList<BoardPlacement> boards, IReadOnlyList<MipecTool> tools)
    {
        Owner = owner;
        Title = L("MipecPanelJobPreview");
        Width = 1040;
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
        var choices = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        top.Children.Add(choices);
        var items = new[] { new ToolChoice(null, "—") }
            .Concat(tools.Select(tool => new ToolChoice(tool.Number, $"T{tool.Number} · {tool.Name}"))).ToArray();
        var copper = AddChoice("MipecCopperTool");
        var outline = AddChoice("MipecOutlineTool");
        var summary = new TextBlock { Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        top.Children.Add(summary);

        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false, CanUserSortColumns = false };
        foreach (var (key, property) in new[]
        {
            ("MipecOrder", nameof(PlanRow.Number)), ("WegstrOperations", nameof(PlanRow.Operation)),
            ("MipecSourceElements", nameof(PlanRow.Elements)), ("MipecEstimatedMoves", nameof(PlanRow.Moves)),
            ("MipecToolDiameter", nameof(PlanRow.Diameter)),
            ("MipecPanelArea", nameof(PlanRow.Area)), ("MipecToolNumber", nameof(PlanRow.Tool)),
            ("MipecToolSlotLabel", nameof(PlanRow.Slot)), ("MipecToolCheck", nameof(PlanRow.Check)),
        })
            grid.Columns.Add(new DataGridTextColumn { Header = L(key), Binding = new Binding(property) });
        panel.Children.Add(grid);
        MipecPanelPlan? geometry = null;
        var closed = false;
        copper.SelectionChanged += (_, _) => Refresh();
        outline.SelectionChanged += (_, _) => Refresh();
        Closed += (_, _) => closed = true;
        ContentRendered += async (_, _) =>
        {
            if (geometry is not null) return;
            summary.Text = L("MipecPlanReading");
            try
            {
                geometry = await Task.Run(() => MipecPanelPlanner.ReadGeometry(boards));
                if (!closed) Refresh();
            }
            catch (Exception exception) when (exception is FormatException or OverflowException or InvalidOperationException or ArgumentException)
            {
                if (!closed) summary.Text = L("MipecPlanReadError");
                AppLog.Warning("MIPEC panel preview could not read source geometry.", exception);
            }
        };

        ComboBox AddChoice(string key)
        {
            choices.Children.Add(new TextBlock { Text = L(key), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            var box = new ComboBox { ItemsSource = items, DisplayMemberPath = nameof(ToolChoice.Label), SelectedIndex = 0,
                Width = 160, Margin = new Thickness(0, 0, 14, 0) };
            choices.Children.Add(box);
            return box;
        }

        void Refresh()
        {
            if (geometry is null) return;
            var plan = MipecPanelPlanner.AssignTools(geometry, tools, (copper.SelectedItem as ToolChoice)?.Number,
                (outline.SelectedItem as ToolChoice)?.Number);
            grid.ItemsSource = plan.Operations.Select((operation, i) => new PlanRow(i + 1,
                L($"MipecPlan{operation.Kind}"), operation.Elements.ToString("N0"), operation.EstimatedMoves?.ToString("N0") ?? "—",
                operation.Diameter?.ToString("0.###") ?? "—",
                operation.Bounds.IsEmpty ? "—" : $"{operation.Bounds.MinX:0.##}, {operation.Bounds.MinY:0.##} → {operation.Bounds.MaxX:0.##}, {operation.Bounds.MaxY:0.##}",
                operation.Tool is { } tool ? $"T{tool.Number} · {tool.Name}" : "—",
                operation.Tool?.Slot?.ToString() ?? "—", L($"MipecMatch{operation.ToolMatch}"))).ToArray();
            var sequence = new List<string>();
            int? previous = null;
            foreach (var operation in plan.Operations)
            {
                int? number = operation.ToolMatch == MipecToolMatch.Assigned ? operation.Tool?.Number : null;
                if (number != previous || sequence.Count == 0) sequence.Add(number is int tool ? $"T{tool}" : "—");
                previous = number;
            }
            summary.Text = string.Format(L("MipecPlanSummary"), plan.Boards,
                plan.Operations.Count, plan.SourceWarnings, string.Join(" → ", sequence));
        }
    }

    private static string L(string key) => LocalizationService.Instance[key];
}
