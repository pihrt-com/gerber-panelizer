using GerberPanelizer.Core.Machines.Mipec;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecLubricationAndManualToolTests
{
    private static MipecSimulator Ready()
    {
        var simulator = new MipecSimulator();
        simulator.LoadLibrary(new([new(1, "First", "Drill", .8, 30, 0, "", 1), new(2, "Second", "Mill", 1, 30, 0, "", 12)]));
        simulator.Connect();
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 1));
        return simulator;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManualReleaseAndPlacementPreservePositionAndLeaveColletOpen(bool opened)
    {
        var simulator = Ready();
        Assert.Null(simulator.Execute(MipecAction.Jog, "X", 8));
        Assert.Null(simulator.Execute(MipecAction.Jog, "Y", 9));
        Assert.Null(simulator.Execute(MipecAction.Jog, "Z", 1));
        var position = simulator.Snapshot.Position;
        if (opened) Assert.Null(simulator.Execute(MipecAction.Open));
        Assert.Null(simulator.Execute(MipecAction.Release));
        Assert.False(simulator.Snapshot.ColletClosed);
        Assert.Null(simulator.Snapshot.ToolNumber);
        Assert.Equal(MipecOccupancy.Empty, simulator.Slots[0].Occupancy);
        Assert.Equal(position, simulator.Snapshot.Position);
        Assert.NotNull(simulator.Execute(MipecAction.RestoreTool, slot: 12));
        Assert.NotNull(simulator.Execute(MipecAction.RestoreTool, slot: 2));
        Assert.Null(simulator.Execute(MipecAction.RestoreTool, slot: 1));
        Assert.False(simulator.Snapshot.ColletClosed);
        Assert.Equal(position, simulator.Snapshot.Position);
        Assert.Equal(MipecOccupancy.Occupied, simulator.Slots[0].Occupancy);
        Assert.NotNull(simulator.Execute(MipecAction.RestoreTool, slot: 1));
        Assert.NotNull(simulator.Execute(MipecAction.Take, slot: 1));
        Assert.Null(simulator.Execute(MipecAction.Close));
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 1));
        Assert.Equal(1, simulator.Snapshot.ToolNumber);
    }

    [Fact]
    public void ManualPlacementCannotDuplicateHeldToolsOrRunWithSpindleOn()
    {
        var simulator = Ready();
        Assert.NotNull(simulator.Execute(MipecAction.RestoreTool, slot: 1));
        Assert.Null(simulator.Execute(MipecAction.Release));
        Assert.Null(simulator.Execute(MipecAction.Close));
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 12));
        Assert.Null(simulator.Execute(MipecAction.SpindleOn));
        Assert.Equal("MipecBlockedSpindle", simulator.Execute(MipecAction.RestoreTool, slot: 1));
        Assert.Equal("MipecBlockedSpindle", simulator.Execute(MipecAction.Release));
        Assert.Null(simulator.Execute(MipecAction.SpindleOff));
        Assert.Null(simulator.Execute(MipecAction.RestoreTool, slot: 1));
        Assert.Equal(2, simulator.Snapshot.ToolNumber);
        Assert.Equal(MipecOccupancy.Occupied, simulator.Slots[0].Occupancy);
        Assert.Equal(MipecOccupancy.Empty, simulator.Slots[11].Occupancy);
    }

    [Fact]
    public void LubricationFollowsAllNineRecordedStagesAndCountsDownToZero()
    {
        int[] percentages = [25, 40, 60, 0, 40, 60, 0, 60, 80];
        int[] seconds = [10, 10, 20, 10, 10, 10, 10, 10, 20];
        var simulator = Ready();
        Assert.Equal(TimeSpan.FromSeconds(110), MipecSimulator.LubricationDuration);
        Assert.Null(simulator.StartLubrication());
        var totalRemaining = 110;
        for (var stage = 0; stage < percentages.Length; stage++)
        {
            var run = simulator.LubricationRun!;
            Assert.Equal(stage + 1, run.Stage);
            Assert.Equal(9, run.StageCount);
            Assert.Equal(percentages[stage], run.SpeedPercent);
            Assert.Equal(TimeSpan.FromSeconds(seconds[stage]), run.StageRemaining);
            Assert.Equal(TimeSpan.FromSeconds(totalRemaining), run.Remaining);
            Assert.Equal(percentages[stage] > 0, simulator.Snapshot.SpindleOn);
            Assert.NotNull(simulator.Execute(MipecAction.Jog, "Z", 1));
            Assert.NotNull(simulator.Execute(MipecAction.Release));
            Assert.NotNull(simulator.Execute(MipecAction.RestoreTool, slot: 1));
            Assert.NotNull(simulator.StartLubrication());
            simulator.AdvanceLubrication(TimeSpan.FromSeconds(seconds[stage] - 1));
            Assert.Equal(TimeSpan.FromSeconds(1), simulator.LubricationRun!.StageRemaining);
            simulator.AdvanceLubrication(TimeSpan.FromSeconds(1));
            totalRemaining -= seconds[stage];
        }
        Assert.False(simulator.IsLubricating);
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.Equal("MipecLubricationCompleted", simulator.LubricationStatusKey);
        Assert.Equal(TimeSpan.Zero, simulator.LubricationRun!.Remaining);
        Assert.Equal(100, simulator.LubricationRun.Progress);
        Assert.Equal(1, simulator.Snapshot.ToolNumber);
    }

    [Fact]
    public void LubricationUsesElapsedTimeAcrossDelayedTicksAndRestartsOnlyExplicitly()
    {
        var simulator = Ready();
        Assert.Null(simulator.StartLubrication());
        simulator.AdvanceLubrication(TimeSpan.FromSeconds(35));
        Assert.Equal(3, simulator.LubricationRun!.Stage);
        Assert.Equal(TimeSpan.FromSeconds(5), simulator.LubricationRun.StageRemaining);
        Assert.Equal(TimeSpan.FromSeconds(75), simulator.LubricationRun.Remaining);
        simulator.AdvanceLubrication(TimeSpan.FromSeconds(5));
        Assert.Equal(4, simulator.LubricationRun.Stage);
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.True(simulator.IsLubricating);
        simulator.AdvanceLubrication(TimeSpan.FromMinutes(10));
        Assert.Equal(100, simulator.LubricationRun.Progress);
        simulator.AdvanceLubrication(TimeSpan.FromMinutes(10));
        Assert.False(simulator.IsLubricating);
        Assert.Null(simulator.StartLubrication());
        Assert.Equal(1, simulator.LubricationRun.Stage);
        Assert.Equal(TimeSpan.FromSeconds(110), simulator.LubricationRun.Remaining);
        Assert.Throws<ArgumentOutOfRangeException>(() => simulator.AdvanceLubrication(TimeSpan.FromSeconds(-1)));
    }

    [Theory]
    [InlineData("Stop")]
    [InlineData("SpindleOff")]
    [InlineData("Disconnect")]
    [InlineData("Cover")]
    [InlineData("Air")]
    [InlineData("Reference")]
    [InlineData("Emergency")]
    public void InterruptionDuringPauseCannotResumeTheSequence(string interruption)
    {
        var simulator = Ready();
        Assert.Null(simulator.StartLubrication());
        simulator.AdvanceLubrication(TimeSpan.FromSeconds(42));
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.True(simulator.IsLubricating);
        if (interruption == "Disconnect") simulator.Disconnect();
        else if (Enum.TryParse<MipecFault>(interruption, out var fault)) simulator.ToggleFault(fault);
        else Assert.Null(simulator.Execute(Enum.Parse<MipecAction>(interruption)));
        Assert.False(simulator.IsLubricating);
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.Equal("MipecLubricationInterrupted", simulator.LubricationStatusKey);
        simulator.AdvanceLubrication(TimeSpan.FromMinutes(10));
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.True(simulator.LubricationRun!.Progress < 100);
    }
}
