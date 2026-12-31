using GerberPanelizer.Core.Geometry;

namespace GerberPanelizer.Core.Machines.Mipec;

public enum MipecState { Initializing, Emergency, NotReferenced, Referencing, Idle, Active, Braking, Pause, Waiting, NoAir, Unknown }
public enum MipecAction { Reference, Jog, Zero, GoToZero, SpindleOn, SpindleOff, Open, Close, Take, Return, Change, Release, RestoreTool, Start, Pause, Stop, Recover, Advance }
public enum MipecOccupancy { Unknown, Empty, Occupied }
public enum MipecSpindleTool { Unknown, Empty, Loaded, Changing, Error }
public enum MipecFault { Cover, Air, Reference, Emergency }
public readonly record struct MipecPosition(double X, double Y, double Z);
public sealed record MipecSlot(int Position, MipecTool? Assignment, MipecOccupancy Occupancy);
public sealed record MipecLubricationStage(int SpeedPercent, int Seconds);
public sealed record MipecLubricationRun(int Stage, int StageCount, int SpeedPercent,
    TimeSpan StageRemaining, TimeSpan Remaining, double Progress);
public sealed record MipecReferenceRun(bool ZOnly, double Progress, string? ResultKey);
public sealed record MipecSnapshot(bool Connected, MipecState State, bool? Referenced, bool? CoverClosed,
    bool? AirAvailable, bool? ColletClosed, bool SpindleOn, MipecSpindleTool ToolState,
    int? ToolNumber, MipecPosition Position, MipecPosition Origin, int Progress, int Total);

public static class MipecSafetyInterlocks
{
    public static bool HasSecuredTool(MipecSnapshot state) =>
        state is { ToolState: MipecSpindleTool.Loaded, ToolNumber: > 0, ColletClosed: true };

    public static string? BlockReason(MipecSnapshot state, MipecAction action, bool inventoryKnown,
        bool toolMatches, bool positionAllowed)
    {
        if (!Enum.IsDefined(action)) return "MipecBlockedState";
        if (!state.Connected) return "MipecBlockedConnection";
        if (action == MipecAction.Stop && state.State is MipecState.Active or MipecState.Pause or MipecState.Waiting)
            return null;
        if (action == MipecAction.SpindleOff && state.State == MipecState.Idle) return null;
        if (action == MipecAction.Pause && state.State == MipecState.Active) return null;
        if (state.State is MipecState.Emergency or MipecState.NoAir or MipecState.Unknown)
            return "MipecBlockedState";
        if (state.CoverClosed != true) return "MipecBlockedCover";
        if (state.AirAvailable != true) return "MipecBlockedAir";
        if (action == MipecAction.Recover && state.State is MipecState.Pause or MipecState.Waiting &&
            state.Referenced is not null && state.ColletClosed == true && inventoryKnown)
            return null;
        var stateAllowed = action switch
        {
            MipecAction.Reference => state.State is MipecState.Idle or MipecState.NotReferenced,
            MipecAction.Start => state.State is MipecState.Idle or MipecState.Pause,
            MipecAction.Advance => state.State == MipecState.Active,
            MipecAction.Pause or MipecAction.Recover => false,
            _ => state.State == MipecState.Idle,
        };
        if (!stateAllowed) return "MipecBlockedState";
        if (action != MipecAction.Reference && state.Referenced != true) return "MipecBlockedReference";
        if (!inventoryKnown || !toolMatches) return "MipecBlockedTool";
        if (!positionAllowed) return "MipecBlockedRange";
        var mayHaveOpenCollet = action is MipecAction.Close or MipecAction.Release or MipecAction.RestoreTool or MipecAction.Advance ||
            action == MipecAction.Start && state.State == MipecState.Pause;
        if (state.ColletClosed is null || !mayHaveOpenCollet && state.ColletClosed != true)
            return "MipecBlockedCollet";
        if (action == MipecAction.SpindleOn && !HasSecuredTool(state)) return "MipecBlockedTool";
        if (state.SpindleOn && action is MipecAction.Reference or MipecAction.Open or MipecAction.Close or
            MipecAction.Take or MipecAction.Return or MipecAction.Change or MipecAction.Release or MipecAction.RestoreTool)
            return "MipecBlockedSpindle";
        if (action == MipecAction.Start && (state.Total <= 0 || state.Progress >= state.Total))
            return "MipecBlockedJob";
        return null;
    }
}

