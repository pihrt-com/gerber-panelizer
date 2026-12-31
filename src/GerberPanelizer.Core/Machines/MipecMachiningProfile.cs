namespace GerberPanelizer.Core.Machines.Mipec;

/// <summary>Local machining parameters; no controller feedback is inferred from this profile.</summary>
public sealed record MipecMachiningProfile
{
    public double MaterialThicknessMm { get; init; } = 1.5;
    public double SafeZMm { get; init; } = 2;
    public double IsolationDepthMm { get; init; } = -0.15;
    public double IsolationOffsetMm { get; init; } = 0.1;
    public double OutlineDepthMm { get; init; } = -1.6;
    public double DrillingDepthMm { get; init; } = -1.6;
    public double MillingFeedMmPerMinute { get; init; } = 1800;
    public double PlungeFeedMmPerMinute { get; init; } = 1320;

    public bool IsValid =>
        new[] { MaterialThicknessMm, SafeZMm, IsolationOffsetMm, MillingFeedMmPerMinute, PlungeFeedMmPerMinute }
            .All(value => double.IsFinite(value) && value > 0) &&
        new[] { IsolationDepthMm, OutlineDepthMm, DrillingDepthMm }
            .All(value => double.IsFinite(value) && value < 0);
}
