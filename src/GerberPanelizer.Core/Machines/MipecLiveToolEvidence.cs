namespace GerberPanelizer.Core.Machines.Mipec;

public sealed class MipecLiveToolEvidence
{
    private static readonly TimeSpan SampleLifetime = TimeSpan.FromSeconds(2);
    private MipecRecordedStatus? previous;
    private TimeSpan previousTime;

    public int Revision { get; private set; }
    public int? ToolNumber { get; private set; }

    public bool CanConfirm(TimeSpan now) =>
        previous is { State: MipecState.Idle, CoverOpen: not true } && now - previousTime < SampleLifetime;

    public void Observe(MipecRecordedStatus sample, TimeSpan now)
    {
        Expire(now);
        if (sample is not { State: MipecState.Idle, CoverOpen: not true } ||
            previous is { } last && (last.OutputBitmap != sample.OutputBitmap || last.VectorIndex != sample.VectorIndex))
            Clear();
        previous = sample;
        previousTime = now;
    }

    public bool Confirm(int toolNumber, int expectedRevision, TimeSpan now)
    {
        if (toolNumber is < 1 or > 999 || Revision != expectedRevision || !CanConfirm(now)) return false;
        ToolNumber = toolNumber;
        Revision++;
        return true;
    }

    public bool Expire(TimeSpan now)
    {
        if (previous is null || now - previousTime < SampleLifetime) return false;
        Reset();
        return true;
    }

    public void Clear()
    {
        ToolNumber = null;
        Revision++;
    }

    public void Reset()
    {
        previous = null;
        Clear();
    }
}