public sealed class MipecSimulator
{
    public const double Travel = 100;
    public const int PanelTickMilliseconds = 40;
    public const int DefaultSimulationIntervalMs = 100;
    private const double ReturnClearance = 2;
    private const double ReturnDistancePerTick = 0.8;
    private readonly HashSet<MipecFault> faults = [];
    private readonly HashSet<int> missingTools = [];
    private readonly Queue<MipecPosition> returnWaypoints = new();
    private MipecToolLibrary library = new([]);
    private MipecPanelPlayback? panelPlayback;
    private TimeSpan panelTimeStep;
    private MipecPosition referenceStart;
    private const int ReferenceTickCount = 10;
    private int referenceTick;
    public static IReadOnlyList<MipecLubricationStage> LubricationStages { get; } = Array.AsReadOnly<MipecLubricationStage>([
        new(25, 10), new(40, 10), new(60, 20), new(0, 10), new(40, 10),
        new(60, 10), new(0, 10), new(60, 10), new(80, 20),
    ]);
    public static TimeSpan LubricationDuration => TimeSpan.FromSeconds(LubricationStages.Sum(stage => stage.Seconds));
    private int lubricationStage;
    private TimeSpan lubricationStageElapsed;
    public MipecLubricationRun? LubricationRun { get; private set; }
    public MipecSnapshot Snapshot { get; private set; } = Offline();
    public MipecReferenceRun? ReferenceRun { get; private set; }
    public bool IsReferencing => ReferenceRun is { ResultKey: null };
    public bool IsLubricating => LubricationStatusKey == "MipecLubricationRunning";
    public string? LubricationStatusKey { get; private set; }
    public bool IsReturningToZero => returnWaypoints.Count > 0;
    public bool IsPanelSimulationOpen => panelPlayback is not null && Snapshot.State is MipecState.Active or MipecState.Pause;
    public bool IsPanelSimulationCompleted => panelPlayback?.Completed == true &&
        Snapshot.State == MipecState.Idle && Snapshot.Progress == Snapshot.Total;
    public MipecPanelFrame? PanelFrame => panelPlayback?.Frame;
    public MipecPanelMagazine? PanelMagazine => panelPlayback?.Magazine;
    public event Action? Changed;

    public IReadOnlyList<MipecSlot> Slots => Enumerable.Range(1, MipecToolLibrary.SlotCount)
        .Select(position =>
        {
            var tool = library.Tools.SingleOrDefault(tool => tool.Slot == position);
            var occupancy = !Snapshot.Connected || Snapshot.ToolState is MipecSpindleTool.Unknown or MipecSpindleTool.Error
                ? MipecOccupancy.Unknown
                : tool is null || tool.Number == Snapshot.ToolNumber || missingTools.Contains(tool.Number)
                    ? MipecOccupancy.Empty : MipecOccupancy.Occupied;
            return new MipecSlot(position, tool, occupancy);
        }).ToArray();

    public void LoadLibrary(MipecToolLibrary value)
    {
        if (Snapshot.Connected) throw new InvalidOperationException();
        library = value;
        Changed?.Invoke();
    }

    public void Connect()
    {
        if (Snapshot.Connected) return;
        faults.Clear();
        missingTools.Clear();
        ReferenceRun = null;
        LubricationStatusKey = null;
        LubricationRun = null;
        Publish(Offline() with { Connected = true, State = MipecState.Initializing });
        Publish(Snapshot with { State = MipecState.NotReferenced, Referenced = false, CoverClosed = true,
            AirAvailable = true, ColletClosed = true, ToolState = MipecSpindleTool.Empty });
    }

    public void Disconnect()
    {
        AbortReference("MipecBlockedConnection");
        StopLubrication();
        returnWaypoints.Clear();
        panelPlayback = null;
        Publish(Offline());
    }

    public bool HasFault(MipecFault fault) => faults.Contains(fault);

