using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using GerberPanelizer.Core.Machines.Mipec;
using Microsoft.Win32;

namespace GerberPanelizer.App;

internal sealed record MipecSimulatorDiagnostic(TimeSpan Time, MipecState State, string? BlockKey);

internal sealed class MipecDiagnosticsWindow : Window
{
    private sealed record DiagnosticRow(string Time, string Direction, string? Command, string? Selector,
        int? Length, string? Hex, string Event, string? State, uint? Vector, string? Leading = null);

    private readonly ObservableCollection<DiagnosticRow> rows = [];
    private readonly IReadOnlyList<MipecSimulatorDiagnostic> simulatorLog;
    private readonly DispatcherTimer timer;
    private readonly Button play;
    private readonly Button pause;
    private readonly Button step;
    private readonly Button rewind;
    private readonly Button interrupt;
    private readonly Button export;
    private readonly TextBlock position = new() { Margin = new Thickness(0, 8, 0, 8) };
    private readonly DataGrid grid;
    private MipecCaptureReplay? replay;
    private bool playing;
    private readonly Stopwatch delayClock = new();
    private TimeSpan? remaining;

    public MipecDiagnosticsWindow(Window owner, IReadOnlyList<MipecSimulatorDiagnostic> simulatorLog)
    {
        this.simulatorLog = simulatorLog;
        Owner = owner;
        Title = L("MipecDiagnostics");
        Width = 1080;
        Height = 580;
        MinWidth = 720;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel { Margin = new Thickness(16) };
        Content = panel;
        var controls = new WrapPanel();
        DockPanel.SetDock(controls, Dock.Top);
        panel.Children.Add(controls);
        var hint = new TextBlock { Text = L("MipecCaptureHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(hint, Dock.Top);
        panel.Children.Add(hint);
        DockPanel.SetDock(position, Dock.Top);
        panel.Children.Add(position);

        Add("MipecOpenCapture", Load);
        play = Add("WegstrStartContinue", Play);
        pause = Add("WegstrPause", StopPlaying);
        step = Add("MipecCaptureStep", Advance);
        rewind = Add("MipecCaptureRewind", Rewind);
        interrupt = Add("MipecCaptureInterrupt", Interrupt);
        export = Add("MipecExportDiagnostics", Export);
        var hex = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 72,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new("Consolas"),
        };
        hex.SetBinding(TextBox.TextProperty, new Binding("SelectedItem.Hex") { Mode = BindingMode.OneWay });
        var detail = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        detail.Children.Add(new TextBlock { Text = L("MipecColumnHex") });
        detail.Children.Add(hex);
        DockPanel.SetDock(detail, Dock.Bottom);
        panel.Children.Add(detail);
        grid = new DataGrid
        {
            ItemsSource = rows, IsReadOnly = true, AutoGenerateColumns = false,
            SelectionMode = DataGridSelectionMode.Single, CanUserAddRows = false,
        };
        hex.DataContext = grid;
        foreach (var (key, property) in new[]
        {
            ("MipecColumnTime", nameof(DiagnosticRow.Time)), ("MipecColumnDirection", nameof(DiagnosticRow.Direction)),
            ("MipecColumnCommand", nameof(DiagnosticRow.Command)), ("MipecColumnSelector", nameof(DiagnosticRow.Selector)),
            ("MipecColumnLength", nameof(DiagnosticRow.Length)), ("MipecLeadingByte", nameof(DiagnosticRow.Leading)),
            ("MipecColumnEvent", nameof(DiagnosticRow.Event)),
            ("MipecControllerState", nameof(DiagnosticRow.State)), ("MipecColumnVector", nameof(DiagnosticRow.Vector)),
        })
            grid.Columns.Add(new DataGridTextColumn { Header = L(key), Binding = new Binding(property) });
        panel.Children.Add(grid);
        timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        timer.Tick += (_, _) => { timer.Stop(); Advance(); if (playing) Schedule(); };
        Closed += (_, _) => timer.Stop();
        RestoreSimulatorRows();
        Refresh();

        Button Add(string key, Action action)
        {
            var button = new Button { Content = L(key), Margin = new Thickness(0, 0, 6, 6) };
            button.Click += (_, _) => action();
            controls.Children.Add(button);
            return button;
        }
    }

    private void Load()
    {
        var picker = new OpenFileDialog { Filter = "JSON Lines (*.jsonl)|*.jsonl", Title = L("MipecOpenCapture") };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            using var stream = File.OpenRead(picker.FileName);
            if (stream.Length > MipecCaptureReplay.MaximumBytes) throw new InvalidDataException();
            using var reader = new StreamReader(stream);
            replay = new MipecCaptureReplay(MipecCaptureReplay.Read(reader));
            Rewind();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            var message = exception.Data["CaptureLine"] is int line
                ? string.Format(L("MipecCaptureLineError"), line) : L("MipecCaptureError");
            MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Play()
    {
        playing = true;
        Schedule();
        Refresh();
    }

    private void StopPlaying()
    {
        if (timer.IsEnabled)
        {
            remaining = timer.Interval - delayClock.Elapsed;
            delayClock.Stop();
        }
        playing = false;
        timer.Stop();
        Refresh();
    }

    private void Schedule()
    {
        if (replay?.CanStep != true) { StopPlaying(); return; }
        var delay = remaining ?? TimeSpan.FromMilliseconds(replay.NextDelay);
        timer.Interval = delay >= TimeSpan.FromMilliseconds(1) ? delay : TimeSpan.FromMilliseconds(1);
        delayClock.Restart();
        timer.Start();
    }

    private void Advance()
    {
        remaining = null;
        delayClock.Stop();
        if (replay?.Step() is not { } entry) return;
        var time = TimeSpan.FromMilliseconds(entry.Record.Milliseconds);
        var state = entry.Status is { } recorded ? L($"MipecState{recorded.State}") + $" (0x{recorded.StateCode:X2})" : null;
        var message = L($"MipecReplay{entry.Event}");
        if (entry.PreviousState is { } from && entry.Status is { } to && from != to.State)
            message += $" · {L($"MipecState{from}")} → {L($"MipecState{to.State}")}";
        var row = new DiagnosticRow(FormatTime(time), entry.Record.Direction.ToString().ToUpperInvariant(),
            Hex(entry.Command), Hex(entry.Selector), entry.Record.Data.Length,
            Convert.ToHexString(entry.Record.Data.Span), message, state, entry.Status?.VectorIndex, Hex(entry.Status?.LeadingByte));
        rows.Add(row);
        grid.SelectedItem = row;
        grid.ScrollIntoView(row);
        Refresh();
    }

    private void Rewind()
    {
        StopPlaying();
        replay?.Rewind();
        remaining = null;
        RestoreSimulatorRows();
        Refresh();
    }

    private void Interrupt()
    {
        StopPlaying();
        if (replay is null) return;
        replay.Interrupt();
        rows.Add(new(FormatTime(TimeSpan.FromMilliseconds(replay.ElapsedMilliseconds)),
            "GAP", null, null, null, null, L("MipecReplayGap"), null, null));
        Refresh();
    }

    private void RestoreSimulatorRows()
    {
        rows.Clear();
        foreach (var entry in simulatorLog)
            rows.Add(new(FormatTime(entry.Time), L("WegstrSimulatorLabel"), null, null, null, null,
                L(entry.BlockKey ?? "MipecSimulatorStateChanged"), L($"MipecState{entry.State}"), null));
    }

    private void Refresh()
    {
        play.IsEnabled = step.IsEnabled = replay?.CanStep == true && !playing;
        pause.IsEnabled = playing;
        rewind.IsEnabled = replay is not null;
        interrupt.IsEnabled = replay is not null;
        export.IsEnabled = rows.Count != 0;
        var state = replay?.CurrentStatus is { } value
            ? $"{L($"MipecState{value.State}")} · {value.VectorIndex:N0}" : L("MipecUnknown");
        position.Text = replay is null ? L("MipecNoCapture") : $"{replay.Position:N0} / {replay.Count:N0}   ·   {state}";
    }

    private void Export()
    {
        var picker = new SaveFileDialog { Filter = "JSON (*.json)|*.json", DefaultExt = ".json",
            FileName = "mipec-diagnostics.json", Title = L("MipecExportDiagnostics") };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var redacted = rows.Select(row => new { row.Time, row.Direction, row.Command, row.Length, row.Event, row.State, row.Vector });
            File.WriteAllText(picker.FileName, JsonSerializer.Serialize(redacted, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, L("MipecCaptureError"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string FormatTime(TimeSpan time) => time.TotalSeconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
    private static string? Hex(byte? value) => value is byte number ? $"0x{number:X2}" : null;
    private static string L(string key) => LocalizationService.Instance[key];
}
