using System.Text.RegularExpressions;
using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Models;
using GerberPanelizer.Core.Panelization;
using GerberPanelizer.Core.Parsing;

namespace GerberPanelizer.Core.Machines.Mipec;

public enum MipecOperationKind { CopperTop, CopperBottom, Drill, Outline }
public enum MipecToolMatch { Assigned, Missing, Unassigned, Ambiguous, Incompatible }

internal sealed record MipecContourSource(BoardPlacement Placement, GerberDocument Document, string Name);
public sealed record MipecPlanOperation(MipecOperationKind Kind, int Elements, PcbBounds Bounds,
    double? Diameter, MipecTool? Tool = null, MipecToolMatch ToolMatch = MipecToolMatch.Missing)
{
    internal IReadOnlyList<MipecContourSource> Contours { get; init; } = [];
    internal IReadOnlyList<PcbPoint> DrillPoints { get; init; } = [];
    public long? EstimatedMoves => Kind == MipecOperationKind.Drill ? 3L * Elements : null;
    public bool HasDrillDiameterMismatch => Kind == MipecOperationKind.Drill && Diameter is double diameter &&
        Tool is { } tool && !MipecPanelPlanner.DrillDiameterMatches(tool.Diameter, diameter);
}
public sealed record MipecPanelPlan(int Boards, IReadOnlyList<MipecPlanOperation> Operations, int SourceWarnings);