    public void ToggleFault(MipecFault fault)
    {
        if (!Snapshot.Connected || !Enum.IsDefined(fault)) return;
        returnWaypoints.Clear();
        panelPlayback = null;
        var active = faults.Add(fault);
        StopLubrication();
        if (!active) faults.Remove(fault);
        var interruptedReference = IsReferencing;
        if (interruptedReference)
            AbortReference(fault switch
            {
                MipecFault.Cover => "MipecBlockedCover",
                MipecFault.Air => "MipecBlockedAir",
                MipecFault.Reference => "MipecBlockedReference",
                _ => "MipecStateEmergency",
            });
        var state = faults.Contains(MipecFault.Emergency) ? MipecState.Emergency :
            faults.Contains(MipecFault.Air) ? MipecState.NoAir : MipecState.Waiting;
        Publish(Snapshot with
        {
            State = state, CoverClosed = !faults.Contains(MipecFault.Cover), AirAvailable = !faults.Contains(MipecFault.Air),
            Referenced = interruptedReference || active && fault is MipecFault.Reference or MipecFault.Emergency ? false : Snapshot.Referenced,
            ColletClosed = true, SpindleOn = false, Total = 0, Progress = 0,
            ToolState = active && fault == MipecFault.Emergency ? MipecSpindleTool.Error : Snapshot.ToolState,
        });
    }

    public string? Check(MipecAction action, string? axis = null, double delta = 0, int slot = 0)
    {
        if (IsReferencing) return action == MipecAction.Stop ? null : "MipecBlockedState";
        if (IsLubricating) return action is MipecAction.Stop or MipecAction.SpindleOff ? null : "MipecBlockedState";
        if (IsReturningToZero)
        {
            if (action == MipecAction.Stop) return null;
            if (action != MipecAction.SpindleOff) return "MipecBlockedState";
        }
        return CheckInterlocks(action, axis, delta, slot);
    }

    private string? CheckInterlocks(MipecAction action, string? axis = null, double delta = 0, int slot = 0)
    {
        var target = Target(action, axis, delta);
        var slotTool = library.Tools.SingleOrDefault(tool => tool.Slot == slot);
        var slotOccupied = slotTool is not null && !missingTools.Contains(slotTool.Number) &&
            slotTool.Number != Snapshot.ToolNumber;
        var toolMatches = action switch
        {
            MipecAction.Take => slotOccupied && Snapshot.ToolNumber is null,
            MipecAction.Change => slotOccupied,
            MipecAction.Return or MipecAction.Release => Snapshot.ToolNumber.HasValue,
            MipecAction.RestoreTool => slotTool is not null && missingTools.Contains(slotTool.Number) && slotTool.Number != Snapshot.ToolNumber,
            MipecAction.Start => panelPlayback is { } playback && playback.RequiredTools.All(HasAssignedTool) && playback.ToolsMatchLibrary(library.Tools) &&
                (Snapshot.ToolNumber is not int held || HasAssignedTool(held)),
            MipecAction.Advance => panelPlayback is not null,
            _ => true,
        };
        var inventoryKnown = Snapshot.ToolState is MipecSpindleTool.Empty or MipecSpindleTool.Loaded ||
            action == MipecAction.Recover && !faults.Contains(MipecFault.Emergency);
        if (action == MipecAction.Recover && faults.Count > 0) return "MipecBlockedState";
        if (action == MipecAction.Reference && faults.Contains(MipecFault.Reference)) return "MipecBlockedReference";
        return MipecSafetyInterlocks.BlockReason(Snapshot, action, inventoryKnown, toolMatches,
            WithinTravel(Snapshot.Position) && WithinTravel(target));
    }

