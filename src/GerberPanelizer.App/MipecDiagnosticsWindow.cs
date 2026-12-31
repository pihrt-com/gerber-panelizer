using System.Collections.ObjectModel;
using System.Collections.Specialized;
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

internal sealed record MipecSessionDiagnostic(TimeSpan Time, MipecState? State, string EventKey,
    bool IsLive = false, MipecRecordedStatus? Sample = null, MipecState? PreviousState = null, MipecWireEvent? Wire = null)
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
}

internal sealed class MipecDiagnosticsWindow : Window
{
    private sealed record DiagnosticRow(string Time, string Direction, string? Command, string? Selector,
        int? Length, string? Hex, string Event, string? State, uint? Vector, string? Leading = null,
        string? Cover = null, string? Output1 = null, string? Output2 = null, string? Value = null);

    private readonly ObservableCollection<DiagnosticRow> rows = [];
    private readonly MipecViewModel machine;
    private int overviewCount;
    private readonly List<Button> faultButtons = [];
    private readonly ObservableCollection<MipecSessionDiagnostic> sessionLog;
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

    public MipecDiagnosticsWindow(Window owner, ObservableCollection<MipecSessionDiagnostic> sessionLog, MipecViewModel machine)
    {
        this.sessionLog = sessionLog;
        this.machine = machine;
        Owner = owner;
        Title = L("MipecDiagnostics");
        Width = 1280;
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

        var read = new Button { Content = L("MipecDiagnosticRefresh"), ToolTip = L("MipecLiveReadoutsHint"),
            Command = machine.ActionCommand, CommandParameter = "LiveReadouts", Margin = new Thickness(0, 0, 12, 6) };
        ToolTipService.SetShowOnDisabled(read, true);
        controls.Children.Add(read);
        foreach (var fault in new[] { "Cover", "Air", "Reference", "Emergency" })
        {
            var button = new Button { Command = machine.ActionCommand, CommandParameter = $"Fault {fault}",
                ToolTip = L("MachineHintFault"), Margin = new Thickness(0, 0, 6, 6),
                Content = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 170 } };
            ToolTipService.SetShowOnDisabled(button, true);
            faultButtons.Add(button);
            controls.Children.Add(button);
        }
        Add("MipecOpenCapture", Load);
        play = Add("WegstrStartContinue", Play);
        pause = Add("WegstrPause", StopPlaying);
        step = Add("MipecCaptureStep", Advance);
        rewind = Add("MipecCaptureRewind", Rewind);
        interrupt = Add("MipecCaptureInterrupt", Interrupt);
        export = Add("MipecExportDiagnostics", Export);
        var hex = new TextBox
        {
            ToolTip = L("MachineHintCaptureHex"), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 72,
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
            ToolTip = L("MachineHintCaptureRows"), ItemsSource = rows, IsReadOnly = true, AutoGenerateColumns = false,
            SelectionMode = DataGridSelectionMode.Single, CanUserAddRows = false,
        };
        hex.DataContext = grid;
        foreach (var (key, property) in new[]
        {
            ("MipecColumnTime", nameof(DiagnosticRow.Time)), ("MipecColumnDirection", nameof(DiagnosticRow.Direction)),
            ("MipecColumnCommand", nameof(DiagnosticRow.Command)), ("MipecColumnSelector", nameof(DiagnosticRow.Selector)),
            ("MipecColumnLength", nameof(DiagnosticRow.Length)), ("MipecLeadingByte", nameof(DiagnosticRow.Leading)),
            ("MipecColumnEvent", nameof(DiagnosticRow.Event)), ("MipecDiagnosticValue", nameof(DiagnosticRow.Value)),
            ("MipecControllerState", nameof(DiagnosticRow.State)), ("MipecColumnVector", nameof(DiagnosticRow.Vector)),
            ("MipecCover", nameof(DiagnosticRow.Cover)), ("MipecOutput1", nameof(DiagnosticRow.Output1)),
            ("MipecOutput2", nameof(DiagnosticRow.Output2)),
        })
            grid.Columns.Add(new DataGridTextColumn { Header = L(key), Binding = new Binding(property) });
        panel.Children.Add(grid);
        timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        timer.Tick += (_, _) => { timer.Stop(); Advance(); if (playing) Schedule(); };
        sessionLog.CollectionChanged += SessionChanged;
        machine.PropertyChanged += MachineChanged;
        Closed += (_, _) =>
        {
            timer.Stop();
            sessionLog.CollectionChanged -= SessionChanged;
            machine.PropertyChanged -= MachineChanged;
        };
        RestoreSessionRows();
        Refresh();

