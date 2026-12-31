using GerberPanelizer.Core.Exporting;
using GerberPanelizer.Core.Geometry;

namespace GerberPanelizer.Core.Machines.Mipec;

public enum MipecPanelPhase { Pickup, Machining, Return }

public sealed record MipecPanelFrame(MipecPosition Position, MipecOperationKind Operation, int ToolNumber,
    MipecPanelPhase Phase = MipecPanelPhase.Machining, int? Slot = null);

public sealed record MipecPanelMagazine(PcbSize WorkArea)
{
    public const double PreviewDepth = 16;
    public double PreviewHeight => WorkArea.Height + PreviewDepth;
    public PcbPoint SlotCenter(int slot) => new(WorkArea.Width * slot / (MipecToolLibrary.SlotCount + 1), -PreviewDepth / 2);
}

public sealed class MipecPanelSimulation
{
    private const double TraverseSpeed = 70;
    internal MipecPosition StartPosition => new(0, 0, Profile.SafeZMm);
    public MipecMachiningProfile Profile { get; }
    internal IReadOnlyList<Move> Moves { get; }
    internal sealed record Move(MipecPosition Target, MipecOperationKind Operation, int ToolNumber, double Speed);

    private MipecPanelSimulation(IReadOnlyList<Move> moves, MipecMachiningProfile profile)
    { Moves = moves; Profile = profile; }

    public static bool CanBuild(MipecPanelPlan plan, MipecMachiningProfile? profile = null) => (profile?.IsValid ?? true) && plan.Operations.Count > 0 &&
        plan.Operations.All(operation => operation.ToolMatch == MipecToolMatch.Assigned && operation.Tool is { Slot: not null } tool &&
            MipecPanelPlanner.IsToolCompatible(operation.Kind, tool));

    public static MipecPanelSimulation Build(MipecPanelPlan plan, MipecMachiningProfile? profile = null)
    {
        if (!CanBuild(plan)) throw new InvalidOperationException("MipecPanelSimulationNeedsTools");
        profile ??= new();
        if (!profile.IsValid) throw new InvalidOperationException("MipecInvalidMachiningSettings");
        var moves = new List<Move>();
        var warnings = new List<string>();
        var previous = new MipecPosition(0, 0, profile.SafeZMm);
        foreach (var operation in plan.Operations)
        {
            var tool = operation.Tool!;
            var countBefore = moves.Count;
            if (operation.Kind == MipecOperationKind.Drill)
            {
                foreach (var point in operation.DrillPoints.OrderBy(point => point.Y).ThenBy(point => point.X))
                {
                    Add(point, profile.SafeZMm, TraverseSpeed);
                    Add(point, profile.DrillingDepthMm, profile.PlungeFeedMmPerMinute / 60);
                    Add(point, profile.SafeZMm, profile.PlungeFeedMmPerMinute / 60);
                }
            }
            else
            {
                var outline = operation.Kind == MipecOperationKind.Outline;
                var depth = outline ? profile.OutlineDepthMm : profile.IsolationDepthMm;
                foreach (var source in operation.Contours)
                {
                    var paths = outline
                        ? WegstrGCodeExportService.BuildOutlineGeometry(source.Document, source.Name, tool.Diameter / 2, warnings)
                        : WegstrGCodeExportService.BuildIsolationGeometry(source.Document, source.Name, profile.IsolationOffsetMm, warnings);
                    foreach (var path in paths.Where(path => path.Count >= 3))
                    {
                        var start = Transform(0);
                        Add(start, profile.SafeZMm, TraverseSpeed);
                        Add(start, depth, profile.PlungeFeedMmPerMinute / 60);
                        for (var index = 1; index < path.Count; index++) Add(Transform(index), depth, profile.MillingFeedMmPerMinute / 60);
                        Add(start, depth, profile.MillingFeedMmPerMinute / 60);
                        Add(start, profile.SafeZMm, profile.PlungeFeedMmPerMinute / 60);

                        PcbPoint Transform(int index) => source.Placement.TransformPoint(new PcbPoint(path[index].x, path[index].y));
                    }
                }
            }
            if (moves.Count == countBefore) throw new InvalidOperationException("MipecPanelSimulationNoGeometry");

            void Add(PcbPoint point, double z, double speed)
            {
                var target = new MipecPosition(point.X, point.Y, z);
                if (!double.IsFinite(target.X) || !double.IsFinite(target.Y))
                    throw new InvalidOperationException("MipecPanelSimulationNoGeometry");
                if (target == previous) return;
                moves.Add(new(target, operation.Kind, tool.Number, speed));
                previous = target;
            }
        }
        return new(moves.AsReadOnly(), profile);
    }
}

internal sealed class MipecPanelPlayback(MipecPanelSimulation plan, MipecPanelMagazine magazine)
{
    internal enum Effect { None, OpenCollet, TakeTool, ReturnTool, CloseCollet, StartSpindle, StopSpindle }
    internal readonly record struct Step(MipecPosition Target, MipecOperationKind Operation, int Tool, int? Slot,
        MipecPanelPhase Phase, double Speed, Effect Action = Effect.None);

    private const double RackTravelSpeed = 220;
    private const double RackVerticalSpeed = 45;
    private const double ActionSeconds = 0.10;
    private const double RackDepth = -4;
    private readonly List<Step> steps = [];
    private readonly (int Number, MipecOperationKind Operation)[] requiredOperations =
        plan.Moves.Select(move => (move.ToolNumber, move.Operation)).Distinct().ToArray();
    private MipecPosition position = plan.StartPosition;
    private int next;
    private double actionTime;