    public string? Execute(MipecAction action, string? axis = null, double delta = 0, int slot = 0)
    {
        if (action == MipecAction.Reference)
        {
            var referenceError = StartReference(axis);
            if (referenceError is null && IsReferencing) CompleteReference();
            return referenceError;
        }

        var reason = Check(action, axis, delta, slot);
        if (reason is not null) return reason;
        var state = Snapshot;
        switch (action)
        {
            case MipecAction.Jog:
                Publish(state with { Position = Target(action, axis, delta) });
                break;
            case MipecAction.GoToZero:
                StartReturnToZero();
                break;
            case MipecAction.Zero:
                Publish(state with { Origin = Coordinate(state.Origin, state.Position, axis) });
                break;
            case MipecAction.SpindleOn:
            case MipecAction.SpindleOff:
                StopLubrication();
                Publish(state with { SpindleOn = action == MipecAction.SpindleOn });
                break;
            case MipecAction.Open:
            case MipecAction.Close:
                Publish(state with { ColletClosed = action == MipecAction.Close });
                break;
            case MipecAction.Take:
            case MipecAction.Change:
            case MipecAction.Return:
            case MipecAction.Release:
                var tool = action is MipecAction.Take or MipecAction.Change
                    ? library.Tools.Single(item => item.Slot == slot).Number : (int?)null;
                Publish(state with { ToolState = MipecSpindleTool.Changing });
                if (action == MipecAction.Release && state.ToolNumber is int released)
                    missingTools.Add(released);
                Publish(state with { ToolNumber = tool, ColletClosed = action != MipecAction.Release,
                    ToolState = tool.HasValue ? MipecSpindleTool.Loaded : MipecSpindleTool.Empty });
                break;
            case MipecAction.RestoreTool:
                missingTools.Remove(library.Tools.Single(item => item.Slot == slot).Number);
                Publish(state);
                break;
            case MipecAction.Start:
                if (state.State != MipecState.Pause)
                {
                    var slots = library.Tools.Where(tool => tool.Slot.HasValue)
                        .ToDictionary(tool => tool.Number, tool => tool.Slot!.Value);
                    panelPlayback!.Begin(state.ToolNumber, slots);
                }
                Publish(state with { State = MipecState.Active, SpindleOn = false, Total = panelPlayback!.Total });
                break;
            case MipecAction.Advance:
                return AdvancePanel();
            case MipecAction.Pause:
                Publish(state with { State = MipecState.Pause, SpindleOn = false });
                break;
            case MipecAction.Stop:
                StopLubrication();
                var stoppedReference = IsReferencing;
                AbortReference("MipecReferenceStopped");
                returnWaypoints.Clear();
                panelPlayback = null;
                Publish(state with { State = MipecState.Braking, SpindleOn = false });
                Publish(state with { State = !stoppedReference && state.Referenced == true ? MipecState.Idle : MipecState.NotReferenced,
                    Referenced = stoppedReference ? false : state.Referenced,
                    SpindleOn = false, Progress = 0, Total = 0 });
                break;
            case MipecAction.Recover:
                panelPlayback = null;
                Publish(state with { State = state.Referenced == true ? MipecState.Idle : MipecState.NotReferenced,
                    SpindleOn = false, ToolState = state.ToolNumber.HasValue ? MipecSpindleTool.Loaded : MipecSpindleTool.Empty,
                    Progress = 0, Total = 0 });
                break;
        }
        return null;
    }

    public string? StartReference(string? axis)
    {
        if (axis is not (null or "Z")) return "MipecBlockedState";
        var reason = Check(MipecAction.Reference, axis);
        if (reason is not null) return reason;
        referenceStart = Snapshot.Position;
        referenceTick = 0;
        ReferenceRun = new(axis == "Z", 0, null);
        Publish(Snapshot with { State = MipecState.Referencing });
        return null;
    }

    public void AdvanceReference()
    {
        if (ReferenceRun is not { ResultKey: null } run) return;
        if (++referenceTick == ReferenceTickCount)
        {
            CompleteReference();
            return;
        }

        var progress = (double)referenceTick / ReferenceTickCount;
        var position = referenceStart with { Z = referenceStart.Z * (1 - progress) };
        if (!run.ZOnly)
            position = position with { X = referenceStart.X * (1 - progress), Y = referenceStart.Y * (1 - progress) };
        ReferenceRun = run with { Progress = progress };
        Publish(Snapshot with { Position = position });
    }

    private void CompleteReference()
    {
        var run = ReferenceRun!;
        var referenced = !run.ZOnly || Snapshot.Referenced == true;
        var axis = run.ZOnly ? "Z" : null;
        ReferenceRun = run with { Progress = 1, ResultKey = "MipecReferenceCompleted" };
        Publish(Snapshot with { State = referenced ? MipecState.Idle : MipecState.NotReferenced, Referenced = referenced,
            Position = Coordinate(Snapshot.Position, default, axis), Origin = Coordinate(Snapshot.Origin, default, axis) });
    }

    private void AbortReference(string reason)
    {
        if (ReferenceRun is { ResultKey: null } run) ReferenceRun = run with { ResultKey = reason };
    }

