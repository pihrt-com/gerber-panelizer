using GerberPanelizer.Core.Geometry;

namespace GerberPanelizer.Core.Panelization;

public static class PanelSelection
{
    public static bool Intersects(PcbBounds first, PcbBounds second) =>
        !first.IsEmpty && !second.IsEmpty &&
        first.MaxX >= second.MinX && first.MinX <= second.MaxX &&
        first.MaxY >= second.MinY && first.MinY <= second.MaxY;

    public static PcbPoint ClampGroupDelta(IEnumerable<BoardPlacement> placements, PcbPoint requestedDelta, PcbSize workspace)
    {
        ArgumentNullException.ThrowIfNull(placements);
        var materialized = placements.Where(placement => !placement.Bounds.IsEmpty).ToList();
        if (materialized.Count == 0) return requestedDelta;

        var minimumX = materialized.Max(placement => -placement.Bounds.MinX);
        var maximumX = materialized.Min(placement => workspace.Width - placement.Bounds.MaxX);
        var minimumY = materialized.Max(placement => -placement.Bounds.MinY);
        var maximumY = materialized.Min(placement => workspace.Height - placement.Bounds.MaxY);
        return new PcbPoint(
            Clamp(requestedDelta.X, minimumX, maximumX),
            Clamp(requestedDelta.Y, minimumY, maximumY));
    }

    private static double Clamp(double value, double minimum, double maximum) => minimum > maximum ? minimum : Math.Clamp(value, minimum, maximum);
}
