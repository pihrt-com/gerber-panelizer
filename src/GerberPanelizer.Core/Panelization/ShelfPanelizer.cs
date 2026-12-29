using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Models;

namespace GerberPanelizer.Core.Panelization;

/// <summary>Provides predictable, non-overlapping placement by filling horizontal shelves from bottom to top.</summary>
public sealed class ShelfPanelizer
{
    public PanelizationResult Arrange(IEnumerable<ImportedBoard> boards, PanelDefinition panel, bool allowRotation = false)
    {
        ArgumentNullException.ThrowIfNull(boards);
        panel.Validate();
        var usable = panel.UsableBounds;
        var placements = new List<BoardPlacement>();
        var unplaced = new List<ImportedBoard>();
        var cursorX = usable.MinX;
        var cursorY = usable.MinY;
        var shelfHeight = 0d;

        foreach (var board in boards.Where(board => !board.Bounds.IsEmpty).OrderByDescending(board => board.Bounds.Height).ThenByDescending(board => board.Bounds.Width))
        {
            var candidates = new[] { CreateCandidate(board, 0), CreateCandidate(board, 90) }
                .Where((_, index) => index == 0 || allowRotation)
                .Where(candidate => candidate.Bounds.Width <= usable.Width && candidate.Bounds.Height <= usable.Height)
                .ToList();
            if (candidates.Count == 0)
            {
                unplaced.Add(board);
                continue;
            }

            var placement = FindPosition(cursorX, cursorY);
            if (placement is null && shelfHeight > 0)
            {
                cursorX = usable.MinX;
                cursorY += shelfHeight + panel.SpacingMillimetres;
                shelfHeight = 0;
                placement = FindPosition(cursorX, cursorY);
            }

            if (placement is null)
            {
                foreach (var y in panel.Pins.Select(pin => pin.Center.Y + pin.ClearanceRadius + PinGap()).Where(y => y > cursorY).Order())
                {
                    placement = FindPosition(usable.MinX, y);
                    if (placement is null) continue;
                    cursorY = y;
                    break;
                }
            }

            if (placement is null)
            {
                unplaced.Add(board);
                continue;
            }
            placements.Add(placement);
            cursorX = placement.Bounds.MaxX + panel.SpacingMillimetres;
            shelfHeight = Math.Max(shelfHeight, placement.Bounds.Height);

            BoardPlacement? FindPosition(double startX, double y)
            {
                foreach (var candidate in candidates)
                {
                    var bounds = candidate.Bounds;
                    if (y + bounds.Height > usable.MaxY) continue;
                    var x = startX;
                    while (x + bounds.Width <= usable.MaxX)
                    {
                        var rectangle = new PcbBounds(x, y, x + bounds.Width, y + bounds.Height);
                        var nextX = panel.Pins.Where(pin => pin.Intersects(rectangle))
                            .Select(pin => pin.Center.X + pin.ClearanceRadius + PinGap()).DefaultIfEmpty(x).Max();
                        if (nextX <= x)
                            return candidate with { Offset = new PcbPoint(x - bounds.MinX, y - bounds.MinY) };
                        x = nextX;
                    }
                }
                return null;
            }
        }

        var used = placements.Aggregate(PcbBounds.Empty, (current, placement) => current.Include(placement.Bounds));
        return new PanelizationResult(placements, unplaced, used);

        double PinGap() => Math.Max(panel.SpacingMillimetres, 0.000001);
    }

    private static BoardPlacement CreateCandidate(ImportedBoard board, double rotationDegrees) => new(board, new PcbPoint(0, 0), rotationDegrees);
}