    public string? StartLubrication()
    {
        var reason = Check(MipecAction.SpindleOn);
        if (reason is not null) return reason;
        if (Snapshot.SpindleOn) return "MipecBlockedSpindle";
        lubricationStage = 0;
        lubricationStageElapsed = TimeSpan.Zero;
        LubricationStatusKey = "MipecLubricationRunning";
        UpdateLubricationRun();
        Publish(Snapshot with { SpindleOn = true });
        return null;
    }

    public void AdvanceLubrication() => AdvanceLubrication(TimeSpan.FromMilliseconds(DefaultSimulationIntervalMs));

    public void AdvanceLubrication(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(elapsed));
        if (!IsLubricating || elapsed == TimeSpan.Zero) return;
        while (IsLubricating && elapsed > TimeSpan.Zero)
        {
            var duration = TimeSpan.FromSeconds(LubricationStages[lubricationStage].Seconds);
            var remaining = duration - lubricationStageElapsed;
            var consumed = elapsed < remaining ? elapsed : remaining;
            lubricationStageElapsed += consumed;
            elapsed -= consumed;
            if (lubricationStageElapsed == duration)
            {
                if (lubricationStage == LubricationStages.Count - 1)
                {
                    LubricationStatusKey = "MipecLubricationCompleted";
                    LubricationRun = new(lubricationStage + 1, LubricationStages.Count,
                        0, TimeSpan.Zero, TimeSpan.Zero, 100);
                    break;
                }
                lubricationStage++;
                lubricationStageElapsed = TimeSpan.Zero;
            }
            UpdateLubricationRun();
        }
        Publish(Snapshot with { SpindleOn = IsLubricating && LubricationStages[lubricationStage].SpeedPercent > 0 });
    }

    private void UpdateLubricationRun()
    {
        var stage = LubricationStages[lubricationStage];
        var stageRemaining = TimeSpan.FromSeconds(stage.Seconds) - lubricationStageElapsed;
        var remaining = stageRemaining + TimeSpan.FromSeconds(LubricationStages.Skip(lubricationStage + 1).Sum(next => next.Seconds));
        LubricationRun = new(lubricationStage + 1, LubricationStages.Count, stage.SpeedPercent,
            stageRemaining, remaining, (LubricationDuration - remaining).TotalSeconds / LubricationDuration.TotalSeconds * 100);
    }

    private void StopLubrication()
    {
        if (IsLubricating) LubricationStatusKey = "MipecLubricationInterrupted";
    }

    public string? PreparePanelSimulation(MipecPanelSimulation plan, int simulationIntervalMs = DefaultSimulationIntervalMs,
        PcbSize? workArea = null)
    {
        var reason = Check(MipecAction.Jog, "X");
        if (reason is not null) return reason;
        var playback = new MipecPanelPlayback(plan, new(workArea ?? new PcbSize(20, 20)));
        if (!playback.RequiredTools.All(HasAssignedTool) || !playback.ToolsMatchLibrary(library.Tools)) return "MipecBlockedTool";
        panelPlayback = playback;
        panelTimeStep = TimeSpan.FromMilliseconds(PanelTickMilliseconds * (double)DefaultSimulationIntervalMs /
            Math.Clamp(simulationIntervalMs, 20, 2000));
        Publish(Snapshot with { Total = panelPlayback.Total, Progress = 0 });
        return null;
    }

    private bool HasAssignedTool(int number) => !missingTools.Contains(number) &&
        library.Tools.Any(tool => tool.Number == number && tool.Slot.HasValue);

    private string? AdvancePanel()
    {
        var playback = panelPlayback!;
        var state = Snapshot;
        if (playback.RequiresRunningSpindle)
        {
            if (!MipecSafetyInterlocks.HasSecuredTool(state) || state.ToolNumber != playback.Frame.ToolNumber)
                return AbortPanelToolAction();
            state = state with { SpindleOn = true };
        }

        if (playback.Advance(panelTimeStep) is { } step)
        {
            state = ApplyPanelToolAction(state, step);
            if (state is null) return AbortPanelToolAction();
        }

        Publish(state with
        {
            State = playback.Completed ? MipecState.Idle : MipecState.Active,
            Progress = playback.Progress,
            SpindleOn = state.SpindleOn && !playback.Completed && playback.Frame.Phase == MipecPanelPhase.Machining,
        });
        return null;
    }

    private MipecSnapshot? ApplyPanelToolAction(MipecSnapshot state, MipecPanelPlayback.Step step)
    {
        var slot = step.Slot is int position ? Slots[position - 1] : null;
        return step.Action switch
        {
            MipecPanelPlayback.Effect.StopSpindle => state with { SpindleOn = false },
            MipecPanelPlayback.Effect.OpenCollet when state.ToolNumber is null && !state.SpindleOn =>
                state with { ColletClosed = false },
            MipecPanelPlayback.Effect.TakeTool when state.ToolNumber is null && state.ColletClosed == false &&
                !state.SpindleOn && slot is { Occupancy: MipecOccupancy.Occupied } && slot.Assignment?.Number == step.Tool =>
                state with { ToolNumber = step.Tool, ToolState = MipecSpindleTool.Loaded, ColletClosed = true },
            MipecPanelPlayback.Effect.ReturnTool when state.ToolNumber == step.Tool && !state.SpindleOn &&
                slot is { Occupancy: MipecOccupancy.Empty } && slot.Assignment?.Number == step.Tool =>
                state with { ToolNumber = null, ToolState = MipecSpindleTool.Empty, ColletClosed = false },
            MipecPanelPlayback.Effect.CloseCollet when state.ToolNumber is null => state with { ColletClosed = true },
            MipecPanelPlayback.Effect.StartSpindle when MipecSafetyInterlocks.HasSecuredTool(state) &&
                state.ToolNumber == step.Tool => state with { SpindleOn = true },
            _ => null,
        };
    }

    private string AbortPanelToolAction()
    {
        Execute(MipecAction.Stop);
        return "MipecBlockedTool";
    }

    private void StartReturnToZero()
    {
        var position = Snapshot.Position;
        var origin = Snapshot.Origin;
        if (position == origin) return;

        var clearance = Math.Max(position.Z, Math.Min(Travel, origin.Z + ReturnClearance));
        var lift = position with { Z = clearance };
        var aboveOrigin = origin with { Z = clearance };
        if (lift != position) returnWaypoints.Enqueue(lift);
        if (aboveOrigin != lift) returnWaypoints.Enqueue(aboveOrigin);
        if (origin != aboveOrigin) returnWaypoints.Enqueue(origin);
        Changed?.Invoke();
    }

    public string? AdvanceReturnToZero()
    {
        if (!returnWaypoints.TryPeek(out var target)) return null;
        var reason = CheckInterlocks(MipecAction.GoToZero);
        if (reason is not null)
        {
            returnWaypoints.Clear();
            Changed?.Invoke();
            return reason;
        }

        var position = Snapshot.Position;
        var x = target.X - position.X;
        var y = target.Y - position.Y;
        var z = target.Z - position.Z;
        var distance = Math.Sqrt(x * x + y * y + z * z);
        if (distance <= ReturnDistancePerTick)
        {
            returnWaypoints.Dequeue();
            Publish(Snapshot with { Position = target });
        }
        else
        {
            var fraction = ReturnDistancePerTick / distance;
            Publish(Snapshot with { Position = new(position.X + x * fraction, position.Y + y * fraction, position.Z + z * fraction) });
        }
        return null;
    }

    private MipecPosition Target(MipecAction action, string? axis, double delta)
    {
        var position = Snapshot.Position;
        return action switch
        {
            MipecAction.Reference => Coordinate(position, default, axis),
            MipecAction.GoToZero => Snapshot.Origin,
            MipecAction.Jog => axis switch
            {
                "X" => position with { X = position.X + delta },
                "Y" => position with { Y = position.Y + delta },
                "Z" => position with { Z = position.Z + delta },
                _ => new(double.NaN, 0, 0),
            },
            _ => position,
        };
    }

    private static MipecPosition Coordinate(MipecPosition original, MipecPosition value, string? axis) => axis switch
    {
        "X" => original with { X = value.X },
        "Y" => original with { Y = value.Y },
        "Z" => original with { Z = value.Z },
        _ => value,
    };

    private static bool WithinTravel(MipecPosition position) =>
        Math.Abs(position.X) <= Travel && Math.Abs(position.Y) <= Travel && Math.Abs(position.Z) <= Travel;

    private void Publish(MipecSnapshot snapshot)
    {
        Snapshot = snapshot;
        Changed?.Invoke();
    }

    private static MipecSnapshot Offline() => new(false, MipecState.Unknown, null, null, null, null,
        false, MipecSpindleTool.Unknown, null, default, default, 0, 0);
}
