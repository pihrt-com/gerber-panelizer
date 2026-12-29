using GerberPanelizer.Core.Exporting;
using GerberPanelizer.Core.Geometry;

namespace GerberPanelizer.Core.Machines.Mipec;

public sealed record MipecPanelFrame(MipecPosition Position, MipecOperationKind Operation, int ToolNumber);

public sealed class MipecPanelSimulation
{
    private const double SafeZ = 2;
    private const double TraverseSpeed = 70;
    private const double PlungeSpeed = 22;
    private const double CutSpeed = 30;
    internal static MipecPosition StartPosition => new(0, 0, SafeZ);
    internal IReadOnlyList<Move> Moves { get; }
    internal sealed record Move(MipecPosition Target, MipecOperationKind Operation, int ToolNumber, double Speed);

    private MipecPanelSimulation(IReadOnlyList<Move> moves) => Moves = moves;

    public static bool CanBuild(MipecPanelPlan plan) => plan.Operations.Count > 0 &&
        plan.Operations.All(operation => operation.ToolMatch == MipecToolMatch.Assigned && operation.Tool?.Slot is not null);

    public static MipecPanelSimulation Build(MipecPanelPlan plan)
    {
        if (!CanBuild(plan)) throw new InvalidOperationException("MipecPanelSimulationNeedsTools");
        var moves = new List<Move>();
        var warnings = new List<string>();
        var previous = StartPosition;
        foreach (var operation in plan.Operations)
        {
            var tool = operation.Tool!;
            var countBefore = moves.Count;
            if (operation.Kind == MipecOperationKind.Drill)
            {
                foreach (var point in operation.DrillPoints.OrderBy(point => point.Y).ThenBy(point => point.X))
                {
                    Add(point, SafeZ, TraverseSpeed);
                    Add(point, -1.6, PlungeSpeed);
                    Add(point, SafeZ, PlungeSpeed);
                }
            }
            else
            {
                var outline = operation.Kind == MipecOperationKind.Outline;
                var depth = outline ? -1.6 : -0.15;
                foreach (var source in operation.Contours)
                {
                    var paths = outline
                        ? WegstrGCodeExportService.BuildOutlineGeometry(source.Document, source.Name, tool.Diameter / 2, warnings)
                        : WegstrGCodeExportService.BuildIsolationGeometry(source.Document, source.Name, tool.Diameter / 2, warnings);
                    foreach (var path in paths.Where(path => path.Count >= 3))
                    {
                        var start = Transform(0);
                        Add(start, SafeZ, TraverseSpeed);
                        Add(start, depth, PlungeSpeed);
                        for (var index = 1; index < path.Count; index++) Add(Transform(index), depth, CutSpeed);
                        Add(start, depth, CutSpeed);
                        Add(start, SafeZ, PlungeSpeed);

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
        return new(moves.AsReadOnly());
    }
}

internal sealed class MipecPanelPlayback(MipecPanelSimulation plan)
{
    private MipecPosition position = MipecPanelSimulation.StartPosition;
    private int next;

    public int Total => plan.Moves.Count;
    public int Progress => next;
    public bool Completed => next == Total;
    public IReadOnlyList<int> RequiredTools { get; } = plan.Moves.Select(move => move.ToolNumber).Distinct().ToArray();
    public MipecPanelFrame Frame
    {
        get
        {
            var move = plan.Moves[Math.Min(next, Total - 1)];
            return new(position, move.Operation, move.ToolNumber);
        }
    }

    public void Advance(TimeSpan interval, int loadedTool)
    {
        var remaining = interval.TotalSeconds;
        while (!Completed && remaining > 0 && plan.Moves[next].ToolNumber == loadedTool)
        {
            var move = plan.Moves[next];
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
    }
}