    public MipecPanelMagazine Magazine { get; } = magazine;
    public int Total => steps.Count == 0 ? plan.Moves.Count : steps.Count;
    public int Progress => next;
    public bool Completed => steps.Count > 0 && next == steps.Count;
    public IReadOnlyList<int> RequiredTools { get; } = plan.Moves.Select(move => move.ToolNumber).Distinct().ToArray();
    public MipecPanelFrame Frame
    {
        get
        {
            if (steps.Count == 0)
                return new(position, plan.Moves[0].Operation, plan.Moves[0].ToolNumber);
            var step = steps[Math.Min(next, steps.Count - 1)];
            return new(position, step.Operation, step.Tool, step.Phase, step.Slot);
        }
    }

    public bool ToolsMatchLibrary(IReadOnlyList<MipecTool> tools) => requiredOperations.All(operation =>
        tools.Any(tool => tool.Number == operation.Number && MipecPanelPlanner.IsToolCompatible(operation.Operation, tool)));

    public bool RequiresRunningSpindle => !Completed && steps[next] is
        { Phase: MipecPanelPhase.Machining, Action: Effect.None };

    public void Begin(int? loadedTool, IReadOnlyDictionary<int, int> slots)
    {
        var target = plan.StartPosition;
        var loaded = loadedTool;
        var operation = plan.Moves[0].Operation;
        var spindleStarted = false;
        var colletOpen = false;

        foreach (var move in plan.Moves)
        {
            if (loaded != move.ToolNumber)
            {
                if (loaded is int oldTool) Return(oldTool);
                operation = move.Operation;
                var pickupSlot = slots[move.ToolNumber];
                Approach(move.ToolNumber, pickupSlot, MipecPanelPhase.Pickup);
                if (!colletOpen) Perform(Effect.OpenCollet, move.ToolNumber, pickupSlot, MipecPanelPhase.Pickup);
                Lower(move.ToolNumber, pickupSlot, MipecPanelPhase.Pickup);
                Perform(Effect.TakeTool, move.ToolNumber, pickupSlot, MipecPanelPhase.Pickup);
                Lift(move.ToolNumber, pickupSlot, MipecPanelPhase.Pickup);
                loaded = move.ToolNumber;
                colletOpen = false;
            }
            if (!spindleStarted)
            {
                Perform(Effect.StartSpindle, move.ToolNumber, null, MipecPanelPhase.Machining);
                spindleStarted = true;
            }
            steps.Add(new(move.Target, move.Operation, move.ToolNumber, null, MipecPanelPhase.Machining, move.Speed));
            target = move.Target;
            operation = move.Operation;
        }

        if (loaded is int finalTool)
        {
            Return(finalTool);
            Perform(Effect.CloseCollet, finalTool, slots[finalTool], MipecPanelPhase.Return);
        }

        void Return(int tool)
        {
            var slot = slots[tool];
            Perform(Effect.StopSpindle, tool, slot, MipecPanelPhase.Return);
            Approach(tool, slot, MipecPanelPhase.Return);
            Lower(tool, slot, MipecPanelPhase.Return);
            Perform(Effect.ReturnTool, tool, slot, MipecPanelPhase.Return);
            Lift(tool, slot, MipecPanelPhase.Return);
            colletOpen = true;
            spindleStarted = false;
        }

        void Approach(int tool, int slot, MipecPanelPhase phase)
        {
            Lift(tool, slot, phase);
            var point = Magazine.SlotCenter(slot);
            Move(target with { X = point.X, Y = point.Y }, tool, slot, phase, RackTravelSpeed);
        }

        void Lower(int tool, int slot, MipecPanelPhase phase) =>
            Move(target with { Z = RackDepth }, tool, slot, phase, RackVerticalSpeed);
        void Lift(int tool, int slot, MipecPanelPhase phase) =>
            Move(target with { Z = plan.StartPosition.Z }, tool, slot, phase, RackVerticalSpeed);
        void Move(MipecPosition destination, int tool, int slot, MipecPanelPhase phase, double speed)
        {
            if (destination == target) return;
            steps.Add(new(destination, operation, tool, slot, phase, speed));
            target = destination;
        }
        void Perform(Effect effect, int tool, int? slot, MipecPanelPhase phase) =>
            steps.Add(new(target, operation, tool, slot, phase, 0, effect));
    }

    public Step? Advance(TimeSpan interval)
    {
        var remaining = interval.TotalSeconds;
        if (steps[next].Action != Effect.None)
        {
            actionTime += remaining;
            if (actionTime < ActionSeconds) return null;
            actionTime = 0;
            return steps[next++];
        }

        var phase = steps[next].Phase;
        while (!Completed && remaining > 0 && steps[next].Action == Effect.None && steps[next].Phase == phase)
        {
            var move = steps[next];
            var x = move.Target.X - position.X;
            var y = move.Target.Y - position.Y;
            var z = move.Target.Z - position.Z;
            var duration = Math.Sqrt(x * x + y * y + z * z) / move.Speed;
            if (duration <= remaining)
            {
                position = move.Target;
                remaining -= duration;
                next++;
            }
            else
            {
                var fraction = remaining / duration;
                position = new(position.X + x * fraction, position.Y + y * fraction, position.Z + z * fraction);
                break;
            }
        }
        return null;
    }
}
