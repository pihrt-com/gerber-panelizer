using GerberPanelizer.Core.Machines.Mipec;
using GerberPanelizer.Core.Geometry;
using GerberPanelizer.Core.Models;
using GerberPanelizer.Core.Panelization;
using Xunit;

namespace GerberPanelizer.Core.Tests;

public sealed class MipecTests
{
    private static MipecTool Tool(int number, int? slot) => new(number, $"Tool {number}", "Drill", 0.8, 30, -0.1, "Note", slot);

    [Theory]
    [InlineData("Drill", MipecToolKind.Drill)]
    [InlineData(" vrták ", MipecToolKind.Drill)]
    [InlineData("Fréza", MipecToolKind.Mill)]
    [InlineData("Cutter", MipecToolKind.Mill)]
    [InlineData("Engraver", MipecToolKind.Engraver)]
    [InlineData("Custom tool", MipecToolKind.Other)]
    public void ToolKindRecognizesExistingLibraryTypes(string type, MipecToolKind kind) =>
        Assert.Equal(kind, (Tool(1, 1) with { Type = type }).Kind);

    [Fact]
    public void LibraryRoundTripsAndRejectsDuplicateAndInvalidEntries()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mipec-{Guid.NewGuid():N}.json");
        try
        {
            var library = new MipecToolLibrary([Tool(1, 1), Tool(2, 12)]);
            library.Save(path);
            Assert.Equal(library.Tools.ToArray(), MipecToolLibrary.Load(path).Tools.ToArray());
            Assert.Throws<InvalidDataException>(() => library.SaveTool(null, Tool(1, null)));
            Assert.Throws<InvalidDataException>(() => library.SaveTool(null, Tool(3, 12)));
            Assert.Throws<InvalidDataException>(() => library.SaveTool(null, Tool(3, 13)));
            Assert.Throws<InvalidDataException>(() => library.SaveTool(null, Tool(3, 4) with { Diameter = double.NaN }));
            Assert.Equal(2, library.Tools.Count);
            var modified = library.SaveTool(1, Tool(7, 3)).Remove(2);
            modified.Save(path);
            Assert.Equal(Tool(7, 3), Assert.Single(MipecToolLibrary.Load(path).Tools));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MagazineTracksOnePhysicalLocationForEachSimulatedTool()
    {
        var simulator = new MipecSimulator();
        simulator.LoadLibrary(new MipecToolLibrary([Tool(1, 1), Tool(2, 12)]));
        Assert.Equal(12, simulator.Slots.Count);
        Assert.All(simulator.Slots, slot => Assert.Equal(MipecOccupancy.Unknown, slot.Occupancy));
        simulator.Connect();
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Equal("MipecBlockedTool", simulator.Execute(MipecAction.Take, slot: 2));
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 1));
        Assert.Equal(MipecOccupancy.Empty, simulator.Slots[0].Occupancy);
        Assert.Equal(1, simulator.Snapshot.ToolNumber);
        Assert.Equal("MipecBlockedTool", simulator.Execute(MipecAction.Take, slot: 12));
        Assert.Null(simulator.Execute(MipecAction.Change, slot: 12));
        Assert.Equal(MipecOccupancy.Occupied, simulator.Slots[0].Occupancy);
        Assert.Equal(MipecOccupancy.Empty, simulator.Slots[11].Occupancy);
        Assert.Null(simulator.Execute(MipecAction.Return));
        Assert.Equal(MipecSpindleTool.Empty, simulator.Snapshot.ToolState);
        Assert.Equal(MipecOccupancy.Occupied, simulator.Slots[11].Occupancy);
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 12));
        Assert.Null(simulator.Execute(MipecAction.Open));
        Assert.Null(simulator.Execute(MipecAction.Release));
        Assert.Equal(MipecOccupancy.Empty, simulator.Slots[11].Occupancy);
        Assert.Equal("MipecBlockedTool", simulator.Execute(MipecAction.Take, slot: 12));
    }

    [Fact]
    public void JogChecksMachineCoordinatesAndZeroChangesOnlyWorkOrigin()
    {
        var simulator = new MipecSimulator();
        Assert.Equal("MipecBlockedConnection", simulator.Execute(MipecAction.Jog, "X", 1));
        var observed = new List<MipecState>();
        simulator.Changed += () => observed.Add(simulator.Snapshot.State);
        simulator.Connect();
        Assert.Null(simulator.Execute(MipecAction.Reference, "Z"));
        Assert.Equal(MipecState.NotReferenced, simulator.Snapshot.State);
        Assert.NotNull(simulator.Execute(MipecAction.Jog, "X", 1));
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Contains(MipecState.Initializing, observed);
        Assert.Contains(MipecState.Referencing, observed);
        Assert.Null(simulator.Execute(MipecAction.Jog, "X", MipecSimulator.Travel));
        Assert.Null(simulator.Execute(MipecAction.Zero, "X"));
        Assert.Equal(MipecSimulator.Travel, simulator.Snapshot.Position.X);
        Assert.Equal("MipecBlockedRange", simulator.Execute(MipecAction.Jog, "X", 1));
        Assert.Equal("MipecBlockedRange", simulator.Execute(MipecAction.Jog, "X", double.NaN));
        Assert.Null(simulator.Execute(MipecAction.Jog, "X", -1));
        Assert.Null(simulator.Execute(MipecAction.GoToZero));
        Assert.Equal(MipecSimulator.Travel - 1, simulator.Snapshot.Position.X);
        for (var tick = 0; tick < 30 && simulator.IsReturningToZero; tick++)
            Assert.Null(simulator.AdvanceReturnToZero());
        Assert.False(simulator.IsReturningToZero);
        Assert.Equal(MipecSimulator.Travel, simulator.Snapshot.Position.X);
    }

    [Fact]
    public void ZReferencePreservesXyPositionAndWorkOriginAndAllAxesCanThenReference()
    {
        var simulator = new MipecSimulator();
        simulator.Connect();
        Assert.Null(simulator.StartReference("Z"));
        for (var tick = 0; tick < 10; tick++) simulator.AdvanceReference();
        Assert.Equal(MipecState.NotReferenced, simulator.Snapshot.State);
        Assert.False(simulator.Snapshot.Referenced);
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Null(simulator.Execute(MipecAction.Jog, "X", 3));
        Assert.Null(simulator.Execute(MipecAction.Zero, "X"));
        Assert.Null(simulator.Execute(MipecAction.Jog, "Y", 5));
        Assert.Null(simulator.Execute(MipecAction.Zero, "Y"));
        Assert.Null(simulator.Execute(MipecAction.Jog, "Z", -10));
        Assert.Null(simulator.StartReference("Z"));
        Assert.Equal(MipecState.Referencing, simulator.Snapshot.State);
        Assert.Equal(new MipecPosition(3, 5, -10), simulator.Snapshot.Position);
        Assert.NotNull(simulator.Execute(MipecAction.Jog, "X", 1));
        simulator.AdvanceReference();
        Assert.InRange(simulator.Snapshot.Position.Z, -9.99, -0.01);
        Assert.InRange(simulator.ReferenceRun!.Progress, 0.01, 0.99);
        for (var tick = 0; tick < 10; tick++) simulator.AdvanceReference();
        Assert.Equal(new MipecPosition(3, 5, 0), simulator.Snapshot.Position);
        Assert.Equal(new MipecPosition(3, 5, 0), simulator.Snapshot.Origin);
        Assert.Equal("MipecReferenceCompleted", simulator.ReferenceRun!.ResultKey);
        Assert.False(simulator.IsReferencing);

        Assert.Null(simulator.StartReference(null));
        Assert.True(simulator.IsReferencing);
        for (var tick = 0; tick < 10; tick++) simulator.AdvanceReference();
        Assert.Equal(default, simulator.Snapshot.Position);
        Assert.Equal(default, simulator.Snapshot.Origin);
        Assert.True(simulator.Snapshot.Referenced);
        Assert.Equal(MipecState.Idle, simulator.Snapshot.State);
    }

    [Theory]
    [InlineData(false, "MipecLubricationCompleted")]
    [InlineData(true, "MipecLubricationInterrupted")]
    public void LubricationRequiresAVirtualToolAndStopsAtCompletionOrFault(bool fault, string result)
    {
        var simulator = new MipecSimulator();
        simulator.LoadLibrary(new([Tool(1, 1)]));
        simulator.Connect();
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Equal("MipecBlockedTool", simulator.StartLubrication());
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 1));
        Assert.Null(simulator.StartLubrication());
        Assert.True(simulator.IsLubricating);
        Assert.True(simulator.Snapshot.SpindleOn);
        Assert.NotNull(simulator.Execute(MipecAction.Jog, "Z", 1));
        if (fault) simulator.ToggleFault(MipecFault.Cover);
        for (var tick = 0; tick < 30; tick++) simulator.AdvanceLubrication();
        Assert.False(simulator.IsLubricating);
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.Equal(1, simulator.Snapshot.ToolNumber);
        Assert.Equal(result, simulator.LubricationStatusKey);
    }

    [Fact]
    public void SpindleRequiresALoadedToolAndAClosedCollet()
    {
        var simulator = new MipecSimulator();
        simulator.LoadLibrary(new([Tool(1, 1)]));
        simulator.Connect();
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Equal("MipecBlockedTool", simulator.Execute(MipecAction.SpindleOn));
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 1));
        Assert.Null(simulator.Execute(MipecAction.Open));
        Assert.Equal("MipecBlockedCollet", simulator.Execute(MipecAction.SpindleOn));
        Assert.Null(simulator.Execute(MipecAction.Close));
        Assert.Null(simulator.Execute(MipecAction.SpindleOn));
        Assert.True(simulator.Snapshot.SpindleOn);
        Assert.NotNull(simulator.Execute(MipecAction.Open));
        Assert.NotNull(simulator.Execute(MipecAction.Return));
        Assert.Null(simulator.Execute(MipecAction.SpindleOff));
        Assert.Null(simulator.Execute(MipecAction.Return));
        Assert.Equal("MipecBlockedTool", simulator.Execute(MipecAction.SpindleOn));
        Assert.False(simulator.Snapshot.SpindleOn);
    }

    [Theory]
    [InlineData(MipecFault.Cover, "MipecBlockedCover")]
    [InlineData(MipecFault.Air, "MipecBlockedAir")]
    [InlineData(MipecFault.Emergency, "MipecStateEmergency")]
    [InlineData(MipecFault.Reference, "MipecBlockedReference")]
    [InlineData(null, "MipecBlockedConnection")]
    [InlineData(null, "MipecReferenceStopped")]
    public void FaultStopOrDisconnectInterruptsSimulatedReference(MipecFault? fault, string result)
    {
        var simulator = new MipecSimulator();
        simulator.Connect();
        Assert.Null(simulator.StartReference(null));
        simulator.AdvanceReference();
        if (fault is { } injected) simulator.ToggleFault(injected);
        else if (result == "MipecBlockedConnection") simulator.Disconnect();
        else Assert.Null(simulator.Execute(MipecAction.Stop));
        Assert.False(simulator.IsReferencing);
        Assert.Equal(result, simulator.ReferenceRun!.ResultKey);
        Assert.InRange(simulator.ReferenceRun.Progress, 0.01, 0.99);
        var stopped = simulator.Snapshot;
        for (var tick = 0; tick < 10; tick++) simulator.AdvanceReference();
        Assert.Equal(stopped, simulator.Snapshot);
        Assert.NotEqual(true, stopped.Referenced);
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("stop")]
    [InlineData("fault")]
    [InlineData("disconnect")]
    public void ReturnToWorkZeroMovesZThenXyAndCanBeInterrupted(string interruption)
    {
        var simulator = new MipecSimulator();
        simulator.Connect();
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Null(simulator.Execute(MipecAction.Jog, "X", 2));
        Assert.Null(simulator.Execute(MipecAction.Zero, "X"));
        Assert.Null(simulator.Execute(MipecAction.Jog, "X", 6));
        Assert.Null(simulator.Execute(MipecAction.Jog, "Y", 4));
        Assert.Null(simulator.Execute(MipecAction.Jog, "Z", -1));
        var initial = simulator.Snapshot.Position;
        var origin = simulator.Snapshot.Origin;

        Assert.Null(simulator.Execute(MipecAction.GoToZero));
        Assert.True(simulator.IsReturningToZero);
        Assert.Equal(initial, simulator.Snapshot.Position);
        Assert.Equal("MipecBlockedState", simulator.Execute(MipecAction.Jog, "X", 1));
        Assert.Null(simulator.AdvanceReturnToZero());
        Assert.Equal(initial.X, simulator.Snapshot.Position.X);
        Assert.True(simulator.Snapshot.Position.Z > initial.Z);

        switch (interruption)
        {
            case "stop": Assert.Null(simulator.Execute(MipecAction.Stop)); break;
            case "fault": simulator.ToggleFault(MipecFault.Cover); break;
            case "disconnect": simulator.Disconnect(); break;
            default:
                for (var tick = 0; tick < 40 && simulator.IsReturningToZero; tick++)
                {
                    var previous = simulator.Snapshot.Position;
                    Assert.Null(simulator.AdvanceReturnToZero());
                    var current = simulator.Snapshot.Position;
                    if (current.X != previous.X || current.Y != previous.Y) Assert.Equal(origin.Z + 2, current.Z);
                }
                Assert.Equal(origin, simulator.Snapshot.Position);
                Assert.Equal(origin, simulator.Snapshot.Origin);
                break;
        }

        Assert.False(simulator.IsReturningToZero);
        var stopped = simulator.Snapshot.Position;
        Assert.Null(simulator.AdvanceReturnToZero());
        Assert.Equal(stopped, simulator.Snapshot.Position);
    }

    [Fact]
    public void PauseRequiresExplicitResumeAndStopDiscardsTheJob()
    {
        var simulator = ReadyWithJob();
        var observed = new List<MipecState>();
        simulator.Changed += () => observed.Add(simulator.Snapshot.State);
        Assert.NotNull(simulator.Execute(MipecAction.Advance));
        Assert.NotNull(simulator.Execute(MipecAction.Pause));
        Assert.Null(simulator.Execute(MipecAction.Start));
        Assert.Null(simulator.Execute(MipecAction.Advance));
        var positionBeforePause = simulator.PanelFrame!.Position;
        Assert.NotNull(simulator.Execute(MipecAction.Jog, "X", 1));
        Assert.Null(simulator.Execute(MipecAction.Pause));
        Assert.NotNull(simulator.Execute(MipecAction.Advance));
        Assert.Equal(positionBeforePause, simulator.PanelFrame!.Position);
        Assert.Null(simulator.Execute(MipecAction.Start));
        Assert.Null(simulator.Execute(MipecAction.Stop));
        Assert.Contains(MipecState.Braking, observed);
        Assert.Equal(0, simulator.Snapshot.Total);
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.NotNull(simulator.Execute(MipecAction.Start));
    }

    [Theory]
    [InlineData(MipecFault.Cover, MipecState.Waiting)]
    [InlineData(MipecFault.Air, MipecState.NoAir)]
    [InlineData(MipecFault.Reference, MipecState.Waiting)]
    [InlineData(MipecFault.Emergency, MipecState.Emergency)]
    public void FaultStopsSimulationAndNeverResumesAutomatically(MipecFault fault, MipecState expected)
    {
        var simulator = ReadyWithJob();
        Assert.Null(simulator.Execute(MipecAction.Start));
        simulator.ToggleFault(fault);
        Assert.Equal(expected, simulator.Snapshot.State);
        Assert.False(simulator.Snapshot.SpindleOn);
        Assert.NotNull(simulator.Execute(MipecAction.Jog, "X", 1));
        Assert.NotNull(simulator.Execute(MipecAction.Advance));
        Assert.NotNull(simulator.Execute(MipecAction.Recover));
        simulator.ToggleFault(fault);
        Assert.Equal(MipecState.Waiting, simulator.Snapshot.State);
        Assert.NotNull(simulator.Execute(MipecAction.Start));
        Assert.Null(simulator.Execute(MipecAction.Recover));
        Assert.Equal(0, simulator.Snapshot.Total);
        Assert.NotEqual(MipecState.Active, simulator.Snapshot.State);
    }

    [Theory]
    [InlineData(MipecState.Initializing)]
    [InlineData(MipecState.Emergency)]
    [InlineData(MipecState.NotReferenced)]
    [InlineData(MipecState.Referencing)]
    [InlineData(MipecState.Active)]
    [InlineData(MipecState.Braking)]
    [InlineData(MipecState.Pause)]
    [InlineData(MipecState.Waiting)]
    [InlineData(MipecState.NoAir)]
    [InlineData(MipecState.Unknown)]
    public void OnlyIdleAllowsNewManualMotion(MipecState state)
    {
        var snapshot = ReadyWithJob().Snapshot with { State = state };
        Assert.NotNull(MipecSafetyInterlocks.BlockReason(snapshot, MipecAction.Jog, true, true, true));
    }

    [Fact]
    public void UnknownInterlocksFailClosedEvenWhenTheControllerReportsIdle()
    {
        var state = ReadyWithJob().Snapshot;
        Assert.Null(MipecSafetyInterlocks.BlockReason(state, MipecAction.Jog, true, true, true));
        Assert.NotNull(MipecSafetyInterlocks.BlockReason(state with { CoverClosed = null }, MipecAction.Jog, true, true, true));
        Assert.NotNull(MipecSafetyInterlocks.BlockReason(state with { AirAvailable = null }, MipecAction.Reference, true, true, true));
        Assert.NotNull(MipecSafetyInterlocks.BlockReason(state with { ColletClosed = null }, MipecAction.Jog, true, true, true));
        Assert.NotNull(MipecSafetyInterlocks.BlockReason(state with { Referenced = null }, MipecAction.Jog, true, true, true));
        Assert.NotNull(MipecSafetyInterlocks.BlockReason(state, MipecAction.Jog, false, true, true));
        Assert.NotNull(MipecSafetyInterlocks.BlockReason(state, MipecAction.Jog, true, false, true));
        Assert.NotNull(MipecSafetyInterlocks.BlockReason(state, MipecAction.Jog, true, true, false));
    }

    private static MipecSimulator ReadyWithJob()
    {
        const string drill = "M48\nMETRIC,TZ,000.000\nT1C0.800\n%\nT1\nX2000Y1000\nM30\n";
        var bounds = new PcbBounds(0, 0, 10, 5);
        var board = new ImportedBoard("fixture", "Test", [
            new("drill.drl", "", ManufacturingLayerKind.Drill, FileFormat.Excellon, drill, bounds, []),
        ], bounds);
        var tools = new[] { Tool(1, 1) };
        var plan = MipecPanelPlanner.AssignTools(MipecPanelPlanner.ReadGeometry([new BoardPlacement(board, default)]), tools);
        var simulator = new MipecSimulator();
        simulator.LoadLibrary(new MipecToolLibrary(tools));
        simulator.Connect();
        Assert.Null(simulator.Execute(MipecAction.Reference));
        Assert.Null(simulator.Execute(MipecAction.Take, slot: 1));
        Assert.Null(simulator.PreparePanelSimulation(MipecPanelSimulation.Build(plan)));
        return simulator;
    }
}