        Button Add(string key, Action action)
        {
            var button = new Button { Content = L(key), ToolTip = L($"MachineHintCapture{key}"), Margin = new Thickness(0, 0, 6, 6) };
            ToolTipService.SetShowOnDisabled(button, true);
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
        var row = WithSample(new(FormatTime(time), entry.Record.Direction.ToString().ToUpperInvariant(),
            Hex(entry.Command), Hex(entry.Selector), entry.Record.Data.Length,
            Convert.ToHexString(entry.Record.Data.Span), L($"MipecReplay{entry.Event}"), null, null),
            entry.Status, entry.PreviousState);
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
        RestoreSessionRows();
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

    private void RestoreSessionRows()
    {
        rows.Clear();
        overviewCount = 0;
        RefreshOverview();
        foreach (var entry in sessionLog) rows.Add(SessionRow(entry));
    }

    private void SessionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Remove)
            rows.RemoveAt(overviewCount + args.OldStartingIndex);
        if (args is { Action: NotifyCollectionChangedAction.Add, NewItems: not null })
        {
            var row = SessionRow((MipecSessionDiagnostic)args.NewItems[0]!);
            rows.Insert(overviewCount + args.NewStartingIndex, row);
            if (replay is null) grid.ScrollIntoView(row);
        }
        Refresh();
    }

    private void MachineChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => RefreshOverview();

    private void RefreshOverview()
    {
        var timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", System.Globalization.CultureInfo.InvariantCulture);
        var index = 0;
        foreach (var (key, value) in new[]
        {
            ("MipecCommunication", machine.ConnectedLabel), ("MipecController", machine.State),
            ("MipecCover", machine.Cover), ("MipecCompressedAir", machine.Air),
            ("MipecReferenced", machine.Referenced),
        })
        {
            var label = L(key);
            var row = new DiagnosticRow(timestamp, L("MipecDiagnosticOverview"), null, null, null, null,
                label, null, null, Value: value);
            if (index >= overviewCount) { rows.Insert(index, row); overviewCount++; }
            else if (rows[index].Event != label || rows[index].Value != value) rows[index] = row;
            index++;
        }
        var faultLabels = new[] { machine.CoverFault, machine.AirFault, machine.ReferenceFault, machine.EmergencyFault };
        for (var faultIndex = 0; faultIndex < faultButtons.Count; faultIndex++)
        {
            faultButtons[faultIndex].Visibility = machine.SimulatorControlsVisibility;
            ((TextBlock)faultButtons[faultIndex].Content).Text = faultLabels[faultIndex];
        }
    }

    private static DiagnosticRow SessionRow(MipecSessionDiagnostic entry)
    {
        if (entry.Wire is { } wire)
            return new(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", System.Globalization.CultureInfo.InvariantCulture), wire.Direction, Hex(wire.Command), Hex(wire.Selector),
                wire.Length, wire.Hex, L(entry.EventKey), null, null, Value: wire.Details);
        var sample = entry.Sample;
        return WithSample(new(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", System.Globalization.CultureInfo.InvariantCulture),
            L(entry.IsLive ? "MipecLiveSource" : "WegstrSimulatorLabel"),
            sample is null ? null : Hex(MipecStatusParser.Command), null,
            sample is null ? null : MipecStatusParser.ReplyLength,
            sample is null ? null : Convert.ToHexString(sample.Payload.Span),
            L(entry.EventKey), entry.State is { } state ? L($"MipecState{state}") : null, null),
            sample, entry.PreviousState);
    }

    private static DiagnosticRow WithSample(DiagnosticRow row, MipecRecordedStatus? sample, MipecState? previous)
    {
        if (sample is null) return row;
        var state = L($"MipecState{sample.State}");
        return row with
        {
            Event = previous is { } from && from != sample.State
                ? $"{row.Event} · {L($"MipecState{from}")} → {state}" : row.Event,
            State = $"{state} (0x{sample.StateCode:X2})", Vector = sample.VectorIndex, Leading = Hex(sample.LeadingByte),
            Cover = L(MipecViewModel.CoverStatusKey(sample)),
            Output1 = L(sample.Output1 ? "MipecYes" : "MipecNo"),
            Output2 = L(sample.Output2 ? "MipecYes" : "MipecNo"),
        };
    }

    private void Refresh()
    {
        play.IsEnabled = step.IsEnabled = replay?.CanStep == true && !playing;
        pause.IsEnabled = playing;
        rewind.IsEnabled = replay is not null;
        interrupt.IsEnabled = replay is not null;
        export.IsEnabled = rows.Count != 0;
        var state = replay?.CurrentStatus is { } value
            ? $"{L($"MipecState{value.State}")} · {value.VectorIndex:N0} · {L(MipecViewModel.CoverStatusKey(value))}"
            : L("MipecUnknown");
        position.Text = replay is null ? L("MipecNoCapture") : $"{replay.Position:N0} / {replay.Count:N0}   ·   {state}";
    }

    private void Export()
    {
        var picker = new SaveFileDialog { Filter = "JSON (*.json)|*.json", DefaultExt = ".json",
            FileName = "mipec-diagnostics.json", Title = L("MipecExportDiagnostics") };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var redacted = rows.Select(row => new
            {
                row.Time, row.Direction, row.Command, row.Length, row.Event, row.State, row.Vector,
                row.Cover, row.Output1, row.Output2, row.Value,
            });
            File.WriteAllText(picker.FileName, JsonSerializer.Serialize(redacted, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, L("MipecCaptureError"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string FormatTime(TimeSpan time) => time.ToString(@"d\.hh\:mm\:ss\.fff", System.Globalization.CultureInfo.InvariantCulture);
    private static string? Hex(byte? value) => value is byte number ? $"0x{number:X2}" : null;
    private static string L(string key) => LocalizationService.Instance[key];
}
