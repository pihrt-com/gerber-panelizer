namespace GerberPanelizer.Core.Machines.Mipec;

public enum MipecState { Initializing, Emergency, NotReferenced, Referencing, Idle, Active, Braking, Pause, Waiting, NoAir, Unknown }
public enum MipecAction { Reference, Jog, Zero, GoToZero, SpindleOn, SpindleOff, Open, Close, Take, Return, Change, Release, Prepare, Start, Pause, Stop, Recover, Advance }
public enum MipecOccupancy { Unknown, Empty, Occupied }
public enum MipecSpindleTool { Unknown, Empty, Loaded, Changing, Error }
public enum MipecFault { Cover, Air, Reference, Emergency }
public readonly record struct MipecPosition(double X, double Y, double Z);
public sealed record MipecSlot(int Position, MipecTool? Assignment, MipecOccupancy Occupancy);
public sealed record MipecSnapshot(bool Connected, MipecState State, bool? Referenced, bool? CoverClosed,
    bool? AirAvailable, bool? ColletClosed, bool SpindleOn, MipecSpindleTool ToolState,
    int? ToolNumber, MipecPosition Position, MipecPosition Origin, int Progress, int Total);

public static class MipecSafetyInterlocks
{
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
        if (state.ColletClosed is null || action is not (MipecAction.Close or MipecAction.Release) && state.ColletClosed != true)
            return "MipecBlockedCollet";
        if (action == MipecAction.Release && state.ColletClosed != false) return "MipecBlockedCollet";
        if (state.SpindleOn && action is MipecAction.Reference or MipecAction.Open or MipecAction.Close or
            MipecAction.Take or MipecAction.Return or MipecAction.Change or MipecAction.Release)
            return "MipecBlockedSpindle";
        if (action == MipecAction.Start && (state.Total <= 0 || state.Progress >= state.Total))
            return "MipecBlockedJob";
        return null;
    }
}

public sealed class MipecSimulator
{
    public const double Travel = 100;
    private readonly HashSet<MipecFault> faults = [];
    private readonly HashSet<int> missingTools = [];
    private MipecToolLibrary library = new([]);
    private int? jobTool;
    public MipecSnapshot Snapshot { get; private set; } = Offline();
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
        Publish(Offline() with { Connected = true, State = MipecState.Initializing });
        Publish(Snapshot with { State = MipecState.NotReferenced, Referenced = false, CoverClosed = true,
            AirAvailable = true, ColletClosed = true, ToolState = MipecSpindleTool.Empty });
    }

    public void Disconnect()
    {
        jobTool = null;
        Publish(Offline());
    }

    public bool HasFault(MipecFault fault) => faults.Contains(fault);

    public void ToggleFault(MipecFault fault)
    {
        if (!Snapshot.Connected || !Enum.IsDefined(fault)) return;
        var active = faults.Add(fault);
        if (!active) faults.Remove(fault);
        var state = faults.Contains(MipecFault.Emergency) ? MipecState.Emergency :
            faults.Contains(MipecFault.Air) ? MipecState.NoAir : MipecState.Waiting;
        Publish(Snapshot with
        {
            State = state, CoverClosed = !faults.Contains(MipecFault.Cover), AirAvailable = !faults.Contains(MipecFault.Air),
            Referenced = active && fault is MipecFault.Reference or MipecFault.Emergency ? false : Snapshot.Referenced,
            ColletClosed = true, SpindleOn = false, Total = 0, Progress = 0,
            ToolState = active && fault == MipecFault.Emergency ? MipecSpindleTool.Error : Snapshot.ToolState,
        });
        jobTool = null;
    }

    public string? Check(MipecAction action, string? axis = null, double delta = 0, int slot = 0)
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
            MipecAction.Prepare or MipecAction.SpindleOn => Snapshot.ToolNumber.HasValue,
            MipecAction.Start or MipecAction.Advance => jobTool.HasValue && Snapshot.ToolNumber == jobTool,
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
        var reason = Check(action, axis, delta, slot);
        if (reason is not null) return reason;
        var state = Snapshot;
        switch (action)
        {
            case MipecAction.Reference:
                Publish(state with { State = MipecState.Referencing });
                // A Z-only reference moves Z to its simulated origin without granting XYZ readiness.
                Publish(state with { State = axis == "Z" && state.Referenced != true ? MipecState.NotReferenced : MipecState.Idle,
                    Referenced = axis != "Z" || state.Referenced == true, Position = Target(action, axis, 0), Origin = default });
                break;
            case MipecAction.Jog:
            case MipecAction.GoToZero:
                Publish(state with { Position = Target(action, axis, delta) });
                break;
            case MipecAction.Zero:
                Publish(state with { Origin = Coordinate(state.Origin, state.Position, axis) });
                break;
            case MipecAction.SpindleOn:
            case MipecAction.SpindleOff:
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
                Publish(state with { ToolNumber = tool, ColletClosed = true,
                    ToolState = tool.HasValue ? MipecSpindleTool.Loaded : MipecSpindleTool.Empty });
                break;
            case MipecAction.Prepare:
                jobTool = state.ToolNumber;
                Publish(state with { Progress = 0, Total = 100 });
                break;
            case MipecAction.Start:
                Publish(state with { State = MipecState.Active, SpindleOn = true });
                break;
            case MipecAction.Advance:
                var progress = state.Progress + 1;
                Publish(progress >= state.Total ? state with { State = MipecState.Idle, SpindleOn = false, Progress = progress }
                    : state with { Progress = progress });
                break;
            case MipecAction.Pause:
                Publish(state with { State = MipecState.Pause, SpindleOn = false });
                break;
            case MipecAction.Stop:
                Publish(state with { State = MipecState.Braking, SpindleOn = false });
                jobTool = null;
                Publish(state with { State = state.Referenced == true ? MipecState.Idle : MipecState.NotReferenced,
                    SpindleOn = false, Progress = 0, Total = 0 });
                break;
            case MipecAction.Recover:
                jobTool = null;
                Publish(state with { State = state.Referenced == true ? MipecState.Idle : MipecState.NotReferenced,
                    SpindleOn = false, ToolState = state.ToolNumber.HasValue ? MipecSpindleTool.Loaded : MipecSpindleTool.Empty,
                    Progress = 0, Total = 0 });
                break;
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