public static class MipecPanelPlanner
{
    private static readonly Regex GerberArc = new(@"G0?[23](?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex DrillRouting = new(@"(?:G0?[0123]|G85|M1[56])(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private sealed class GeometryCount
    {
        public int Count { get; set; }
        public List<MipecContourSource> Contours { get; } = [];
        public List<PcbPoint> DrillPoints { get; } = [];
        public PcbBounds Bounds { get; private set; } = PcbBounds.Empty;
        public void Include(BoardPlacement placement, PcbPoint point) => Bounds = Bounds.Include(placement.TransformPoint(point));
    }

    public static MipecPanelPlan ReadGeometry(IReadOnlyList<BoardPlacement> boards)
    {
        var top = new GeometryCount();
        var bottom = new GeometryCount();
        var outline = new GeometryCount();
        var drillGroups = new SortedDictionary<double, GeometryCount>();
        var unknownDrills = new GeometryCount();
        var gerber = new GerberParser();
        var excellon = new ExcellonParser();
        var warnings = 0;
        var gerberCache = new Dictionary<ManufacturingFile, GerberDocument>();
        var drillCache = new Dictionary<ManufacturingFile, ExcellonDocument>();
        var excluded = new HashSet<ManufacturingFile>();
        foreach (var board in boards)
        foreach (var file in board.Board.Files)
        {
            if (file is { Layer: ManufacturingLayerKind.Drill, Format: FileFormat.Excellon })
            {
                if (excluded.Contains(file) || (!drillCache.ContainsKey(file) && HasUnsupportedGeometry(file, DrillRouting)))
                {
                    excluded.Add(file);
                    warnings++;
                    continue;
                }
                if (!drillCache.TryGetValue(file, out var document))
                {
                    document = excellon.Parse(file.Content);
                    drillCache.Add(file, document);
                }
                warnings += Math.Max(file.Warnings.Count, document.Warnings.Count);
                foreach (var hit in document.Hits)
                {
                    var group = unknownDrills;
                    if (document.Tools.TryGetValue(hit.ToolNumber, out var diameter) && double.IsFinite(diameter) && diameter > 0)
                    {
                        if (!drillGroups.TryGetValue(diameter, out var byDiameter))
                            drillGroups.Add(diameter, byDiameter = new GeometryCount());
                        group = byDiameter;
                    }
                    group.Count++;
                    group.Include(board, hit.Position);
                    group.DrillPoints.Add(board.TransformPoint(hit.Position));
                }
                continue;
            }

            var geometry = file.Layer switch
            {
                ManufacturingLayerKind.CopperTop => top,
                ManufacturingLayerKind.CopperBottom => bottom,
                ManufacturingLayerKind.Profile => outline,
                _ => null,
            };
            if (geometry is null && file.Layer != ManufacturingLayerKind.Drill) continue;
            if (geometry is null || file.Format != FileFormat.Gerber)
            {
                warnings++;
                continue;
            }
            if (excluded.Contains(file) || (!gerberCache.ContainsKey(file) && HasUnsupportedGeometry(file, GerberArc)))
            {
                excluded.Add(file);
                warnings++;
                continue;
            }
            if (!gerberCache.TryGetValue(file, out var parsed))
            {
                parsed = gerber.Parse(file.Content);
                gerberCache.Add(file, parsed);
            }
            warnings += Math.Max(file.Warnings.Count, parsed.Warnings.Count);
            var before = geometry.Count;
            foreach (var operation in parsed.Operations)
            {
                if (operation.Type == GerberOperationType.Move) continue;
                if (geometry == outline && operation.Type != GerberOperationType.Draw)
                {
                    warnings++;
                    continue;
                }
                geometry.Count++;
                if (operation.Type == GerberOperationType.Draw) geometry.Include(board, operation.Start);
                geometry.Include(board, operation.End);
                if (operation.RegionPoints is { } points)
                    foreach (var point in points) geometry.Include(board, point);
            }
            if (geometry.Count > before) geometry.Contours.Add(new(board, parsed, file.Name));
        }

        var rows = new List<MipecPlanOperation>();
        Add(MipecOperationKind.CopperTop, top, null);
        Add(MipecOperationKind.CopperBottom, bottom, null);
        foreach (var (diameter, group) in drillGroups)
            Add(MipecOperationKind.Drill, group, diameter);
        Add(MipecOperationKind.Drill, unknownDrills, null);
        Add(MipecOperationKind.Outline, outline, null);
        return new(boards.Count, rows.AsReadOnly(), warnings);

        void Add(MipecOperationKind kind, GeometryCount group, double? diameter)
        {
            if (group.Count > 0) rows.Add(new(kind, group.Count, group.Bounds, diameter)
            {
                Contours = group.Contours.AsReadOnly(), DrillPoints = group.DrillPoints.AsReadOnly(),
            });
        }
    }

    private static bool HasUnsupportedGeometry(ManufacturingFile file, Regex commands)
    {
        return file.Format == FileFormat.Gerber
            ? file.Content.Split('*').Any(token =>
                !token.TrimStart().StartsWith("G04", StringComparison.OrdinalIgnoreCase) && commands.IsMatch(token))
            : file.Content.Split('\n').Any(line => commands.IsMatch(line.Split(';', 2)[0]));
    }

    public static MipecPanelPlan AssignTools(MipecPanelPlan geometry, IReadOnlyList<MipecTool> tools,
        int? copperTool = null, int? outlineTool = null, IReadOnlyDictionary<int, int?>? overrides = null)
    {
        return geometry with { Operations = geometry.Operations.Select(Assign).ToArray() };

        MipecPlanOperation Assign(MipecPlanOperation operation, int index)
        {
            int? selectedNumber = null;
            var explicitlySelected = overrides is not null && overrides.TryGetValue(index, out selectedNumber);
            var matching = tools.Where(tool => explicitlySelected ? tool.Number == selectedNumber : operation.Kind switch
            {
                MipecOperationKind.Drill => operation.Diameter is double diameter && DrillDiameterMatches(tool.Diameter, diameter),
                MipecOperationKind.Outline => tool.Number == outlineTool,
                _ => tool.Number == copperTool,
            }).ToArray();
            var compatible = matching.Where(tool => IsToolCompatible(operation.Kind, tool)).ToArray();
            if (matching.Length > 0 && compatible.Length == 0)
                return operation with { Tool = null, ToolMatch = MipecToolMatch.Incompatible };
            matching = compatible;
            var assigned = matching.Where(tool => tool.Slot.HasValue).ToArray();
            if (assigned.Length == 1) return operation with { Tool = assigned[0], ToolMatch = MipecToolMatch.Assigned };
            return operation with
            {
                Tool = matching.Length == 1 ? matching[0] : null,
                ToolMatch = matching.Length switch
                {
                    0 => MipecToolMatch.Missing,
                    1 => MipecToolMatch.Unassigned,
                    _ => MipecToolMatch.Ambiguous,
                },
            };
        }
    }

    public static bool IsToolCompatible(MipecOperationKind operation, MipecTool tool) => operation switch
    {
        MipecOperationKind.Drill => tool.Kind == MipecToolKind.Drill,
        MipecOperationKind.Outline => tool.Kind == MipecToolKind.Mill,
        MipecOperationKind.CopperTop or MipecOperationKind.CopperBottom =>
            tool.Kind is MipecToolKind.Mill or MipecToolKind.Engraver,
        _ => false,
    };

    internal static bool DrillDiameterMatches(double tool, double nominal) => Math.Abs(tool - nominal) <= 0.001;
}
